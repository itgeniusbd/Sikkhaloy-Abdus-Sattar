using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.SyncApi.Services;
using Sikkhaloy.SyncApi.Services.Agent;

namespace Sikkhaloy.SyncApi.Controllers;

/// <summary>
/// Institution side of AI billing (/ai/billing): balance + free quota meter, packs (ShurjoPay, kind=ai result
/// page), model choice, purchase / usage history and in-app low-balance notifications. Office users only.
/// </summary>
[ApiController]
[Authorize]
[Route("api/sync/ai")]
public sealed class AiBillingController : ControllerBase
{
    private readonly AiBillingService _billing;
    private readonly AgentPermissionGuard _guard;

    public AiBillingController(AiBillingService billing, AgentPermissionGuard guard)
    {
        _billing = billing;
        _guard = guard;
    }

    [HttpGet("meter")]
    public async Task<ActionResult<AiMeterDto>> Meter(CancellationToken ct)
    {
        var s = JwtTokenService.FromPrincipal(User);
        if (!AgentPermissionGuard.IsOfficeUser(s))
            return Forbid();
        return Ok(await _billing.GetMeterAsync(s, ct));
    }

    [HttpGet("billing")]
    public async Task<ActionResult<AiBillingPageDto>> Page(CancellationToken ct)
    {
        var s = JwtTokenService.FromPrincipal(User);
        if (!AgentPermissionGuard.IsOfficeUser(s))
            return Forbid();
        var canBuy = await _guard.CanBuyAsync(s, ct);
        var canChange = AgentPermissionGuard.IsAdmin(s) || await _guard.HasRouteAsync(s, AgentPermissionGuard.RouteAiBilling, ct);
        return Ok(await _billing.GetPageAsync(s, canBuy, canChange, ct));
    }

    [HttpPost("buy")]
    public async Task<ActionResult<AiBuyResult>> Buy([FromBody] AiBuyRequest? request, CancellationToken ct)
    {
        var s = JwtTokenService.FromPrincipal(User);
        if (!AgentPermissionGuard.IsOfficeUser(s) || !await _guard.CanBuyAsync(s, ct))
            return Ok(new AiBuyResult { Error = "ai.forbidden", Message = "AI প্যাক কেনার অনুমতি আপনার নেই।" });
        return Ok(await _billing.StartPurchaseAsync(s, request, ct));
    }

    [HttpPost("model")]
    public async Task<ActionResult<AiResult>> SelectModel([FromBody] AiSelectModelRequest? request, CancellationToken ct)
    {
        var s = JwtTokenService.FromPrincipal(User);
        if (!AgentPermissionGuard.IsOfficeUser(s)
            || !(AgentPermissionGuard.IsAdmin(s) || await _guard.HasRouteAsync(s, AgentPermissionGuard.RouteAiBilling, ct)))
            return Ok(new AiResult { Error = "ai.forbidden", Message = "মডেল পরিবর্তনের অনুমতি আপনার নেই।" });
        return Ok(await _billing.SelectModelAsync(s, request, ct));
    }

    [HttpPost("notifications/read")]
    public async Task<ActionResult<AiResult>> MarkRead(CancellationToken ct)
    {
        var s = JwtTokenService.FromPrincipal(User);
        if (!AgentPermissionGuard.IsOfficeUser(s))
            return Forbid();
        return Ok(await _billing.MarkNotificationsReadAsync(s, ct));
    }
}