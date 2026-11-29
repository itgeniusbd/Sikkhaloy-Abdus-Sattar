using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Authority;
using Sikkhaloy.Shared.Hifz;
using Sikkhaloy.SyncApi.Services;

namespace Sikkhaloy.SyncApi.Controllers;

[ApiController]
[Authorize]
[Route("api/sync/hifz")]
public sealed class HifzController : ControllerBase
{
    private readonly HifzService _hifz;
    private readonly MasterDataService _masters;
    private readonly ILogger<HifzController> _log;

    public HifzController(HifzService hifz, MasterDataService masters, ILogger<HifzController> log)
    {
        _hifz = hifz;
        _masters = masters;
        _log = log;
    }

    [HttpGet("assigned")]
    public async Task<ActionResult<HifzAssignedDto>> Assigned(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var on = session.SchoolID > 0 && await _hifz.IsAssignedAsync(session.SchoolID, ct);
        return Ok(new HifzAssignedDto { Assigned = on });
    }

    [HttpGet("students")]
    public async Task<ActionResult<IReadOnlyList<HifzStudentPickDto>>> Students(
        [FromQuery] int classId, [FromQuery] string? q, [FromQuery] int take, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var gate = await OfficeAsync(session, HifzRoutes.EntryPath, ct);
        if (gate is not null) return gate;
        return Ok(await _hifz.SearchStudentsAsync(session, classId, q, take, ct));
    }

    [HttpGet("opening")]
    public async Task<ActionResult<HifzOpeningDto>> Opening([FromQuery] int studentId, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var gate = await OfficeAsync(session, HifzRoutes.EntryPath, ct);
        if (gate is not null) return gate;
        return Ok(await _hifz.GetOpeningAsync(session, studentId, ct));
    }

    [HttpPost("opening")]
    public async Task<ActionResult<HifzResult>> SaveOpening([FromBody] SaveHifzOpeningRequest request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var gate = await OfficeAsync(session, HifzRoutes.EntryPath, ct);
        if (gate is not null) return gate;
        return Ok(await _hifz.SaveOpeningAsync(session, request, ct));
    }

    [HttpGet("entry")]
    public async Task<ActionResult<HifzEntryDto>> Entry(
        [FromQuery] int studentId, [FromQuery] DateTime date, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var gate = await OfficeAsync(session, HifzRoutes.EntryPath, ct);
        if (gate is not null) return gate;
        return Ok(await _hifz.GetEntryAsync(session, studentId, date, ct));
    }

    [HttpPost("entry")]
    public async Task<ActionResult<HifzResult>> SaveEntry([FromBody] SaveHifzEntryRequest request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var gate = await OfficeAsync(session, HifzRoutes.EntryPath, ct);
        if (gate is not null) return gate;
        return Ok(await _hifz.SaveEntryAsync(session, request, ct));
    }

    [HttpGet("progress")]
    public async Task<ActionResult<HifzProgressDto>> Progress(
        [FromQuery] int studentId, [FromQuery] int year, [FromQuery] int month,
        [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] string? lang, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var assigned = session.SchoolID > 0 && await _hifz.IsAssignedAsync(session.SchoolID, ct);
        if (!assigned)
            return StatusCode(StatusCodes.Status403Forbidden, new { error = SchoolLinkFilter.ClosedMessage });

        if (session.IsStudent)
        {
            if (session.StudentID <= 0)
                return StatusCode(StatusCodes.Status403Forbidden, new { error = "auth.forbidden" });
            studentId = session.StudentID;
        }
        else
        {
            var gate = await OfficeAsync(session, HifzRoutes.ProgressPath, ct, alreadyAssigned: true);
            if (gate is not null) return gate;
        }

        var bangla = !string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase);
        return Ok(await _hifz.GetProgressAsync(session, studentId, year, month, from, to, bangla, ct));
    }

    private async Task<ActionResult?> OfficeAsync(SessionSnapshot session, string route, CancellationToken ct, bool alreadyAssigned = false)
    {
        if (session.SchoolID <= 0 || session.IsStudent || session.IsAuthority)
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "auth.forbidden" });
        if (!alreadyAssigned && !await _hifz.IsAssignedAsync(session.SchoolID, ct))
            return StatusCode(StatusCodes.Status403Forbidden, new { error = SchoolLinkFilter.ClosedMessage });
        if (!await HoldsPageAsync(session, route, ct))
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "auth.forbidden" });
        return null;
    }

    private async Task<bool> HoldsPageAsync(SessionSnapshot session, string route, CancellationToken ct)
    {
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
            _log.LogWarning(ex, "Hifz: menu lookup failed for {User}.", session.UserName);
            return false;
        }
    }
}
