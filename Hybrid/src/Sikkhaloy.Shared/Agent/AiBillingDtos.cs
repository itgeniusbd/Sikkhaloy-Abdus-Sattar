namespace Sikkhaloy.Shared.Agent;

/// <summary>Usage meter: monthly free quota (resets on the 1st, Asia/Dhaka) + purchased credits (never expire).</summary>
public sealed class AiMeterDto
{
    public bool Ready { get; set; }
    public bool Enabled { get; set; }
    public int FreeQuota { get; set; }
    public int FreeUsed { get; set; }
    public int FreeLeft { get; set; }
    public int PaidBalance { get; set; }
    public int Available { get; set; }
    public DateTime ResetDate { get; set; }
    public int ModelID { get; set; }
    public string ModelName { get; set; } = "";
    public string ModelNameBn { get; set; } = "";
    public string TierLabel { get; set; } = "";
    public int Multiplier { get; set; } = 1;
    public bool Low { get; set; }
    public bool Zero { get; set; }
}

public sealed class AiModelDto
{
    public int ModelID { get; set; }
    public string Provider { get; set; } = "Google";
    public string ProviderModelId { get; set; } = "";
    public string DisplayNameBn { get; set; } = "";
    public string DisplayNameEn { get; set; } = "";
    public string? DescriptionBn { get; set; }
    public string Tier { get; set; } = "Basic";
    public string TierLabelBn { get; set; } = "";
    public int Multiplier { get; set; } = 1;
    public string? TaskWeightsJson { get; set; }
    public bool SupportsVision { get; set; }
    public bool SupportsAudio { get; set; }
    public decimal CostInputPer1M { get; set; }
    public decimal CostOutputPer1M { get; set; }
    public decimal? NextCostInputPer1M { get; set; }
    public decimal? NextCostOutputPer1M { get; set; }
    public DateTime? NextCostFrom { get; set; }
    public DateTime? CostVerifiedAt { get; set; }
    public string Status { get; set; } = "Active";
    public DateTime? DeprecatedAfter { get; set; }
    public int? FallbackModelID { get; set; }
    public bool IsEnabled { get; set; }
    public int SortOrder { get; set; }

    // computed by the server (read-only)
    public bool ProviderConfigured { get; set; }
    public bool ProviderSupported { get; set; }
    public decimal? MarginPercent { get; set; }
    public decimal? OcrMarginPercent { get; set; }
    /// <summary>ok / warn / loss</summary>
    public string MarginLevel { get; set; } = "ok";
    public decimal CostPerTaskBdt { get; set; }
}

public sealed class AiPackDto
{
    public int PackID { get; set; }
    public string PackName { get; set; } = "";
    public int Credits { get; set; }
    public decimal PriceBdt { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    public decimal GatewayFeeBdt { get; set; }
    public decimal TotalBdt { get; set; }
}

public sealed class AiPurchaseRowDto
{
    public int PurchaseID { get; set; }
    public int SchoolID { get; set; }
    public string? SchoolName { get; set; }
    public string? PackName { get; set; }
    public int Credits { get; set; }
    public decimal PriceBdt { get; set; }
    public decimal GatewayFeeBdt { get; set; }
    public decimal TotalBdt { get; set; }
    public string Source { get; set; } = "";
    public string Status { get; set; } = "";
    public string? OrderID { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? PaidAt { get; set; }
}

public sealed class AiUsageRowDto
{
    public DateTime CreatedAt { get; set; }
    public string UserName { get; set; } = "";
    public string ToolName { get; set; } = "";
    public string Status { get; set; } = "";
    public string? ModelName { get; set; }
    public int Credits { get; set; }
}

public sealed class AiLedgerRowDto
{
    public long LedgerID { get; set; }
    public string EntryType { get; set; } = "";
    public int FreeDelta { get; set; }
    public int PaidDelta { get; set; }
    public int FreeUsedAfter { get; set; }
    public int PaidBalanceAfter { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class AiNotificationDto
{
    public long NotificationID { get; set; }
    public string Kind { get; set; } = "";
    public string Message { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public bool Read { get; set; }
}

public sealed class AiBillingPageDto
{
    public AiMeterDto Meter { get; set; } = new();
    public List<AiPackDto> Packs { get; set; } = [];
    public List<AiModelDto> Models { get; set; } = [];
    public int? SchoolModelID { get; set; }
    public int? OcrModelID { get; set; }
    public List<AiPurchaseRowDto> Purchases { get; set; } = [];
    public List<AiUsageRowDto> Usage { get; set; } = [];
    public List<AiNotificationDto> Notifications { get; set; } = [];
    public bool LocalMode { get; set; }
    public bool CanBuy { get; set; }
    public bool CanChangeModel { get; set; }
    /// <summary>Client only (the server never sets it): why the sheet could not be loaded - no internet, session ended,
    /// server error. Null when the sheet came from the server.</summary>
    public string? LoadError { get; set; }

    // custom credit purchase (any number of credits, like an SMS balance top-up)
    public decimal PricePerCredit { get; set; } = 1m;
    public int MinPurchaseCredits { get; set; } = 10;
    public int MaxPurchaseCredits { get; set; } = 100000;
    /// <summary>Gateway fee per 1,000 BDT added on top for the buyer (19 = 1.9%).</summary>
    public decimal GatewayFeePerThousand { get; set; } = 19m;
    /// <summary>Credits per action category (tier x the school's model multiplier) for the "how much does it cost" table.</summary>
    public List<AiActionCostDto> Costs { get; set; } = [];
}

public sealed class AiActionCostDto
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public int Credits { get; set; }
}

public sealed class AiBuyRequest
{
    /// <summary>Legacy fixed pack (kept for old clients). Ignored when <see cref="Credits"/> is set.</summary>
    public int PackID { get; set; }
    /// <summary>Custom amount: any whole number of credits between the minimum and maximum purchase settings.</summary>
    public int Credits { get; set; }
}

public sealed class AiBuyResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public string? CheckoutUrl { get; set; }
    public string? SpOrderId { get; set; }
    public bool LocalMode { get; set; }
    public string? Message { get; set; }
    public decimal TotalBdt { get; set; }
}

public sealed class AiSelectModelRequest
{
    public int? ModelID { get; set; }
    public int? OcrModelID { get; set; }
}

public sealed class AiResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public string? Message { get; set; }
    public int Id { get; set; }
    /// <summary>Margin warnings computed on save (Authority).</summary>
    public List<string> Warnings { get; set; } = [];
    /// <summary>True when the save was refused because the margin is negative and ForceNegativeMargin was not set.</summary>
    public bool NeedsForce { get; set; }
}

// ---------------- Authority (/authority/ai-billing) ----------------

public sealed class AiBillingSettingsDto
{
    public int DefaultMonthlyFreeQuota { get; set; } = 20;
    public int LowBalancePercent { get; set; } = 80;
    /// <summary>No longer used (every submitted message is charged); kept for old rows / clients.</summary>
    public int MaxFreeTurnsPerAction { get; set; } = 10;
    /// <summary>Credit tier per action category, e.g. {"answer":1,"notice":2,...} (see AgentActionTiers).</summary>
    public string ToolWeightsJson { get; set; } = AgentActionTiers.DefaultJson();
    /// <summary>Price of one purchased credit (BDT).</summary>
    public decimal PricePerCredit { get; set; } = 1m;
    public int MinPurchaseCredits { get; set; } = 10;
    public int MaxPurchaseCredits { get; set; } = 100000;
    /// <summary>ElevenLabs voice: AI credits a school pays for 1000 characters of new text (1..10000). 0 = not sent by an older client: the stored value is kept.</summary>
    public decimal VoiceCreditsPer1000 { get; set; }
    /// <summary>ElevenLabs voice: the Face / Push pages warn "credits low" below this balance (1..1,000,000). 0 = not sent by an older client: the stored value is kept.</summary>
    public int VoiceLowCredits { get; set; }
    public bool IsEnabled { get; set; } = true;
    public int? DefaultModelID { get; set; }
    public decimal UsdToBdt { get; set; } = 123.20m;
    public int AvgInputTokens { get; set; } = 8000;
    public int AvgOutputTokens { get; set; } = 800;
    public int OcrInputTokens { get; set; } = 4000;
    public int OcrOutputTokens { get; set; } = 1500;
    public int MinMarginWarnPercent { get; set; } = 20;
    public int DeprecationNoticeDays { get; set; } = 14;
    public decimal GatewayFeePerThousand { get; set; } = 19m;
    public int MaxRecipientsPerAction { get; set; } = 500;
    public int DailyRecipientLimitPerUser { get; set; } = 2000;
    public int DailyWriteLimitPerUser { get; set; } = 50;
    public int DailyDraftLimitPerUser { get; set; } = 100;
    public int ChatPerMinuteLimit { get; set; } = 15;
    public int ChatPerDayLimit { get; set; } = 300;
    public int MaxToolRounds { get; set; } = 5;
    public int MaxOutputTokens { get; set; } = 1024;
    public int PendingActionMinutes { get; set; } = 10;
}

public sealed class AiProviderStatusDto
{
    public string Provider { get; set; } = "";
    public bool Supported { get; set; }
    public bool Configured { get; set; }
}

public sealed class AiAuthorityPageDto
{
    public bool Ready { get; set; }
    public AiBillingSettingsDto Settings { get; set; } = new();
    public List<AiPackDto> Packs { get; set; } = [];
    public List<AiModelDto> Models { get; set; } = [];
    public List<AiProviderStatusDto> Providers { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
    public decimal MinRevenuePerCredit { get; set; }
}

public sealed class AiSaveModelRequest
{
    public AiModelDto Model { get; set; } = new();
    public bool ForceNegativeMargin { get; set; }
    public string? Reason { get; set; }
}

public sealed class AiSavePackRequest
{
    public AiPackDto Pack { get; set; } = new();
    public bool ForceNegativeMargin { get; set; }
    public string? Reason { get; set; }
}

public sealed class AiInstitutionRowDto
{
    public int SchoolID { get; set; }
    public string SchoolName { get; set; } = "";
    public int? FreeQuotaOverride { get; set; }
    public int EffectiveQuota { get; set; }
    public int FreeUsed { get; set; }
    public int PaidBalance { get; set; }
    public bool IsEnabled { get; set; } = true;
    public bool HasWallet { get; set; }
    public int? DefaultModelID { get; set; }
    public string? ModelName { get; set; }
    public int MonthCredits { get; set; }
    public DateTime? LastActivity { get; set; }
}

public sealed class AiInstitutionUpdateRequest
{
    public int SchoolID { get; set; }
    /// <summary>NULL = use the global default quota.</summary>
    public int? FreeQuotaOverride { get; set; }
    public bool IsEnabled { get; set; } = true;
}

public sealed class AiTopUpRequest
{
    public int SchoolID { get; set; }
    /// <summary>Positive adds credits; negative (Adjust only) removes, never below zero.</summary>
    public int Credits { get; set; }
    /// <summary>gift (Adjust, no invoice) / invoice (credits now + unpaid 'AI' invoice, 15 days)</summary>
    public string Mode { get; set; } = "gift";
    public decimal PriceBdt { get; set; }
    public string? Note { get; set; }
}

public sealed class AiReportMonthDto
{
    public DateTime Month { get; set; }
    public decimal PackRevenueBdt { get; set; }
    public int PacksSold { get; set; }
    public int CreditsConsumed { get; set; }
    public int FreeCreditsConsumed { get; set; }
    public int PaidCreditsConsumed { get; set; }
    public decimal LlmCostBdt { get; set; }
    public decimal MarginBdt { get; set; }
}

public sealed class AiReportModelDto
{
    public string ModelName { get; set; } = "";
    public int Calls { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public decimal CostBdt { get; set; }
    public int CreditsCharged { get; set; }
}

public sealed class AiReportDto
{
    public List<AiReportMonthDto> Months { get; set; } = [];
    public List<AiReportModelDto> Models { get; set; } = [];
    public List<AiPurchaseRowDto> RecentPurchases { get; set; } = [];
}