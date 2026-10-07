namespace Sikkhaloy.Shared.Agent;

/// <summary>Chat turn sent from the AI assistant panel. School / session always come from the JWT, never from here.</summary>
public sealed class AgentChatRequest
{
    public Guid? ConversationId { get; set; }
    public string Message { get; set; } = "";
}

public sealed class AgentChatResponse
{
    public bool Succeeded { get; set; }
    /// <summary>Error key (ai.*) or plain message.</summary>
    public string? Error { get; set; }
    public Guid ConversationId { get; set; }
    public string Reply { get; set; } = "";
    public List<AgentConfirmCard> Cards { get; set; } = [];
    public List<AgentLinkDto> Links { get; set; } = [];
    /// <summary>True when free quota + purchased balance cannot cover the next AI call: show the "buy pack" card.</summary>
    public bool NeedsPack { get; set; }
    public int CreditsCharged { get; set; }
    public AiMeterDto? Meter { get; set; }
}

public sealed class AgentLinkDto
{
    public string Title { get; set; } = "";
    public string Route { get; set; } = "";
}

/// <summary>
/// Confirmation card for a write action (notice / homework / SMS). Nothing is saved or sent until the user confirms.
/// The token is single-use and expires (default 10 minutes).
/// </summary>
public sealed class AgentConfirmCard
{
    public long ActionId { get; set; }
    public string Token { get; set; } = "";
    public string ToolName { get; set; } = "";
    /// <summary>notice / homework / sms</summary>
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public List<int> ClassIds { get; set; } = [];
    public List<string> ClassNames { get; set; } = [];

    // SMS only
    /// <summary>students / teachers / contacts</summary>
    public string Audience { get; set; } = "";
    public int RecipientCount { get; set; }
    public List<string> SampleNames { get; set; } = [];
    public int InvalidPhones { get; set; }
    public int SmsParts { get; set; }
    public int SmsTotal { get; set; }
    public int SmsBalance { get; set; }
    public int SmsBalanceAfter { get; set; }
    public bool SmsLow { get; set; }
    public bool SmsLocalMode { get; set; }

    // AI credits (quoted at proposal time; never charged more than this)
    public string ModelName { get; set; } = "";
    public string TierLabel { get; set; } = "";
    public int TaskWeight { get; set; } = 1;
    public int Multiplier { get; set; } = 1;
    public int Credits { get; set; } = 1;
    public int FreeLeft { get; set; }
    public int FreeQuota { get; set; }
    public int PaidBalance { get; set; }
    public bool CreditsLow { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
    public List<string> Warnings { get; set; } = [];
    /// <summary>Tool arguments (JSON, no phone numbers) so the panel can offer "Edit" and re-propose.</summary>
    public string ArgsJson { get; set; } = "{}";
    /// <summary>Proposed / Executed / Cancelled / Failed / Expired (client-side display state).</summary>
    public string Status { get; set; } = "Proposed";
}

/// <summary>Re-propose an action from the panel (e.g. after "Edit") without an LLM call. Free; abuse-limited.</summary>
public sealed class AgentProposeRequest
{
    public Guid? ConversationId { get; set; }
    public long ReplacesActionId { get; set; }
    public string? ReplacesToken { get; set; }
    public string ToolName { get; set; } = "";
    public string ArgsJson { get; set; } = "{}";
}

public sealed class AgentConfirmRequest
{
    public long ActionId { get; set; }
    public string Token { get; set; } = "";
}

public sealed class AgentCancelRequest
{
    public long ActionId { get; set; }
    public string? Token { get; set; }
}

public sealed class AgentActionResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public string? Message { get; set; }
    public int CreditsCharged { get; set; }
    public int Sent { get; set; }
    public int Failed { get; set; }
    public bool NeedsPack { get; set; }
    public AgentConfirmCard? Card { get; set; }
    public AiMeterDto? Meter { get; set; }
}

/// <summary>Panel bootstrap: is the assistant available for this user right now?</summary>
public sealed class AgentStatusDto
{
    public bool Enabled { get; set; }
    public bool Configured { get; set; }
    public bool Allowed { get; set; }
    public bool CanBuy { get; set; }
    public string? Reason { get; set; }
    public AiMeterDto? Meter { get; set; }
    public List<AiNotificationDto> Notifications { get; set; } = [];
}