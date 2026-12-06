using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sikkhaloy.Shared.Push;
using Sikkhaloy.SyncApi.Services;
using Sikkhaloy.SyncApi.Services.NetCall;

namespace Sikkhaloy.SyncApi.Controllers;

/// <summary>
/// নেট কল (in-app internet voice call, WebRTC) from অভিভাবকের সাথে যোগাযোগ to the guardian's school app.
///   GET  api/netcall/devices?ids=1,2   office (Admin / Sub-Admin): which students have an active app device
///   POST api/netcall/start             office: ring the student's app devices (FCM "net_call")
/// Signaling (no login; header X-NetCall-Key = the caller's or the guardian's own per-call key):
///   POST api/netcall/{id}/join     guardian page: call info + ICE servers (TURN credentials)
///   GET  api/netcall/{id}/state    both: status + the other side's SDP
///   POST api/netcall/{id}/offer    caller SDP offer   { sdp }
///   POST api/netcall/{id}/accept   guardian accepted
///   POST api/netcall/{id}/answer   guardian SDP answer { sdp }
///   POST api/netcall/{id}/reject   guardian declined
///   POST api/netcall/{id}/end      either side hung up { reason }
/// Not under api/sync, so the student / teacher role filter in Program.cs does not apply.
/// </summary>
[ApiController]
[Route("api/netcall")]
public sealed class NetCallController : ControllerBase
{
    private const string KeyHeader = "X-NetCall-Key";
    private readonly NetCallService _calls;

    public NetCallController(NetCallService calls) => _calls = calls;

    public sealed class SdpBody
    {
        public string? Sdp { get; set; }
    }

    public sealed class EndBody
    {
        public string? Reason { get; set; }
    }

    [Authorize]
    [HttpGet("devices")]
    public async Task<ActionResult<NetCallDevicesDto>> Devices(string? ids, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!IsOffice(session.Role))
            return Forbid();
        var list = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => int.TryParse(x, out var n) ? n : 0).Where(x => x > 0).ToList();
        return Ok(await _calls.DevicesAsync(session, list, ct));
    }

    [Authorize]
    [HttpPost("start")]
    public async Task<ActionResult<NetCallStartResult>> Start([FromBody] NetCallStartRequest? request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!IsOffice(session.Role))
            return Forbid();
        return Ok(await _calls.StartAsync(session, request?.StudentID ?? 0, ct));
    }

    [AllowAnonymous]
    [HttpPost("{id}/join")]
    public IActionResult Join(string id)
    {
        var call = Find(id, out var role);
        if (call is null || role != NetCallRole.Callee)
            return NotFound(new { error = "netcall.notFound" });
        return Ok(_calls.Join(call));
    }

    [AllowAnonymous]
    [HttpGet("{id}/state")]
    public IActionResult State(string id)
    {
        var call = Find(id, out var role);
        if (call is null)
            return NotFound(new { error = "netcall.notFound" });
        Response.Headers.CacheControl = "no-store";
        return Ok(_calls.State(call, role));
    }

    [AllowAnonymous]
    [HttpPost("{id}/offer")]
    public IActionResult Offer(string id, [FromBody] SdpBody? body)
    {
        var call = Find(id, out var role);
        if (call is null)
            return NotFound(new { error = "netcall.notFound" });
        return Result(_calls.SetOffer(call, role, body?.Sdp));
    }

    [AllowAnonymous]
    [HttpPost("{id}/answer")]
    public IActionResult Answer(string id, [FromBody] SdpBody? body)
    {
        var call = Find(id, out var role);
        if (call is null)
            return NotFound(new { error = "netcall.notFound" });
        return Result(_calls.SetAnswer(call, role, body?.Sdp));
    }

    [AllowAnonymous]
    [HttpPost("{id}/accept")]
    public IActionResult Accept(string id)
    {
        var call = Find(id, out var role);
        if (call is null)
            return NotFound(new { error = "netcall.notFound" });
        return Result(_calls.Accept(call, role));
    }

    [AllowAnonymous]
    [HttpPost("{id}/reject")]
    public IActionResult Reject(string id)
    {
        var call = Find(id, out var role);
        if (call is null)
            return NotFound(new { error = "netcall.notFound" });
        _calls.Reject(call, role);
        return Ok(new { ok = true });
    }

    [AllowAnonymous]
    [HttpPost("{id}/end")]
    public IActionResult End(string id, [FromBody] EndBody? body)
    {
        var call = Find(id, out var role);
        if (call is null)
            return NotFound(new { error = "netcall.notFound" });
        _calls.End(call, role, body?.Reason);
        return Ok(new { ok = true });
    }

    private NetCallSession? Find(string id, out NetCallRole role)
    {
        role = NetCallRole.None;
        if (id is not { Length: 32 } || id.Any(c => !char.IsAsciiHexDigitLower(c) && !char.IsAsciiDigit(c)))
            return null;
        var key = Request.Headers[KeyHeader].ToString();
        if (string.IsNullOrWhiteSpace(key))
            key = Request.Query["k"].ToString();
        if (key is not { Length: 32 })
            return null;
        return _calls.Find(id, key, out role);
    }

    private IActionResult Result(string? error) =>
        error is null ? Ok(new { ok = true }) : Conflict(new { error });

    private static bool IsOffice(string? role) =>
        string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase)
        || string.Equals(role, "Sub-Admin", StringComparison.OrdinalIgnoreCase);
}
