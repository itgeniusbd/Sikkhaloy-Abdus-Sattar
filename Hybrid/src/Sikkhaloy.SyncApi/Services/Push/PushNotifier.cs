using System.Text.RegularExpressions;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Push;

namespace Sikkhaloy.SyncApi.Services.Push;

/// <summary>What a due push did: Status is queued, nodue, dup, off (push not ready / school switch off), payment (payment switch off) or error.</summary>
public sealed record DuePushOutcome(string Status, int Devices, string Mode);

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
    private static readonly TimeSpan DeliverNowTimeout = TimeSpan.FromSeconds(75);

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
                TtlSeconds = 7 * 24 * 3600,
                VoiceMode = settings.ResultMode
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
    /// Entry, exit, late, late-absent, absent and bunk for one student. One school switch covers every kind.
    /// Each kind can go once per student per day. True = "skip the attendance SMS when the push arrived" and a device accepted it.
    /// </summary>
    public async Task<bool> NotifyAttendanceAsync(SessionSnapshot session, int studentId, string? code, string? name,
        string status, DateTime date, CancellationToken ct, int scheduleId = 0)
    {
        try
        {
            var settings = await ActiveSettingsAsync(session.SchoolID, ct);
            if (settings is null || !settings.Attendance || studentId <= 0 || !IsPushAttendance(status))
                return false;
            var kind = AttendanceKey(status);
            var refKey = $"att:{studentId}:{date:yyyyMMdd}:{kind}";
            var prior = await _store.FindLogByRefAsync(session.SchoolID, PushKinds.Attendance, refKey, ct);
            if (prior is not null)
                return settings.SkipAttendanceSms && prior.Sent > 0;

            var school = await _store.SchoolNameAsync(session.SchoolID, session.SchoolName, ct);
            var payload = new PushPayload
            {
                Title = school,
                Body = await AttendanceSmsBodyAsync(session.SchoolID, studentId, code, name, school, kind, date, scheduleId, null, null, status, ct),
                Url = "/student/attendance",
                Tag = $"att-{studentId}-{date:yyyyMMdd}-{kind}",
                TtlSeconds = 24 * 3600,
                Urgent = true,
                VoiceMode = settings.AttendanceMode
            };
            var audience = new PushAudienceSpec { SchoolID = session.SchoolID, StudentIds = [studentId] };
            // Voice must go out now as a call (audio, or speech text if TTS fails). Queue is only for plain text
            // when the office still wants the attendance SMS regardless of whether the push arrived.
            if (PushModes.WantsVoice(settings.AttendanceMode) || settings.SkipAttendanceSms)
            {
                var result = await DeliverNowAsync(audience, PushKinds.Attendance, payload, refKey, ct);
                if (result.VoiceFailure is not null)
                    _log.LogInformation("Push attendance: school {SchoolID} student {StudentId} voice fallback {Reason}.",
                        session.SchoolID, studentId, result.VoiceFailure);
                return settings.SkipAttendanceSms && result.Sent > 0;
            }
            await QueueAsync(audience, PushKinds.Attendance, payload, refKey, "student:" + studentId, null, null, ct);
            return false;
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
        decimal amount, string? receiptNo, bool smsWanted, CancellationToken ct, string? details = null, decimal due = 0,
        string eventKind = "fee")
    {
        try
        {
            var settings = await ActiveSettingsAsync(session.SchoolID, ct);
            if (settings is null || !settings.Payment || studentId <= 0)
            {
                _log.LogInformation("Push payment: no push for school {SchoolID} student {StudentId} receipt {Receipt} (push settings {Settings}, payment switch {Payment}).",
                    session.SchoolID, studentId, receiptNo, settings is null ? "off or not ready" : "on", settings?.Payment);
                return false;
            }
            _log.LogInformation("Push payment: school {SchoolID} student {StudentId} receipt {Receipt} mode={Mode} smsWanted={Sms} skipSms={Skip}.",
                session.SchoolID, studentId, receiptNo, settings.PaymentMode, smsWanted, settings.SkipSmsWhenPushed);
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
            var sale = string.Equals(eventKind, "sale", StringComparison.OrdinalIgnoreCase);
            var payload = new PushPayload
            {
                Title = school,
                Body = await PaymentSmsBodyAsync(session.SchoolID, name, code, amount, receiptNo, details, due, school, sale, false, ct),
                Url = "/student/accounts",
                Tag = (sale ? "sale-" : "pay-") + (string.IsNullOrWhiteSpace(receiptNo) ? studentId.ToString() : receiptNo.Trim()),
                TtlSeconds = 3 * 24 * 3600,
                VoiceMode = settings.PaymentMode
            };
            var refKey = string.IsNullOrWhiteSpace(receiptNo) ? null : (sale ? "sale:" : "pay:") + receiptNo.Trim();
            if (refKey is not null && await _store.FindLogByRefAsync(session.SchoolID, PushKinds.Payment, refKey, ct) is not null)
                return false;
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

    /// <summary>
    /// Due reminder for one student, sent together with the due SMS ("Send due SMS"). The body is the school's Due SMS template
    /// (or the previous due-push text when the school has no template). Goes as text or voice like a receipt.
    /// </summary>
    public async Task<DuePushOutcome> NotifyStudentDueAsync(SessionSnapshot session, int studentId, string? code, string? name, decimal due,
        string? details, CancellationToken ct, string? autoKey = null, string? className = null, string? rollNo = null)
    {
        // autoKey = the automatic monthly due push: once per key, and only for students that have a device.
        // No key = the manual push button: it can be pressed any number of times.
        var mode = PushModes.Text;
        try
        {
            var settings = await ActiveSettingsAsync(session.SchoolID, ct);
            if (settings is null)
                return new DuePushOutcome("off", 0, mode);
            mode = PushModes.Normalize(settings.PaymentMode);
            if (!settings.Payment)
                return new DuePushOutcome("payment", 0, mode);
            if (studentId <= 0 || due <= 0)
                return new DuePushOutcome("nodue", 0, mode);
            var school = await _store.SchoolNameAsync(session.SchoolID, session.SchoolName, ct);
            var refKey = autoKey ?? $"due:{studentId}:{DateTime.Now:yyyyMMddHHmmss}";
            if (autoKey is not null && await _store.FindLogByRefAsync(session.SchoolID, PushKinds.Payment, refKey, ct) is not null)
                return new DuePushOutcome("dup", 0, mode);
            var payload = new PushPayload
            {
                Title = school,
                Body = await PaymentSmsBodyAsync(session.SchoolID, name, code, due, null, details, 0, school, false, true, ct, className, rollNo),
                Url = "/student/accounts",
                Tag = "due-" + studentId,
                TtlSeconds = 3 * 24 * 3600,
                VoiceMode = settings.PaymentMode
            };
            var audience = new PushAudienceSpec { SchoolID = session.SchoolID, StudentIds = [studentId] };
            var devices = 0;
            try
            {
                devices = (await _store.LoadTargetsAsync(audience, ct)).Select(x => x.Endpoint.Trim()).Distinct(StringComparer.Ordinal).Count()
                          + (await _store.LoadFcmAsync(audience, ct)).Count;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "Push: could not count the devices of student {StudentId}.", studentId);
            }
            if (autoKey is not null && devices == 0)
                return new DuePushOutcome("nodevice", 0, mode);
            var logId = await QueueAsync(audience, PushKinds.Payment, payload, refKey, "student:" + studentId, null, null, ct);
            return new DuePushOutcome(logId > 0 ? "queued" : "error", devices, mode);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Push: due push failed (student {StudentId}).", studentId);
            return new DuePushOutcome("error", 0, mode);
        }
    }

    /// <summary>Phones / browsers / apps of one student that have push on.</summary>
    public async Task<int> CountStudentDevicesAsync(int schoolId, int studentId, CancellationToken ct)
    {
        var audience = new PushAudienceSpec { SchoolID = schoolId, StudentIds = [studentId] };
        return (await _store.LoadTargetsAsync(audience, ct)).Select(x => x.Endpoint.Trim()).Distinct(StringComparer.Ordinal).Count()
               + (await _store.LoadFcmAsync(audience, ct)).Count;
    }

    /// <summary>
    /// Donation receipt, due reminder, or a manual committee message. Uses the same fee-push switch as student receipts.
    /// </summary>
    public async Task NotifyDonorAsync(SessionSnapshot session, int memberId, string? name, decimal amount, string? receiptNo,
        string? details, decimal due, string eventKind, CancellationToken ct)
    {
        try
        {
            var settings = await ActiveSettingsAsync(session.SchoolID, ct);
            if (settings is null || !settings.Payment || memberId <= 0)
                return;
            var registrations = await _store.DonorRegistrationIdsAsync(session.SchoolID, [memberId], ct);
            if (registrations.Count == 0)
                return;
            var sale = string.Equals(eventKind, "sale", StringComparison.OrdinalIgnoreCase);
            var dueOnly = string.Equals(eventKind, "due", StringComparison.OrdinalIgnoreCase);
            var refKey = dueOnly
                ? $"donordue:{memberId}:{DateTime.Today:yyyyMMdd}"
                : (string.IsNullOrWhiteSpace(receiptNo) ? null : $"donorpay:{eventKind}:{receiptNo.Trim()}");
            if (refKey is not null && await _store.FindLogByRefAsync(session.SchoolID, PushKinds.Payment, refKey, ct) is not null)
                return;
            var school = await _store.SchoolNameAsync(session.SchoolID, session.SchoolName, ct);
            var payload = new PushPayload
            {
                Title = school,
                Body = MoneyBody(name, null, amount, receiptNo, details, dueOnly ? 0 : due, school, sale, dueOnly),
                Url = "/donor/notifications",
                Tag = refKey ?? "donor-" + memberId,
                TtlSeconds = 3 * 24 * 3600,
                VoiceMode = settings.PaymentMode
            };
            await QueueAsync(new PushAudienceSpec { SchoolID = session.SchoolID, RegistrationIds = registrations },
                PushKinds.Payment, payload, refKey, "donor:" + memberId, null, null, ct);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Push: donor push failed (member {MemberId}).", memberId);
        }
    }

    /// <summary>Entry, exit, late, late absent, absent and bunk. Present and leave are not pushed.</summary>
    public static bool IsPushAttendance(string? status) => AttendanceKey(status) is "entry" or "exit" or "late" or "lateabs" or "abs" or "bunk";

    private static string AttendanceKey(string? status)
    {
        var key = (status ?? "").Trim().ToLowerInvariant().Replace(" ", "").Replace("_", "").Replace("-", "");
        return key switch
        {
            "entry" or "in" => "entry",
            "exit" or "out" => "exit",
            "late" => "late",
            "lateabs" => "lateabs",
            "abs" or "absent" => "abs",
            "bunk" => "bunk",
            _ => key
        };
    }

    private static string AttendanceLabel(string kind) => kind switch
    {
        "entry" => "প্রতিষ্ঠানে প্রবেশ করেছে",
        "exit" => "প্রতিষ্ঠান থেকে বের হয়েছে",
        "late" => "দেরিতে এসেছে",
        "lateabs" => "লেট অ্যাবসেন্ট হয়েছে",
        "bunk" => "ক্লাস ফাঁকি দিয়েছে",
        _ => "অনুপস্থিত"
    };

    private async Task<string> PaymentSmsBodyAsync(
        int schoolId, string? name, string? code, decimal amount, string? receiptNo, string? details,
        decimal due, string school, bool sale, bool dueOnly, CancellationToken ct,
        string? className = null, string? rollNo = null)
    {
        var fallback = MoneyBody(name, code, amount, receiptNo, details, due, school, sale, dueOnly);
        if (sale)
            return fallback;
        try
        {
            await using var con = _store.CreateConnection();
            await con.OpenAsync(ct);
            if (dueOnly)
            {
                var dueTemplate = await PaymentSmsService.ReadDueTemplateAsync(con, schoolId, ct);
                if (string.IsNullOrWhiteSpace(dueTemplate))
                    return fallback;
                return Clean(PaymentSmsService.BuildDueMessage(dueTemplate, name ?? "", code ?? "", amount, details ?? "", school, className, rollNo), 900);
            }
            else
            {
                var payTemplate = await PaymentSmsService.ReadTemplateAsync(con, schoolId, ct);
                if (string.IsNullOrWhiteSpace(payTemplate))
                    return fallback;
                return Clean(PaymentSmsService.BuildMessage(payTemplate, name ?? "", code ?? "", amount, receiptNo ?? "", details ?? "", due, school), 900);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Push: could not fill the payment SMS template.");
            return fallback;
        }
    }

    private static string Money(decimal amount) =>
        amount == decimal.Truncate(amount) ? decimal.Truncate(amount).ToString("0") : amount.ToString("0.##");

    private static string MoneyBody(string? name, string? code, decimal amount, string? receiptNo, string? details,
        decimal due, string school, bool sale, bool dueOnly = false)
    {
        var who = string.IsNullOrWhiteSpace(code) ? Clean(name, 80) : $"{Clean(name, 80)} (আইডি: {code!.Trim()})";
        var about = Clean(details, 600).Trim().TrimStart(',').Trim();
        var parts = new List<string> { "আসসালামু আলাইকুম।" };
        if (who.Length > 0)
            parts.Add(who + "।");
        if (dueOnly)
            parts.Add($"আপনার মোট {Money(amount)} টাকা বাকি।");
        else if (sale)
            parts.Add($"ইনভেন্টরি থেকে মোট {Money(amount)} টাকা কিনেছেন।");
        else
            parts.Add($"মোট {Money(amount)} টাকা জমা হয়েছে।");
        if (!dueOnly && !string.IsNullOrWhiteSpace(receiptNo))
            parts.Add($"রসিদ নং {receiptNo.Trim()}।");
        if (about.Length > 0)
            parts.Add((sale ? "পণ্য: " : dueOnly ? "খাত: " : "খাত/মাস: ") + about + "।");
        if (!dueOnly && due > 0)
            parts.Add($"বর্তমান বকেয়া {Money(due)} টাকা।");
        if (!string.IsNullOrWhiteSpace(school))
            parts.Add(school.Trim() + "।");
        return Clean(string.Join(" ", parts), 900);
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
