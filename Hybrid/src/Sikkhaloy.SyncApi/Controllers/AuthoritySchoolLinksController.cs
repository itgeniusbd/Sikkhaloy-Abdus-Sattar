using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sikkhaloy.Shared.Authority;
using Sikkhaloy.SyncApi.Services;

namespace Sikkhaloy.SyncApi.Controllers;

/// <summary>Authority > School links (/authority/school-links): hide / show any Admin sidebar link per school. Main Authority, or a Sub-Authority granted the page.</summary>
[ApiController]
[Authorize]
[Route("api/sync/authority/school-links")]
public sealed class AuthoritySchoolLinksController : ControllerBase
{
    private readonly SchoolLinkAccessService _links;
    private readonly MasterDataService _masters;
    private readonly AuthorityPageGuard _pages;

    public AuthoritySchoolLinksController(SchoolLinkAccessService links, MasterDataService masters, AuthorityPageGuard pages)
    {
        _links = links;
        _masters = masters;
        _pages = pages;
    }

    private async Task<Sikkhaloy.Shared.Auth.SessionSnapshot?> AllowedAsync(CancellationToken ct)
    {
        var s = JwtTokenService.FromPrincipal(User);
        return await _pages.AllowsAsync(s, AuthorityPageCatalog.SchoolLinks, ct) ? s : null;
    }

    [HttpGet("schools")]
    public async Task<ActionResult<SchoolLinkSearchDto>> Schools(string? q, CancellationToken ct)
    {
        if (await AllowedAsync(ct) is null) return Forbid();
        return Ok(await _links.SearchAsync(q, ct));
    }

    [HttpGet("{schoolId:int}")]
    public async Task<ActionResult<SchoolLinkPageDto>> Page(int schoolId, CancellationToken ct)
    {
        if (await AllowedAsync(ct) is null) return Forbid();
        return Ok(await _links.PageAsync(await _masters.GetFullAdminTreeAsync(ct), schoolId, ct));
    }

    [HttpPost]
    public async Task<ActionResult<AuthorityResult>> Save([FromBody] SchoolLinkSaveRequest? request, CancellationToken ct)
    {
        if (await AllowedAsync(ct) is not { } s)
            return Ok(new AuthorityResult { Error = "auth.forbidden", Message = "এই পেজের অনুমতি আপনার নেই।" });
        return Ok(await _links.SaveAsync(s, request, ct));
    }
}
