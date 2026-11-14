using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Sikkhaloy.Shared.Push;

namespace Sikkhaloy.SyncApi.Services.Push;

/// <summary>What the service worker shows (sw.js reads title / body / url / tag / icon / badge).</summary>
public sealed class PushPayload
{
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";
    /// <summary>Hybrid route opened on tap ("/student/notice"); the service worker keeps it on its own origin.</summary>
    public string Url { get; init; } = "/";
    /// <summary>Same tag = a newer notification replaces the older one on the phone.</summary>
    public string? Tag { get; init; }
    public int TtlSeconds { get; init; } = 3 * 24 * 3600;
    public bool Urgent { get; init; }
    /// <summary>Lock-screen call alert. The phone shows it and vibrates; it cannot play a looping ringtone while the screen is off.</summary>
    public bool Call { get; init; }
    public string? Topic { get; init; }
    /// <summary>Saved notice audio. Kept off the phone notification JSON.</summary>
    public string? AudioUrl { get; init; }
    /// <summary>Saved ringtone. Kept off the phone notification JSON.</summary>
    public string? RingtoneUrl { get; init; }
    /// <summary>
    /// <see cref="PushModes"/>: text or voice. For voice the dispatcher speaks <see cref="Body"/> with the school's natural
    /// voice (<see cref="PushVoiceMaker"/>) and attaches the file; if that fails the push goes out as text.
    /// </summary>
    public string VoiceMode { get; init; } = PushModes.Text;
    /// <summary>The spoken copy is attached: a tap opens the voice screen, where the guardian can play it.</summary>
    public bool Voiced { get; init; }
    /// <summary>Phone text when it must differ from <see cref="Body"/> (voice only). The full Body still goes to the log and the notification list.</summary>
    public string? NoticeBody { get; init; }

    /// <summary>What the phone notification shows.</summary>
    public string ShownBody => string.IsNullOrWhiteSpace(NoticeBody) ? Body : NoticeBody;

    /// <summary>Full notice/receipt text to speak. Never the "tap to listen" tray placeholder.</summary>
    public string SpokenText
    {
        get
        {
            var text = (Body ?? "").Trim();
            return IsListenPlaceholder(text) ? "" : text;
        }
    }

    public static bool IsListenPlaceholder(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0)
            return false;
        return t.Contains("ভয়েস বার্তা", StringComparison.Ordinal)
            && (t.Contains("ট্যাপ করুন", StringComparison.Ordinal) || t.Contains("টেপ করুন", StringComparison.Ordinal));
    }

    private PushPayload Copy(string? audioUrl, bool voiced, string voiceMode, string? noticeBody, bool call, bool urgent, string? ringtoneUrl) => new()
    {
        Title = Title, Body = Body, Url = Url, Tag = Tag, TtlSeconds = TtlSeconds, Urgent = urgent, Call = call, Topic = Topic,
        AudioUrl = audioUrl, RingtoneUrl = ringtoneUrl, VoiceMode = voiceMode, Voiced = voiced, NoticeBody = noticeBody
    };

    /// <summary>
    /// The same push with its spoken copy. It then behaves like a voice announcement: call alert on the phone, the school's saved
    /// ringtone in the app, and the voice screen on tap.
    /// </summary>
    public PushPayload WithVoice(string audioUrl, bool voiceOnly, string voiceOnlyNotice, string? ringtoneUrl) =>
        Copy(audioUrl, true, VoiceMode, voiceOnly ? voiceOnlyNotice : null, true, true, string.IsNullOrWhiteSpace(ringtoneUrl) ? RingtoneUrl : ringtoneUrl);

    /// <summary>The same push without a voice (the voice could not be made).</summary>
    public PushPayload AsText() => Copy(AudioUrl, false, PushModes.Text, null, Call, Urgent, RingtoneUrl);

    /// <summary>
    /// Voice was wanted but no audio file could be made. Still ring as a voice call so the phone can speak the full text.
    /// </summary>
    public PushPayload AsSpokenCall() => Copy(null, true, PushModes.Voice, null, true, Urgent, RingtoneUrl);

    public string ToJson(string? urlOverride = null)
    {
        var url = string.IsNullOrWhiteSpace(urlOverride) ? Url : urlOverride;
        return JsonSerializer.Serialize(new
        {
            title = Title,
            body = ShownBody,
            url = string.IsNullOrWhiteSpace(url) ? "/" : url,
            tag = Tag,
            call = Call,
            icon = "/pwa/icon-192.png",
            badge = "/pwa/badge-72.png",
            ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });
    }
}

public sealed record PushJobResult(int Targets, int Sent, int Failed, int Expired, bool Skipped = false, string? VoiceFailure = null)
{
    public static readonly PushJobResult None = new(0, 0, 0, 0, true);
}

public sealed class PushJob
{
    public long LogId { get; init; }
    public string Kind { get; init; } = "";
    public PushAudienceSpec Audience { get; init; } = new();
    public PushPayload Payload { get; init; } = new();
}

/// <summary>
/// Background push queue (requests never wait for the push services). Two workers take jobs from a bounded channel,
/// resolve the audience to devices, send with up to 8 parallel requests, switch off gone devices (404/410) and write
/// the counts to dbo.Hybrid_Push_Log. <see cref="RunAsync"/> is also used directly when the caller needs the outcome
/// (the "skip the SMS when the push arrived" rule).
/// </summary>
public sealed class PushDispatcher : BackgroundService
{
    private const int Workers = 2;
    private const int ParallelSends = 8;

    private readonly Channel<PushJob> _queue = Channel.CreateBounded<PushJob>(new BoundedChannelOptions(5000)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = false,
        SingleWriter = false
    });

    private readonly PushStore _store;
    private readonly WebPushSender _sender;
    private readonly FcmSender _fcm;
    private readonly PushHeardLink _heard;
    private readonly PushVoiceMaker _voice;
    private readonly ILogger<PushDispatcher> _log;
    private readonly ConcurrentDictionary<long, byte> _running = new();

    public PushDispatcher(PushStore store, WebPushSender sender, FcmSender fcm, PushHeardLink heard, PushVoiceMaker voice, ILogger<PushDispatcher> log)
    {
        _store = store;
        _sender = sender;
        _fcm = fcm;
        _heard = heard;
        _voice = voice;
        _log = log;
    }

    public bool Enqueue(PushJob job)
    {
        if (_queue.Writer.TryWrite(job))
            return true;
        _log.LogWarning("Push queue full: job {Kind} for school {SchoolID} dropped.", job.Kind, job.Audience.SchoolID);
        return false;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Enumerable.Range(0, Workers).Select(_ => WorkerAsync(stoppingToken)).Append(RetentionLoopAsync(stoppingToken)));

    private async Task WorkerAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var job in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await RunAsync(job, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Push job {Kind} (log {LogId}) failed.", job.Kind, job.LogId);
                    await _store.UpdateLogAsync(job.LogId, 0, 0, 0, 0, ErrorStatus(ex), true, CancellationToken.None);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Drops read notices after 7 days and everything else after 30, so voice files do not fill the database.</summary>
    private async Task RetentionLoopAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var removed = await _store.PurgeExpiredAsync(stoppingToken);
                    if (removed.Inbox + removed.Audio + removed.Logs > 0)
                        _log.LogInformation(
                            "Push retention removed {Inbox} inbox rows, {Audio} voice files, {Logs} send logs.",
                            removed.Inbox, removed.Audio, removed.Logs);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogWarning(ex, "Push retention cleanup failed.");
                }
                await Task.Delay(TimeSpan.FromHours(6), stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Sends one job now and returns the counts (one device = one endpoint, whatever users share it).</summary>
    public async Task<PushJobResult> RunAsync(PushJob job, CancellationToken ct)
    {
        if (!_sender.IsConfigured && !_fcm.IsConfigured)
        {
            await _store.UpdateLogAsync(job.LogId, 0, 0, 0, 0, "skipped", true, CancellationToken.None);
            return PushJobResult.None;
        }
        if (job.LogId > 0 && !_running.TryAdd(job.LogId, 0))
            return PushJobResult.None;
        try
        {
            // Text / voice: the spoken copy is made here (background workers), never in the request that saved the receipt.
            var voiced = await _voice.ApplyAsync(job.Payload, job.Audience.SchoolID, ct);
            var payload = voiced.Payload;
            // a wanted voice that could not be made shows in Hybrid_Push_Log.Status as "novoice:<reason>"
            var doneStatus = voiced.Failure is null ? "done" : "novoice:" + voiced.Failure;
            await _store.WriteInboxAsync(job.LogId, job.Kind, job.Audience, payload.Title, payload.Body, payload.Url, ct);
            await _store.SetInboxMediaAsync(job.LogId, payload.AudioUrl, payload.RingtoneUrl, ct);
            var rows = _sender.IsConfigured ? await _store.LoadTargetsAsync(job.Audience, ct) : [];
            var devices = rows
                .GroupBy(t => t.Endpoint.Trim(), StringComparer.Ordinal)
                .Select(g => (Target: g.First(), Ids: g.Select(x => x.Id).Distinct().ToList()))
                .ToList();
            var apps = new List<PushStore.FcmDevice>();
            try
            {
                if (_fcm.IsConfigured)
                    apps = await _store.LoadFcmAsync(job.Audience, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "Push: FCM token list could not be loaded for log {LogId}.", job.LogId);
            }
            if (devices.Count == 0 && apps.Count == 0)
            {
                await _store.UpdateLogAsync(job.LogId, 0, 0, 0, 0, doneStatus, true, CancellationToken.None);
                return new PushJobResult(0, 0, 0, 0, VoiceFailure: voiced.Failure);
            }
            await _store.UpdateLogAsync(job.LogId, devices.Count + apps.Count, 0, 0, 0, "sending", false, CancellationToken.None);

            var openPath = job.LogId > 0
                ? (job.Kind == PushKinds.Voice || payload.Voiced ? "/voice-call?log=" : "/notifications?log=") + job.LogId
                : payload.Url;
            var json = payload.ToJson(job.LogId > 0 ? openPath : null);
            var appUrl = openPath.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? openPath
                : "https://hybrid.sikkhaloy.com" + (openPath.StartsWith('/') ? openPath : "/" + openPath);
            var sentIds = new ConcurrentBag<long>();
            var gone = new ConcurrentBag<string>();
            var failed = new ConcurrentBag<(long, string)>();
            var sentDevices = 0;
            await Parallel.ForEachAsync(devices, new ParallelOptions { MaxDegreeOfParallelism = ParallelSends, CancellationToken = ct },
                async (device, token) =>
                {
                    var outcome = await _sender.SendAsync(device.Target, json, payload.TtlSeconds, payload.Urgent,
                        payload.Topic, token);
                    switch (outcome.Status)
                    {
                        case PushSendStatus.Sent:
                            Interlocked.Increment(ref sentDevices);
                            foreach (var id in device.Ids)
                                sentIds.Add(id);
                            break;
                        case PushSendStatus.Gone:
                            gone.Add(device.Target.Endpoint);
                            break;
                        default:
                            foreach (var id in device.Ids)
                                failed.Add((id, outcome.Error ?? outcome.Status.ToString()));
                            break;
                    }
                });

            string? schoolName = null;
            var schoolId = job.Audience.SchoolID;
            if (schoolId > 0)
            {
                try
                {
                    schoolName = await _store.SchoolNameAsync(schoolId, null, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogWarning(ex, "Push: school name could not be read for school {SchoolID}.", schoolId);
                }
            }

            var goneApps = new List<long>();
            if (apps.Count > 0)
            {
                await Parallel.ForEachAsync(apps, new ParallelOptions { MaxDegreeOfParallelism = ParallelSends, CancellationToken = ct },
                    async (app, token) =>
                    {
                        try
                        {
                            var voiceCall = payload.Call || payload.Voiced || job.Kind == PushKinds.Voice;
                            var logoUrl = schoolId > 0 ? $"api/public/institutes/{schoolId}/logo" : null;
                            string? photoUrl;
                            try
                            {
                                photoUrl = PhotoFor(app, schoolId, logoUrl);
                            }
                            catch (Exception ex)
                            {
                                _log.LogWarning(ex, "Push: photo URL skipped for FCM {Id}.", app.Id);
                                photoUrl = logoUrl;
                            }
                            string? heardUrl = null;
                            try
                            {
                                if (voiceCall && job.LogId > 0)
                                {
                                    var heardUser = new PushUser(schoolId, app.UserType, app.RegistrationID, app.StudentID, app.TeacherID);
                                    heardUrl = _heard.Create(heardUser, job.LogId);
                                }
                            }
                            catch (Exception ex)
                            {
                                _log.LogWarning(ex, "Push: heard URL skipped for FCM {Id}.", app.Id);
                            }
                            var outcome = await _fcm.SendAsync(app.Token, new FcmSender.FcmMessage
                            {
                                Title = payload.Title,
                                Body = voiceCall && payload.SpokenText.Length > 0 ? payload.SpokenText : payload.ShownBody,
                                Speech = payload.SpokenText,
                                Url = appUrl,
                                CollapseKey = payload.Tag,
                                Call = voiceCall,
                                Type = voiceCall ? "voice_call" : "text",
                                AudioUrl = payload.AudioUrl,
                                RingtoneUrl = payload.RingtoneUrl,
                                LogId = job.LogId > 0 ? job.LogId.ToString() : null,
                                SchoolName = schoolName,
                                PhotoUrl = photoUrl,
                                LogoUrl = logoUrl,
                                HeardUrl = heardUrl
                            }, token);
                            if (outcome.Status == PushSendStatus.Sent)
                                Interlocked.Increment(ref sentDevices);
                            else if (outcome.Status == PushSendStatus.Gone)
                                lock (goneApps) goneApps.Add(app.Id);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            _log.LogWarning(ex, "Push: FCM send failed for token {Id} (log {LogId}).", app.Id, job.LogId);
                        }
                    });
                await _store.DeactivateFcmAsync(goneApps, CancellationToken.None);
            }

            var total = devices.Count + apps.Count;
            var goneDevices = gone.Count + goneApps.Count;
            var failedDevices = total - sentDevices - goneDevices;
            await _store.SaveOutcomesAsync(sentIds.ToList(), gone.ToList(), failed.ToList(), CancellationToken.None);
            await _store.UpdateLogAsync(job.LogId, total, sentDevices, failedDevices, goneDevices, doneStatus, true,
                CancellationToken.None);
            if (failedDevices > 0)
                _log.LogInformation("Push {Kind} school {SchoolID}: {Sent}/{Total} sent, {Failed} failed, {Gone} gone.",
                    job.Kind, job.Audience.SchoolID, sentDevices, total, failedDevices, goneDevices);
            return new PushJobResult(total, sentDevices, failedDevices, goneDevices, VoiceFailure: voiced.Failure);
        }
        finally
        {
            if (job.LogId > 0)
                _running.TryRemove(job.LogId, out _);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _queue.Writer.TryComplete();
        await base.StopAsync(cancellationToken);
    }


    /// <summary>Hybrid_Push_Log.Status is nvarchar(20). Keep these codes short; the UI maps them to Bangla.</summary>
    private static string ErrorStatus(Exception ex) => ex switch
    {
        UnauthorizedAccessException or IOException or DirectoryNotFoundException => "error:appdata",
        Microsoft.Data.SqlClient.SqlException => "error:db",
        _ => "error:server"
    };

    private static string? PhotoFor(PushStore.FcmDevice app, int schoolId, string? logoUrl)
    {
        if (schoolId <= 0)
            return logoUrl;
        if (string.Equals(app.UserType, "Student", StringComparison.OrdinalIgnoreCase) && app.StudentID > 0)
            return $"api/public/website/{schoolId}/students/{app.StudentID}/photo";
        var employeeId = app.EmployeeID > 0 ? app.EmployeeID : 0;
        if (string.Equals(app.UserType, "Teacher", StringComparison.OrdinalIgnoreCase) && employeeId > 0)
            return $"api/public/website/{schoolId}/teachers/{employeeId}/photo";
        return logoUrl;
    }
}
