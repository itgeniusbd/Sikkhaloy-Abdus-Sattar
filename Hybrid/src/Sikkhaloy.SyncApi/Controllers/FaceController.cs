using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Face;
using Sikkhaloy.SyncApi.Services;
using Sikkhaloy.SyncApi.Services.Face;

namespace Sikkhaloy.SyncApi.Controllers;

/// <summary>
/// Face + GPS attendance.
///   admin  api/face/admin/...      Admin, or a Sub-Admin holding the page (menu access); each action checks it itself.
///   kiosk  api/face/kiosk/...      gate tablet, header X-Face-Device (token made on /attendance/face-devices)
///   me     api/face/me, me/punch   the signed-in teacher's own phone
/// </summary>
[ApiController]
[Route("api/face")]
public sealed class FaceController : ControllerBase
{
    public const string SettingsPage = "/attendance/face-settings";
    public const string EnrollPage = "/attendance/face-enroll";
    public const string DevicesPage = "/attendance/face-devices";
    public const string ReviewPage = "/attendance/face-review";
    public const string DeviceHeader = "X-Face-Device";
    public const string QrScanPage = "/attendance/qr-scan";
    public const string QrSettingsPage = "/attendance/qr-settings";
    public const string QrCardsPage = "/attendance/qr-cards";

    private static readonly ConcurrentDictionary<int, (DateTime Start, int Count)> PunchWindow = new();
    private const int PunchesPerMinute = 90;

    private static readonly ConcurrentDictionary<int, (DateTime Start, int Count)> VoiceWindow = new();
    private const int VoiceLinesPerMinute = 240;

    private readonly FaceAttendanceService _face;
    private readonly Services.Face.Voice.FaceVoiceService _voice;
    private readonly Services.Face.Voice.ElevenVoiceCatalog _voices;
    private readonly MasterDataService _masters;
    private readonly ILogger<FaceController> _log;

    private readonly AutoAbsentPolicy _autoAbsent;

    public FaceController(FaceAttendanceService face, Services.Face.Voice.FaceVoiceService voice, Services.Face.Voice.ElevenVoiceCatalog voices, MasterDataService masters, ILogger<FaceController> log, IConfiguration config)
    {
        _autoAbsent = AutoAbsentPolicy.FromConfig(config);
        _face = face;
        _voice = voice;
        _voices = voices;
        _masters = masters;
        _log = log;
    }

    private static ObjectResult Forbidden(object body) => new(body) { StatusCode = StatusCodes.Status403Forbidden };

    private async Task<bool> HoldsPageAsync(SessionSnapshot session, string route, CancellationToken ct)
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
            return menu.ContainsRoute(route);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Face: menu lookup failed for {User}.", session.UserName);
            return false;
        }
    }

    // ------------------------------------------------------------------ admin: settings

    [Authorize]
    [HttpGet("admin/settings")]
    public async Task<IActionResult> GetSettings(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, SettingsPage, ct))
            return Forbidden(new FaceSettingsDto { LoadError = "auth.forbidden" });
        return Ok(await _face.GetSettingsAsync(session, ct, _autoAbsent));
    }

    [Authorize]
    [HttpPost("admin/settings")]
    public async Task<IActionResult> SaveSettings([FromBody] FaceSettingsDto? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, SettingsPage, ct))
            return Forbidden(FaceAttendanceService.Fail("auth.forbidden"));
        return Ok(await _face.SaveSettingsAsync(session, request, ct));
    }

    /// <summary>Settings page "Test voice": speaks one sample with the provider / voice on the form (no key ever leaves the server).</summary>
    [HttpPost("admin/voice/test")]
    public async Task<IActionResult> TestVoice([FromBody] FaceVoiceTestRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, SettingsPage, ct))
            return Forbidden(new FaceVoiceTestResult { Error = "auth.forbidden" });
        return Ok(await _face.TestVoiceAsync(_voice, session, request, ct));
    }

    /// <summary>Face settings page: the voices of the server's ElevenLabs account for the Voice ID drop-down (cached 10 minutes; no key in the answer; Failed = type the Voice ID instead).</summary>
    [Authorize]
    [HttpGet("admin/voice/voices")]
    public async Task<IActionResult> ElevenVoices(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, SettingsPage, ct))
            return Forbidden(new FaceVoiceListDto { LoadError = "auth.forbidden" });
        return Ok(await _voices.ListAsync(ct));
    }

    /// <summary>Face settings page and Push page: the school's bought AI credits and the ElevenLabs rate. Any signed-in user of a school may read it (no secret in it).</summary>
    [Authorize]
    [HttpGet("admin/voice/credits")]
    public async Task<IActionResult> VoiceCredits(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (session.SchoolID <= 0)
            return Forbidden(new FaceVoiceCreditsDto { LoadError = "auth.forbidden" });
        return Ok(await _face.VoiceCreditsAsync(session, ct));
    }

    // ------------------------------------------------------------------ admin: enrolment

    [Authorize]
    [HttpGet("admin/people")]
    public async Task<IActionResult> People(
        [FromQuery] string? kind, [FromQuery] int classId, [FromQuery] string? q, [FromQuery] bool onlyMissing, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, EnrollPage, ct))
            return Forbidden(new FacePeopleDto { LoadError = "auth.forbidden" });
        return Ok(await _face.ListPeopleAsync(session, kind, classId, q, onlyMissing, ct));
    }

    [Authorize]
    [HttpGet("admin/profile-photo")]
    public async Task<IActionResult> ProfilePhoto([FromQuery] string? kind, [FromQuery] int id, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, EnrollPage, ct))
            return Forbidden(new FaceProfilePhotoDto { Error = "auth.forbidden" });
        return Ok(await _face.GetProfilePhotoAsync(session, kind, id, ct));
    }

    [Authorize]
    [HttpPost("admin/enroll")]
    public async Task<IActionResult> Enroll([FromBody] FaceEnrollRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, EnrollPage, ct))
            return Forbidden(FaceAttendanceService.Fail("auth.forbidden"));
        return Ok(await _face.EnrollAsync(session, request, ct));
    }

    [Authorize]
    [HttpPost("admin/enroll/delete")]
    public async Task<IActionResult> DeleteEnrollment([FromQuery] string? kind, [FromQuery] int id, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, EnrollPage, ct))
            return Forbidden(FaceAttendanceService.Fail("auth.forbidden"));
        return Ok(await _face.DeleteEnrollmentAsync(session, kind, id, ct));
    }

    // ------------------------------------------------------------------ admin: devices

    [Authorize]
    [HttpGet("admin/devices")]
    public async Task<IActionResult> Devices(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, DevicesPage, ct))
            return Forbidden(new FaceDevicesPageDto { LoadError = "auth.forbidden" });
        return Ok(await _face.ListDevicesAsync(session, ct));
    }

    [Authorize]
    [HttpPost("admin/devices")]
    public async Task<IActionResult> CreateDevice([FromBody] FaceDeviceCreateRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, DevicesPage, ct))
            return Forbidden(new FaceDeviceCreateResult { Error = "auth.forbidden" });
        return Ok(await _face.CreateDeviceAsync(session, request, ct));
    }

    [Authorize]
    [HttpPost("admin/devices/{id:int}/revoke")]
    public async Task<IActionResult> RevokeDevice(int id, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, DevicesPage, ct))
            return Forbidden(FaceAttendanceService.Fail("auth.forbidden"));
        return Ok(await _face.RevokeDeviceAsync(session, id, ct));
    }

    [Authorize]
    [HttpDelete("admin/devices/{id:int}")]
    public async Task<IActionResult> DeleteDevice(int id, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, DevicesPage, ct))
            return Forbidden(FaceAttendanceService.Fail("auth.forbidden"));
        return Ok(await _face.DeleteDeviceAsync(session, id, ct));
    }

    [Authorize]
    [HttpPost("admin/devices/delete-revoked")]
    public async Task<IActionResult> DeleteRevokedDevices(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, DevicesPage, ct))
            return Forbidden(FaceAttendanceService.Fail("auth.forbidden"));
        return Ok(await _face.DeleteRevokedDevicesAsync(session, ct));
    }

    // ------------------------------------------------------------------ admin: suspicious punches + staff sheet

    [Authorize]
    [HttpGet("admin/review")]
    public async Task<IActionResult> Review([FromQuery] string? state, [FromQuery] int days, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ReviewPage, ct))
            return Forbidden(new FaceReviewPageDto { LoadError = "auth.forbidden" });
        return Ok(await _face.ListReviewAsync(session, state, days <= 0 ? 30 : days, ct));
    }

    [Authorize]
    [HttpPost("admin/review/decide")]
    public async Task<IActionResult> DecideReview([FromBody] FaceReviewDecision? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ReviewPage, ct))
            return Forbidden(FaceAttendanceService.Fail("auth.forbidden"));
        return Ok(await _face.DecideReviewAsync(session, request, ct));
    }

    [Authorize]
    [HttpGet("admin/review/proof")]
    public async Task<IActionResult> ReviewProof([FromQuery] long id, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ReviewPage, ct))
            return Forbidden(new FaceProofDto { Error = "auth.forbidden" });
        return Ok(await _face.GetProofAsync(session, id, ct));
    }

    [Authorize]
    [HttpGet("admin/sheet")]
    public async Task<IActionResult> StaffSheet([FromQuery] int year, [FromQuery] int month, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ReviewPage, ct))
            return Forbidden(new FaceSheetDto { Error = "auth.forbidden" });
        return Ok(await _face.GetStaffSheetAsync(session, year, month, ct));
    }

    // ------------------------------------------------------------------ gate tablet (device token)

    private async Task<FaceDeviceInfo?> DeviceAsync(CancellationToken ct) =>
        await _face.AuthenticateDeviceAsync(Request.Headers[DeviceHeader].ToString(), ct);

    [HttpGet("kiosk/config")]
    public async Task<IActionResult> KioskConfig(CancellationToken ct)
    {
        var device = await DeviceAsync(ct);
        if (device is null)
            return Unauthorized(new FaceKioskConfigDto { Error = "face.deviceInvalid" });
        Response.Headers.CacheControl = "no-store";
        return Ok(await _face.GetKioskConfigAsync(device, ct));
    }

    /// <summary>Institution logo for the tablet header (image bytes, 404 when the institution has none).</summary>
    [HttpGet("kiosk/logo")]
    public async Task<IActionResult> KioskLogo(CancellationToken ct)
    {
        var device = await DeviceAsync(ct);
        if (device is null)
            return Unauthorized();
        var bytes = await _face.GetKioskLogoAsync(device, ct);
        if (bytes is null)
            return NotFound();
        Response.Headers.CacheControl = "private, max-age=300";
        var mime = bytes.Length > 3 && bytes[0] == 0x89 && bytes[1] == 0x50 ? "image/png"
            : bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 ? "image/jpeg"
            : bytes.Length > 3 && bytes[0] == 0x47 && bytes[1] == 0x49 ? "image/gif"
            : bytes.Length > 11 && bytes[0] == 0x52 && bytes[8] == 0x57 ? "image/webp"
            : "image/png";
        return File(bytes, mime);
    }

    [HttpGet("kiosk/roster")]
    public async Task<IActionResult> KioskRoster(CancellationToken ct)
    {
        var device = await DeviceAsync(ct);
        if (device is null)
            return Unauthorized(new FaceRosterDto { Error = "face.deviceInvalid" });
        Response.Headers.CacheControl = "no-store";
        return Ok(await _face.GetRosterAsync(device, ct));
    }

    /// <summary>Today's attendance states (present / late / late-absent / absent, per schedule) of this institution for the tablet's "recent attendance" slider and its filters.</summary>
    [HttpGet("kiosk/recent")]
    public async Task<IActionResult> KioskRecent([FromQuery] int take = 30, [FromQuery] int schedule = 0, [FromQuery] string? states = null, CancellationToken ct = default)
    {
        var device = await DeviceAsync(ct);
        if (device is null)
            return Unauthorized(new FaceRecentDto { Error = "face.deviceInvalid" });
        Response.Headers.CacheControl = "no-store";
        return Ok(await _face.GetKioskRecentAsync(device, take, schedule, states, ct));
    }

    /// <summary>
    /// The natural voice of the gate tablet: one sentence in, MP3 out (204 for a warm-up). The school's provider / voice come from the settings, the provider key stays
    /// here, every line is cached on disk. 409 = this school uses the tablet's own voice (or the server has no key), the tablet then speaks it itself.
    /// </summary>
    [HttpPost("kiosk/tts")]
    public async Task<IActionResult> KioskSpeak([FromBody] FaceVoiceSpeakRequest? request, CancellationToken ct)
    {
        var device = await DeviceAsync(ct);
        if (device is null)
            return Unauthorized(new FaceResult { Error = "face.deviceInvalid" });
        if (request is null)
            return BadRequest(new FaceResult { Error = "face.voice.badText" });
        var now = DateTime.UtcNow;
        var count = VoiceWindow.AddOrUpdate(device.DeviceID, _ => (now, 1),
            (_, old) => now - old.Start > TimeSpan.FromMinutes(1) ? (now, 1) : (old.Start, old.Count + 1)).Count;
        if (count > VoiceLinesPerMinute)
            return StatusCode(StatusCodes.Status429TooManyRequests, new FaceResult { Error = "face.voice.rate" });
        var result = await _face.SpeakForDeviceAsync(_voice, device, request.Text, request.Lang, request.Warm, ct);
        if (!result.Ok)
        {
            var status = result.Error switch
            {
                "face.voice.off" or "face.voice.consent" or "face.voice.needId" => StatusCodes.Status409Conflict,
                "face.voice.badText" => StatusCodes.Status400BadRequest,
                "face.voice.quota" or "face.voice.rate" => StatusCodes.Status429TooManyRequests,
                "face.voice.nocredit" => StatusCodes.Status402PaymentRequired,
                _ => StatusCodes.Status502BadGateway
            };
            return StatusCode(status, new FaceResult { Error = result.Error });
        }
        Response.Headers["X-Voice-Cache"] = result.Cached ? "hit" : "miss";
        if (result.Fallback)
            Response.Headers["X-Voice-Fallback"] = "1";          // the school's ElevenLabs credits are finished: this is the normal voice, the tablet must not keep it under the ElevenLabs voice
        if (request.Warm || result.Audio is null)
            return NoContent();
        return File(result.Audio, result.ContentType);
    }

    [HttpPost("kiosk/punch")]
    public async Task<IActionResult> KioskPunch([FromBody] FacePunchRequest? request, CancellationToken ct)
    {
        var device = await DeviceAsync(ct);
        if (device is null)
            return Unauthorized(new FacePunchResult { Reason = "DeviceInvalid", Message = "ডিভাইস নিবন্ধিত নয় বা বাতিল করা হয়েছে" });
        if (device.Kind != FaceSources.Kiosk)
            return Forbidden(new FacePunchResult { Reason = "Disabled", Message = "এটি গেটের ট্যাবের ডিভাইস নয়" });
        if (TooMany(device.DeviceID))
            return StatusCode(StatusCodes.Status429TooManyRequests,
                new FacePunchResult { Reason = "Busy", Message = "অনেক দ্রুত পাঞ্চ আসছে, একটু অপেক্ষা করুন" });
        var result = string.IsNullOrWhiteSpace(request?.QrToken)
            ? await _face.PunchFromDeviceAsync(device, request, ct)
            : await _face.PunchFromQrDeviceAsync(device, request, ct);
        // a server-side failure is not an answer about the person: 503 keeps the punch in the kiosk queue (it retries) instead of dropping it
        if (result.Reason is "DbError" or "NoSchema" or "Busy")
            return StatusCode(StatusCodes.Status503ServiceUnavailable, result);
        return Ok(result);
    }

    private static bool TooMany(int deviceId)
    {
        var now = DateTime.UtcNow;
        var state = PunchWindow.AddOrUpdate(deviceId, (now, 1),
            (_, old) => now - old.Start > TimeSpan.FromMinutes(1) ? (now, 1) : (old.Start, old.Count + 1));
        return state.Count > PunchesPerMinute;
    }

    // ------------------------------------------------------------------ the teacher's own phone

    [Authorize]
    [HttpGet("me")]
    public async Task<IActionResult> MyStatus(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        Response.Headers.CacheControl = "no-store";
        return Ok(await _face.GetMyStatusAsync(session, ct));
    }

    [Authorize]
    [HttpPost("me/punch")]
    public async Task<IActionResult> MyPunch([FromBody] FacePunchRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        return Ok(await _face.PunchFromTeacherAsync(session, request, ct));
    }
    // ------------------------------------------------------------------ QR card attendance

    [Authorize]
    [HttpGet("admin/qr/settings")]
    public async Task<IActionResult> QrSettings(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, QrSettingsPage, ct))
            return Forbidden(new QrSettingsDto { LoadError = "auth.forbidden" });
        Response.Headers.CacheControl = "no-store";
        return Ok(await _face.GetQrSettingsAsync(session, ct));
    }

    [Authorize]
    [HttpPost("admin/qr/settings")]
    public async Task<IActionResult> SaveQrSettings([FromBody] QrSettingsSaveRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, QrSettingsPage, ct))
            return Forbidden(FaceAttendanceService.Fail("auth.forbidden"));
        return Ok(await _face.SaveQrSettingsAsync(session, request, ct));
    }

    /// <summary>QR settings page: people by ID / name with their card version, and the cancelled cards.</summary>
    [Authorize]
    [HttpGet("admin/qr/card-search")]
    public async Task<IActionResult> QrCardSearch([FromQuery] string? q, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, QrSettingsPage, ct))
            return Forbidden(new QrCardSearchDto { Error = "auth.forbidden" });
        Response.Headers.CacheControl = "no-store";
        return Ok(await _face.SearchQrCardsAsync(session, q, ct));
    }

    /// <summary>Cancels one person's card (only that printed card stops working).</summary>
    [Authorize]
    [HttpPost("admin/qr/card-cancel")]
    public async Task<IActionResult> QrCardCancel([FromBody] QrCardCancelRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, QrSettingsPage, ct))
            return Forbidden(FaceAttendanceService.Fail("auth.forbidden"));
        return Ok(await _face.CancelQrCardAsync(session, request, ct));
    }

    /// <summary>People with their signed card text for the QR ID cards page.</summary>
    [Authorize]
    [HttpGet("admin/qr/cards")]
    public async Task<IActionResult> QrCards([FromQuery] string? kind, [FromQuery] int classId, [FromQuery] string? q, [FromQuery] bool photos, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, QrCardsPage, ct))
            return Forbidden(new QrCardsDto { Error = "auth.forbidden" });
        Response.Headers.CacheControl = "no-store";
        return Ok(await _face.GetQrCardsAsync(session, kind, classId, q, photos, ct));
    }

    [Authorize]
    [HttpGet("qr/roster")]
    public async Task<IActionResult> QrRoster(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, QrScanPage, ct))
            return Forbidden(new QrRosterDto { Error = "auth.forbidden" });
        Response.Headers.CacheControl = "no-store";
        return Ok(await _face.GetQrRosterAsync(session.SchoolID, session.EducationYearID, ct));
    }

    /// <summary>One card scanned on /attendance/qr-scan (only users holding that page).</summary>
    [Authorize]
    [HttpPost("qr/punch")]
    public async Task<IActionResult> QrPunch([FromBody] FacePunchRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, QrScanPage, ct))
            return Forbidden(new FacePunchResult { Reason = "Forbidden", Message = "auth.forbidden" });
        if (TooMany(-session.RegistrationID))
            return StatusCode(StatusCodes.Status429TooManyRequests, new FacePunchResult { Reason = "Busy" });
        var result = await _face.PunchFromQrScanAsync(session, request, ct);
        if (result.Reason is "DbError" or "NoSchema" or "Busy")
            return StatusCode(StatusCodes.Status503ServiceUnavailable, result);
        return Ok(result);
    }

    /// <summary>Today's "attendance done" slider of the scan page, with small photos.</summary>
    [Authorize]
    [HttpGet("qr/recent")]
    public async Task<IActionResult> QrRecent([FromQuery] int take = 30, CancellationToken ct = default)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, QrScanPage, ct))
            return Forbidden(new FaceRecentDto { Error = "auth.forbidden" });
        Response.Headers.CacheControl = "no-store";
        return Ok(await _face.GetQrScanRecentAsync(session.SchoolID, take, ct));
    }

    /// <summary>Small photo of a scanned person for the scan page card (data URL in FaceResult.Message; empty = none).</summary>
    [Authorize]
    [HttpGet("qr/photo")]
    public async Task<IActionResult> QrPhoto([FromQuery] string? t, [FromQuery] int id, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, QrScanPage, ct))
            return Forbidden(new FaceResult { Error = "auth.forbidden" });
        Response.Headers.CacheControl = "private, max-age=600";
        var url = await _face.GetQrPhotoAsync(session.SchoolID, t ?? "S", id, ct);
        return Ok(new FaceResult { Succeeded = url is not null, Message = url });
    }

    /// <summary>One spoken line of the scan page with the school's face-kiosk voice (MP3 as base64). face.voice.off = use the browser voice.</summary>
    [Authorize]
    [HttpPost("qr/tts")]
    public async Task<IActionResult> QrSpeak([FromBody] FaceVoiceSpeakRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, QrScanPage, ct))
            return Forbidden(new FaceVoiceTestResult { Error = "auth.forbidden" });
        var now = DateTime.UtcNow;
        var count = VoiceWindow.AddOrUpdate(-session.RegistrationID, _ => (now, 1),
            (_, old) => now - old.Start > TimeSpan.FromMinutes(1) ? (now, 1) : (old.Start, old.Count + 1)).Count;
        if (count > VoiceLinesPerMinute)
            return Ok(new FaceVoiceTestResult { Error = "face.voice.rate" });
        return Ok(await _face.SpeakForQrScanAsync(_voice, session.SchoolID, request, ct));
    }

    [HttpGet("kiosk/qr-roster")]
    public async Task<IActionResult> KioskQrRoster(CancellationToken ct)
    {
        var device = await DeviceAsync(ct);
        if (device is null)
            return Unauthorized(new QrRosterDto { Error = "face.deviceInvalid" });
        Response.Headers.CacheControl = "no-store";
        return Ok(await _face.GetQrRosterAsync(device.SchoolID, 0, ct));
    }

    /// <summary>Today's "attendance done" list of the QR gate tablet with small photos (same data as qr/recent of the signed-in scan page, here with the device token).</summary>
    [HttpGet("kiosk/qr-recent")]
    public async Task<IActionResult> KioskQrRecent([FromQuery] int take = 30, CancellationToken ct = default)
    {
        var device = await DeviceAsync(ct);
        if (device is null)
            return Unauthorized(new FaceRecentDto { Error = "face.deviceInvalid" });
        Response.Headers.CacheControl = "no-store";
        return Ok(await _face.GetQrScanRecentAsync(device.SchoolID, Math.Clamp(take, 1, 60), ct));
    }

    /// <summary>Small photo of a scanned person for the QR gate tablet (data URL in FaceResult.Message; empty = none).</summary>
    [HttpGet("kiosk/qr-photo")]
    public async Task<IActionResult> KioskQrPhoto([FromQuery] string? t, [FromQuery] int id, CancellationToken ct)
    {
        var device = await DeviceAsync(ct);
        if (device is null)
            return Unauthorized(new FaceResult { Error = "face.deviceInvalid" });
        Response.Headers.CacheControl = "private, max-age=600";
        var url = await _face.GetQrPhotoAsync(device.SchoolID, t ?? "S", id, ct);
        return Ok(new FaceResult { Succeeded = url is not null, Message = url });
    }
}
