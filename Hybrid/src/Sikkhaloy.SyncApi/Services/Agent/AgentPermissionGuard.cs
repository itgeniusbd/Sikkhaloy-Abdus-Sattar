using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Menu;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>
/// Per-tool permission: the agent can only do what the user could do by hand. Admin has every page; Sub-Admin
/// needs the page in Link_Users (MasterDataService.GetMenuAsync + MenuTreeDto.ContainsRoute, exact route).
/// Phase 1: office users only (Admin / Sub-Admin). Teachers, students and authority are not allowed.
/// School / session always come from the JWT (SessionSnapshot), never from the LLM or the request body.
/// </summary>
public sealed class AgentPermissionGuard
{
    public const string RouteSmsSend = "/sms/send";
    public const string RouteSmsContacts = "/sms/contacts";
    public const string RouteSmsRecharge = "/sms/recharge";
    public const string RouteNotice = "/student-mgmt/notice";
    public const string RouteAiBilling = "/ai/billing";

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

    public async Task<bool> HasRouteAsync(SessionSnapshot s, string route, CancellationToken ct)
    {
        if (!IsOfficeUser(s))
            return false;
        if (IsAdmin(s))
            return true;
        if (_menu is null || _menuFor != s.RegistrationID)
        {
            _menu = await _masters.GetMenuAsync(s, ct);
            _menuFor = s.RegistrationID;
        }
        return _menu.ContainsRoute(route);
    }

    /// <summary>Can this user run <paramref name="toolName"/> (optionally for an SMS audience)?</summary>
    public async Task<bool> CanUseToolAsync(SessionSnapshot s, string toolName, string? audience, CancellationToken ct)
    {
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
            case AgentToolNames.DraftSms:
                if (!await HasRouteAsync(s, RouteSmsSend, ct))
                    return false;
                return !string.Equals(audience, "contacts", StringComparison.OrdinalIgnoreCase)
                       || await HasRouteAsync(s, RouteSmsContacts, ct);
            default:
                return false;
        }
    }

    /// <summary>Buying AI packs: Admin, or anyone allowed to recharge SMS / open the AI billing page.</summary>
    public async Task<bool> CanBuyAsync(SessionSnapshot s, CancellationToken ct) =>
        IsOfficeUser(s) && (IsAdmin(s) || await HasRouteAsync(s, RouteSmsRecharge, ct) || await HasRouteAsync(s, RouteAiBilling, ct));
}