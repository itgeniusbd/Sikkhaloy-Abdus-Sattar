using Sikkhaloy.LocalData.Sync;
using Sikkhaloy.Shared.Agent;

namespace Sikkhaloy.App.Services;

/// <summary>One chat bubble in the AI assistant panel.</summary>
public sealed class AiChatItem
{
    /// <summary>user / assistant / error / info</summary>
    public string Role { get; set; } = "assistant";
    public string Text { get; set; } = "";
    public List<AgentConfirmCard> Cards { get; set; } = [];
    public List<AgentLinkDto> Links { get; set; } = [];
    /// <summary>workflow_guide checklists (status per step, open / "AI করে দিক" buttons).</summary>
    public List<AgentRoadmapDto> Roadmaps { get; set; } = [];
    public bool NeedsPack { get; set; }
    public int CreditsCharged { get; set; }
    /// <summary>Links are pages to open beside the panel (open_page quick-pick / suggestions), not "go there and close".</summary>
    public bool OpenLinks { get; set; }
}

/// <summary>
/// AI assistant state shared by the header meter chip, the floating chat panel and /ai/billing
/// (scoped per circuit on Web, singleton in the MAUI client). Admin / Sub-Admin office users and teachers see the assistant.
/// </summary>
public sealed class AiAssistantState
{
    private readonly IAgentApiClient _api;
    private readonly AppSession _session;
    private string _userKey = "";
    private DateTimeOffset _loadedAt = DateTimeOffset.MinValue;
    private bool _loading;

    public AiAssistantState(IAgentApiClient api, AppSession session)
    {
        _api = api;
        _session = session;
    }

    public AgentStatusDto? Status { get; private set; }
    public AiMeterDto? Meter { get; private set; }
    /// <summary>Last meter the server sent for this user; the header chip shows it greyed out while offline.</summary>
    public AiMeterDto? LastMeter { get; private set; }
    public Guid? ConversationId { get; set; }
    public List<AiChatItem> Items { get; } = [];
    public bool IsOpen { get; set; }
    public bool Busy { get; set; }
    /// <summary>Panel docked beside the page (no backdrop) after the assistant opened a page or acted on it.</summary>
    public bool Docked { get; set; }

    public event Action? Changed;

    public bool IsOfficeUser
    {
        get
        {
            var role = _session.Current?.Role;
            return _session.IsAuthenticated
                   && !_session.IsAuthority && !_session.IsStudent && !_session.IsTeacher
                   && (string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(role, "Sub-Admin", StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Teacher-portal user: may use the assistant for own classes / subjects; no billing page, no SMS.</summary>
    public bool IsTeacherUser =>
        _session.IsAuthenticated && _session.IsTeacher && !_session.IsAuthority && !_session.IsStudent;

    /// <summary>Office user or teacher.</summary>
    public bool IsAgentUser => IsOfficeUser || IsTeacherUser;

    /// <summary>Only office users can open /ai/billing (teachers consume the school wallet but cannot buy).</summary>
    public bool CanOpenBilling => IsOfficeUser;

    /// <summary>The full assistant (chat + meter) is usable only when the server says the user may use it.</summary>
    public bool Visible => IsAgentUser && Status?.Allowed == true && Meter?.Ready == true;

    /// <summary>
    /// Office users / teachers always get the floating button once the status check has run. When the assistant is
    /// not usable (tables not installed, disabled, API unreachable) the panel shows <see cref="UnavailableReason"/>
    /// instead of hiding everything silently.
    /// </summary>
    public bool ShowLauncher => IsAgentUser && StatusChecked && !string.IsNullOrWhiteSpace(_session.AccessToken);

    /// <summary>
    /// The status check could not reach the server (no internet / server down / timeout). Desktop app offline: the
    /// launcher stays (greyed, "offline") and explains that the assistant works only online; nothing else changes.
    /// </summary>
    public bool Offline => IsAgentUser && !Visible && AgentApiClient.IsNetworkError(Status?.Reason);

    /// <summary>True after the first /api/agent/status attempt for the current user (success or failure).</summary>
    public bool StatusChecked { get; private set; }

    /// <summary>Server reason (Bengali) why the assistant is not usable; null when unknown.</summary>
    public string? UnavailableReason => Visible ? null : Status?.Reason;

    public List<AiNotificationDto> UnreadNotifications =>
        Status?.Notifications.Where(x => !x.Read).ToList() ?? [];

    private string CurrentUserKey =>
        _session.Current is { } s ? $"{s.SchoolID}:{s.RegistrationID}:{s.Role}" : "";

    /// <summary>Loads /api/agent/status at most once a minute (or when the signed-in user changes).</summary>
    public async Task RefreshAsync(bool force = false)
    {
        var key = CurrentUserKey;
        if (!string.Equals(key, _userKey, StringComparison.Ordinal))
        {
            Reset();
            _userKey = key;
            force = true;
        }
        if (!IsAgentUser || string.IsNullOrWhiteSpace(_session.AccessToken))
        {
            if (Status is not null || Meter is not null)
            {
                Status = null;
                Meter = null;
                Changed?.Invoke();
            }
            return;
        }
        if (_loading || (!force && DateTimeOffset.UtcNow - _loadedAt < TimeSpan.FromSeconds(60)))
            return;
        _loading = true;
        try
        {
            var status = await _api.GetStatusAsync(_session.AccessToken);
            if (!string.Equals(CurrentUserKey, key, StringComparison.Ordinal))
                return;
            Status = status;
            Meter = status.Meter;
            if (Meter?.Ready == true)
                LastMeter = Meter;
            _loadedAt = DateTimeOffset.UtcNow;
        }
        catch
        {
            // Network / server not updated yet: the launcher shows a generic "not available" message.
            Status = null;
            Meter = null;
        }
        finally
        {
            _loading = false;
            if (string.Equals(CurrentUserKey, key, StringComparison.Ordinal))
                StatusChecked = true;
        }
        Changed?.Invoke();
    }

    public void SetMeter(AiMeterDto? meter)
    {
        if (meter is null)
            return;
        Meter = meter;
        if (meter.Ready)
            LastMeter = meter;
        if (Status is not null)
            Status.Meter = meter;
        Changed?.Invoke();
    }

    public void MarkNotificationsReadLocal()
    {
        if (Status is null)
            return;
        foreach (var n in Status.Notifications)
            n.Read = true;
        Changed?.Invoke();
    }

    public void NewConversation()
    {
        ConversationId = null;
        Items.Clear();
        Changed?.Invoke();
    }

    public void Notify() => Changed?.Invoke();

    private void Reset()
    {
        Status = null;
        Meter = null;
        LastMeter = null;
        StatusChecked = false;
        ConversationId = null;
        Items.Clear();
        IsOpen = false;
        Busy = false;
        Docked = false;
        _loadedAt = DateTimeOffset.MinValue;
    }
}