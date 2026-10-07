using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.SyncApi.Services;
using Sikkhaloy.SyncApi.Services.Agent;

namespace Sikkhaloy.SyncApi.Controllers;

/// <summary>
/// Authority AI billing (/authority/ai-billing). Reads: Authority + Sub-Authority. Changes (settings, packs, models,
/// institution quota, top-up): full Authority only. Every change is audited in AI_Billing_AuditLog.
/// </summary>
[ApiController]
[Authorize]
[Route("api/sync/authority/ai")]
public sealed class AuthorityAiController : ControllerBase
{
    private readonly AiAuthorityService _service;

    public AuthorityAiController(AiAuthorityService service) => _service = service;

    private bool CanRead(out SessionSnapshot s)
    {
        s = JwtTokenService.FromPrincipal(User);
        return s.IsAuthority;
    }

    private bool CanWrite(out SessionSnapshot s)
    {
        s = JwtTokenService.FromPrincipal(User);
        return string.Equals(s.Role, "Authority", StringComparison.OrdinalIgnoreCase);
    }

    private static AiResult Denied() => new() { Error = "ai.forbidden", Message = "এই পরিবর্তনের অনুমতি শুধু মূল Authority অ্যাকাউন্টের আছে।" };

    [HttpGet]
    public async Task<ActionResult<AiAuthorityPageDto>> Page(CancellationToken ct)
    {
        if (!CanRead(out _)) return Forbid();
        return Ok(await _service.GetPageAsync(ct));
    }

    [HttpPost("settings")]
    public async Task<ActionResult<AiResult>> SaveSettings([FromBody] AiBillingSettingsDto? request, CancellationToken ct)
    {
        if (!CanWrite(out var s)) return Ok(Denied());
        return Ok(await _service.SaveSettingsAsync(s, request, ct));
    }

    [HttpPost("packs")]
    public async Task<ActionResult<AiResult>> SavePack([FromBody] AiSavePackRequest? request, CancellationToken ct)
    {
        if (!CanWrite(out var s)) return Ok(Denied());
        return Ok(await _service.SavePackAsync(s, request, ct));
    }

    [HttpDelete("packs/{id:int}")]
    public async Task<ActionResult<AiResult>> DeletePack(int id, CancellationToken ct)
    {
        if (!CanWrite(out var s)) return Ok(Denied());
        return Ok(await _service.DeletePackAsync(s, id, ct));
    }

    [HttpPost("models")]
    public async Task<ActionResult<AiResult>> SaveModel([FromBody] AiSaveModelRequest? request, CancellationToken ct)
    {
        if (!CanWrite(out var s)) return Ok(Denied());
        return Ok(await _service.SaveModelAsync(s, request, ct));
    }

    [HttpGet("institutions")]
    public async Task<ActionResult<List<AiInstitutionRowDto>>> Institutions([FromQuery] string? q, CancellationToken ct)
    {
        if (!CanRead(out _)) return Forbid();
        return Ok(await _service.GetInstitutionsAsync(q, ct));
    }

    [HttpPost("institutions")]
    public async Task<ActionResult<AiResult>> UpdateInstitution([FromBody] AiInstitutionUpdateRequest? request, CancellationToken ct)
    {
        if (!CanWrite(out var s)) return Ok(Denied());
        return Ok(await _service.UpdateInstitutionAsync(s, request, ct));
    }

    [HttpPost("topup")]
    public async Task<ActionResult<AiResult>> TopUp([FromBody] AiTopUpRequest? request, CancellationToken ct)
    {
        if (!CanWrite(out var s)) return Ok(Denied());
        return Ok(await _service.TopUpAsync(s, request, ct));
    }

    [HttpGet("report")]
    public async Task<ActionResult<AiReportDto>> Report([FromQuery] int months = 6, CancellationToken ct = default)
    {
        if (!CanRead(out _)) return Forbid();
        return Ok(await _service.GetReportAsync(months, ct));
    }
}