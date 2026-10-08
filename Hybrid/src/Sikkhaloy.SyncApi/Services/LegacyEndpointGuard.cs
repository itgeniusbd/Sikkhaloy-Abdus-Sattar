using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Menu;
using Sikkhaloy.SyncApi.Services.Agent;

namespace Sikkhaloy.SyncApi.Services;

/// <summary>
/// Server-side page-permission check for the existing (non-AI) SMS send, class-notice and student-report endpoints, using the same
/// exact menu routes the UI uses (Link_Users via MasterDataService.GetMenuAsync + MenuTreeDto.ContainsRoute).
///
/// Config "Agent:LegacyGuard:Mode":
///   "log"     (default) never blocks; a request the UI would not allow is logged (ILogger warning + AI audit row).
///   "enforce" Sub-Admins without any of the allowed pages get 403. Admin is always allowed; other roles are only logged.
///   "off"     no checks.
/// A menu lookup failure never blocks a request.
/// </summary>
public sealed class LegacyEndpointGuard
{
    public const string ModeLog = "log";
    public const string ModeEnforce = "enforce";
    public const string ModeOff = "off";

    // Pages that call POST api/sync/sms/send (SmsSendPage, SmsContactListPage, StudentEditPage admission SMS).
    private static readonly string[] SmsRoutes = ["/sms/send", "/sms/contacts"];
    private static readonly string[] SmsNumberRoutes = ["/sms/send", "/students/new", "/students"];
    // ClassNoticePage calls POST api/sync/student-mgmt/notices.
    private static readonly string[] NoticeRoutes = ["/student-mgmt/notice"];
    // StudentFaultReportsPage (শিক্ষার্থীর রিপোর্ট) calls POST api/sync/student-info/fault-reports/multi.
    private static readonly string[] StudentReportRoutes = [HybridMenuRoutes.StudentReportsRoute];

    private readonly MasterDataService _masters;
    private readonly AgentStore _store;
    private readonly IConfiguration _config;
    private readonly ILogger<LegacyEndpointGuard> _log;

    public LegacyEndpointGuard(MasterDataService masters, AgentStore store, IConfiguration config, ILogger<LegacyEndpointGuard> log)
    {
        _masters = masters;
        _store = store;
        _config = config;
        _log = log;
    }

    public string Mode
    {
        get
        {
            var m = (_config["Agent:LegacyGuard:Mode"] ?? ModeLog).Trim().ToLowerInvariant();
            return m is ModeEnforce or ModeOff ? m : ModeLog;
        }
    }

    /// <summary>True when the request may proceed (always true in log mode).</summary>
    public Task<bool> AllowSmsSendAsync(SessionSnapshot s, string? smsMode, CancellationToken ct) =>
        CheckAsync(s, "sms/send", string.Equals(smsMode, "numbers", StringComparison.OrdinalIgnoreCase) ? SmsNumberRoutes : SmsRoutes, ct);

    public Task<bool> AllowNoticeSaveAsync(SessionSnapshot s, CancellationToken ct) =>
        CheckAsync(s, "student-mgmt/notices", NoticeRoutes, ct);

    public Task<bool> AllowStudentReportSaveAsync(SessionSnapshot s, CancellationToken ct) =>
        CheckAsync(s, "student-info/fault-reports/multi", StudentReportRoutes, ct);

    private async Task<bool> CheckAsync(SessionSnapshot s, string endpoint, string[] routes, CancellationToken ct)
    {
        var mode = Mode;
        if (mode == ModeOff || AgentPermissionGuard.IsAdmin(s))
            return true;

        var subAdmin = string.Equals(s.Role, "Sub-Admin", StringComparison.OrdinalIgnoreCase);
        string reason;
        if (subAdmin)
        {
            MenuTreeDto menu;
            try
            {
                menu = await _masters.GetMenuAsync(s, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "Legacy guard: menu lookup failed for {Endpoint}; allowing.", endpoint);
                return true;
            }
            if (routes.Any(menu.ContainsRoute))
                return true;
            reason = "Sub-Admin without page access (" + string.Join(" / ", routes) + ")";
        }
        else
        {
            reason = "unexpected role '" + s.Role + "'";
        }

        var block = mode == ModeEnforce && subAdmin;
        _log.LogWarning("Legacy guard [{Mode}] {Endpoint}: user {User} ({Role}) school {SchoolID}: {Reason}. {Outcome}",
            mode, endpoint, s.UserName, s.Role, s.SchoolID, reason, block ? "BLOCKED" : "allowed (audit only)");
        await _store.AuditAsync("LegacyGuard", null, s.SchoolID > 0 ? s.SchoolID : null, null, null,
            $"[{mode}] {endpoint}: {s.UserName} ({s.Role}) {reason}. {(block ? "BLOCKED" : "allowed")}", s.RegistrationID, ct);
        return !block;
    }
}