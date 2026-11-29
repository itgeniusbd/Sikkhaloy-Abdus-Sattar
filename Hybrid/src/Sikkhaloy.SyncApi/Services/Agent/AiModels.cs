using System.Text.Json;
using Sikkhaloy.Shared.Agent;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>Row of dbo.AI_Billing_Settings with safe fallbacks when the row is missing.</summary>
public sealed class AiSettings
{
    public int DefaultMonthlyFreeQuota { get; set; } = 20;
    public int LowBalancePercent { get; set; } = 80;
    /// <summary>Not used any more: every submitted message is charged (column kept for old databases).</summary>
    public int MaxFreeTurnsPerAction { get; set; } = 10;
    /// <summary>Credit tier per action category (AgentActionTiers keys).</summary>
    public string ToolWeightsJson { get; set; } = AgentActionTiers.DefaultJson();
    /// <summary>BDT per purchased credit (custom purchase; also the revenue basis for margin checks).</summary>
    public decimal PricePerCredit { get; set; } = 1m;
    /// <summary>ElevenLabs voice: AI credits per 1000 characters of new text (AI_Voice_Rate_Setting.sql; the Face voice service reads it itself, this copy is for the Authority page).</summary>
    public decimal VoiceCreditsPer1000 { get; set; } = 75m;
    public int VoiceLowCredits { get; set; } = 100;
    public int MinPurchaseCredits { get; set; } = 10;
    public int MaxPurchaseCredits { get; set; } = 100000;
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

/// <summary>Row of dbo.AI_Model.</summary>
public sealed class AiModelRow
{
    public int ModelID { get; set; }
    public string Provider { get; set; } = "";
    public string ProviderModelId { get; set; } = "";
    public string DisplayNameBn { get; set; } = "";
    public string DisplayNameEn { get; set; } = "";
    public string? DescriptionBn { get; set; }
    public string Tier { get; set; } = "";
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
}

/// <summary>Wallet state after the lazy monthly reset.</summary>
public sealed class AiWalletState
{
    public int SchoolID { get; set; }
    public DateTime PeriodMonth { get; set; }
    public int FreeUsed { get; set; }
    public int PaidBalance { get; set; }
    public int? FreeQuotaOverride { get; set; }
    public int EffectiveQuota { get; set; }
    public int? LastPackCredits { get; set; }
    public bool IsEnabled { get; set; } = true;
    public int? DefaultModelID { get; set; }
    public int? OcrModelID { get; set; }
    public DateTime? LowNotifiedAt { get; set; }
    public DateTime? ZeroNotifiedAt { get; set; }
    public int FreeLeft => Math.Max(0, EffectiveQuota - FreeUsed);
    public int Available => FreeLeft + Math.Max(0, PaidBalance);
}

/// <summary>
/// Credits quoted for one task (locked at proposal time). TaskWeight = the category's credit tier; every submitted
/// message costs the "answer" tier (1) x multiplier; an action costs its tier x multiplier in total, i.e. the
/// message credit plus <see cref="Credits"/> = (tier - answer tier) x multiplier charged when it executes.
/// </summary>
public sealed class AiQuote
{
    public AiModelRow Model { get; set; } = new();
    public string TaskKey { get; set; } = AiTaskKeys.Chat;
    public int TaskWeight { get; set; } = 1;
    public int Multiplier { get; set; } = 1;
    /// <summary>Credits this quote charges: a message turn = answer tier x multiplier; an action = the rest of its tier x multiplier (may be 0).</summary>
    public int Credits { get; set; } = 1;
    /// <summary>The message credit (answer tier x multiplier) already charged before an action's confirm.</summary>
    public int TurnCredits { get; set; } = 1;
    /// <summary>Whole cost of the task including the message credit.</summary>
    public int TotalCredits => AiTaskKeys.IsTurn(TaskKey) ? Credits : TurnCredits + Credits;
    /// <summary>True when the school's chosen model was unusable and a fallback was picked.</summary>
    public bool Switched { get; set; }
}

public static class AiTaskKeys
{
    public const string Chat = "chat";
    public const string Answer = AgentActionTiers.Answer;
    public const string Notice = AgentActionTiers.Notice;
    public const string Homework = AgentActionTiers.Homework;
    public const string Sms = AgentActionTiers.Sms;
    public const string OcrMarks = AgentActionTiers.OcrMarks;
    public const string Marks = AgentActionTiers.Marks;
    /// <summary>Fee / payment collection card (draft_fee_collect).</summary>
    public const string Fee = AgentActionTiers.Fee;
    /// <summary>Class routine generation (draft_class_routine). Tier 4.</summary>
    public const string Routine = AgentActionTiers.Routine;
    /// <summary>Exam routine generation (draft_exam_routine). Tier 4.</summary>
    public const string ExamRoutine = AgentActionTiers.ExamRoutine;
    /// <summary>শিক্ষার্থীর রিপোর্ট card (draft_student_report). Tier 2.</summary>
    public const string StudentReport = AgentActionTiers.StudentReport;

    /// <summary>Class routine from a photo (draft_class_routine, source = photo). Tier 4.</summary>
    public const string RoutinePhoto = AgentActionTiers.RoutinePhoto;
    /// <summary>Exam routine from a photo (draft_exam_routine, source = photo). Tier 4.</summary>
    public const string ExamRoutinePhoto = AgentActionTiers.ExamRoutinePhoto;

    /// <summary>Tasks read from a photo: priced on the school's OCR (vision) model.</summary>
    public static bool IsVision(string? taskKey) => taskKey is OcrMarks or RoutinePhoto or ExamRoutinePhoto;

    /// <summary>A plain message turn (question / guide / open page), not an action.</summary>
    public static bool IsTurn(string? taskKey) => taskKey is Chat or Answer;
}

public sealed record AiConsumeResult(bool Ok, string? Error, int FromFree, int FromPaid, int FreeUsedAfter, int PaidAfter);

internal static class AiWeights
{
    /// <summary>
    /// Code defaults used when neither the model's TaskWeightsJson nor AI_Billing_Settings.ToolWeightsJson names the task
    /// (both stay the place to change a weight; a value there always wins).
    /// </summary>
    public static readonly string BuiltIn = AgentActionTiers.DefaultJson();

    /// <summary>Reads a positive integer weight for <paramref name="taskKey"/> from a JSON object like {"ocr_marks":2}.</summary>
    public static int? Read(string? json, string taskKey)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (!string.Equals(p.Name, taskKey, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out var n) && n >= 1)
                    return n;
                if (p.Value.ValueKind == JsonValueKind.String && int.TryParse(p.Value.GetString(), out var s) && s >= 1)
                    return s;
            }
        }
        catch (JsonException)
        {
        }
        return null;
    }

    public static bool IsValidJsonObject(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return true;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}