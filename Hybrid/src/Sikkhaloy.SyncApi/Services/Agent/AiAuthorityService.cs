using System.Text.Json;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>
/// Authority side of AI billing (/authority/ai-billing): global settings, packs CRUD, model catalog CRUD with
/// negative-margin guard (force + reason, audited), per-institution quota override / enable, manual top-up
/// (gift or invoiced) and a usage / revenue report. Every change is written to AI_Billing_AuditLog.
/// </summary>
public sealed class AiAuthorityService
{
    private static readonly string[] Statuses = ["Active", "Deprecated", "Retired", "ProviderError"];
    private static readonly string[] Tiers = ["Basic", "Smart", "SmartPlus", "Pro"];

    private readonly EduConnectionFactory _connections;
    private readonly IAiProviderStatus _providers;
    private readonly AiBillingService _billing;

    public AiAuthorityService(EduConnectionFactory connections, IAiProviderStatus providers, AiBillingService billing)
    {
        _connections = connections;
        _providers = providers;
        _billing = billing;
    }

    private static AiResult Fail(string message, string error = "ai.invalid") => new() { Error = error, Message = message };
    private static AiResult NotReady() => Fail("AI টেবিল এখনো তৈরি হয়নি। আগে AI_Agent_Tables.sql ও AI_Agent_Seed.sql চালান।", "ai.notInstalled");

    // ------------------------------------------------------------------ page

    public async Task<AiAuthorityPageDto> GetPageAsync(CancellationToken ct)
    {
        var dto = new AiAuthorityPageDto
        {
            Providers = _providers.KnownProviders.Select(p => new AiProviderStatusDto
            {
                Provider = p,
                Supported = _providers.IsSupported(p),
                Configured = _providers.IsConfigured(p)
            }).ToList()
        };
        if (!await _billing.IsReadyAsync(ct))
        {
            dto.Warnings.Add("AI টেবিল এখনো তৈরি হয়নি (AI_Agent_Tables.sql → AI_Agent_Seed.sql)।");
            return dto;
        }
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await AiInvoiceSync.MarkPaidAsync(con, null, 0, ct);
        var settings = await AiBillingService.LoadSettingsAsync(con, null, ct);
        var packs = await AiBillingService.LoadPacksAsync(con, null, activeOnly: false, settings, ct);
        var models = await AiBillingService.LoadModelsAsync(con, null, ct);
        var rpc = AiBillingService.RevenuePerCredit(settings);
        dto.Ready = true;
        dto.Settings = ToSettingsDto(settings);
        dto.Packs = packs;
        dto.Models = models.Select(m => AiBillingService.ToModelDto(m, settings, rpc, _providers)).ToList();
        dto.MinRevenuePerCredit = Math.Round(rpc, 4);
        dto.Warnings = BuildWarnings(settings, packs, models, dto.Models);
        if (!await AiBillingService.HasCreditColumnsAsync(con, null, ct))
            dto.Warnings.Insert(0, "ক্রেডিটের দাম / সর্বনিম্ন কেনা / নতুন চার্জ টিয়ার এখনো ডাটাবেসে নেই: Database\\AI_Agent_Update_Credits.sql চালান (আগে @Apply = 0 দিয়ে দেখে নিন)।");
        return dto;
    }

    private List<string> BuildWarnings(AiSettings settings, List<AiPackDto> packs, List<AiModelRow> models, List<AiModelDto> dtos)
    {
        var list = new List<string>();
        if (!_providers.IsConfigured(ConfigAiProviderStatus.Google))
            list.Add("Gemini API key কনফিগার করা নেই (Agent:Providers:Google:ApiKey / Gemini:ApiKey)। AI সহকারী বন্ধ থাকবে।");
        if (settings.PricePerCredit <= 0)
            list.Add("প্রতি ক্রেডিটের দাম সেট করা নেই — প্রতিষ্ঠান ক্রেডিট কিনতে পারবে না।");
        var today = AiTime.DhakaToday;
        var def = settings.DefaultModelID is { } id ? models.FirstOrDefault(m => m.ModelID == id) : null;
        if (def is null)
            list.Add("ডিফল্ট মডেল নির্ধারণ করা নেই।");
        else if (!AiModelResolver.IsUsable(def, AiTaskKeys.Answer, _providers.IsReady, today))
            list.Add($"ডিফল্ট মডেল '{def.DisplayNameEn}' এখন ব্যবহারযোগ্য নয় (বন্ধ / অবসরপ্রাপ্ত / প্রোভাইডার প্রস্তুত নয়)।");
        foreach (var m in dtos.Where(x => x.IsEnabled))
        {
            if (m.MarginLevel == "loss")
                list.Add($"লোকসান: '{m.DisplayNameEn}' মডেলে মার্জিন {m.MarginPercent}% (OCR {m.OcrMarginPercent?.ToString() ?? "-"}%)।");
            else if (m.MarginLevel == "warn")
                list.Add($"কম মার্জিন: '{m.DisplayNameEn}' মডেলে মার্জিন {m.MarginPercent}% (সর্বনিম্ন {settings.MinMarginWarnPercent}%)।");
            if (m.DeprecatedAfter is { } dep && dep.Date >= today && (dep.Date - today).TotalDays <= settings.DeprecationNoticeDays)
                list.Add($"'{m.DisplayNameEn}' মডেল {dep:dd MMM yyyy} তারিখের পর বন্ধ হবে — ফলব্যাক ঠিক আছে কিনা দেখুন।");
            if (m.NextCostFrom is { } next && next.Date >= today)
                list.Add($"'{m.DisplayNameEn}' মডেলের নতুন দাম {next:dd MMM yyyy} থেকে কার্যকর হবে।");
            if (!m.ProviderSupported)
                list.Add($"'{m.DisplayNameEn}' মডেলের প্রোভাইডার ({m.Provider}) এখনো সমর্থিত নয় — ব্যবহার হবে না।");
        }
        return list;
    }

    private static AiBillingSettingsDto ToSettingsDto(AiSettings s) => new()
    {
        DefaultMonthlyFreeQuota = s.DefaultMonthlyFreeQuota,
        LowBalancePercent = s.LowBalancePercent,
        MaxFreeTurnsPerAction = s.MaxFreeTurnsPerAction,
        ToolWeightsJson = s.ToolWeightsJson,
        IsEnabled = s.IsEnabled,
        DefaultModelID = s.DefaultModelID,
        UsdToBdt = s.UsdToBdt,
        AvgInputTokens = s.AvgInputTokens,
        AvgOutputTokens = s.AvgOutputTokens,
        OcrInputTokens = s.OcrInputTokens,
        OcrOutputTokens = s.OcrOutputTokens,
        MinMarginWarnPercent = s.MinMarginWarnPercent,
        DeprecationNoticeDays = s.DeprecationNoticeDays,
        GatewayFeePerThousand = s.GatewayFeePerThousand,
        MaxRecipientsPerAction = s.MaxRecipientsPerAction,
        DailyRecipientLimitPerUser = s.DailyRecipientLimitPerUser,
        DailyWriteLimitPerUser = s.DailyWriteLimitPerUser,
        DailyDraftLimitPerUser = s.DailyDraftLimitPerUser,
        ChatPerMinuteLimit = s.ChatPerMinuteLimit,
        ChatPerDayLimit = s.ChatPerDayLimit,
        MaxToolRounds = s.MaxToolRounds,
        MaxOutputTokens = s.MaxOutputTokens,
        PendingActionMinutes = s.PendingActionMinutes,
        PricePerCredit = s.PricePerCredit,
        MinPurchaseCredits = s.MinPurchaseCredits,
        MaxPurchaseCredits = s.MaxPurchaseCredits,
        VoiceCreditsPer1000 = s.VoiceCreditsPer1000,
        VoiceLowCredits = s.VoiceLowCredits
    };

    private static AiSettings ToSettings(AiBillingSettingsDto d) => new()
    {
        DefaultMonthlyFreeQuota = d.DefaultMonthlyFreeQuota,
        LowBalancePercent = d.LowBalancePercent,
        MaxFreeTurnsPerAction = d.MaxFreeTurnsPerAction,
        ToolWeightsJson = d.ToolWeightsJson,
        IsEnabled = d.IsEnabled,
        DefaultModelID = d.DefaultModelID,
        UsdToBdt = d.UsdToBdt,
        AvgInputTokens = d.AvgInputTokens,
        AvgOutputTokens = d.AvgOutputTokens,
        OcrInputTokens = d.OcrInputTokens,
        OcrOutputTokens = d.OcrOutputTokens,
        MinMarginWarnPercent = d.MinMarginWarnPercent,
        DeprecationNoticeDays = d.DeprecationNoticeDays,
        GatewayFeePerThousand = d.GatewayFeePerThousand,
        MaxRecipientsPerAction = d.MaxRecipientsPerAction,
        DailyRecipientLimitPerUser = d.DailyRecipientLimitPerUser,
        DailyWriteLimitPerUser = d.DailyWriteLimitPerUser,
        DailyDraftLimitPerUser = d.DailyDraftLimitPerUser,
        ChatPerMinuteLimit = d.ChatPerMinuteLimit,
        ChatPerDayLimit = d.ChatPerDayLimit,
        MaxToolRounds = d.MaxToolRounds,
        MaxOutputTokens = d.MaxOutputTokens,
        PendingActionMinutes = d.PendingActionMinutes,
        PricePerCredit = d.PricePerCredit,
        MinPurchaseCredits = d.MinPurchaseCredits,
        MaxPurchaseCredits = d.MaxPurchaseCredits,
        VoiceCreditsPer1000 = d.VoiceCreditsPer1000 > 0 ? d.VoiceCreditsPer1000 : 75m,
        VoiceLowCredits = d.VoiceLowCredits > 0 ? d.VoiceLowCredits : 100
    };

    // ------------------------------------------------------------------ settings

    public async Task<AiResult> SaveSettingsAsync(SessionSnapshot s, AiBillingSettingsDto? d, CancellationToken ct)
    {
        if (d is null)
            return Fail("তথ্য পাওয়া যায়নি।");
        if (!await _billing.IsReadyAsync(ct))
            return NotReady();
        d.ToolWeightsJson = string.IsNullOrWhiteSpace(d.ToolWeightsJson) ? "{}" : d.ToolWeightsJson.Trim();
        var error = ValidateSettings(d);
        if (error is not null)
            return Fail(error);

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        var models = await AiBillingService.LoadModelsAsync(con, null, ct);
        if (d.DefaultModelID is { } mid && models.All(m => m.ModelID != mid))
            return Fail("ডিফল্ট মডেল পাওয়া যায়নি।");

        await using var tx = (SqlTransaction)await con.BeginTransactionAsync(ct);
        try
        {
            var before = await AiBillingService.LoadSettingsAsync(con, tx, ct);
            await using (var cmd = new SqlCommand("""
IF NOT EXISTS (SELECT 1 FROM dbo.AI_Billing_Settings WITH (UPDLOCK, HOLDLOCK) WHERE SettingsID = 1)
    INSERT INTO dbo.AI_Billing_Settings (SettingsID) VALUES (1);
UPDATE dbo.AI_Billing_Settings SET
    DefaultMonthlyFreeQuota = @Quota, LowBalancePercent = @LowPct, MaxFreeTurnsPerAction = @FreeTurns,
    ToolWeightsJson = @Weights, IsEnabled = @Enabled, DefaultModelID = @Model, UsdToBdt = @Usd,
    AvgInputTokens = @AvgIn, AvgOutputTokens = @AvgOut, OcrInputTokens = @OcrIn, OcrOutputTokens = @OcrOut,
    MinMarginWarnPercent = @Margin, DeprecationNoticeDays = @DepDays, GatewayFeePerThousand = @Fee,
    MaxRecipientsPerAction = @MaxRcp, DailyRecipientLimitPerUser = @DayRcp, DailyWriteLimitPerUser = @DayWrite,
    DailyDraftLimitPerUser = @DayDraft, ChatPerMinuteLimit = @Min, ChatPerDayLimit = @Day, MaxToolRounds = @Rounds,
    MaxOutputTokens = @MaxOut, PendingActionMinutes = @Pending, UpdatedBy = @RegID, UpdatedAt = SYSDATETIME()
WHERE SettingsID = 1;
-- purchase settings exist after AI_Agent_Update_Credits.sql (dynamic so this also runs before that script)
IF COL_LENGTH(N'dbo.AI_Billing_Settings', N'PricePerCredit') IS NOT NULL
    EXEC sys.sp_executesql
        N'UPDATE dbo.AI_Billing_Settings SET PricePerCredit = @P, MinPurchaseCredits = @MinB, MaxPurchaseCredits = @MaxB WHERE SettingsID = 1',
        N'@P DECIMAL(10,2), @MinB INT, @MaxB INT', @P = @Price, @MinB = @MinBuy, @MaxB = @MaxBuy;
-- ElevenLabs voice rate exists after AI_Voice_Rate_Setting.sql; 0 = an older page that does not send it: keep the stored value
IF @VoiceRate > 0 AND @VoiceLow > 0
   AND COL_LENGTH(N'dbo.AI_Billing_Settings', N'VoiceCreditsPer1000') IS NOT NULL AND COL_LENGTH(N'dbo.AI_Billing_Settings', N'VoiceLowCredits') IS NOT NULL
    EXEC sys.sp_executesql
        N'UPDATE dbo.AI_Billing_Settings SET VoiceCreditsPer1000 = @R, VoiceLowCredits = @L WHERE SettingsID = 1',
        N'@R DECIMAL(10,2), @L INT', @R = @VoiceRate, @L = @VoiceLow;
""", con, tx))
            {
                cmd.Parameters.AddWithValue("@Quota", d.DefaultMonthlyFreeQuota);
                cmd.Parameters.AddWithValue("@LowPct", d.LowBalancePercent);
                cmd.Parameters.AddWithValue("@FreeTurns", d.MaxFreeTurnsPerAction);
                cmd.Parameters.AddWithValue("@Weights", d.ToolWeightsJson);
                cmd.Parameters.AddWithValue("@Enabled", d.IsEnabled);
                cmd.Parameters.AddWithValue("@Model", AiDb.Db(d.DefaultModelID));
                cmd.Parameters.AddWithValue("@Usd", d.UsdToBdt);
                cmd.Parameters.AddWithValue("@AvgIn", d.AvgInputTokens);
                cmd.Parameters.AddWithValue("@AvgOut", d.AvgOutputTokens);
                cmd.Parameters.AddWithValue("@OcrIn", d.OcrInputTokens);
                cmd.Parameters.AddWithValue("@OcrOut", d.OcrOutputTokens);
                cmd.Parameters.AddWithValue("@Margin", d.MinMarginWarnPercent);
                cmd.Parameters.AddWithValue("@DepDays", d.DeprecationNoticeDays);
                cmd.Parameters.AddWithValue("@Fee", d.GatewayFeePerThousand);
                cmd.Parameters.AddWithValue("@MaxRcp", d.MaxRecipientsPerAction);
                cmd.Parameters.AddWithValue("@DayRcp", d.DailyRecipientLimitPerUser);
                cmd.Parameters.AddWithValue("@DayWrite", d.DailyWriteLimitPerUser);
                cmd.Parameters.AddWithValue("@DayDraft", d.DailyDraftLimitPerUser);
                cmd.Parameters.AddWithValue("@Min", d.ChatPerMinuteLimit);
                cmd.Parameters.AddWithValue("@Day", d.ChatPerDayLimit);
                cmd.Parameters.AddWithValue("@Rounds", d.MaxToolRounds);
                cmd.Parameters.AddWithValue("@MaxOut", d.MaxOutputTokens);
                cmd.Parameters.AddWithValue("@Pending", d.PendingActionMinutes);
                cmd.Parameters.Add("@Price", System.Data.SqlDbType.Decimal).Value = d.PricePerCredit;
                cmd.Parameters["@Price"].Precision = 10;
                cmd.Parameters["@Price"].Scale = 2;
                cmd.Parameters.Add("@VoiceRate", System.Data.SqlDbType.Decimal).Value = d.VoiceCreditsPer1000;
                cmd.Parameters["@VoiceRate"].Precision = 10;
                cmd.Parameters["@VoiceRate"].Scale = 2;
                cmd.Parameters.AddWithValue("@VoiceLow", d.VoiceLowCredits);
                cmd.Parameters.AddWithValue("@MinBuy", d.MinPurchaseCredits);
                cmd.Parameters.AddWithValue("@MaxBuy", d.MaxPurchaseCredits);
                cmd.Parameters.AddWithValue("@RegID", s.RegistrationID);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await AiBillingService.AuditAsync(con, tx, "Settings", 1, null,
                JsonSerializer.Serialize(ToSettingsDto(before)), JsonSerializer.Serialize(d), false, null, s.RegistrationID, ct);
            await tx.CommitAsync(ct);
            Face.Voice.FaceVoiceCredits.InvalidateRate();          // the school's voice pages use the new rate at once
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }

        // margin warnings with the new settings (token averages / exchange rate / default model may have changed)
        var result = new AiResult { Succeeded = true, Message = "সেটিংস সংরক্ষণ হয়েছে।" };
        var settings = ToSettings(d);
        var rpc = AiBillingService.RevenuePerCredit(settings);
        foreach (var m in models.Where(x => x.IsEnabled))
        {
            var dto = AiBillingService.ToModelDto(m, settings, rpc, _providers);
            if (dto.MarginLevel != "ok")
                result.Warnings.Add($"'{m.DisplayNameEn}': মার্জিন {dto.MarginPercent}% ({(dto.MarginLevel == "loss" ? "লোকসান" : "কম")})");
        }
        return result;
    }

    private static string? ValidateSettings(AiBillingSettingsDto d)
    {
        if (d.DefaultMonthlyFreeQuota is < 0 or > 100000) return "মাসিক ফ্রি কোটা ০ থেকে ১,০০,০০০ এর মধ্যে হতে হবে।";
        if (d.LowBalancePercent is < 1 or > 99) return "লো-ব্যালেন্স শতাংশ ১–৯৯ এর মধ্যে হতে হবে।";
        if (d.MaxFreeTurnsPerAction is < 1 or > 100) d.MaxFreeTurnsPerAction = 10; // unused now
        if (d.ToolWeightsJson.Length > 1000 || !AiWeights.IsValidJsonObject(d.ToolWeightsJson) || !WeightsArePositive(d.ToolWeightsJson))
            return $"কাজভিত্তিক ক্রেডিট (টিয়ার) সঠিক নয়: প্রতিটি মান {AgentActionTiers.MinCredits}–{AgentActionTiers.MaxCredits} এর মধ্যে পূর্ণসংখ্যা হতে হবে।";
        if (d.PricePerCredit is < 0.01m or > 1000m) return "প্রতি ক্রেডিটের দাম ০.০১–১০০০ ৳ এর মধ্যে হতে হবে।";
        if (d.MinPurchaseCredits is < 1 or > 100000) return "সর্বনিম্ন কেনা ক্রেডিট ১–১,০০,০০০ এর মধ্যে হতে হবে।";
        if (d.MaxPurchaseCredits < d.MinPurchaseCredits || d.MaxPurchaseCredits > 1_000_000) return "সর্বোচ্চ কেনা ক্রেডিট সর্বনিম্নের সমান বা বেশি এবং ১০,০০,০০০ এর মধ্যে হতে হবে।";
        if (d.VoiceCreditsPer1000 != 0 && d.VoiceCreditsPer1000 is < 1m or > 10000m) return "ElevenLabs \u09AD\u09DF\u09C7\u09B8\u09C7\u09B0 \u09AA\u09CD\u09B0\u09A4\u09BF \u09E7\u09E6\u09E6\u09E6 \u0985\u0995\u09CD\u09B7\u09B0\u09C7\u09B0 \u0995\u09CD\u09B0\u09C7\u09A1\u09BF\u099F \u09E7\u2013\u09E7\u09E6\u09E6\u09E6\u09E6-\u098F\u09B0 \u09AE\u09A7\u09CD\u09AF\u09C7 \u09B9\u09A4\u09C7 \u09B9\u09AC\u09C7";
        if (d.VoiceLowCredits is < 0 or > 1_000_000) return "ElevenLabs \u0995\u09AE \u0995\u09CD\u09B0\u09C7\u09A1\u09BF\u099F \u09B8\u09A4\u09B0\u09CD\u0995\u09A4\u09BE \u09E7\u2013\u09E7\u09E6\u09E6\u09E6\u09E6\u09E6\u09E6-\u098F\u09B0 \u09AE\u09A7\u09CD\u09AF\u09C7 \u09B9\u09A4\u09C7 \u09B9\u09AC\u09C7";
        if (d.UsdToBdt is <= 0 or > 1000) return "ডলার রেট সঠিক নয়।";
        if (d.AvgInputTokens < 0 || d.AvgOutputTokens < 0 || d.OcrInputTokens < 0 || d.OcrOutputTokens < 0) return "টোকেন সংখ্যা ঋণাত্মক হতে পারে না।";
        if (d.MinMarginWarnPercent is < 0 or > 95) return "সর্বনিম্ন মার্জিন ০–৯৫% এর মধ্যে হতে হবে।";
        if (d.DeprecationNoticeDays is < 0 or > 365) return "ডেপ্রিকেশন নোটিশ দিন ০–৩৬৫ এর মধ্যে হতে হবে।";
        if (d.GatewayFeePerThousand is < 0 or > 100) return "গেটওয়ে ফি (প্রতি হাজারে) ০–১০০ এর মধ্যে হতে হবে।";
        if (d.MaxRecipientsPerAction is < 1 or > 500) return "প্রতি কাজে সর্বোচ্চ প্রাপক ১–৫০০ এর মধ্যে হতে হবে।";
        if (d.DailyRecipientLimitPerUser < 1 || d.DailyWriteLimitPerUser < 1 || d.DailyDraftLimitPerUser < 1) return "দৈনিক সীমা ১ বা বেশি হতে হবে।";
        if (d.ChatPerMinuteLimit is < 1 or > 120 || d.ChatPerDayLimit is < 1 or > 10000) return "চ্যাট সীমা সঠিক নয়।";
        if (d.MaxToolRounds is < 1 or > 8) return "টুল রাউন্ড ১–৮ এর মধ্যে হতে হবে।";
        if (d.MaxOutputTokens is < 128 or > 8192) return "সর্বোচ্চ আউটপুট টোকেন ১২৮–৮১৯২ এর মধ্যে হতে হবে।";
        if (d.PendingActionMinutes is < 1 or > 60) return "কনফার্ম কার্ডের মেয়াদ ১–৬০ মিনিট হতে হবে।";
        return null;
    }

    private static bool WeightsArePositive(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetInt32(out var n) || n < AgentActionTiers.MinCredits || n > AgentActionTiers.MaxCredits)
                    return false;
            }
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ packs

    public async Task<AiResult> SavePackAsync(SessionSnapshot s, AiSavePackRequest? req, CancellationToken ct)
    {
        var p = req?.Pack;
        if (p is null)
            return Fail("তথ্য পাওয়া যায়নি।");
        if (!await _billing.IsReadyAsync(ct))
            return NotReady();
        p.PackName = (p.PackName ?? "").Trim();
        if (p.PackName.Length is 0 or > 100) return Fail("প্যাকের নাম লিখুন (সর্বোচ্চ ১০০ অক্ষর)।");
        if (p.Credits is < 1 or > 1_000_000) return Fail("ক্রেডিট ১ থেকে ১০,০০,০০০ এর মধ্যে হতে হবে।");
        if (p.PriceBdt is < 0 or > 10_000_000) return Fail("দাম সঠিক নয়।");

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        var settings = await AiBillingService.LoadSettingsAsync(con, null, ct);
        var models = await AiBillingService.LoadModelsAsync(con, null, ct);

        // margin check: this pack's BDT per credit against every enabled model
        var warnings = new List<string>();
        var loss = false;
        if (p.IsActive)
        {
            var rate = p.Credits > 0 ? p.PriceBdt / p.Credits : 0m;
            foreach (var m in models.Where(x => x.IsEnabled))
            {
                var margin = AiModelResolver.MarginPercent(m, settings, rate, ocr: false);
                if (m.SupportsVision)
                    margin = Math.Min(margin, AiModelResolver.MarginPercent(m, settings, rate, ocr: true));
                var level = AiModelResolver.MarginLevel(margin, settings);
                if (level == "loss") loss = true;
                if (level != "ok")
                    warnings.Add($"'{m.DisplayNameEn}': এই প্যাকের দামে মার্জিন {margin}%");
            }
        }
        var forced = false;
        if (loss)
        {
            if (!(req!.ForceNegativeMargin))
                return new AiResult { Error = "ai.negativeMargin", NeedsForce = true, Warnings = warnings, Message = "এই প্যাকের দামে অন্তত একটি মডেলে লোকসান হবে। তবুও সংরক্ষণ করতে কারণ লিখে নিশ্চিত করুন।" };
            if (string.IsNullOrWhiteSpace(req.Reason))
                return new AiResult { Error = "ai.needReason", NeedsForce = true, Warnings = warnings, Message = "লোকসানে সংরক্ষণের কারণ লিখুন।" };
            forced = true;
        }

        await using var tx = (SqlTransaction)await con.BeginTransactionAsync(ct);
        try
        {
            string? oldJson = null;
            int id;
            if (p.PackID > 0)
            {
                await using (var get = new SqlCommand("SELECT PackName, Credits, PriceBdt, IsActive, SortOrder FROM dbo.AI_Pack WITH (UPDLOCK) WHERE PackID = @ID", con, tx))
                {
                    get.Parameters.AddWithValue("@ID", p.PackID);
                    await using var r = await get.ExecuteReaderAsync(ct);
                    if (!await r.ReadAsync(ct))
                    {
                        await r.CloseAsync();
                        await tx.RollbackAsync(ct);
                        return Fail("প্যাক পাওয়া যায়নি।");
                    }
                    oldJson = JsonSerializer.Serialize(new
                    {
                        PackName = AiDb.Str(r, "PackName"), Credits = AiDb.Int(r, "Credits"), PriceBdt = AiDb.Dec(r, "PriceBdt"),
                        IsActive = AiDb.Bool(r, "IsActive"), SortOrder = AiDb.Int(r, "SortOrder")
                    });
                }
                await using var upd = new SqlCommand("""
UPDATE dbo.AI_Pack SET PackName = @Name, Credits = @Credits, PriceBdt = @Price, IsActive = @Active, SortOrder = @Sort, UpdatedAt = SYSDATETIME()
WHERE PackID = @ID
""", con, tx);
                AddPackParams(upd, p);
                upd.Parameters.AddWithValue("@ID", p.PackID);
                await upd.ExecuteNonQueryAsync(ct);
                id = p.PackID;
            }
            else
            {
                await using var ins = new SqlCommand("""
INSERT INTO dbo.AI_Pack (PackName, Credits, PriceBdt, IsActive, SortOrder) VALUES (@Name, @Credits, @Price, @Active, @Sort);
SELECT CAST(SCOPE_IDENTITY() AS INT);
""", con, tx);
                AddPackParams(ins, p);
                id = Convert.ToInt32(await ins.ExecuteScalarAsync(ct));
            }
            await AiBillingService.AuditAsync(con, tx, "Pack", id, null, oldJson,
                JsonSerializer.Serialize(new { p.PackName, p.Credits, p.PriceBdt, p.IsActive, p.SortOrder }), forced, forced ? req!.Reason : null, s.RegistrationID, ct);
            await tx.CommitAsync(ct);
            return new AiResult { Succeeded = true, Id = id, Warnings = warnings, Message = "প্যাক সংরক্ষণ হয়েছে।" };
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    private static void AddPackParams(SqlCommand cmd, AiPackDto p)
    {
        cmd.Parameters.AddWithValue("@Name", p.PackName);
        cmd.Parameters.AddWithValue("@Credits", p.Credits);
        cmd.Parameters.AddWithValue("@Price", p.PriceBdt);
        cmd.Parameters.AddWithValue("@Active", p.IsActive);
        cmd.Parameters.AddWithValue("@Sort", p.SortOrder);
    }

    /// <summary>Deletes an unused pack; a pack with purchase history is only deactivated (history keeps its name).</summary>
    public async Task<AiResult> DeletePackAsync(SessionSnapshot s, int packId, CancellationToken ct)
    {
        if (packId <= 0)
            return Fail("প্যাক পাওয়া যায়নি।");
        if (!await _billing.IsReadyAsync(ct))
            return NotReady();
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var tx = (SqlTransaction)await con.BeginTransactionAsync(ct);
        try
        {
            await using var cmd = new SqlCommand("""
DECLARE @old NVARCHAR(MAX) = (SELECT PackName, Credits, PriceBdt, IsActive, SortOrder FROM dbo.AI_Pack WHERE PackID = @ID FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
IF @old IS NULL BEGIN SELECT -1, CAST(NULL AS NVARCHAR(MAX)); RETURN; END;
IF EXISTS (SELECT 1 FROM dbo.AI_Pack_Purchase WHERE PackID = @ID)
BEGIN
    UPDATE dbo.AI_Pack SET IsActive = 0, UpdatedAt = SYSDATETIME() WHERE PackID = @ID;
    SELECT 0, @old;
END
ELSE
BEGIN
    DELETE FROM dbo.AI_Pack WHERE PackID = @ID;
    SELECT 1, @old;
END
""", con, tx);
            cmd.Parameters.AddWithValue("@ID", packId);
            int code;
            string? old;
            await using (var r = await cmd.ExecuteReaderAsync(ct))
            {
                await r.ReadAsync(ct);
                code = r.GetInt32(0);
                old = r.IsDBNull(1) ? null : r.GetString(1);
            }
            if (code < 0)
            {
                await tx.RollbackAsync(ct);
                return Fail("প্যাক পাওয়া যায়নি।");
            }
            await AiBillingService.AuditAsync(con, tx, "Pack", packId, null, old,
                code == 1 ? "{\"deleted\":true}" : "{\"IsActive\":false}", false, code == 1 ? "delete" : "deactivate (has purchases)", s.RegistrationID, ct);
            await tx.CommitAsync(ct);
            return new AiResult
            {
                Succeeded = true,
                Id = packId,
                Message = code == 1 ? "প্যাক মুছে ফেলা হয়েছে।" : "এই প্যাকে কেনার ইতিহাস আছে, তাই মুছে না ফেলে নিষ্ক্রিয় করা হয়েছে।"
            };
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    // ------------------------------------------------------------------ models

    public async Task<AiResult> SaveModelAsync(SessionSnapshot s, AiSaveModelRequest? req, CancellationToken ct)
    {
        var m = req?.Model;
        if (m is null)
            return Fail("তথ্য পাওয়া যায়নি।");
        if (!await _billing.IsReadyAsync(ct))
            return NotReady();
        m.Provider = (m.Provider ?? "").Trim();
        m.ProviderModelId = (m.ProviderModelId ?? "").Trim();
        m.DisplayNameBn = (m.DisplayNameBn ?? "").Trim();
        m.DisplayNameEn = (m.DisplayNameEn ?? "").Trim();
        m.DescriptionBn = string.IsNullOrWhiteSpace(m.DescriptionBn) ? null : m.DescriptionBn.Trim();
        m.TierLabelBn = (m.TierLabelBn ?? "").Trim();
        m.TaskWeightsJson = string.IsNullOrWhiteSpace(m.TaskWeightsJson) ? null : m.TaskWeightsJson.Trim();
        var known = _providers.KnownProviders.FirstOrDefault(p => string.Equals(p, m.Provider, StringComparison.OrdinalIgnoreCase));
        if (known is null) return Fail("প্রোভাইডার সঠিক নয় (Google / OpenAI / Anthropic)।");
        m.Provider = known;
        if (m.ProviderModelId.Length is 0 or > 100 || m.ProviderModelId.Any(ch => char.IsWhiteSpace(ch) || ch is '/' or '?' or '#' or '&'))
            return Fail("প্রোভাইডার মডেল আইডি সঠিক নয় (যেমন gemini-3.1-flash-lite)।");
        if (m.DisplayNameBn.Length is 0 or > 100 || m.DisplayNameEn.Length is 0 or > 100) return Fail("মডেলের বাংলা ও ইংরেজি নাম লিখুন।");
        if (m.DescriptionBn is { Length: > 300 }) return Fail("বিবরণ সর্বোচ্চ ৩০০ অক্ষর।");
        var tier = Tiers.FirstOrDefault(t => string.Equals(t, m.Tier, StringComparison.OrdinalIgnoreCase));
        if (tier is null) return Fail("টিয়ার সঠিক নয় (Basic / Smart / SmartPlus / Pro)।");
        m.Tier = tier;
        if (m.TierLabelBn.Length is 0 or > 30) return Fail("টিয়ারের বাংলা লেবেল লিখুন।");
        if (m.Multiplier is < 1 or > 100) return Fail("গুণক ১–১০০ এর মধ্যে হতে হবে।");
        if (m.TaskWeightsJson is not null && (m.TaskWeightsJson.Length > 500 || !AiWeights.IsValidJsonObject(m.TaskWeightsJson) || !WeightsArePositive(m.TaskWeightsJson)))
            return Fail("মডেলের টাস্ক ওজন সঠিক JSON অবজেক্ট হতে হবে।");
        if (m.CostInputPer1M < 0 || m.CostOutputPer1M < 0 || m.NextCostInputPer1M < 0 || m.NextCostOutputPer1M < 0 || m.CostInputPer1M > 999999 || m.CostOutputPer1M > 999999)
            return Fail("খরচ সঠিক নয়।");
        var status = Statuses.FirstOrDefault(x => string.Equals(x, m.Status, StringComparison.OrdinalIgnoreCase));
        if (status is null) return Fail("স্ট্যাটাস সঠিক নয়।");
        m.Status = status;
        if (m.FallbackModelID is <= 0) m.FallbackModelID = null;
        if (m.FallbackModelID is { } fb && fb == m.ModelID) return Fail("একটি মডেল নিজের ফলব্যাক হতে পারে না।");
        if (m.IsEnabled && !_providers.IsSupported(m.Provider))
            return Fail($"{m.Provider} প্রোভাইডার এখনো সমর্থিত নয় — মডেলটি চালু করা যাবে না (তালিকায় রাখা যাবে)।");

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        var settings = await AiBillingService.LoadSettingsAsync(con, null, ct);
        var models = await AiBillingService.LoadModelsAsync(con, null, ct);
        var packs = await AiBillingService.LoadPacksAsync(con, null, activeOnly: false, settings, ct);
        if (m.ModelID > 0 && models.All(x => x.ModelID != m.ModelID))
            return Fail("মডেল পাওয়া যায়নি।");
        if (m.FallbackModelID is { } f && models.All(x => x.ModelID != f))
            return Fail("ফলব্যাক মডেল পাওয়া যায়নি।");
        if (m.FallbackModelID is { } f2 && m.ModelID > 0 && CreatesLoop(models, m.ModelID, f2))
            return Fail("ফলব্যাক চেইনে লুপ তৈরি হচ্ছে।");
        if (!m.IsEnabled && settings.DefaultModelID == m.ModelID && m.ModelID > 0)
            return Fail("এটি সিস্টেমের ডিফল্ট মডেল — বন্ধ করার আগে সেটিংসে অন্য ডিফল্ট মডেল দিন।");

        var row = new AiModelRow
        {
            ModelID = m.ModelID, Provider = m.Provider, ProviderModelId = m.ProviderModelId, DisplayNameBn = m.DisplayNameBn,
            DisplayNameEn = m.DisplayNameEn, DescriptionBn = m.DescriptionBn, Tier = m.Tier, TierLabelBn = m.TierLabelBn,
            Multiplier = m.Multiplier, TaskWeightsJson = m.TaskWeightsJson, SupportsVision = m.SupportsVision, SupportsAudio = m.SupportsAudio,
            CostInputPer1M = m.CostInputPer1M, CostOutputPer1M = m.CostOutputPer1M, NextCostInputPer1M = m.NextCostInputPer1M,
            NextCostOutputPer1M = m.NextCostOutputPer1M, NextCostFrom = m.NextCostFrom, CostVerifiedAt = m.CostVerifiedAt,
            Status = m.Status, DeprecatedAfter = m.DeprecatedAfter, FallbackModelID = m.FallbackModelID, IsEnabled = m.IsEnabled, SortOrder = m.SortOrder
        };
        var rpc = AiBillingService.RevenuePerCredit(settings);
        var dto = AiBillingService.ToModelDto(row, settings, rpc, _providers);
        var warnings = new List<string>();
        if (dto.MarginLevel != "ok")
            warnings.Add($"মার্জিন {dto.MarginPercent}%" + (dto.OcrMarginPercent is { } om ? $", OCR {om}%" : "") + $" (প্রতি ক্রেডিট {Math.Round(rpc, 2)} ৳ ধরে)");
        var forced = false;
        if (m.IsEnabled && dto.MarginLevel == "loss")
        {
            if (!req!.ForceNegativeMargin)
                return new AiResult { Error = "ai.negativeMargin", NeedsForce = true, Warnings = warnings, Message = "এই মডেলে প্রতি কাজে লোকসান হবে। গুণক বাড়ান, অথবা কারণ লিখে জোর করে সংরক্ষণ করুন।" };
            if (string.IsNullOrWhiteSpace(req.Reason))
                return new AiResult { Error = "ai.needReason", NeedsForce = true, Warnings = warnings, Message = "লোকসানে সংরক্ষণের কারণ লিখুন।" };
            forced = true;
        }

        await using var tx = (SqlTransaction)await con.BeginTransactionAsync(ct);
        try
        {
            var old = m.ModelID > 0 ? JsonSerializer.Serialize(models.First(x => x.ModelID == m.ModelID)) : null;
            int id;
            await using (var cmd = new SqlCommand(m.ModelID > 0 ? """
UPDATE dbo.AI_Model SET Provider = @Provider, ProviderModelId = @Pid, DisplayNameBn = @Bn, DisplayNameEn = @En, DescriptionBn = @Desc,
    Tier = @Tier, TierLabelBn = @TierBn, Multiplier = @Mult, TaskWeightsJson = @Weights, SupportsVision = @Vision, SupportsAudio = @Audio,
    CostInputPer1M = @CostIn, CostOutputPer1M = @CostOut, NextCostInputPer1M = @NextIn, NextCostOutputPer1M = @NextOut, NextCostFrom = @NextFrom,
    CostVerifiedAt = @Verified, Status = @Status, DeprecatedAfter = @DepAfter, FallbackModelID = @Fallback, IsEnabled = @Enabled,
    SortOrder = @Sort, UpdatedBy = @RegID, UpdatedAt = SYSDATETIME()
WHERE ModelID = @ID;
SELECT @ID;
""" : """
INSERT INTO dbo.AI_Model (Provider, ProviderModelId, DisplayNameBn, DisplayNameEn, DescriptionBn, Tier, TierLabelBn, Multiplier, TaskWeightsJson,
    SupportsVision, SupportsAudio, CostInputPer1M, CostOutputPer1M, NextCostInputPer1M, NextCostOutputPer1M, NextCostFrom, CostVerifiedAt,
    Status, DeprecatedAfter, FallbackModelID, IsEnabled, SortOrder, UpdatedBy)
VALUES (@Provider, @Pid, @Bn, @En, @Desc, @Tier, @TierBn, @Mult, @Weights, @Vision, @Audio, @CostIn, @CostOut, @NextIn, @NextOut, @NextFrom,
    @Verified, @Status, @DepAfter, @Fallback, @Enabled, @Sort, @RegID);
SELECT CAST(SCOPE_IDENTITY() AS INT);
""", con, tx))
            {
                cmd.Parameters.AddWithValue("@ID", m.ModelID);
                cmd.Parameters.AddWithValue("@Provider", m.Provider);
                cmd.Parameters.AddWithValue("@Pid", m.ProviderModelId);
                cmd.Parameters.AddWithValue("@Bn", m.DisplayNameBn);
                cmd.Parameters.AddWithValue("@En", m.DisplayNameEn);
                cmd.Parameters.AddWithValue("@Desc", AiDb.Db(m.DescriptionBn));
                cmd.Parameters.AddWithValue("@Tier", m.Tier);
                cmd.Parameters.AddWithValue("@TierBn", m.TierLabelBn);
                cmd.Parameters.AddWithValue("@Mult", m.Multiplier);
                cmd.Parameters.AddWithValue("@Weights", AiDb.Db(m.TaskWeightsJson));
                cmd.Parameters.AddWithValue("@Vision", m.SupportsVision);
                cmd.Parameters.AddWithValue("@Audio", m.SupportsAudio);
                cmd.Parameters.AddWithValue("@CostIn", m.CostInputPer1M);
                cmd.Parameters.AddWithValue("@CostOut", m.CostOutputPer1M);
                cmd.Parameters.AddWithValue("@NextIn", AiDb.Db(m.NextCostInputPer1M));
                cmd.Parameters.AddWithValue("@NextOut", AiDb.Db(m.NextCostOutputPer1M));
                cmd.Parameters.Add("@NextFrom", System.Data.SqlDbType.Date).Value = AiDb.Db(m.NextCostFrom?.Date);
                cmd.Parameters.Add("@Verified", System.Data.SqlDbType.Date).Value = AiDb.Db(m.CostVerifiedAt?.Date);
                cmd.Parameters.AddWithValue("@Status", m.Status);
                cmd.Parameters.Add("@DepAfter", System.Data.SqlDbType.Date).Value = AiDb.Db(m.DeprecatedAfter?.Date);
                cmd.Parameters.AddWithValue("@Fallback", AiDb.Db(m.FallbackModelID));
                cmd.Parameters.AddWithValue("@Enabled", m.IsEnabled);
                cmd.Parameters.AddWithValue("@Sort", m.SortOrder);
                cmd.Parameters.AddWithValue("@RegID", s.RegistrationID);
                id = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
            }
            await AiBillingService.AuditAsync(con, tx, "Model", id, null, old, JsonSerializer.Serialize(m), forced, forced ? req!.Reason : null, s.RegistrationID, ct);
            await tx.CommitAsync(ct);
            return new AiResult { Succeeded = true, Id = id, Warnings = warnings, Message = "মডেল সংরক্ষণ হয়েছে।" };
        }
        catch (SqlException ex) when (AiDb.IsDuplicateKey(ex))
        {
            await tx.RollbackAsync(ct);
            return Fail("এই প্রোভাইডার + মডেল আইডি আগেই তালিকায় আছে।");
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    private static bool CreatesLoop(List<AiModelRow> models, int modelId, int fallbackId)
    {
        var seen = new HashSet<int> { modelId };
        int? next = fallbackId;
        while (next is { } n)
        {
            if (!seen.Add(n))
                return true;
            next = models.FirstOrDefault(x => x.ModelID == n)?.FallbackModelID;
        }
        return false;
    }

    // ------------------------------------------------------------------ institutions

    public async Task<List<AiInstitutionRowDto>> GetInstitutionsAsync(string? query, CancellationToken ct)
    {
        var list = new List<AiInstitutionRowDto>();
        if (!await _billing.IsReadyAsync(ct))
            return list;
        var q = (query ?? "").Trim();
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        var settings = await AiBillingService.LoadSettingsAsync(con, null, ct);
        await using var cmd = new SqlCommand($"""
SELECT TOP (100) s.SchoolID, s.SchoolName,
       w.SchoolID AS WalletSchoolID, w.FreeQuotaOverride, w.PaidBalance, w.IsEnabled, w.DefaultModelID,
       CASE WHEN w.PeriodMonth = @Month THEN w.FreeUsed ELSE 0 END AS FreeUsed,
       m.DisplayNameEn AS ModelName,
       (SELECT -SUM(l.FreeDelta + l.PaidDelta) FROM dbo.AI_Credit_Ledger l
         WHERE l.SchoolID = s.SchoolID AND l.EntryType IN (N'Consume', N'Refund') AND l.CreatedAt >= @Month) AS MonthCredits,
       (SELECT MAX(l.CreatedAt) FROM dbo.AI_Credit_Ledger l WHERE l.SchoolID = s.SchoolID) AS LastActivity
FROM dbo.SchoolInfo s
LEFT JOIN dbo.AI_School_Wallet w ON w.SchoolID = s.SchoolID
LEFT JOIN dbo.AI_Model m ON m.ModelID = w.DefaultModelID
{(q.Length == 0 ? "WHERE w.SchoolID IS NOT NULL" : "WHERE (s.SchoolName LIKE @Q OR CAST(s.SchoolID AS NVARCHAR(20)) = @Exact)")}
ORDER BY CASE WHEN w.SchoolID IS NULL THEN 1 ELSE 0 END, LastActivity DESC, s.SchoolID
""", con);
        cmd.Parameters.Add("@Month", System.Data.SqlDbType.Date).Value = AiTime.CurrentMonth;
        cmd.Parameters.AddWithValue("@Q", "%" + q.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%");
        cmd.Parameters.AddWithValue("@Exact", q);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var hasWallet = AiDb.NInt(r, "WalletSchoolID").HasValue;
            var ov = AiDb.NInt(r, "FreeQuotaOverride");
            list.Add(new AiInstitutionRowDto
            {
                SchoolID = AiDb.Int(r, "SchoolID"),
                SchoolName = AiDb.Str(r, "SchoolName"),
                HasWallet = hasWallet,
                FreeQuotaOverride = ov,
                EffectiveQuota = ov ?? settings.DefaultMonthlyFreeQuota,
                FreeUsed = AiDb.Int(r, "FreeUsed"),
                PaidBalance = AiDb.Int(r, "PaidBalance"),
                IsEnabled = !hasWallet || AiDb.Bool(r, "IsEnabled", true),
                DefaultModelID = AiDb.NInt(r, "DefaultModelID"),
                ModelName = AiDb.NStr(r, "ModelName"),
                MonthCredits = AiDb.Int(r, "MonthCredits"),
                LastActivity = AiDb.NDate(r, "LastActivity")
            });
        }
        return list;
    }

    private static async Task<string?> SchoolNameAsync(SqlConnection con, SqlTransaction tx, int schoolId, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("SELECT TOP 1 SchoolName FROM dbo.SchoolInfo WHERE SchoolID = @ID", con, tx);
        cmd.Parameters.AddWithValue("@ID", schoolId);
        var v = await cmd.ExecuteScalarAsync(ct);
        return v is null or DBNull ? null : v.ToString();
    }

    public async Task<AiResult> UpdateInstitutionAsync(SessionSnapshot s, AiInstitutionUpdateRequest? req, CancellationToken ct)
    {
        if (req is null || req.SchoolID <= 0)
            return Fail("প্রতিষ্ঠান পাওয়া যায়নি।");
        if (req.FreeQuotaOverride is < 0 or > 100000)
            return Fail("ফ্রি কোটা ০ থেকে ১,০০,০০০ এর মধ্যে হতে হবে (খালি = গ্লোবাল ডিফল্ট)।");
        if (!await _billing.IsReadyAsync(ct))
            return NotReady();
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var tx = (SqlTransaction)await con.BeginTransactionAsync(ct);
        try
        {
            if (await SchoolNameAsync(con, tx, req.SchoolID, ct) is null)
            {
                await tx.RollbackAsync(ct);
                return Fail("প্রতিষ্ঠান পাওয়া যায়নি।");
            }
            var settings = await AiBillingService.LoadSettingsAsync(con, tx, ct);
            var before = await AiBillingService.GetWalletAsync(con, tx, req.SchoolID, settings, ct);
            await using (var cmd = new SqlCommand("""
UPDATE dbo.AI_School_Wallet SET FreeQuotaOverride = @Override, IsEnabled = @Enabled, UpdatedAt = SYSDATETIME() WHERE SchoolID = @SchoolID
""", con, tx))
            {
                cmd.Parameters.AddWithValue("@SchoolID", req.SchoolID);
                cmd.Parameters.AddWithValue("@Override", AiDb.Db(req.FreeQuotaOverride));
                cmd.Parameters.AddWithValue("@Enabled", req.IsEnabled);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await AiBillingService.AuditAsync(con, tx, "SchoolQuota", req.SchoolID, req.SchoolID,
                JsonSerializer.Serialize(new { before.FreeQuotaOverride, before.IsEnabled }),
                JsonSerializer.Serialize(new { req.FreeQuotaOverride, req.IsEnabled }), false, null, s.RegistrationID, ct);
            await tx.CommitAsync(ct);
            return new AiResult { Succeeded = true, Id = req.SchoolID, Message = "প্রতিষ্ঠানের AI সেটিং সংরক্ষণ হয়েছে।" };
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    // ------------------------------------------------------------------ top-up

    /// <summary>
    /// gift: Adjust ledger entry (positive adds, negative removes but never below zero), no invoice.
    /// invoice: credits now + an unpaid 'AI' platform invoice due in 15 days (paid later through the normal invoice flow).
    /// </summary>
    public async Task<AiResult> TopUpAsync(SessionSnapshot s, AiTopUpRequest? req, CancellationToken ct)
    {
        if (req is null || req.SchoolID <= 0)
            return Fail("প্রতিষ্ঠান পাওয়া যায়নি।");
        var mode = string.Equals(req.Mode, "invoice", StringComparison.OrdinalIgnoreCase) ? "invoice" : "gift";
        if (req.Credits == 0 || Math.Abs(req.Credits) > 1_000_000)
            return Fail("ক্রেডিট সংখ্যা সঠিক নয়।");
        if (mode == "invoice" && (req.Credits < 0 || req.PriceBdt <= 0 || req.PriceBdt > 10_000_000))
            return Fail("ইনভয়েস টপ-আপে ক্রেডিট ও দাম দুটোই ধনাত্মক হতে হবে।");
        var note = AiBillingService.Trim(req.Note, 250);
        if (!await _billing.IsReadyAsync(ct))
            return NotReady();

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var tx = (SqlTransaction)await con.BeginTransactionAsync(ct);
        try
        {
            var schoolName = await SchoolNameAsync(con, tx, req.SchoolID, ct);
            if (schoolName is null)
            {
                await tx.RollbackAsync(ct);
                return Fail("প্রতিষ্ঠান পাওয়া যায়নি।");
            }
            var settings = await AiBillingService.LoadSettingsAsync(con, tx, ct);
            var wallet = await AiBillingService.GetWalletAsync(con, tx, req.SchoolID, settings, ct);
            var delta = req.Credits < 0 ? -Math.Min(-req.Credits, wallet.PaidBalance) : req.Credits;
            if (delta == 0)
            {
                await tx.RollbackAsync(ct);
                return Fail("কেনা ব্যালেন্স শূন্য — কমানোর মতো ক্রেডিট নেই।");
            }

            int? purchaseId = null;
            var invoiceId = 0;
            if (delta > 0)
            {
                var price = mode == "invoice" ? Math.Round(req.PriceBdt, 2) : 0m;
                await using (var ins = new SqlCommand("""
INSERT INTO dbo.AI_Pack_Purchase (SchoolID, PackID, Credits, PriceBdt, GatewayFeeBdt, TotalBdt, Source, Status, RegistrationID, Note, PaidAt)
VALUES (@SchoolID, NULL, @Credits, @Price, 0, @Price, @Source, @Status, @RegID, @Note, CASE WHEN @Status = N'Paid' THEN SYSDATETIME() END);
SELECT CAST(SCOPE_IDENTITY() AS INT);
""", con, tx))
                {
                    ins.Parameters.AddWithValue("@SchoolID", req.SchoolID);
                    ins.Parameters.AddWithValue("@Credits", delta);
                    ins.Parameters.AddWithValue("@Price", price);
                    ins.Parameters.AddWithValue("@Source", mode == "invoice" ? "Authority" : "Gift");
                    ins.Parameters.AddWithValue("@Status", mode == "invoice" ? "Unpaid" : "Paid");
                    ins.Parameters.AddWithValue("@RegID", s.RegistrationID);
                    ins.Parameters.AddWithValue("@Note", AiDb.Db(string.IsNullOrEmpty(note) ? null : note));
                    purchaseId = Convert.ToInt32(await ins.ExecuteScalarAsync(ct));
                }

                if (mode == "invoice")
                {
                    object? categoryId;
                    await using (var cat = new SqlCommand("SELECT TOP 1 InvoiceCategoryID FROM dbo.AAP_Invoice_Category WHERE InvoiceCategory = N'AI'", con, tx))
                        categoryId = await cat.ExecuteScalarAsync(ct);
                    if (categoryId is null or DBNull)
                    {
                        await tx.RollbackAsync(ct);
                        return Fail("'AI' ইনভয়েস ক্যাটাগরি নেই — AI_Agent_Seed.sql চালান।");
                    }
                    var now = DateTime.Now;
                    await using (var inv = new SqlCommand("""
INSERT INTO dbo.AAP_Invoice (RegistrationID, InvoiceCategoryID, SchoolID, IssuDate, EndDate, Invoice_For, TotalAmount, MonthName, Invoice_SN, Unit, UnitPrice)
VALUES (@RegID, @Cat, @SchoolID, @Issue, @End, @For, @Total, @Month, dbo.Invoice_SerialNumber(@SchoolID), @Unit, @UnitPrice);
SELECT CAST(SCOPE_IDENTITY() AS INT);
""", con, tx))
                    {
                        inv.Parameters.AddWithValue("@RegID", s.RegistrationID);
                        inv.Parameters.AddWithValue("@Cat", Convert.ToInt32(categoryId));
                        inv.Parameters.AddWithValue("@SchoolID", req.SchoolID);
                        inv.Parameters.AddWithValue("@Issue", now.Date);
                        inv.Parameters.AddWithValue("@End", now.Date.AddDays(15));
                        inv.Parameters.AddWithValue("@For", AiBillingService.Trim($"AI Credits: {delta} credits ({now:d MMM yyyy})", 250));
                        inv.Parameters.AddWithValue("@Total", price);
                        inv.Parameters.AddWithValue("@Month", now.Date);
                        inv.Parameters.AddWithValue("@Unit", delta);
                        inv.Parameters.AddWithValue("@UnitPrice", Math.Round(price / delta, 4));
                        invoiceId = Convert.ToInt32(await inv.ExecuteScalarAsync(ct));
                    }
                    await using var link = new SqlCommand("UPDATE dbo.AI_Pack_Purchase SET InvoiceID = @Inv WHERE PurchaseID = @ID", con, tx);
                    link.Parameters.AddWithValue("@Inv", invoiceId);
                    link.Parameters.AddWithValue("@ID", purchaseId.Value);
                    await link.ExecuteNonQueryAsync(ct);
                }
            }

            int paidAfter;
            await using (var credit = new SqlCommand("""
DECLARE @after TABLE (FreeUsed INT, PaidBalance INT);
UPDATE dbo.AI_School_Wallet
SET PaidBalance = PaidBalance + @Delta,
    LastPackCredits = CASE WHEN @Delta > 0 THEN @Delta ELSE LastPackCredits END,
    LowNotifiedAt = CASE WHEN @Delta > 0 THEN NULL ELSE LowNotifiedAt END,
    ZeroNotifiedAt = CASE WHEN @Delta > 0 THEN NULL ELSE ZeroNotifiedAt END,
    UpdatedAt = SYSDATETIME()
OUTPUT inserted.FreeUsed, inserted.PaidBalance INTO @after
WHERE SchoolID = @SchoolID AND PaidBalance + @Delta >= 0;
INSERT INTO dbo.AI_Credit_Ledger (SchoolID, EntryType, FreeDelta, PaidDelta, FreeUsedAfter, PaidBalanceAfter, PurchaseID, RegistrationID, Note)
SELECT @SchoolID, @Type, 0, @Delta, FreeUsed, PaidBalance, @PurchaseID, @RegID, @Note FROM @after;
SELECT TOP 1 PaidBalance FROM @after;
""", con, tx))
            {
                credit.Parameters.AddWithValue("@SchoolID", req.SchoolID);
                credit.Parameters.AddWithValue("@Delta", delta);
                credit.Parameters.AddWithValue("@Type", mode == "invoice" ? "Purchase" : "Adjust");
                credit.Parameters.AddWithValue("@PurchaseID", AiDb.Db(purchaseId));
                credit.Parameters.AddWithValue("@RegID", s.RegistrationID);
                credit.Parameters.AddWithValue("@Note", AiBillingService.Trim($"Authority {mode}{(string.IsNullOrEmpty(note) ? "" : ": " + note)}", 300));
                var v = await credit.ExecuteScalarAsync(ct);
                if (v is null or DBNull)
                {
                    await tx.RollbackAsync(ct);
                    return Fail("ওয়ালেট হালনাগাদ করা যায়নি (ব্যালেন্স ঋণাত্মক হয়ে যেত)।");
                }
                paidAfter = Convert.ToInt32(v);
            }

            await AiBillingService.AddNotificationAsync(con, tx, req.SchoolID, "Purchase",
                delta > 0 ? $"শিক্ষালয় কর্তৃপক্ষ আপনার AI ব্যালেন্সে {delta} ক্রেডিট যোগ করেছে।" : $"শিক্ষালয় কর্তৃপক্ষ আপনার AI ব্যালেন্স থেকে {-delta} ক্রেডিট সমন্বয় করেছে।", ct);
            await AiBillingService.AuditAsync(con, tx, "TopUp", purchaseId, req.SchoolID,
                JsonSerializer.Serialize(new { wallet.PaidBalance }),
                JsonSerializer.Serialize(new { Mode = mode, Credits = delta, req.PriceBdt, InvoiceID = invoiceId, PaidBalance = paidAfter }),
                false, string.IsNullOrEmpty(note) ? null : note, s.RegistrationID, ct);
            await tx.CommitAsync(ct);
            return new AiResult
            {
                Succeeded = true,
                Id = purchaseId ?? 0,
                Message = mode == "invoice"
                    ? $"{schoolName}: {delta} ক্রেডিট যোগ হয়েছে এবং {req.PriceBdt:0.##} ৳ এর অপরিশোধিত ইনভয়েস তৈরি হয়েছে।"
                    : $"{schoolName}: কেনা ব্যালেন্স এখন {paidAfter} ক্রেডিট।"
            };
        }
        catch (SqlException ex) when (AiDb.IsDuplicateKey(ex))
        {
            await tx.RollbackAsync(ct);
            return Fail("একই টপ-আপ দুবার হয়েছে — পেজ রিফ্রেশ করুন।");
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    // ------------------------------------------------------------------ report

    public async Task<AiReportDto> GetReportAsync(int months, CancellationToken ct)
    {
        var dto = new AiReportDto();
        if (!await _billing.IsReadyAsync(ct))
            return dto;
        months = AiBillingService.Clamp(months, 1, 24);
        var from = AiTime.CurrentMonth.AddMonths(1 - months);
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await AiInvoiceSync.MarkPaidAsync(con, null, 0, ct);
        var settings = await AiBillingService.LoadSettingsAsync(con, null, ct);

        var byMonth = new SortedDictionary<DateTime, AiReportMonthDto>();
        for (var m = from; m <= AiTime.CurrentMonth; m = m.AddMonths(1))
            byMonth[m] = new AiReportMonthDto { Month = m };

        await using (var cmd = new SqlCommand("""
SELECT DATEFROMPARTS(YEAR(PaidAt), MONTH(PaidAt), 1) AS M, SUM(PriceBdt) AS Revenue, COUNT(*) AS Packs
FROM dbo.AI_Pack_Purchase
WHERE Status = N'Paid' AND Source <> N'Gift' AND PaidAt >= @From
GROUP BY DATEFROMPARTS(YEAR(PaidAt), MONTH(PaidAt), 1);

SELECT DATEFROMPARTS(YEAR(CreatedAt), MONTH(CreatedAt), 1) AS M,
       -SUM(FreeDelta) AS FreeUsed, -SUM(PaidDelta) AS PaidUsed
FROM dbo.AI_Credit_Ledger
WHERE EntryType IN (N'Consume', N'Refund') AND CreatedAt >= @From
GROUP BY DATEFROMPARTS(YEAR(CreatedAt), MONTH(CreatedAt), 1);

SELECT DATEFROMPARTS(YEAR(CreatedAt), MONTH(CreatedAt), 1) AS M, SUM(CostUsd) AS CostUsd
FROM dbo.AI_Agent_Usage
WHERE CreatedAt >= @From
GROUP BY DATEFROMPARTS(YEAR(CreatedAt), MONTH(CreatedAt), 1);
""", con))
        {
            cmd.Parameters.Add("@From", System.Data.SqlDbType.Date).Value = from;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                if (byMonth.TryGetValue(AiDb.Date(r, "M"), out var row))
                {
                    row.PackRevenueBdt = AiDb.Dec(r, "Revenue");
                    row.PacksSold = AiDb.Int(r, "Packs");
                }
            }
            await r.NextResultAsync(ct);
            while (await r.ReadAsync(ct))
            {
                if (byMonth.TryGetValue(AiDb.Date(r, "M"), out var row))
                {
                    row.FreeCreditsConsumed = AiDb.Int(r, "FreeUsed");
                    row.PaidCreditsConsumed = AiDb.Int(r, "PaidUsed");
                    row.CreditsConsumed = row.FreeCreditsConsumed + row.PaidCreditsConsumed;
                }
            }
            await r.NextResultAsync(ct);
            while (await r.ReadAsync(ct))
            {
                if (byMonth.TryGetValue(AiDb.Date(r, "M"), out var row))
                    row.LlmCostBdt = Math.Round(AiDb.Dec(r, "CostUsd") * settings.UsdToBdt, 2);
            }
        }
        foreach (var row in byMonth.Values)
            row.MarginBdt = row.PackRevenueBdt - row.LlmCostBdt;
        dto.Months = byMonth.Values.Reverse().ToList();

        await using (var cmd = new SqlCommand("""
SELECT COALESCE(m.DisplayNameEn, u.Model) AS ModelName, COUNT(*) AS Calls, SUM(CAST(u.InputTokens AS BIGINT)) AS InTok,
       SUM(CAST(u.OutputTokens AS BIGINT)) AS OutTok, SUM(u.CostUsd) AS CostUsd,
       (SELECT ISNULL(SUM(a.CreditsCharged), 0) FROM dbo.AI_Agent_Action a
         WHERE a.CreatedAt >= @From AND ((u.ModelID IS NOT NULL AND a.ModelID = u.ModelID))) AS Credits
FROM dbo.AI_Agent_Usage u
LEFT JOIN dbo.AI_Model m ON m.ModelID = u.ModelID
WHERE u.CreatedAt >= @From
GROUP BY u.ModelID, COALESCE(m.DisplayNameEn, u.Model)
ORDER BY CostUsd DESC
""", con))
        {
            cmd.Parameters.Add("@From", System.Data.SqlDbType.Date).Value = from;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                dto.Models.Add(new AiReportModelDto
                {
                    ModelName = AiDb.Str(r, "ModelName"),
                    Calls = AiDb.Int(r, "Calls"),
                    InputTokens = AiDb.Long(r, "InTok"),
                    OutputTokens = AiDb.Long(r, "OutTok"),
                    CostBdt = Math.Round(AiDb.Dec(r, "CostUsd") * settings.UsdToBdt, 2),
                    CreditsCharged = AiDb.Int(r, "Credits")
                });
            }
        }

        await using (var cmd = new SqlCommand("""
SELECT TOP (50) p.PurchaseID, p.SchoolID, s.SchoolName, k.PackName, p.Credits, p.PriceBdt, p.GatewayFeeBdt, p.TotalBdt,
       p.Source, p.Status, p.OrderID, p.Note, p.CreatedAt, p.PaidAt
FROM dbo.AI_Pack_Purchase p
LEFT JOIN dbo.SchoolInfo s ON s.SchoolID = p.SchoolID
LEFT JOIN dbo.AI_Pack k ON k.PackID = p.PackID
ORDER BY p.PurchaseID DESC
""", con))
        {
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                dto.RecentPurchases.Add(AiBillingService.ReadPurchase(r));
        }
        return dto;
    }
}