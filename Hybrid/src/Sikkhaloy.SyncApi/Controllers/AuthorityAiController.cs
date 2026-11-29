using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Authority;
using Sikkhaloy.SyncApi.Services;
using Sikkhaloy.SyncApi.Services.Agent;

namespace Sikkhaloy.SyncApi.Controllers;

/// <summary>
/// Authority AI billing (/authority/ai-billing). Main Authority: always. Sub-Authority: only with Page Access to
/// /authority/ai-billing (granted in /authority/page-access), then reads and every change (settings, packs, models,
/// institution quota, top-up). Provider API keys are not editable here (server config only). Every change is
/// audited in AI_Billing_AuditLog with the user who made it.
/// </summary>
[ApiController]
[Authorize]
[Route("api/sync/authority/ai")]
public sealed class AuthorityAiController : ControllerBase
{
    private readonly AiAuthorityService _service;
    private readonly AuthorityPageGuard _pages;

    public AuthorityAiController(AiAuthorityService service, AuthorityPageGuard pages)
    {
        _service = service;
        _pages = pages;
    }

    /// <summary>Main Authority, or a Sub-Authority with Page Access to AI billing; null otherwise.</summary>
    private async Task<SessionSnapshot?> AllowedAsync(CancellationToken ct)
    {
        var s = JwtTokenService.FromPrincipal(User);
        return await _pages.AllowsAsync(s, AuthorityPageCatalog.AiBilling, ct) ? s : null;
    }

    private static AiResult Denied() => new()
    {
        Error = "ai.forbidden",
        Message = "AI বিলিং পেজের অনুমতি আপনার নেই। মূল Authority অ্যাকাউন্ট Page Access থেকে অনুমতি দিতে পারবে।"
    };

    [HttpGet]
    public async Task<ActionResult<AiAuthorityPageDto>> Page(CancellationToken ct)
    {
        if (await AllowedAsync(ct) is null) return Forbid();
        return Ok(await _service.GetPageAsync(ct));
    }

    [HttpPost("settings")]
    public async Task<ActionResult<AiResult>> SaveSettings([FromBody] AiBillingSettingsDto? request, CancellationToken ct)
    {
        if (await AllowedAsync(ct) is not { } s) return Ok(Denied());
        return Ok(await _service.SaveSettingsAsync(s, request, ct));
    }

    [HttpPost("packs")]
    public async Task<ActionResult<AiResult>> SavePack([FromBody] AiSavePackRequest? request, CancellationToken ct)
    {
        if (await AllowedAsync(ct) is not { } s) return Ok(Denied());
        return Ok(await _service.SavePackAsync(s, request, ct));
    }

    [HttpDelete("packs/{id:int}")]
    public async Task<ActionResult<AiResult>> DeletePack(int id, CancellationToken ct)
    {
        if (await AllowedAsync(ct) is not { } s) return Ok(Denied());
        return Ok(await _service.DeletePackAsync(s, id, ct));
    }

    [HttpPost("models")]
    public async Task<ActionResult<AiResult>> SaveModel([FromBody] AiSaveModelRequest? request, CancellationToken ct)
    {
        if (await AllowedAsync(ct) is not { } s) return Ok(Denied());
        return Ok(await _service.SaveModelAsync(s, request, ct));
    }

    [HttpGet("institutions")]
    public async Task<ActionResult<List<AiInstitutionRowDto>>> Institutions([FromQuery] string? q, CancellationToken ct)
    {
        if (await AllowedAsync(ct) is null) return Forbid();
        return Ok(await _service.GetInstitutionsAsync(q, ct));
    }

    [HttpPost("institutions")]
    public async Task<ActionResult<AiResult>> UpdateInstitution([FromBody] AiInstitutionUpdateRequest? request, CancellationToken ct)
    {
        if (await AllowedAsync(ct) is not { } s) return Ok(Denied());
        return Ok(await _service.UpdateInstitutionAsync(s, request, ct));
    }

    [HttpPost("topup")]
    public async Task<ActionResult<AiResult>> TopUp([FromBody] AiTopUpRequest? request, CancellationToken ct)
    {
        if (await AllowedAsync(ct) is not { } s) return Ok(Denied());
        return Ok(await _service.TopUpAsync(s, request, ct));
    }

    [HttpGet("report")]
    public async Task<ActionResult<AiReportDto>> Report([FromQuery] int months = 6, CancellationToken ct = default)
    {
        if (await AllowedAsync(ct) is null) return Forbid();
        return Ok(await _service.GetReportAsync(months, ct));
    }
}