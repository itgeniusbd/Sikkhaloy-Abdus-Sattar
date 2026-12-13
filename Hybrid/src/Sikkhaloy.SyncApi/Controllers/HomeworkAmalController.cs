using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sikkhaloy.Shared.Students;
using Sikkhaloy.SyncApi.Services;

namespace Sikkhaloy.SyncApi.Controllers;

[ApiController]
[Authorize]
[Route("api/sync/homework-amal")]
public sealed class HomeworkAmalController : ControllerBase
{
    private readonly HomeworkAmalService _service;

    public HomeworkAmalController(HomeworkAmalService service) => _service = service;

    [HttpGet("subjects")]
    public async Task<ActionResult<List<HomeworkSubjectOptionDto>>> Subjects(int classId, CancellationToken cancellationToken)
    {
        var session = JwtTokenService.FromPrincipal(User);
        return Ok(await _service.ListSubjectsAsync(session, classId, cancellationToken));
    }

    [HttpGet("assignments")]
    public async Task<ActionResult<List<HomeworkAssignmentDto>>> Assignments(
        int classId = 0, DateTime? from = null, DateTime? to = null, CancellationToken cancellationToken = default)
    {
        var session = JwtTokenService.FromPrincipal(User);
        return Ok(await _service.ListAssignmentsAsync(session, classId, from, to, cancellationToken));
    }

    [HttpPost("assignments")]
    public async Task<ActionResult<HomeworkAmalResult>> SaveAssignment(
        [FromBody] SaveHomeworkAssignmentRequest request, CancellationToken cancellationToken)
    {
        var session = JwtTokenService.FromPrincipal(User);
        return Ok(await _service.SaveAssignmentAsync(session, request, cancellationToken));
    }

    [HttpGet("student-home")]
    public async Task<ActionResult<StudentHomeworkHomeDto>> StudentHome(
        DateTime? day = null, CancellationToken cancellationToken = default)
    {
        var session = JwtTokenService.FromPrincipal(User);
        return Ok(await _service.GetStudentHomeAsync(session, day, cancellationToken));
    }

    [HttpPost("done")]
    public async Task<ActionResult<HomeworkAmalResult>> SaveDone(
        [FromBody] HomeworkDoneRequest request, CancellationToken cancellationToken)
    {
        var session = JwtTokenService.FromPrincipal(User);
        return Ok(await _service.SaveHomeworkDoneAsync(session, request, cancellationToken));
    }

    [HttpPost("amal")]
    public async Task<ActionResult<HomeworkAmalResult>> SaveAmal(
        [FromBody] SaveGuardianAmalRequest request, CancellationToken cancellationToken)
    {
        var session = JwtTokenService.FromPrincipal(User);
        return Ok(await _service.SaveGuardianAmalAsync(session, request, cancellationToken));
    }

    [HttpGet("institute-sheet")]
    public async Task<ActionResult<InstituteDailySheetDto>> InstituteSheet(
        int classId, DateTime? day = null, CancellationToken cancellationToken = default)
    {
        var session = JwtTokenService.FromPrincipal(User);
        return Ok(await _service.GetInstituteSheetAsync(session, classId, day, cancellationToken));
    }

    [HttpPost("institute-sheet")]
    public async Task<ActionResult<HomeworkAmalResult>> SaveInstituteSheet(
        [FromBody] SaveInstituteDailyRequest request, CancellationToken cancellationToken)
    {
        var session = JwtTokenService.FromPrincipal(User);
        return Ok(await _service.SaveInstituteSheetAsync(session, request, cancellationToken));
    }

    /// <summary>Classes the caller may post homework for (teacher = only classes assigned in TecherSubject, Admin / Sub-Admin = all).</summary>
    [HttpGet("my-homework-classes")]
    public async Task<ActionResult<List<DailyAmalClassOptionDto>>> MyHomeworkClasses(CancellationToken cancellationToken)
    {
        var session = JwtTokenService.FromPrincipal(User);
        return Ok(await _service.GetMyHomeworkClassesAsync(session, cancellationToken));
    }

    /// <summary>Classes the caller may use in Daily Evaluation Entry (teacher = only assigned classes, Admin / Sub-Admin = all).</summary>
    [HttpGet("my-classes")]
    public async Task<ActionResult<List<DailyAmalClassOptionDto>>> MyClasses(CancellationToken cancellationToken)
    {
        var session = JwtTokenService.FromPrincipal(User);
        return Ok(await _service.GetMyClassesAsync(session, cancellationToken));
    }

    [HttpGet("teacher-class-access")]
    public async Task<ActionResult<DailyAmalTeacherAccessDto>> TeacherClassAccess(CancellationToken cancellationToken)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!HomeworkAmalService.CanManageTeacherAccess(session))
            return Forbid();
        return Ok(await _service.GetTeacherAccessAsync(session, cancellationToken));
    }

    [HttpPost("teacher-class-access")]
    public async Task<ActionResult<HomeworkAmalResult>> SaveTeacherClassAccess(
        [FromBody] SaveDailyAmalTeacherAccessRequest request, CancellationToken cancellationToken)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!HomeworkAmalService.CanManageTeacherAccess(session))
            return Forbid();
        return Ok(await _service.SaveTeacherAccessAsync(session, request, cancellationToken));
    }

    [HttpGet("ranking")]
    public async Task<ActionResult<RankingBoardDto>> Ranking(
        string scope = "class", string period = "week", int classId = 0,
        DateTime? fromDate = null, DateTime? toDate = null, CancellationToken cancellationToken = default)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var board = await _service.GetRankingAsync(session, scope, period, classId, cancellationToken, fromDate, toDate);
        if (session.IsStudent || string.Equals(session.Role, "Guardian", StringComparison.OrdinalIgnoreCase))
        {
            // Students only ever see their own row (MyRank / MyScore); the other students' rows are not sent.
            board.Rows = board.Rows.Where(r => r.IsMe).ToList();
            board.TopOfInstitute = [];
            board.TopOfClass = [];
        }
        return Ok(board);
    }

    [HttpGet("my-rank")]
    public async Task<ActionResult<StudentMyRankDto>> MyRank(string period = "week", CancellationToken cancellationToken = default)
    {
        var session = JwtTokenService.FromPrincipal(User);
        return Ok(await _service.GetStudentMyRankAsync(session, period, cancellationToken));
    }
}
