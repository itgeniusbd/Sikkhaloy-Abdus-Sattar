using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Push;

namespace Sikkhaloy.SyncApi.Services.Push;

/// <summary>
/// Automatic due push. Once an hour (only from 10:00 am to 8:00 pm Bangladesh time) every school that switched on
/// "auto due push" (Hybrid_Push_Setting.AutoDueOn) is checked: a student who still owes a fee whose end date has passed gets the due push
/// (per-student total and heads, text or voice by the school's payment mode) exactly once per end date. Nothing is kept in memory:
/// the once-only rule is the log row with RefKey "dueauto:{StudentID}:{yyyyMMdd}" (yyyyMMdd = the newest passed end date still unpaid), so a restart
/// or a second run never sends the same one twice. Students without a phone that has push on are skipped and picked up on a later run.
/// Config (optional): AutoDuePush:Enabled (true), AutoDuePush:IntervalMinutes (60), AutoDuePush:StartHour (10), AutoDuePush:EndHour (20),
/// AutoDuePush:WindowDays (25, at most 28), AutoDuePush:MaxPerSchool (2000).
/// </summary>
public sealed class AutoDuePushWorker : BackgroundService
{
    private readonly PushStore _store;
    private readonly PushNotifier _push;
    private readonly IServiceScopeFactory _scopes;
    private readonly IConfiguration _config;
    private readonly ILogger<AutoDuePushWorker> _log;

    public AutoDuePushWorker(PushStore store, PushNotifier push, IServiceScopeFactory scopes, IConfiguration config, ILogger<AutoDuePushWorker> log)
    {
        _store = store;
        _push = push;
        _scopes = scopes;
        _config = config;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_config.GetValue("AutoDuePush:Enabled", true))
        {
            _log.LogInformation("Automatic due push is switched off (AutoDuePush:Enabled = false).");
            return;
        }
        var interval = TimeSpan.FromMinutes(Math.Max(10, _config.GetValue("AutoDuePush:IntervalMinutes", 60)));
        var startHour = Math.Clamp(_config.GetValue("AutoDuePush:StartHour", 10), 0, 23);
        var endHour = Math.Clamp(_config.GetValue("AutoDuePush:EndHour", 20), startHour + 1, 24);
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var hour = LocalNow().Hour;
                    if (hour >= startHour && hour < endHour)
                        await RunOnceAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Automatic due push cycle failed.");
                }
                await Task.Delay(interval, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    private static DateTime LocalNow()
    {
        foreach (var id in new[] { "Bangladesh Standard Time", "Asia/Dhaka" })
        {
            try
            {
                return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(id));
            }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
            }
        }
        return DateTime.Now;
    }

    /// <summary>One pass over all schools with the switch on. Returns how many pushes were queued (also used by tests / one-off runs).</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var queued = 0;
        var window = Math.Clamp(_config.GetValue("AutoDuePush:WindowDays", 25), 1, 28);
        var max = Math.Clamp(_config.GetValue("AutoDuePush:MaxPerSchool", 2000), 1, 5000);
        foreach (var schoolId in await _store.ListAutoDueSchoolsAsync(ct))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                queued += await RunSchoolAsync(schoolId, window, max, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "Automatic due push failed for school {SchoolID}.", schoolId);
            }
        }
        return queued;
    }

    private async Task<int> RunSchoolAsync(int schoolId, int window, int max, CancellationToken ct)
    {
        var settings = await _push.ActiveSettingsAsync(schoolId, ct);
        if (settings is null || !settings.Payment || !settings.AutoDue)
            return 0;
        var (year, candidates) = await _store.AutoDueCandidatesAsync(schoolId, window, max, ct);
        if (candidates.Count == 0)
            return 0;
        var sent = await _store.AutoDueSentKeysAsync(schoolId, ct);
        var session = new SessionSnapshot { SchoolID = schoolId, EducationYearID = year, UserName = "auto-due", Role = "System" };
        await using var scope = _scopes.CreateAsyncScope();
        var reports = scope.ServiceProvider.GetRequiredService<ReportsService>();
        var queued = 0;
        foreach (var student in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var key = $"dueauto:{student.StudentId}:{student.LastEnd:yyyyMMdd}";
            if (sent.Contains(key) || string.IsNullOrWhiteSpace(student.Code))
                continue;
            if (await _push.CountStudentDevicesAsync(schoolId, student.StudentId, ct) == 0)
                continue;
            var detail = await reports.GetDueDetailsAsync(session, student.Code, "%", ct);
            if (detail.StudentID <= 0 || detail.Due <= 0)
                continue;
            var heads = string.Join(", ", detail.Lines.Select(x => $"{x.Role}: {x.PayFor} - {x.Due:0.##} \u099f\u09be\u0995\u09be"));
            var outcome = await _push.NotifyStudentDueAsync(session, detail.StudentID, detail.ID, detail.Name, detail.Due, heads, ct, key);
            if (outcome.Status == "queued")
            {
                queued++;
                sent.Add(key);
            }
        }
        if (queued > 0)
            _log.LogInformation("Automatic due push: school {SchoolID} queued {Count} pushes.", schoolId, queued);
        return queued;
    }
}
