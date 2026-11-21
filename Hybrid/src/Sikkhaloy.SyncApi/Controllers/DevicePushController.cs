using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.DevicePush;
using Sikkhaloy.SyncApi.Services;
using Sikkhaloy.SyncApi.Services.DevicePush;

namespace Sikkhaloy.SyncApi.Controllers;

/// <summary>
/// Office page of the third attendance path (devices that push straight to the server): api/devicepush/admin/...
/// Admin, or a Sub-Admin holding the page "/attendance/device-push" (menu access). The device calls are in <see cref="IclockController"/>.
/// </summary>
[ApiController]
[Route("api/devicepush/admin")]
public sealed class DevicePushController : ControllerBase
{
    public const string Page = "/attendance/device-push";

    private readonly DevicePushService _push;
    private readonly MasterDataService _masters;
    private readonly ILogger<DevicePushController> _log;

    public DevicePushController(DevicePushService push, MasterDataService masters, ILogger<DevicePushController> log)
    {
        _push = push;
        _masters = masters;
        _log = log;
    }

    private static ObjectResult Forbidden(object body) => new(body) { StatusCode = StatusCodes.Status403Forbidden };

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
            return menu.ContainsRoute(Page);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Device push: menu lookup failed for {User}.", session.UserName);
            return false;
        }
    }

    /// <summary>What to type into the device: the configured public address, or the address this request came through.</summary>
    private DevicePushSetupDto Setup()
    {
        var o = _push.Options;
        var https = Request.IsHttps;
        var host = Request.Host.Host;
        var port = Request.Host.Port ?? (https ? 443 : 80);
        var baseUrl = $"{(https ? "https" : "http")}://{Request.Host}";
        if (o.PublicUrl.Length > 0 && Uri.TryCreate(o.PublicUrl, UriKind.Absolute, out var uri))
        {
            https = uri.Scheme == Uri.UriSchemeHttps;
            host = uri.Host;
            port = uri.Port;
            baseUrl = o.PublicUrl;
        }
        return new DevicePushSetupDto { Host = host, Port = port, UseHttps = https, BaseUrl = baseUrl, HttpAllowed = o.AllowHttp };
    }

    [Authorize]
    [HttpGet("devices")]
    public async Task<IActionResult> Devices(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushPageDto { LoadError = "auth.forbidden" });
        return Ok(await _push.ListAsync(session, Setup(), ct));
    }

    [Authorize]
    [HttpPost("devices")]
    public async Task<IActionResult> Create([FromBody] DevicePushCreateRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushCreateResult { Error = "auth.forbidden" });
        return Ok(await _push.CreateAsync(session, request, Setup(), ct));
    }

    [Authorize]
    [HttpPost("devices/update")]
    public async Task<IActionResult> Update([FromBody] DevicePushUpdateRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushResult { Error = "auth.forbidden" });
        return Ok(await _push.UpdateAsync(session, request, ct));
    }

    [Authorize]
    [HttpPost("devices/{id:int}/token")]
    public async Task<IActionResult> NewToken(int id, [FromBody] DevicePushNewTokenRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushCreateResult { Error = "auth.forbidden" });
        return Ok(await _push.NewTokenAsync(session, id, Setup(), ct, request?.ShortCode == true));
    }

    [Authorize]
    [HttpPost("devices/{id:int}/delete")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushResult { Error = "auth.forbidden" });
        return Ok(await _push.DeleteAsync(session, id, ct));
    }

    [Authorize]
    [HttpGet("unmapped")]
    public async Task<IActionResult> Unmapped(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushUnmappedPageDto { LoadError = "auth.forbidden" });
        return Ok(await _push.UnmappedAsync(session, ct));
    }

    [Authorize]
    [HttpGet("recent")]
    public async Task<IActionResult> Recent([FromQuery] int take, [FromQuery] string? scope, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushRecentPageDto { LoadError = "auth.forbidden" });
        return Ok(await _push.RecentAsync(session, take <= 0 ? 50 : take, ct, scope is "today" or "stuck" ? scope : null));
    }

    [Authorize]
    [HttpPost("reprocess")]
    public async Task<IActionResult> Reprocess(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushResult { Error = "auth.forbidden" });
        return Ok(await _push.ReprocessAsync(session, DateTime.Now, ct));
    }

    [Authorize]
    [HttpGet("log/stuck")]
    public async Task<IActionResult> Stuck(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushStuckDto { LoadError = "auth.forbidden" });
        return Ok(await _push.StuckAsync(session, ct));
    }

    [Authorize]
    [HttpPost("log/delete")]
    public async Task<IActionResult> DeleteLogs([FromBody] DevicePushLogIdsRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushResult { Error = "auth.forbidden" });
        return Ok(await _push.DeleteLogsAsync(session, request, ct));
    }

    [Authorize]
    [HttpPost("log/purge")]
    public async Task<IActionResult> PurgeStuck([FromBody] DevicePushPurgeRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushResult { Error = "auth.forbidden" });
        return Ok(await _push.PurgeStuckAsync(session, request, ct));
    }

    [Authorize]
    [HttpPost("log/process")]
    public async Task<IActionResult> ProcessLogs([FromBody] DevicePushLogIdsRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushResult { Error = "auth.forbidden" });
        return Ok(await _push.ProcessAsync(session, (request?.LogIds ?? []).Where(i => i > 0).Distinct().Take(500).ToList(), DateTime.Now, ct));
    }

    // ------------------------------------------------------------------ users on the devices (server -> device user sync)

    [Authorize]
    [HttpGet("users/options")]
    public async Task<IActionResult> UserOptions(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushUserOptionsDto { LoadError = "auth.forbidden" });
        return Ok(await _push.UserOptionsAsync(session, ct));
    }

    [Authorize]
    [HttpGet("users/people")]
    public async Task<IActionResult> UserPeople([FromQuery] string? type, [FromQuery] int classId, [FromQuery] int sectionId, [FromQuery] string? q, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushUserPeopleDto { LoadError = "auth.forbidden" });
        return Ok(await _push.UserPeopleAsync(session, type is "S" or "E" ? type : null, classId, sectionId, q is { Length: > 100 } ? q[..100] : q, ct));
    }

    [Authorize]
    [HttpPost("users/send")]
    public async Task<IActionResult> SendUsers([FromBody] DevicePushUserSendRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushUserSendResult { Error = "auth.forbidden" });
        return Ok(await _push.SendUsersAsync(session, request, ct));
    }

    [Authorize]
    [HttpGet("users/commands")]
    public async Task<IActionResult> Commands([FromQuery] int deviceId, [FromQuery] string? status, [FromQuery] int take, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushCommandPageDto { LoadError = "auth.forbidden" });
        return Ok(await _push.CommandsAsync(session, deviceId, status, take <= 0 ? 100 : take, ct));
    }

    [Authorize]
    [HttpPost("users/commands/action")]
    public async Task<IActionResult> CommandAction([FromBody] DevicePushCommandActionRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushResult { Error = "auth.forbidden" });
        return Ok(await _push.CommandActionAsync(session, request, ct));
    }

    [Authorize]
    [HttpPost("users/autosync")]
    public async Task<IActionResult> AutoSync([FromBody] DevicePushAutoSyncRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushResult { Error = "auth.forbidden" });
        return Ok(await _push.SetAutoSyncAsync(session, request, ct));
    }

    [Authorize]
    [HttpPost("users/pin")]
    public async Task<IActionResult> AssignPin([FromBody] DevicePushAssignPinRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushAssignPinResult { Error = "auth.forbidden" });
        return Ok(await _push.AssignPinAsync(session, request, ct));
    }

    [Authorize]
    [HttpGet("users/compare")]
    public async Task<IActionResult> Compare([FromQuery] int deviceId, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushCompareDto { LoadError = "auth.forbidden" });
        return Ok(await _push.CompareDeviceAsync(session, deviceId, ct));
    }

    [Authorize]
    [HttpPost("users/compare/ask")]
    public async Task<IActionResult> CompareAsk([FromBody] DevicePushCompareRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushResult { Error = "auth.forbidden" });
        return Ok(await _push.AskDeviceUsersAsync(session, request, ct));
    }

    [Authorize]
    [HttpPost("users/compare/remove")]
    public async Task<IActionResult> CompareRemove([FromBody] DevicePushCompareRemoveRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushResult { Error = "auth.forbidden" });
        return Ok(await _push.RemoveDeviceExtrasAsync(session, request, ct));
    }

    [Authorize]
    [HttpPost("users/compare/cards")]
    public async Task<IActionResult> CompareSaveCards([FromBody] DevicePushCompareCardRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushCompareCardResult { Error = "auth.forbidden" });
        return Ok(await _push.SaveDeviceCardsAsync(session, request, ct));
    }

    [Authorize]
    [HttpPost("users/compare/push")]
    public async Task<IActionResult> ComparePush([FromBody] DevicePushComparePushRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushResult { Error = "auth.forbidden" });
        return Ok(await _push.PushCompareAsync(session, request, ct));
    }

    // fingerprint backup / restore: counts only, templates never leave the server (Admin or a Sub-Admin with the device push page, own school)

    [Authorize]
    [HttpGet("users/bio")]
    public async Task<IActionResult> BioStatus(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushBioStatusDto { LoadError = "auth.forbidden" });
        return Ok(await _push.BioStatusAsync(session, ct));
    }

    [Authorize]
    [HttpPost("users/bio/backup")]
    public async Task<IActionResult> BioBackup([FromBody] DevicePushBioAskRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushResult { Error = "auth.forbidden" });
        return Ok(await _push.AskBioBackupAsync(session, request, ct));
    }

    [Authorize]
    [HttpPost("users/bio/restore")]
    public async Task<IActionResult> BioRestore([FromBody] DevicePushBioRestoreRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushBioRestoreResult { Error = "auth.forbidden" });
        return Ok(await _push.RestoreBioAsync(session, request, ct));
    }

    [Authorize]
    [HttpPost("users/bio/auto")]
    public async Task<IActionResult> BioAuto([FromBody] DevicePushAutoSyncRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!await HoldsPageAsync(session, ct))
            return Forbidden(new DevicePushResult { Error = "auth.forbidden" });
        return Ok(await _push.SetAutoBackupAsync(session, request, ct));
    }
}
