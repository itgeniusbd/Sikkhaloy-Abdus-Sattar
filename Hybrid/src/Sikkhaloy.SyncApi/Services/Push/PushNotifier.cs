using System.Text.RegularExpressions;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Push;

namespace Sikkhaloy.SyncApi.Services.Push;

/// <summary>
/// Push side of the existing flows (called next to the SMS, never instead of the flow itself; every method swallows
/// its own errors so a push problem can never break saving a notice / receipt / attendance / result):
///   notice + homework  -> students (guardians) of the notice's classes      (StudentManagementService.SaveNoticeAsync)
///   absent / late      -> that student's devices                            (PaymentSmsService.TrySendManualAttendanceAsync)
///   fee receipt        -> that student's devices                            (PaymentSmsService.TryNotifyAfterCollectAsync)
///   result publish     -> students of the class                             (SyncController exam/publish)
/// Text is Bengali, the school name is the title, a tap opens the matching student-portal page.
/// </summary>
public sealed partial class PushNotifier
{
    /// <summary>How long a fee-receipt / attendance SMS waits for the push outcome before it is sent anyway.</summary>
    private static readonly TimeSpan DeliverNowTimeout = TimeSpan.FromSeconds(15);

    private readonly PushStore _store;
    private readonly PushDispatcher _dispatcher;
    private readonly WebPushSender _sender;
    private readonly ILogger<PushNotifier> _log;

    public PushNotifier(PushStore store, PushDispatcher dispatcher, WebPushSender sender, ILogger<PushNotifier> log)
    {
        _store = store;
        _dispatcher = dispatcher;
        _sender = sender;
        _log = log;
    }

    public PushStore Store => _store;
    public WebPushSender Sender => _sender;

    /// <summary>Settings when push can go to this school now (keys + tables + school switch), else null.</summary>
    public async Task<PushSettingsDto?> ActiveSettingsAsync(int schoolId, CancellationToken ct)
    {
        if (schoolId <= 0 || !_sender.IsConfigured || !await _store.SchemaReadyAsync(ct))
            return null;
        var settings = await _store.GetSettingsAsync(schoolId, ct);
        return settings.Enabled ? settings : null;
    }

    /// <summary>Logs and queues a job. 0 = not queued (not configured / queue full).</summary>
    public async Task<long> QueueAsync(PushAudienceSpec audience, string kind, PushPayload payload, string? refKey,
        string? audienceText, int? createdBy, string? createdByName, CancellationToken ct)
    {
        var logId = await _store.CreateLogAsync(audience.SchoolID, kind, refKey, payload.Title, payload.Body, payload.Url,
            audienceText, createdBy, createdByName, ct);
        if (logId <= 0)
            return 0;
        if (_dispatcher.Enqueue(new PushJob { LogId = logId, Kind = kind, Audience = audience, Payload = payload }))
            return logId;
        await _store.UpdateLogAsync(logId, 0, 0, 0, 0, "dropped", true, CancellationToken.None);
        return 0;
    }

    /// <summary>Sends now (bounded by <see cref="DeliverNowTimeout"/>) and returns the counts.</summary>
    public async Task<PushJobResult> DeliverNowAsync(PushAudienceSpec audience, string kind, PushPayload payload, string? refKey,
        CancellationToken ct)
    {
        var logId = await _store.CreateLogAsync(audience.SchoolID, kind, refKey, payload.Title, payload.Body, payload.Url,
            null, null, null, ct);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(DeliverNowTimeout);
        try
        {
            return await _dispatcher.RunAsync(new PushJob { LogId = logId, Kind = kind, Audience = audience, Payload = payload }, cts.Token);
        }
        catch (OperationCanceledException)
        {
            await _store.UpdateLogAsync(logId, 0, 0, 0, 0, "timeout", true, CancellationToken.None);
            return PushJobResult.None;
        }
    }

    // ------------------------------------------------------------------ triggers

    /// <summary>Class notice / homework (fire and forget).</summary>
    public async Task NotifyNoticeAsync(SessionSnapshot session, int noticeId, string title, string? notice, bool homework,
        IReadOnlyList<int> classIds)
    {
        try
        {
            var settings = await ActiveSettingsAsync(session.SchoolID, CancellationToken.None);
            if (settings is null || (homework ? !settings.Homework : !settings.Notice) || classIds.Count == 0)
                return;
            var school = await _store.SchoolNameAsync(session.SchoolID, session.SchoolName, CancellationToken.None);
            var head = (homework ? "হোমওয়ার্ক: " : "নোটিশ: ") + Clean(title, 90);
            var snippet = Clean(notice, 160);
            var payload = new PushPayload
            {
                Title = school,
                Body = snippet.Length > 0 ? head + "\n" + snippet : head,
                Url = "/student/notice",
                Tag = "notice-" + noticeId,
                TtlSeconds = 3 * 24 * 3600
            };
            await QueueAsync(new PushAudienceSpec
            {
                SchoolID = session.SchoolID,
                EducationYearID = session.EducationYearID,
                ClassIds = classIds
            }, homework ? PushKinds.Homework : PushKinds.Notice, payload, "notice:" + noticeId,
                "classes:" + string.Join(",", classIds), session.RegistrationID, session.UserName, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Push: notice {NoticeId} push failed.", noticeId);
        }
    }

    /// <summary>Exam / cumulative result published for a class (once per class + exam per day).</summary>
    public async Task NotifyResultAsync(SessionSnapshot session, int classId, int examId, bool cumulative)
    {
        try
        {
            var settings = await ActiveSettingsAsync(session.SchoolID, CancellationToken.None);
            if (settings is null || !settings.Result || classId <= 0 || examId <= 0)
                return;
            var refKey = $"result:{(cumulative ? "c" : "e")}{examId}:{classId}:{DateTime.Now:yyyyMMdd}";
            if (await _store.FindLogByRefAsync(session.SchoolID, PushKinds.Result, refKey, CancellationToken.None) is not null)
                return;
            var school = await _store.SchoolNameAsync(session.SchoolID, session.SchoolName, CancellationToken.None);
            var exam = await _store.ExamNameAsync(session.SchoolID, examId, cumulative, CancellationToken.None);
            var payload = new PushPayload
            {
                Title = school,
                Body = (string.IsNullOrWhiteSpace(exam) ? "পরীক্ষার" : Clean(exam, 80)) + " ফলাফল প্রকাশিত হয়েছে। দেখতে ট্যাপ করুন।",
                Url = cumulative ? "/student/result" : "/student/exam",
                Tag = $"result-{(cumulative ? "c" : "e")}{examId}",
                TtlSeconds = 7 * 24 * 3600
            };
            await QueueAsync(new PushAudienceSpec
            {
                SchoolID = session.SchoolID,
                EducationYearID = session.EducationYearID,
                ClassIds = [classId]
            }, PushKinds.Result, payload, refKey, "class:" + classId, session.RegistrationID, session.UserName, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Push: result push failed (class {ClassId}, exam {ExamId}).", classId, examId);
        }
    }

    /// <summary>
    /// Absent / late / bunk push for one student (once per student per day). True = the school chose
    /// "skip the attendance SMS when the push arrived" and at least one device accepted it.
    /// </summary>
    public async Task<bool> NotifyAttendanceAsync(SessionSnapshot session, int studentId, string? code, string? name,
        string status, DateTime date, CancellationToken ct)
    {
        try
        {
            var settings = await ActiveSettingsAsync(session.SchoolID, ct);
            if (settings is null || !settings.Attendance || studentId <= 0)
                return false;
            var refKey = $"att:{studentId}:{date:yyyyMMdd}";
            var prior = await _store.FindLogByRefAsync(session.SchoolID, PushKinds.Attendance, refKey, ct);
            if (prior is not null)
                return settings.SkipAttendanceSms && prior.Sent > 0;

            var label = status switch
            {
                "Late" => "দেরিতে উপস্থিত হয়েছে",
                "Bunk" => "ক্লাস ফাঁকি দিয়েছে (বাঙ্ক)",
                _ => "অনুপস্থিত"
            };
            var school = await _store.SchoolNameAsync(session.SchoolID, session.SchoolName, ct);
            var who = string.IsNullOrWhiteSpace(code) ? Clean(name, 60) : $"{Clean(name, 60)} (আইডি: {code!.Trim()})";
            var payload = new PushPayload
            {
                Title = school,
                Body = $"{who} {date:dd/MM/yyyy} তারিখে {label}।",
                Url = "/student/attendance",
                Tag = $"att-{studentId}-{date:yyyyMMdd}",
                TtlSeconds = 24 * 3600,
                Urgent = true
            };
            var audience = new PushAudienceSpec { SchoolID = session.SchoolID, StudentIds = [studentId] };
            if (!settings.SkipAttendanceSms)
            {
                await QueueAsync(audience, PushKinds.Attendance, payload, refKey, "student:" + studentId, null, null, ct);
                return false;
            }
            var result = await DeliverNowAsync(audience, PushKinds.Attendance, payload, refKey, ct);
            return result.Sent > 0;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Push: attendance push failed (student {StudentId}).", studentId);
            return false;
        }
    }

    /// <summary>
    /// Fee receipt push for one student. True = "পুশ গেলে SMS পাঠাবে না" is on and at least one device accepted it.
    /// </summary>
    public async Task<bool> NotifyPaymentAsync(SessionSnapshot session, int studentId, string? code, string? name,
        decimal amount, string? receiptNo, bool smsWanted, CancellationToken ct)
    {
        try
        {
            var settings = await ActiveSettingsAsync(session.SchoolID, ct);
            if (settings is null || !settings.Payment || studentId <= 0)
                return false;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(code))
            {
                var st = await _store.StudentAsync(session.SchoolID, studentId, ct);
                if (st is { } found)
                {
                    code = string.IsNullOrWhiteSpace(code) ? found.Code : code;
                    name = string.IsNullOrWhiteSpace(name) ? found.Name : name;
                }
            }
            var school = await _store.SchoolNameAsync(session.SchoolID, session.SchoolName, ct);
            var paid = amount == decimal.Truncate(amount) ? decimal.Truncate(amount).ToString("0") : amount.ToString("0.00");
            var who = string.IsNullOrWhiteSpace(code) ? Clean(name, 60) : $"{Clean(name, 60)} (আইডি: {code!.Trim()})";
            var receipt = string.IsNullOrWhiteSpace(receiptNo) ? "" : $" রসিদ নং: {receiptNo.Trim()}।";
            var payload = new PushPayload
            {
                Title = school,
                Body = $"{who} এর {paid} টাকা জমা হয়েছে।{receipt}",
                Url = "/student/accounts",
                Tag = "pay-" + (string.IsNullOrWhiteSpace(receiptNo) ? studentId.ToString() : receiptNo.Trim()),
                TtlSeconds = 3 * 24 * 3600
            };
            var refKey = string.IsNullOrWhiteSpace(receiptNo) ? null : "pay:" + receiptNo.Trim();
            var audience = new PushAudienceSpec { SchoolID = session.SchoolID, StudentIds = [studentId] };
            if (!smsWanted || !settings.SkipSmsWhenPushed)
            {
                await QueueAsync(audience, PushKinds.Payment, payload, refKey, "student:" + studentId, null, null, ct);
                return false;
            }
            var result = await DeliverNowAsync(audience, PushKinds.Payment, payload, refKey, ct);
            return result.Sent > 0;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Push: receipt push failed (student {StudentId}).", studentId);
            return false;
        }
    }

    /// <summary>Plain text for a notification: no HTML tags / entities, one line, at most <paramref name="max"/> chars.</summary>
    public static string Clean(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";
        var plain = TagRegex().Replace(text, " ");
        plain = System.Net.WebUtility.HtmlDecode(plain);
        plain = SpaceRegex().Replace(plain, " ").Trim();
        return plain.Length > max ? plain[..(max - 1)].TrimEnd() + "…" : plain;
    }

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();
}
