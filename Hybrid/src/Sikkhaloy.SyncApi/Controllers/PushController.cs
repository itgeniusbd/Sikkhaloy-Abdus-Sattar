using System.Collections.Concurrent;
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
    private readonly MasterDataService _masters;
    private readonly ILogger<PushController> _log;

    public PushController(PushNotifier push, MasterDataService masters, ILogger<PushController> log)
    {
        _push = push;
        _masters = masters;
        _log = log;
    }

    private PushStore Store => _push.Store;

    [HttpGet("config")]
    public async Task<ActionResult<PushConfigDto>> Config(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var dto = new PushConfigDto { Configured = _push.Sender.IsConfigured };
        if (!dto.Configured || PushUser.From(session) is null)
            return Ok(dto);
        dto.Enabled = await _push.ActiveSettingsAsync(session.SchoolID, ct) is not null;
        if (dto.Enabled)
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
            SchemaReady = await Store.SchemaReadyAsync(ct)
        };
        dto.Classes = await Store.ClassOptionsAsync(session.SchoolID, session.EducationYearID, dto.SchemaReady, ct);
        if (dto.SchemaReady)
        {
            dto.Settings = await Store.GetSettingsAsync(session.SchoolID, ct);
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
        if (!await Store.SaveSettingsAsync(session.SchoolID, session.RegistrationID, request, ct))
            return Ok(Fail("push.noSchema"));
        _log.LogInformation("Push settings of school {SchoolID} saved by {User}: enabled={Enabled}, skipSms={Skip}, skipAttendanceSms={SkipAtt}.",
            session.SchoolID, session.UserName, request.Enabled, request.SkipSmsWhenPushed, request.SkipAttendanceSms);
        return Ok(new PushResult { Succeeded = true });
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

        var body = PushNotifier.Clean(request?.Body, 300);
        if (body.Length == 0)
            return Ok(Fail("push.needBody"));
        var audience = (request!.Audience ?? "").Trim().ToLowerInvariant();
        var classIds = new List<int>();
        if (audience == PushAudience.Classes)
        {
            classIds = await Store.OwnClassesAsync(session.SchoolID, request.ClassIds ?? [], ct);
            if (classIds.Count == 0)
                return Ok(Fail("push.needClass"));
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
            Teachers = audience is PushAudience.Teachers or PushAudience.Everyone,
            Office = audience is PushAudience.Office or PushAudience.Everyone
        };
        var title = PushNotifier.Clean(request.Title, 80);
        if (title.Length == 0)
            title = await Store.SchoolNameAsync(session.SchoolID, session.SchoolName, ct);
        var url = SafeRoute(request.Url) ?? audience switch
        {
            PushAudience.Guardians or PushAudience.Classes => "/student/notice",
            PushAudience.Teachers => "/teacher",
            PushAudience.Office => "/dashboard",
            _ => "/"
        };
        var payload = new PushPayload
        {
            Title = title,
            Body = body,
            Url = url,
            Tag = "manual-" + DateTime.Now.ToString("yyyyMMddHHmmss"),
            TtlSeconds = 3 * 24 * 3600
        };
        var audienceText = audience == PushAudience.Classes ? "classes:" + string.Join(",", classIds) : audience;
        var logId = await _push.QueueAsync(spec, PushKinds.Manual, payload, null, audienceText, session.RegistrationID,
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

    private static PushResult Fail(string code) => new() { Succeeded = false, Error = code };
}
