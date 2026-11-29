using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Push;
using Sikkhaloy.SyncApi.Services;
using Sikkhaloy.SyncApi.Services.Push;

namespace Sikkhaloy.SyncApi.Controllers;

/// <summary>
/// Free Web Push (VAPID). Every endpoint needs a login and only touches the signed-in user's own school:
///   GET  api/push/config        VAPID public key + whether push is on (opt-in banner; Admin, Sub-Admin, Teacher, Student)
///   POST api/push/subscribe     save this browser for the signed-in user (endpoint must be a browser push service)
///   POST api/push/unsubscribe   remove this browser for the signed-in user only
///   POST api/push/test          a test push to the signed-in user's own devices
///   GET  api/push/inbox         this guardian's or teacher's notification list (date, source, unread)
///   POST api/push/inbox/{id}/read
///   POST api/push/inbox/read-all
///   GET  api/push/admin         /sms/push page data      (Admin, or Sub-Admin holding /sms/push)
///   POST api/push/admin/settings                          (same)
///   POST api/push/admin/send    manual push to guardians / classes / teachers / office (same)
///   GET  api/push/admin/log/{id} progress of one send   (same)
/// Not under api/sync, so the student / teacher portal role filter in Program.cs does not block the student / teacher
/// calls; the admin endpoints check the role and the page themselves.
/// </summary>
[ApiController]
[Authorize]
[Route("api/push")]
public sealed class PushController : ControllerBase
{
    public const string PageRoute = "/sms/push";
    private static readonly ConcurrentDictionary<string, DateTime> LastSend = new();

    private readonly PushNotifier _push;
    private readonly FcmSender _fcm;
    private readonly PushVoiceMaker _voice;
    private readonly MasterDataService _masters;
    private readonly ILogger<PushController> _log;
    private readonly PushHeardLink _heard;

    public PushController(PushNotifier push, FcmSender fcm, PushVoiceMaker voice, MasterDataService masters, ILogger<PushController> log, PushHeardLink heard)
    {
        _push = push;
        _fcm = fcm;
        _voice = voice;
        _masters = masters;
        _log = log;
        _heard = heard;
    }

    private PushStore Store => _push.Store;

    [HttpGet("config")]
    public async Task<ActionResult<PushConfigDto>> Config(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var dto = new PushConfigDto { Configured = _push.Sender.IsConfigured || _fcm.IsConfigured };
        if (!dto.Configured || PushUser.From(session) is null)
            return Ok(dto);
        dto.Enabled = await _push.ActiveSettingsAsync(session.SchoolID, ct) is not null;
        if (dto.Enabled && _push.Sender.IsConfigured)
            dto.PublicKey = _push.Sender.PublicKey;
        return Ok(dto);
    }

    [HttpPost("subscribe")]
    public async Task<ActionResult<PushResult>> Subscribe([FromBody] PushSubscribeRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var user = PushUser.From(session);
        if (user is null)
            return StatusCode(StatusCodes.Status403Forbidden, Fail("push.role"));
        if (!_push.Sender.IsConfigured)
            return Ok(Fail("push.notConfigured"));
        if (request is null || !_push.Sender.IsAllowedEndpoint(request.Endpoint))
            return BadRequest(Fail("push.badEndpoint"));
        if (!IsKey(request.P256dh, 65, 0x04) || !IsKey(request.Auth, 16, null))
            return BadRequest(Fail("push.badKeys"));
        if (await _push.ActiveSettingsAsync(session.SchoolID, ct) is null)
            return Ok(Fail(await Store.SchemaReadyAsync(ct) ? "push.off" : "push.noSchema"));
        if (!await Store.UpsertSubscriptionAsync(user, request, ct))
            return Ok(Fail("push.noSchema"));
        return Ok(new PushResult { Succeeded = true });
    }

    /// <summary>The school Android app hands its Firebase token here after the user logs in. No browser shortcut.</summary>
    [HttpPost("fcm")]
    public async Task<ActionResult<PushResult>> RegisterFcm([FromBody] PushFcmRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var user = PushUser.From(session);
        if (user is null)
            return StatusCode(StatusCodes.Status403Forbidden, Fail("push.role"));
        var token = (request?.Token ?? "").Trim();
        if (token.Length < 20 || token.Length > 512)
            return BadRequest(Fail("push.badEndpoint"));
        if (await _push.ActiveSettingsAsync(session.SchoolID, ct) is null)
            return Ok(Fail(await Store.SchemaReadyAsync(ct) ? "push.off" : "push.noSchema"));
        var ok = await Store.SaveFcmAsync(user, token, ct);
        return Ok(new PushResult { Succeeded = ok, Error = ok ? null : "push.noSchema" });
    }

    /// <summary>The school Android app drops this Firebase token on logout. Other devices stay registered.</summary>
    [HttpPost("fcm/unregister")]
    public async Task<ActionResult<PushResult>> UnregisterFcm([FromBody] PushFcmRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var user = PushUser.From(session);
        if (user is null)
            return StatusCode(StatusCodes.Status403Forbidden, Fail("push.role"));
        var token = (request?.Token ?? "").Trim();
        if (token.Length < 20 || token.Length > 512)
            return BadRequest(Fail("push.badEndpoint"));
        await Store.RemoveFcmAsync(user, token, ct);
        return Ok(new PushResult { Succeeded = true });
    }

    [HttpPost("unsubscribe")]
    public async Task<ActionResult<PushResult>> Unsubscribe([FromBody] PushUnsubscribeRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var user = PushUser.From(session);
        if (user is null)
            return StatusCode(StatusCodes.Status403Forbidden, Fail("push.role"));
        if (string.IsNullOrWhiteSpace(request?.Endpoint) || request.Endpoint.Length > 2000)
            return BadRequest(Fail("push.badEndpoint"));
        var removed = await Store.RemoveSubscriptionAsync(user, request.Endpoint, ct);
        return Ok(new PushResult { Succeeded = true, Targets = removed });
    }

    /// <summary>Test push to the caller's own devices (at most one every 20 seconds per user).</summary>
    [HttpPost("test")]
    public async Task<ActionResult<PushResult>> Test(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var user = PushUser.From(session);
        if (user is null)
            return StatusCode(StatusCodes.Status403Forbidden, Fail("push.role"));
        if (await _push.ActiveSettingsAsync(session.SchoolID, ct) is null)
            return Ok(Fail(_push.Sender.IsConfigured ? "push.off" : "push.notConfigured"));
        if (!Throttle($"test:{user.SchoolID}:{user.UserType}:{user.RegistrationID}:{user.StudentID}:{user.TeacherID}", TimeSpan.FromSeconds(20)))
            return Ok(Fail("push.wait"));
        var devices = await Store.CountUserDevicesAsync(user, ct);
        if (devices == 0)
            return Ok(Fail("push.noDevice"));
        var school = await Store.SchoolNameAsync(session.SchoolID, session.SchoolName, ct);
        var logId = await _push.QueueAsync(new PushAudienceSpec { SchoolID = session.SchoolID, Self = user }, PushKinds.Test,
            new PushPayload
            {
                Title = school,
                Body = "টেস্ট নোটিফিকেশন: আপনার ডিভাইসে পুশ নোটিফিকেশন ঠিকমতো কাজ করছে।",
                Url = HomeOf(user),
                Tag = "push-test",
                TtlSeconds = 3600
            }, null, "self", session.RegistrationID, session.UserName, ct);
        return Ok(new PushResult { Succeeded = logId > 0, LogId = logId, Targets = devices, Error = logId > 0 ? null : "push.queue" });
    }

    // ------------------------------------------------------------------ guardian / teacher inbox

    [HttpGet("inbox")]
    public async Task<ActionResult<PushInboxPageDto>> Inbox(CancellationToken ct)
    {
        var user = PushUser.From(JwtTokenService.FromPrincipal(User));
        if (user is null || user.UserType is not (PushUser.Student or PushUser.Teacher or PushUser.Donor))
            return StatusCode(StatusCodes.Status403Forbidden, new PushInboxPageDto { Error = "push.role" });
        return Ok(await Store.ListInboxAsync(user, ct));
    }

    [HttpPost("inbox/{id:long}/read")]
    public async Task<ActionResult<PushResult>> ReadOne(long id, CancellationToken ct)
    {
        var user = PushUser.From(JwtTokenService.FromPrincipal(User));
        if (user is null || user.UserType is not (PushUser.Student or PushUser.Teacher or PushUser.Donor))
            return StatusCode(StatusCodes.Status403Forbidden, Fail("push.role"));
        var ok = await Store.MarkInboxReadAsync(user, id, ct);
        return Ok(new PushResult { Succeeded = ok, Error = ok ? null : "push.missing" });
    }

    [HttpPost("inbox/read-all")]
    public async Task<ActionResult<PushResult>> ReadAll(CancellationToken ct)
    {
        var user = PushUser.From(JwtTokenService.FromPrincipal(User));
        if (user is null || user.UserType is not (PushUser.Student or PushUser.Teacher or PushUser.Donor))
            return StatusCode(StatusCodes.Status403Forbidden, Fail("push.role"));
        var n = await Store.MarkInboxAllReadAsync(user, ct);
        return Ok(new PushResult { Succeeded = true, Targets = n });
    }

    // ------------------------------------------------------------------ admin page (/sms/push)

    [HttpGet("admin")]
    public async Task<ActionResult<PushAdminPageDto>> Admin(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return StatusCode(StatusCodes.Status403Forbidden, new PushAdminPageDto { LoadError = "auth.forbidden" });
        var dto = new PushAdminPageDto
        {
            Configured = _push.Sender.IsConfigured,
            SchemaReady = await Store.SchemaReadyAsync(ct),
            VoiceReady = _voice.IsAvailable
        };
        dto.Classes = await Store.ClassOptionsAsync(session.SchoolID, session.EducationYearID, dto.SchemaReady, ct);
        if (dto.SchemaReady)
        {
            dto.Settings = await Store.GetSettingsAsync(session.SchoolID, ct);
            dto.VoiceModeSchemaReady = await Store.ModeColumnsAsync(ct);
            dto.ResultModeSchemaReady = await Store.ResultModeColumnAsync(ct);
            dto.AutoDueSchemaReady = await Store.AutoDueColumnAsync(ct);
            dto.Devices = await Store.DeviceCountsAsync(session.SchoolID, ct);
            dto.Logs = await Store.ListLogsAsync(session.SchoolID, 30, ct);
            if (PushUser.From(session) is { } me)
                dto.MyDevices = await Store.CountUserDevicesAsync(me, ct);
        }
        return Ok(dto);
    }

    [HttpPost("admin/settings")]
    public async Task<ActionResult<PushResult>> SaveSettings([FromBody] PushSettingsDto? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return StatusCode(StatusCodes.Status403Forbidden, Fail("auth.forbidden"));
        if (request is null)
            return BadRequest(Fail("push.bad"));
        request.AttendanceMode = PushModes.Normalize(request.AttendanceMode);
        request.PaymentMode = PushModes.Normalize(request.PaymentMode);
        request.ResultMode = PushModes.Normalize(request.ResultMode);
        if (!await Store.SaveSettingsAsync(session.SchoolID, session.RegistrationID, request, ct))
            return Ok(Fail("push.noSchema"));
        _log.LogInformation("Push settings of school {SchoolID} saved by {User}: enabled={Enabled}, skipSms={Skip}, skipAttendanceSms={SkipAtt}, attendanceMode={AttMode}, paymentMode={PayMode}, resultMode={ResMode}.",
            session.SchoolID, session.UserName, request.Enabled, request.SkipSmsWhenPushed, request.SkipAttendanceSms,
            request.AttendanceMode, request.PaymentMode, request.ResultMode);
        // The other settings are saved; the voice choice needs Push_Voice_Mode_Migration.sql.
        if ((PushModes.WantsVoice(request.AttendanceMode) || PushModes.WantsVoice(request.PaymentMode)) && !await Store.ModeColumnsAsync(ct))
            return Ok(Fail("push.noVoiceColumns"));
        if (PushModes.WantsVoice(request.ResultMode) && !await Store.ResultModeColumnAsync(ct))
            return Ok(Fail("push.noResultModeColumn"));
        if (request.AutoDue && !await Store.AutoDueColumnAsync(ct))
            return Ok(Fail("push.noAutoDueColumn"));
        return Ok(new PushResult { Succeeded = true });
    }

    /// <summary>Active students of this session, matched by name, id, or roll.</summary>
    [HttpGet("admin/students")]
    public async Task<ActionResult<List<PushStudentHitDto>>> Students([FromQuery] string? q, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return StatusCode(StatusCodes.Status403Forbidden, new List<PushStudentHitDto>());
        return Ok(await Store.SearchStudentsAsync(session.SchoolID, session.EducationYearID, q, ct));
    }

    [HttpPost("admin/send")]
    public async Task<ActionResult<PushResult>> Send([FromBody] PushSendRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return StatusCode(StatusCodes.Status403Forbidden, Fail("auth.forbidden"));
        if (!_push.Sender.IsConfigured)
            return Ok(Fail("push.notConfigured"));
        if (!await Store.SchemaReadyAsync(ct))
            return Ok(Fail("push.noSchema"));
        if (await _push.ActiveSettingsAsync(session.SchoolID, ct) is null)
            return Ok(Fail("push.off"));

        var voice = request?.Voice == true;
        var audioUrl = await OwnAudioAsync(session.SchoolID, request?.AudioUrl, ct);
        var ringtoneUrl = await OwnAudioAsync(session.SchoolID, request?.RingtoneUrl, ct);
        if (voice && ((request?.AudioUrl is { Length: > 0 } && audioUrl is null) || (request?.RingtoneUrl is { Length: > 0 } && ringtoneUrl is null)))
            return Ok(Fail("push.badAudio"));
        var body = PushNotifier.Clean(request?.Body, voice ? 2000 : 300);
        if (body.Length == 0)
            body = voice && audioUrl is not null ? "ভয়েস ঘোষণা" : "";
        if (body.Length == 0)
            return Ok(Fail("push.needBody"));
        var audience = (request!.Audience ?? "").Trim().ToLowerInvariant();
        var classIds = new List<int>();
        var studentIds = new List<int>();
        if (audience == PushAudience.Classes)
        {
            classIds = await Store.OwnClassesAsync(session.SchoolID, request.ClassIds ?? [], ct);
            if (classIds.Count == 0)
                return Ok(Fail("push.needClass"));
        }
        else if (audience == PushAudience.Student)
        {
            var requested = (request.StudentIds ?? []).Where(x => x > 0).Distinct().Take(50).ToList();
            if (request.StudentId > 0 && !requested.Contains(request.StudentId))
                requested.Insert(0, request.StudentId);
            studentIds = await Store.StudentsInYearAsync(session.SchoolID, session.EducationYearID, requested, ct);
            if (studentIds.Count == 0)
                return Ok(Fail("push.needStudent"));
        }
        else if (audience == PushAudience.Donors)
        {
        }
        else if (audience is not (PushAudience.Guardians or PushAudience.Teachers or PushAudience.Office or PushAudience.Everyone))
        {
            return Ok(Fail("push.needAudience"));
        }
        if (!Throttle("send:" + session.SchoolID, TimeSpan.FromSeconds(15)))
            return Ok(Fail("push.wait"));

        var spec = new PushAudienceSpec
        {
            SchoolID = session.SchoolID,
            EducationYearID = session.EducationYearID,
            AllStudents = audience is PushAudience.Guardians or PushAudience.Everyone,
            ClassIds = classIds,
            StudentIds = studentIds,
            Teachers = audience is PushAudience.Teachers or PushAudience.Everyone,
            Office = audience is PushAudience.Office or PushAudience.Everyone,
            Donors = audience == PushAudience.Donors
        };
        var title = PushNotifier.Clean(request.Title, 80);
        if (title.Length == 0)
            title = voice ? "ভয়েস ঘোষণা" : await Store.SchoolNameAsync(session.SchoolID, session.SchoolName, ct);
        var url = voice ? "/voice-call" : SafeRoute(request.Url) ?? audience switch
        {
            PushAudience.Guardians or PushAudience.Classes or PushAudience.Student => "/student/notice",
            PushAudience.Teachers => "/teacher",
            PushAudience.Donors => "/donor/notifications",
            PushAudience.Office => "/dashboard",
            _ => "/"
        };
        var payload = new PushPayload
        {
            Title = title,
            Body = body,
            Url = url,
            Tag = (voice ? "voice-" : "manual-") + DateTime.Now.ToString("yyyyMMddHHmmss"),
            TtlSeconds = 3 * 24 * 3600,
            Urgent = voice,
            Call = voice,
            // Voice call with no uploaded clip: synthesize the typed body. A preset/uploaded
            // audio file is left as-is so a recorded announcement still plays.
            VoiceMode = voice
                ? (string.IsNullOrWhiteSpace(audioUrl) ? PushModes.Voice : PushModes.Text)
                : PushModes.Normalize(request.Tts),
            AudioUrl = voice ? audioUrl : null,
            RingtoneUrl = voice ? ringtoneUrl : null
        };
        var audienceText = audience switch
        {
            PushAudience.Classes => "classes:" + string.Join(",", classIds),
            PushAudience.Student => StudentAudience(studentIds),
            _ => audience
        };
        var logId = await _push.QueueAsync(spec, voice ? PushKinds.Voice : PushKinds.Manual, payload, null, audienceText, session.RegistrationID,
            string.IsNullOrWhiteSpace(session.DisplayName) ? session.UserName : session.DisplayName, ct);
        if (logId <= 0)
            return Ok(Fail("push.queue"));
        _log.LogInformation("Manual push queued by {User} (school {SchoolID}, audience {Audience}, log {LogId}).",
            session.UserName, session.SchoolID, audienceText, logId);
        return Ok(new PushResult { Succeeded = true, LogId = logId });
    }

    [HttpGet("admin/log/{id:long}")]
    public async Task<ActionResult<PushLogDto>> Log(long id, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbid();
        var row = (await Store.ListLogsAsync(session.SchoolID, 1, ct, id)).FirstOrDefault();
        return row is null ? NotFound() : Ok(row);
    }

    /// <summary>Saves a notice voice or ringtone in the database (mp3, m4a, wav, ogg, webm, up to 4 MB).</summary>
    [HttpPost("admin/audio")]
    [RequestSizeLimit(5_000_000)]
    public async Task<ActionResult<PushResult>> UploadAudio(IFormFile? file, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return StatusCode(StatusCodes.Status403Forbidden, Fail("auth.forbidden"));
        if (file is null || file.Length is <= 0 or > 4_000_000)
            return Ok(Fail("push.badAudio"));
        var ext = AudioExt(file.FileName, file.ContentType);
        if (ext is null)
            return Ok(Fail("push.badAudio"));
        var name = Guid.NewGuid().ToString("N") + ext;
        await using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);
        if (!await Store.SaveAudioAsync(session.SchoolID, name, AudioType(name), buffer.ToArray(), ct))
            return Ok(Fail("push.badAudio"));
        return Ok(new PushResult { Succeeded = true, AudioUrl = $"api/push/audio/{session.SchoolID}/{name}" });
    }

    [HttpGet("admin/presets")]
    public async Task<ActionResult<PushPresetPageDto>> Presets(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return StatusCode(StatusCodes.Status403Forbidden, new PushPresetPageDto { Error = "auth.forbidden" });
        var items = await Store.ListPresetsAsync(session.SchoolID, ct);
        return Ok(new PushPresetPageDto { Items = items });
    }

    [HttpPost("admin/presets")]
    public async Task<ActionResult<PushResult>> SavePreset([FromBody] PushPresetSaveRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return StatusCode(StatusCodes.Status403Forbidden, Fail("auth.forbidden"));
        if (request is null || PushPresets.Find(request.Key) is null)
            return Ok(Fail("push.bad"));
        var audio = await OwnAudioAsync(session.SchoolID, request.AudioUrl, ct);
        var ring = await OwnAudioAsync(session.SchoolID, request.RingtoneUrl, ct);
        if (request.AudioUrl is { Length: > 0 } && audio is null)
            return Ok(Fail("push.badAudio"));
        if (audio is null)
            return Ok(Fail("push.needVoice"));
        request.AudioUrl = audio;
        request.RingtoneUrl = ring;
        if (!await Store.SavePresetAsync(session.SchoolID, request, ct))
            return Ok(Fail("push.badAudio"));
        return Ok(new PushResult { Succeeded = true, AudioUrl = audio });
    }

    /// <summary>Plays a saved file. The name is an unguessable id, so the portal can use it in an audio tag.</summary>
    [AllowAnonymous]
    [HttpGet("audio/{schoolId:int}/{name}")]
    public async Task<IActionResult> Audio(int schoolId, string name, CancellationToken ct)
    {
        if (schoolId <= 0 || !AudioName.IsMatch(name))
            return NotFound();
        var file = await Store.ReadAudioAsync(schoolId, name.ToLowerInvariant(), ct);
        if (file is null)
            return NotFound();
        return File(file.Value.Bytes, file.Value.Type, enableRangeProcessing: true);
    }

    /// <summary>
    /// Lock-screen school apps report that the voice was answered / listened to.
    /// Same inbox write as POST api/push/inbox/{id}/read, but signed so no login cookie is needed.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("call/heard")]
    [HttpPost("call/heard")]
    public async Task<IActionResult> Heard([FromQuery] string? p, [FromQuery] string? s, CancellationToken ct)
    {
        if (!_heard.TryOpen(p, s, out var user, out var logId))
            return Unauthorized();
        var ok = await Store.MarkInboxReadByLogAsync(user, logId, ct);
        return ok ? Ok() : NotFound();
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Admin always; Sub-Admin when /sms/push is in the menu (granted, or implied by Send SMS while the
    /// page is not registered in Link_Pages). Teachers / students / authority never.</summary>
    private async Task<bool> HoldsPageAsync(SessionSnapshot session, CancellationToken ct)
    {
        if (session.SchoolID <= 0)
            return false;
        if (string.Equals(session.Role, "Admin", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!string.Equals(session.Role, "Sub-Admin", StringComparison.OrdinalIgnoreCase) || session.RegistrationID <= 0)
            return false;
        try
        {
            var menu = await _masters.GetMenuAsync(session, ct);
            return menu.ContainsRoute(PageRoute);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Push: menu lookup failed for {User}.", session.UserName);
            return false;
        }
    }

    private static string HomeOf(PushUser user) => user.UserType switch
    {
        PushUser.Student => "/student",
        PushUser.Teacher => "/teacher",
        _ => "/dashboard"
    };

    /// <summary>Only an app route ("/student/notice"); full URLs / other sites are dropped.</summary>
    private static string? SafeRoute(string? url)
    {
        var value = (url ?? "").Trim();
        if (value.Length == 0 || value.Length > 200)
            return null;
        if (!value.StartsWith('/'))
            value = "/" + value;
        if (value.StartsWith("//", StringComparison.Ordinal) || value.Contains("://", StringComparison.Ordinal)
            || value.Contains('\\') || value.Any(char.IsWhiteSpace))
            return null;
        return value;
    }

    private static bool Throttle(string key, TimeSpan gap)
    {
        var now = DateTime.UtcNow;
        if (LastSend.TryGetValue(key, out var last) && now - last < gap)
            return false;
        LastSend[key] = now;
        if (LastSend.Count > 5000)
        {
            foreach (var old in LastSend.Where(x => now - x.Value > TimeSpan.FromMinutes(10)).Select(x => x.Key).ToList())
                LastSend.TryRemove(old, out _);
        }
        return true;
    }

    /// <summary>base64url key of the expected length (P-256 point 65 bytes starting 0x04, auth secret 16 bytes).</summary>
    private static bool IsKey(string? value, int length, byte? first)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 200)
            return false;
        try
        {
            var s = value.Trim().Replace('-', '+').Replace('_', '/');
            s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
            var bytes = Convert.FromBase64String(s);
            return bytes.Length == length && (first is null || bytes[0] == first.Value);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static readonly Regex AudioName = new(@"^[a-f0-9]{32}\.(mp3|m4a|wav|ogg|webm)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private async Task<string?> OwnAudioAsync(int schoolId, string? url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;
        var match = Regex.Match(url.Trim(), $"^api/push/audio/{schoolId}/([a-f0-9]{{32}}\\.(mp3|m4a|wav|ogg|webm))$", RegexOptions.IgnoreCase);
        if (!match.Success)
            return null;
        var name = match.Groups[1].Value.ToLowerInvariant();
        return await Store.AudioOwnedAsync(schoolId, name, ct) ? $"api/push/audio/{schoolId}/{name}" : null;
    }

    private static string? AudioExt(string fileName, string? contentType)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (ext is ".mp3" or ".m4a" or ".wav" or ".ogg" or ".webm")
            return ext;
        return (contentType ?? "").ToLowerInvariant() switch
        {
            "audio/mpeg" or "audio/mp3" => ".mp3",
            "audio/mp4" or "audio/aac" or "audio/x-m4a" => ".m4a",
            "audio/wav" or "audio/x-wav" => ".wav",
            "audio/ogg" => ".ogg",
            "audio/webm" => ".webm",
            _ => null
        };
    }

    private static string AudioType(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".mp3" => "audio/mpeg",
        ".m4a" => "audio/mp4",
        ".wav" => "audio/wav",
        ".ogg" => "audio/ogg",
        ".webm" => "audio/webm",
        _ => "application/octet-stream"
    };

    private static string StudentAudience(IReadOnlyList<int> studentIds)
    {
        if (studentIds.Count == 1)
            return "student:" + studentIds[0];
        var text = "students:";
        foreach (var id in studentIds)
        {
            var next = text.Length == "students:".Length ? id.ToString() : "," + id;
            if (text.Length + next.Length > 200)
                break;
            text += next;
        }
        return text;
    }

    private static PushResult Fail(string code) => new() { Succeeded = false, Error = code };
}
