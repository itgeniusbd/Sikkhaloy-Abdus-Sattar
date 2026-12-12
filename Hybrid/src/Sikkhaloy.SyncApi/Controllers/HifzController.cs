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
    public async Task<ActionResult<HifzAssignedDto>> Assigned([FromQuery] int studentId, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        return Ok(await _hifz.GetAssignedAsync(session, studentId, ct));
    }

    [HttpGet("teachers")]
    public async Task<ActionResult<HifzTeacherAccessDto>> Teachers(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var gate = await ManageTeachersAsync(session, ct);
        if (gate is not null) return gate;
        return Ok(await _hifz.GetTeachersAsync(session, ct));
    }

    [HttpPost("teachers")]
    public async Task<ActionResult<HifzResult>> SaveTeachers([FromBody] SaveHifzTeachersRequest request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var gate = await ManageTeachersAsync(session, ct);
        if (gate is not null) return gate;
        return Ok(await _hifz.SaveTeachersAsync(session, request ?? new SaveHifzTeachersRequest(), ct));
    }

    [HttpGet("class-config")]
    public async Task<ActionResult<HifzClassConfigDto>> ClassConfig(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var gate = await ManageClassConfigAsync(session, ct);
        if (gate is not null) return gate;
        return Ok(await _hifz.GetClassConfigAsync(session, ct));
    }

    [HttpPost("class-config")]
    public async Task<ActionResult<HifzResult>> SaveClassConfig([FromBody] SaveHifzClassConfigRequest request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var gate = await ManageClassConfigAsync(session, ct);
        if (gate is not null) return gate;
        return Ok(await _hifz.SaveClassConfigAsync(session, request ?? new SaveHifzClassConfigRequest(), ct));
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
        gate = await HifzClassGateAsync(session, studentId, ct);
        if (gate is not null) return gate;
        return Ok(await _hifz.GetOpeningAsync(session, studentId, ct));
    }

    [HttpPost("opening")]
    public async Task<ActionResult<HifzResult>> SaveOpening([FromBody] SaveHifzOpeningRequest request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var gate = await OfficeAsync(session, HifzRoutes.EntryPath, ct);
        if (gate is not null) return gate;
        gate = await HifzClassGateAsync(session, request?.StudentID ?? 0, ct);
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
        gate = await HifzClassGateAsync(session, studentId, ct);
        if (gate is not null) return gate;
        return Ok(await _hifz.GetEntryAsync(session, studentId, date, ct));
    }

    [HttpPost("entry")]
    public async Task<ActionResult<HifzResult>> SaveEntry([FromBody] SaveHifzEntryRequest request, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var gate = await OfficeAsync(session, HifzRoutes.EntryPath, ct);
        if (gate is not null) return gate;
        gate = await HifzClassGateAsync(session, request?.StudentID ?? 0, ct);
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
            if (!await _hifz.IsStudentInHifzClassAsync(session, studentId, ct))
                return StatusCode(StatusCodes.Status403Forbidden, new { error = "hifz.notHifzClass" });
        }
        else
        {
            var gate = await OfficeAsync(session, HifzRoutes.ProgressPath, ct, alreadyAssigned: true);
            if (gate is not null) return gate;
            gate = await HifzClassGateAsync(session, studentId, ct);
            if (gate is not null) return gate;
        }

        var bangla = !string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase);
        return Ok(await _hifz.GetProgressAsync(session, studentId, year, month, from, to, bangla, ct));
    }

    [HttpGet("daily-report")]
    public async Task<ActionResult<HifzDailyReportDto>> DailyReport(
        [FromQuery] int classId, [FromQuery] int sectionId, [FromQuery] int shiftId, [FromQuery] int groupId,
        [FromQuery] DateTime? date, [FromQuery] string? lang, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (session.IsTeacher)
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "auth.forbidden" });
        // Admin always; Sub-Admin only when "Daily Hifz Report" was granted in Manage Page Access.
        var gate = await OfficeAsync(session, HifzRoutes.DailyReportPath, ct, strictPage: true);
        if (gate is not null) return gate;
        var day = date ?? DateTime.UtcNow.AddHours(6).Date;
        var bangla = !string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase);
        return Ok(await _hifz.GetDailyReportAsync(session, classId, sectionId, shiftId, groupId, day, bangla, ct));
    }

    private async Task<ActionResult?> OfficeAsync(SessionSnapshot session, string route, CancellationToken ct, bool alreadyAssigned = false, bool strictPage = false)
    {
        if (session.SchoolID <= 0 || session.IsStudent || session.IsAuthority)
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "auth.forbidden" });
        if (!alreadyAssigned && !await _hifz.IsAssignedAsync(session.SchoolID, ct))
            return StatusCode(StatusCodes.Status403Forbidden, new { error = SchoolLinkFilter.ClosedMessage });
        if (!await HoldsPageAsync(session, route, ct, strictPage))
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "auth.forbidden" });
        return null;
    }

    private async Task<bool> HoldsPageAsync(SessionSnapshot session, string route, CancellationToken ct, bool strictPage = false)
    {
        if (string.Equals(session.Role, "Admin", StringComparison.OrdinalIgnoreCase))
            return true;
        if (session.IsTeacher)
            return await _hifz.IsTeacherAllowedAsync(session, ct);
        if (!string.Equals(session.Role, "Sub-Admin", StringComparison.OrdinalIgnoreCase) || session.RegistrationID <= 0)
            return false;
        try
        {
            var menu = await _masters.GetMenuAsync(session, ct);
            return menu.ContainsRoute(route) || (!strictPage && menu.ContainsRoute(HifzRoutes.SettingsPath));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Hifz: menu lookup failed for {User}.", session.UserName);
            return false;
        }
    }

    /// <summary>With Hifz classes configured, office pages only load students of those classes (no-op when none are configured).</summary>
    private async Task<ActionResult?> HifzClassGateAsync(SessionSnapshot session, int studentId, CancellationToken ct)
    {
        if (studentId > 0 && !await _hifz.IsStudentAllowedForOfficeAsync(session, studentId, ct))
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "hifz.notHifzClass" });
        return null;
    }

    /// <summary>Admin always; Sub-Admin when any Hifz page (or Hifz settings) was granted.</summary>
    private async Task<ActionResult?> ManageClassConfigAsync(SessionSnapshot session, CancellationToken ct)
    {
        if (session.SchoolID <= 0 || session.IsStudent || session.IsAuthority || session.IsTeacher)
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "auth.forbidden" });
        if (!await _hifz.IsAssignedAsync(session.SchoolID, ct))
            return StatusCode(StatusCodes.Status403Forbidden, new { error = SchoolLinkFilter.ClosedMessage });
        foreach (var route in new[] { HifzRoutes.EntryPath, HifzRoutes.ProgressPath, HifzRoutes.DailyReportPath })
        {
            if (await HoldsPageAsync(session, route, ct))
                return null;
        }
        return StatusCode(StatusCodes.Status403Forbidden, new { error = "auth.forbidden" });
    }

    private async Task<ActionResult?> ManageTeachersAsync(SessionSnapshot session, CancellationToken ct)
    {
        if (session.SchoolID <= 0 || session.IsStudent || session.IsAuthority || session.IsTeacher)
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "auth.forbidden" });
        if (!await _hifz.IsAssignedAsync(session.SchoolID, ct))
            return StatusCode(StatusCodes.Status403Forbidden, new { error = SchoolLinkFilter.ClosedMessage });
        if (!await HoldsPageAsync(session, HifzRoutes.EntryPath, ct))
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "auth.forbidden" });
        return null;
    }
}
