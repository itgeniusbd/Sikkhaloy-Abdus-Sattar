using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Menu;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>
/// Per-tool permission: the agent can only do what the user could do by hand. Admin has every page; Sub-Admin
/// needs the page in Link_Users (MasterDataService.GetMenuAsync + MenuTreeDto.ContainsRoute, exact route).
/// Office users (Admin / Sub-Admin) and teachers. Teachers are scoped like the teacher portal: notices / homework
/// only for the classes they teach (TecherSubject), no SMS, no pack buying. Students and authority are not allowed.
/// School / session always come from the JWT (SessionSnapshot), never from the LLM or the request body.
/// </summary>
public sealed class AgentPermissionGuard
{
    public const string RouteSmsSend = "/sms/send";
    public const string RouteSmsContacts = "/sms/contacts";
    public const string RouteSmsRecharge = "/sms/recharge";
    public const string RouteNotice = "/student-mgmt/notice";
    public const string RouteAiBilling = "/ai/billing";
    public const string RouteMarksInput = "/exam/input";
    public const string RouteCurrentDue = "/accounts/reports/current-due";
    public const string RouteAttendanceRecords = "/attendance/student/records";
    public const string RouteAttendanceManual = "/attendance/student/manual";
    public const string RouteMerit = "/exam/merit";
    public const string RouteResultCard = "/exam/result-card";
    public const string RouteFeeCollect = "/accounts/collect";
    public const string RouteFeeCollectByDate = "/accounts/collect-by-date";
    public const string RouteRoutineCreate = "/routine/create";
    public const string RouteRoutineAssign = "/routine/assign";
    public const string RouteExamRoutine = "/routine/exam";
    public const string RouteExamRoutineBn = "/routine/exam-bn";
    public const string RouteStudentReports = HybridMenuRoutes.StudentReportsRoute;

    private readonly MasterDataService _masters;
    private MenuTreeDto? _menu;
    private int _menuFor;

    public AgentPermissionGuard(MasterDataService masters)
    {
        _masters = masters;
    }

    public static bool IsOfficeUser(SessionSnapshot s) =>
        s.SchoolID > 0 && s.RegistrationID > 0
        && (string.Equals(s.Role, "Admin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(s.Role, "Sub-Admin", StringComparison.OrdinalIgnoreCase));

    public static bool IsAdmin(SessionSnapshot s) => string.Equals(s.Role, "Admin", StringComparison.OrdinalIgnoreCase);

    /// <summary>Teacher-portal user (JWT role Teacher with a TeacherID).</summary>
    public static bool IsTeacherUser(SessionSnapshot s) =>
        s.IsTeacher && s.SchoolID > 0 && s.TeacherID > 0 && s.RegistrationID > 0;

    /// <summary>Anyone who may open the assistant at all (office user or teacher).</summary>
    public static bool IsAgentUser(SessionSnapshot s) => IsOfficeUser(s) || IsTeacherUser(s);

    public async Task<bool> HasRouteAsync(SessionSnapshot s, string route, CancellationToken ct)
    {
        if (!IsOfficeUser(s))
            return false;
        var menu = await MenuAsync(s, ct);
        if (IsAdmin(s))
            return !menu.IsHiddenRoute(route);   // Admin: all but the pages the Authority hid for the school
        return menu.ContainsRoute(route);
    }

    /// <summary>The office user's own menu (Admin: every page). Empty for anyone else. Cached per request scope.</summary>
    public async Task<MenuTreeDto> MenuAsync(SessionSnapshot s, CancellationToken ct)
    {
        if (!IsOfficeUser(s))
            return new MenuTreeDto();
        if (_menu is null || _menuFor != s.RegistrationID)
        {
            _menu = await _masters.GetMenuAsync(s, ct);
            _menuFor = s.RegistrationID;
        }
        return _menu;
    }

    /// <summary>Can this user run <paramref name="toolName"/> (optionally for an SMS audience)?</summary>
    public async Task<bool> CanUseToolAsync(SessionSnapshot s, string toolName, string? audience, CancellationToken ct)
    {
        if (IsTeacherUser(s))
            return CanTeacherUseTool(toolName);
        if (!IsOfficeUser(s))
            return false;
        switch (toolName)
        {
            case AgentToolNames.ListClasses:
                return true;
            case AgentToolNames.GetSmsBalance:
            case AgentToolNames.ListTeachers:
                return await HasRouteAsync(s, RouteSmsSend, ct);
            case AgentToolNames.ListSmsGroups:
                return await HasRouteAsync(s, RouteSmsSend, ct) || await HasRouteAsync(s, RouteSmsContacts, ct);
            case AgentToolNames.DraftNotice:
            case AgentToolNames.DraftHomework:
                return await HasRouteAsync(s, RouteNotice, ct);
            case AgentToolNames.MarksOptions:
            case AgentToolNames.DraftMarks:
                return await HasRouteAsync(s, RouteMarksInput, ct);
            case AgentToolNames.FindPage:
                return true; // searches only the user's own menu
            case AgentToolNames.WorkflowGuide:
                return true; // read-only counts; steps are filtered to pages the user may open
            case AgentToolNames.OpenPage:
            case AgentToolNames.PageSteps:
                return true; // carried out by the app with the user's own page access (MainLayout page check, catalog = own menu)
            case AgentToolNames.AttendanceToday:
                return await HasRouteAsync(s, RouteAttendanceRecords, ct) || await HasRouteAsync(s, RouteAttendanceManual, ct);
            case AgentToolNames.DuesSummary:
            case AgentToolNames.DraftDueSms:
                return await HasRouteAsync(s, RouteCurrentDue, ct); // the Current Due page also sends the due SMS
            case AgentToolNames.ResultsSummary:
                return await HasRouteAsync(s, RouteMerit, ct) || await HasRouteAsync(s, RouteResultCard, ct);
            case AgentToolNames.DraftAbsentSms:
                // manual attendance page sends absent SMS; SMS page can text any class anyway
                return await HasRouteAsync(s, RouteAttendanceManual, ct) || await HasRouteAsync(s, RouteSmsSend, ct);
            case AgentToolNames.FeeDues:
            case AgentToolNames.DraftFeeCollect:
                // same pages that collect fees by hand (Payment Collection); teachers never reach here
                return await HasRouteAsync(s, RouteFeeCollect, ct) || await HasRouteAsync(s, RouteFeeCollectByDate, ct);
            case AgentToolNames.RoutineOptions:
            case AgentToolNames.DraftClassRoutine:
                // saving needs both pages: Routine Create (name, days, periods) and Routine Assign (subjects/teachers)
                return await HasRouteAsync(s, RouteRoutineCreate, ct) && await HasRouteAsync(s, RouteRoutineAssign, ct);
            case AgentToolNames.ExamRoutineOptions:
            case AgentToolNames.DraftExamRoutine:
                // the Exam Routine page (English or Bangla menu entry) saves the same tables
                return await HasRouteAsync(s, RouteExamRoutine, ct) || await HasRouteAsync(s, RouteExamRoutineBn, ct);
            case AgentToolNames.EditPhotoRoutine:
                // edits an open class / exam routine card: either routine permission (checked again per card tool)
                return (await HasRouteAsync(s, RouteRoutineCreate, ct) && await HasRouteAsync(s, RouteRoutineAssign, ct))
                       || await HasRouteAsync(s, RouteExamRoutine, ct) || await HasRouteAsync(s, RouteExamRoutineBn, ct);
            case AgentToolNames.DraftStudentReport:
                // the শিক্ষার্থীর রিপোর্ট page adds the same Student_Fault rows by hand
                return await HasRouteAsync(s, RouteStudentReports, ct);
            case AgentToolNames.DraftSms:
                if (!await HasRouteAsync(s, RouteSmsSend, ct))
                    return false;
                return !string.Equals(audience, "contacts", StringComparison.OrdinalIgnoreCase)
                       || await HasRouteAsync(s, RouteSmsContacts, ct);
            default:
                return false;
        }
    }

    /// <summary>
    /// Teacher tools mirror the teacher portal: class list (own classes), notice / homework (own classes).
    /// SMS, SMS groups / teachers / balance are office-only.
    /// </summary>
    private static bool CanTeacherUseTool(string toolName) => toolName switch
    {
        AgentToolNames.ListClasses => true,
        AgentToolNames.DraftNotice => false,   // notice posting is removed from the teacher portal
        AgentToolNames.DraftHomework => true,
        AgentToolNames.MarksOptions => true,   // TeacherPortalService limits to own TecherSubject class + subject
        AgentToolNames.DraftMarks => true,
        AgentToolNames.AttendanceToday => true, // own TecherSubject classes only
        AgentToolNames.ResultsSummary => true,  // own classes / exams only
        AgentToolNames.FindPage => true,        // teacher portal pages only
        AgentToolNames.WorkflowGuide => true,   // only teacher-portal steps (marks input), no school-wide numbers
        AgentToolNames.OpenPage => true,        // teacher portal pages only (app catalog + server route check)
        AgentToolNames.PageSteps => true,       // acts on the open teacher page through its own controls
        _ => false
    };

    /// <summary>
    /// Buying AI packs: Admin, or anyone who has the AI billing page. While that page is not registered in Link_Pages
    /// the menu still adds it for SMS Recharge holders (old rule); once registered it must be granted.
    /// </summary>
    public async Task<bool> CanBuyAsync(SessionSnapshot s, CancellationToken ct) =>
        IsOfficeUser(s) && (IsAdmin(s) || await HasRouteAsync(s, RouteAiBilling, ct));
}