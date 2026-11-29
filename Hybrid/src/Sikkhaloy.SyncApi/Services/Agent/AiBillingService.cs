using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>
/// Prepaid AI credits (plan section 4): wallet with lazy monthly free-quota reset (Asia/Dhaka), atomic consume
/// (UPDLOCK + transaction + UNIQUE (ActionID, EntryType)), refund on failure, in-app low/zero notifications.
/// Everything is DB-driven; code only holds safe fallbacks for a missing settings row.
/// </summary>
public sealed partial class AiBillingService
{
    private static volatile bool _tablesReady;

    private readonly EduConnectionFactory _connections;
    private readonly IAiProviderStatus _providers;
    private readonly LocalOfficeMode _local;
    private readonly ShurjoPayOrderClient _orders;

    public AiBillingService(EduConnectionFactory connections, IAiProviderStatus providers, LocalOfficeMode local, ShurjoPayOrderClient orders)
    {
        _connections = connections;
        _providers = providers;
        _local = local;
        _orders = orders;
    }

    public IAiProviderStatus Providers => _providers;

    // ------------------------------------------------------------------ setup / reads

    /// <summary>True once the AI_* tables exist (scripts AI_Agent_Tables.sql + AI_Agent_Seed.sql have been run).</summary>
    public async Task<bool> IsReadyAsync(CancellationToken ct)
    {
        if (_tablesReady)
            return true;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("""
SELECT CASE WHEN OBJECT_ID(N'dbo.AI_Model', N'U') IS NOT NULL
             AND OBJECT_ID(N'dbo.AI_Billing_Settings', N'U') IS NOT NULL
             AND OBJECT_ID(N'dbo.AI_School_Wallet', N'U') IS NOT NULL
             AND OBJECT_ID(N'dbo.AI_Credit_Ledger', N'U') IS NOT NULL
             AND OBJECT_ID(N'dbo.AI_Agent_Action', N'U') IS NOT NULL
             AND OBJECT_ID(N'dbo.AI_Agent_Message', N'U') IS NOT NULL
             AND OBJECT_ID(N'dbo.AI_Pack_Purchase', N'U') IS NOT NULL
            THEN 1 ELSE 0 END
""", con);
            _tablesReady = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
            _tablesReady = false;
        }
        return _tablesReady;
    }

    internal static async Task<AiSettings> LoadSettingsAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct)
    {
        var s = new AiSettings();
        await using var cmd = new SqlCommand("SELECT TOP (1) * FROM dbo.AI_Billing_Settings WHERE SettingsID = 1", con, tx);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
            return s;
        s.DefaultMonthlyFreeQuota = Math.Max(0, AiDb.Int(r, "DefaultMonthlyFreeQuota", s.DefaultMonthlyFreeQuota));
        s.LowBalancePercent = Clamp(AiDb.Int(r, "LowBalancePercent", s.LowBalancePercent), 1, 99);
        s.MaxFreeTurnsPerAction = Math.Max(1, AiDb.Int(r, "MaxFreeTurnsPerAction", s.MaxFreeTurnsPerAction));
        s.ToolWeightsJson = AiDb.Str(r, "ToolWeightsJson", s.ToolWeightsJson);
        s.IsEnabled = AiDb.Bool(r, "IsEnabled", true);
        s.DefaultModelID = AiDb.NInt(r, "DefaultModelID");
        s.UsdToBdt = AiDb.Dec(r, "UsdToBdt", s.UsdToBdt);
        s.AvgInputTokens = AiDb.Int(r, "AvgInputTokens", s.AvgInputTokens);
        s.AvgOutputTokens = AiDb.Int(r, "AvgOutputTokens", s.AvgOutputTokens);
        s.OcrInputTokens = AiDb.Int(r, "OcrInputTokens", s.OcrInputTokens);
        s.OcrOutputTokens = AiDb.Int(r, "OcrOutputTokens", s.OcrOutputTokens);
        s.MinMarginWarnPercent = AiDb.Int(r, "MinMarginWarnPercent", s.MinMarginWarnPercent);
        s.DeprecationNoticeDays = AiDb.Int(r, "DeprecationNoticeDays", s.DeprecationNoticeDays);
        s.GatewayFeePerThousand = AiDb.Dec(r, "GatewayFeePerThousand", s.GatewayFeePerThousand);
        s.MaxRecipientsPerAction = Math.Max(1, AiDb.Int(r, "MaxRecipientsPerAction", s.MaxRecipientsPerAction));
        s.DailyRecipientLimitPerUser = Math.Max(1, AiDb.Int(r, "DailyRecipientLimitPerUser", s.DailyRecipientLimitPerUser));
        s.DailyWriteLimitPerUser = Math.Max(1, AiDb.Int(r, "DailyWriteLimitPerUser", s.DailyWriteLimitPerUser));
        s.DailyDraftLimitPerUser = Math.Max(1, AiDb.Int(r, "DailyDraftLimitPerUser", s.DailyDraftLimitPerUser));
        s.ChatPerMinuteLimit = Math.Max(1, AiDb.Int(r, "ChatPerMinuteLimit", s.ChatPerMinuteLimit));
        s.ChatPerDayLimit = Math.Max(1, AiDb.Int(r, "ChatPerDayLimit", s.ChatPerDayLimit));
        s.MaxToolRounds = Clamp(AiDb.Int(r, "MaxToolRounds", s.MaxToolRounds), 1, 8);
        s.MaxOutputTokens = Clamp(AiDb.Int(r, "MaxOutputTokens", s.MaxOutputTokens), 128, 8192);
        s.PendingActionMinutes = Clamp(AiDb.Int(r, "PendingActionMinutes", s.PendingActionMinutes), 1, 60);
        // custom credit purchase (columns added by AI_Agent_Update_Credits.sql; code defaults until then)
        var price = AiDb.Dec(r, "PricePerCredit", s.PricePerCredit);
        s.PricePerCredit = price > 0 ? price : 1m;
        s.MinPurchaseCredits = Clamp(AiDb.Int(r, "MinPurchaseCredits", s.MinPurchaseCredits), 1, 1_000_000);
        s.MaxPurchaseCredits = Clamp(AiDb.Int(r, "MaxPurchaseCredits", s.MaxPurchaseCredits), s.MinPurchaseCredits, 1_000_000);
        // ElevenLabs voice rate (AI_Voice_Rate_Setting.sql; the defaults until then)
        var voiceRate = AiDb.Dec(r, "VoiceCreditsPer1000", s.VoiceCreditsPer1000);
        s.VoiceCreditsPer1000 = voiceRate is > 0 and <= 10000m ? voiceRate : 75m;
        s.VoiceLowCredits = Clamp(AiDb.Int(r, "VoiceLowCredits", s.VoiceLowCredits), 1, 1_000_000);
        return s;
    }

    /// <summary>True once AI_Agent_Update_Credits.sql added the purchase settings (price per credit, min / max purchase).</summary>
    internal static async Task<bool> HasCreditColumnsAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(
            "SELECT CASE WHEN COL_LENGTH(N'dbo.AI_Billing_Settings', N'PricePerCredit') IS NOT NULL THEN 1 ELSE 0 END", con, tx);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
    }

    internal static async Task<List<AiModelRow>> LoadModelsAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct)
    {
        var list = new List<AiModelRow>();
        await using var cmd = new SqlCommand("SELECT * FROM dbo.AI_Model ORDER BY SortOrder, ModelID", con, tx);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new AiModelRow
            {
                ModelID = AiDb.Int(r, "ModelID"),
                Provider = AiDb.Str(r, "Provider"),
                ProviderModelId = AiDb.Str(r, "ProviderModelId"),
                DisplayNameBn = AiDb.Str(r, "DisplayNameBn"),
                DisplayNameEn = AiDb.Str(r, "DisplayNameEn"),
                DescriptionBn = AiDb.NStr(r, "DescriptionBn"),
                Tier = AiDb.Str(r, "Tier"),
                TierLabelBn = AiDb.Str(r, "TierLabelBn"),
                Multiplier = Math.Max(1, AiDb.Int(r, "Multiplier", 1)),
                TaskWeightsJson = AiDb.NStr(r, "TaskWeightsJson"),
                SupportsVision = AiDb.Bool(r, "SupportsVision"),
                SupportsAudio = AiDb.Bool(r, "SupportsAudio"),
                CostInputPer1M = AiDb.Dec(r, "CostInputPer1M"),
                CostOutputPer1M = AiDb.Dec(r, "CostOutputPer1M"),
                NextCostInputPer1M = AiDb.NDec(r, "NextCostInputPer1M"),
                NextCostOutputPer1M = AiDb.NDec(r, "NextCostOutputPer1M"),
                NextCostFrom = AiDb.NDate(r, "NextCostFrom"),
                CostVerifiedAt = AiDb.NDate(r, "CostVerifiedAt"),
                Status = AiDb.Str(r, "Status", "Active"),
                DeprecatedAfter = AiDb.NDate(r, "DeprecatedAfter"),
                FallbackModelID = AiDb.NInt(r, "FallbackModelID"),
                IsEnabled = AiDb.Bool(r, "IsEnabled"),
                SortOrder = AiDb.Int(r, "SortOrder")
            });
        }
        return list;
    }

    internal static async Task<List<AiPackDto>> LoadPacksAsync(
        SqlConnection con, SqlTransaction? tx, bool activeOnly, AiSettings settings, CancellationToken ct)
    {
        var list = new List<AiPackDto>();
        await using var cmd = new SqlCommand(
            "SELECT PackID, PackName, Credits, PriceBdt, IsActive, SortOrder FROM dbo.AI_Pack"
            + (activeOnly ? " WHERE IsActive = 1" : "")
            + " ORDER BY SortOrder, PackID", con, tx);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var price = AiDb.Dec(r, "PriceBdt");
            var fee = GatewayFee(price, settings);
            list.Add(new AiPackDto
            {
                PackID = AiDb.Int(r, "PackID"),
                PackName = AiDb.Str(r, "PackName"),
                Credits = AiDb.Int(r, "Credits"),
                PriceBdt = price,
                IsActive = AiDb.Bool(r, "IsActive"),
                SortOrder = AiDb.Int(r, "SortOrder"),
                GatewayFeeBdt = fee,
                TotalBdt = price + fee
            });
        }
        return list;
    }

    /// <summary>Same rule as SMS recharge: fee per thousand (default 19 = 1.9%), added on top for the buyer.</summary>
    internal static decimal GatewayFee(decimal price, AiSettings settings) =>
        Math.Round(price / 1000m * settings.GatewayFeePerThousand, 2);

    // ------------------------------------------------------------------ wallet

    /// <summary>
    /// Creates the wallet on first use and applies the lazy monthly reset (FreeUsed = 0 when PeriodMonth is not the
    /// current Asia/Dhaka month) in one transaction, writing a MonthlyReset ledger row.
    /// </summary>
    internal static async Task<AiWalletState> GetWalletAsync(
        SqlConnection con, int schoolId, AiSettings settings, CancellationToken ct)
    {
        await using var tx = (SqlTransaction)await con.BeginTransactionAsync(ct);
        try
        {
            var wallet = await GetWalletAsync(con, tx, schoolId, settings, ct);
            await tx.CommitAsync(ct);
            return wallet;
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    internal static async Task<AiWalletState> GetWalletAsync(
        SqlConnection con, SqlTransaction tx, int schoolId, AiSettings settings, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("""
IF NOT EXISTS (SELECT 1 FROM dbo.AI_School_Wallet WITH (UPDLOCK, HOLDLOCK) WHERE SchoolID = @SchoolID)
    INSERT INTO dbo.AI_School_Wallet (SchoolID, PeriodMonth) VALUES (@SchoolID, @Month);

DECLARE @old TABLE (FreeUsed INT, PaidBalance INT);
UPDATE dbo.AI_School_Wallet
SET FreeUsed = 0, PeriodMonth = @Month, LowNotifiedAt = NULL, ZeroNotifiedAt = NULL, UpdatedAt = SYSDATETIME()
OUTPUT deleted.FreeUsed, inserted.PaidBalance INTO @old
WHERE SchoolID = @SchoolID AND PeriodMonth <> @Month;

INSERT INTO dbo.AI_Credit_Ledger (SchoolID, EntryType, FreeDelta, PaidDelta, FreeUsedAfter, PaidBalanceAfter, Note)
SELECT @SchoolID, N'MonthlyReset', FreeUsed, 0, 0, PaidBalance, CONVERT(NVARCHAR(10), @Month, 23) FROM @old;

SELECT SchoolID, PeriodMonth, FreeUsed, PaidBalance, FreeQuotaOverride, LastPackCredits, IsEnabled,
       DefaultModelID, OcrModelID, LowNotifiedAt, ZeroNotifiedAt
FROM dbo.AI_School_Wallet WHERE SchoolID = @SchoolID;
""", con, tx);
        cmd.Parameters.AddWithValue("@SchoolID", schoolId);
        cmd.Parameters.Add("@Month", System.Data.SqlDbType.Date).Value = AiTime.CurrentMonth;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var w = new AiWalletState { SchoolID = schoolId, PeriodMonth = AiTime.CurrentMonth };
        if (await r.ReadAsync(ct))
        {
            w.PeriodMonth = AiDb.Date(r, "PeriodMonth");
            w.FreeUsed = AiDb.Int(r, "FreeUsed");
            w.PaidBalance = AiDb.Int(r, "PaidBalance");
            w.FreeQuotaOverride = AiDb.NInt(r, "FreeQuotaOverride");
            w.LastPackCredits = AiDb.NInt(r, "LastPackCredits");
            w.IsEnabled = AiDb.Bool(r, "IsEnabled", true);
            w.DefaultModelID = AiDb.NInt(r, "DefaultModelID");
            w.OcrModelID = AiDb.NInt(r, "OcrModelID");
            w.LowNotifiedAt = AiDb.NDate(r, "LowNotifiedAt");
            w.ZeroNotifiedAt = AiDb.NDate(r, "ZeroNotifiedAt");
        }
        w.EffectiveQuota = w.FreeQuotaOverride ?? settings.DefaultMonthlyFreeQuota;
        return w;
    }

    internal AiQuote? Quote(IReadOnlyList<AiModelRow> models, AiSettings settings, AiWalletState? wallet, string taskKey) =>
        AiModelResolver.Quote(models, settings, wallet, taskKey, _providers.IsReady, AiTime.DhakaToday);

    internal static AiMeterDto BuildMeter(AiWalletState w, AiSettings settings, AiQuote? quote) => new()
    {
        Ready = true,
        Enabled = settings.IsEnabled && w.IsEnabled,
        FreeQuota = w.EffectiveQuota,
        FreeUsed = Math.Min(w.FreeUsed, Math.Max(w.EffectiveQuota, w.FreeUsed)),
        FreeLeft = w.FreeLeft,
        PaidBalance = w.PaidBalance,
        Available = w.Available,
        ResetDate = AiTime.NextResetDate,
        ModelID = quote?.Model.ModelID ?? 0,
        ModelName = quote?.Model.DisplayNameEn ?? "",
        ModelNameBn = quote?.Model.DisplayNameBn ?? "",
        TierLabel = quote?.Model.TierLabelBn ?? "",
        Multiplier = quote?.Multiplier ?? 1,
        Low = IsLow(w, settings),
        Zero = w.Available <= 0
    };

    /// <summary>Low when 80% (LowBalancePercent) of the free quota is used and nothing is purchased, or the purchased balance is below 20% of the last pack.</summary>
    internal static bool IsLow(AiWalletState w, AiSettings settings)
    {
        if (w.Available <= 0)
            return false;
        if (w.PaidBalance <= 0)
            return w.EffectiveQuota > 0 && w.FreeUsed * 100 >= w.EffectiveQuota * settings.LowBalancePercent;
        var last = w.LastPackCredits ?? 0;
        return last > 0 && w.Available * 100 < last * (100 - settings.LowBalancePercent);
    }

    public async Task<AiMeterDto> GetMeterAsync(SessionSnapshot session, CancellationToken ct)
    {
        if (session.SchoolID <= 0 || !await IsReadyAsync(ct))
            return new AiMeterDto { Ready = false };
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        var settings = await LoadSettingsAsync(con, null, ct);
        var models = await LoadModelsAsync(con, null, ct);
        var wallet = await GetWalletAsync(con, session.SchoolID, settings, ct);
        return BuildMeter(wallet, settings, Quote(models, settings, wallet, AiTaskKeys.Answer));
    }

    // ------------------------------------------------------------------ consume / refund

    /// <summary>
    /// Atomically deducts <paramref name="quote"/> credits (free quota first, then purchased) inside the caller's
    /// transaction. The wallet row is read WITH (UPDLOCK, HOLDLOCK); the ledger has UNIQUE (ActionID, EntryType)
    /// so the same action can never be charged twice.
    /// </summary>
    internal static async Task<AiConsumeResult> ConsumeAsync(
        SqlConnection con, SqlTransaction tx, int schoolId, int registrationId, long actionId, AiQuote quote,
        int effectiveQuota, CancellationToken ct)
    {
        if (quote.Credits <= 0)
            return new AiConsumeResult(true, null, 0, 0, 0, 0); // tier fully covered by the message credit: nothing more to charge
        await using var cmd = new SqlCommand("""
DECLARE @Used INT, @Paid INT, @Period DATE, @Enabled BIT;
SELECT @Used = FreeUsed, @Paid = PaidBalance, @Period = PeriodMonth, @Enabled = IsEnabled
FROM dbo.AI_School_Wallet WITH (UPDLOCK, ROWLOCK, HOLDLOCK)
WHERE SchoolID = @SchoolID;

IF @Period IS NULL BEGIN SELECT 0 AS Code, 0 AS FromFree, 0 AS FreeUsed, 0 AS Paid; RETURN; END;
IF @Enabled = 0 BEGIN SELECT 2 AS Code, 0 AS FromFree, @Used AS FreeUsed, @Paid AS Paid; RETURN; END;
IF EXISTS (SELECT 1 FROM dbo.AI_Credit_Ledger WITH (UPDLOCK, HOLDLOCK) WHERE ActionID = @ActionID AND EntryType = N'Consume')
BEGIN SELECT 4 AS Code, 0 AS FromFree, @Used AS FreeUsed, @Paid AS Paid; RETURN; END;

IF @Period <> @Month
BEGIN
    INSERT INTO dbo.AI_Credit_Ledger (SchoolID, EntryType, FreeDelta, PaidDelta, FreeUsedAfter, PaidBalanceAfter, Note)
    VALUES (@SchoolID, N'MonthlyReset', @Used, 0, 0, @Paid, CONVERT(NVARCHAR(10), @Month, 23));
    SET @Used = 0;
END;

DECLARE @FreeLeft INT = CASE WHEN @Quota - @Used > 0 THEN @Quota - @Used ELSE 0 END;
IF @FreeLeft + @Paid < @Units BEGIN SELECT 3 AS Code, 0 AS FromFree, @Used AS FreeUsed, @Paid AS Paid; RETURN; END;

DECLARE @FromFree INT = CASE WHEN @FreeLeft >= @Units THEN @Units ELSE @FreeLeft END;

UPDATE dbo.AI_School_Wallet
SET FreeUsed = @Used + @FromFree,
    PaidBalance = @Paid - (@Units - @FromFree),
    PeriodMonth = @Month,
    LowNotifiedAt = CASE WHEN @Period <> @Month THEN NULL ELSE LowNotifiedAt END,
    ZeroNotifiedAt = CASE WHEN @Period <> @Month THEN NULL ELSE ZeroNotifiedAt END,
    UpdatedAt = SYSDATETIME()
WHERE SchoolID = @SchoolID;

INSERT INTO dbo.AI_Credit_Ledger
    (SchoolID, EntryType, FreeDelta, PaidDelta, FreeUsedAfter, PaidBalanceAfter, ActionID, ModelID, TaskWeight, Multiplier, RegistrationID)
VALUES
    (@SchoolID, N'Consume', -@FromFree, -(@Units - @FromFree), @Used + @FromFree, @Paid - (@Units - @FromFree),
     @ActionID, @ModelID, @Weight, @Multiplier, @RegistrationID);

UPDATE dbo.AI_Agent_Action SET CreditsCharged = @Units WHERE ActionID = @ActionID AND SchoolID = @SchoolID;

SELECT 1 AS Code, @FromFree AS FromFree, @Used + @FromFree AS FreeUsed, @Paid - (@Units - @FromFree) AS Paid;
""", con, tx);
        cmd.Parameters.AddWithValue("@SchoolID", schoolId);
        cmd.Parameters.AddWithValue("@RegistrationID", registrationId);
        cmd.Parameters.AddWithValue("@ActionID", actionId);
        cmd.Parameters.AddWithValue("@Units", quote.Credits);
        cmd.Parameters.AddWithValue("@Quota", Math.Max(0, effectiveQuota));
        cmd.Parameters.AddWithValue("@ModelID", quote.Model.ModelID > 0 ? quote.Model.ModelID : DBNull.Value);
        cmd.Parameters.AddWithValue("@Weight", quote.TaskWeight);
        cmd.Parameters.AddWithValue("@Multiplier", quote.Multiplier);
        cmd.Parameters.Add("@Month", System.Data.SqlDbType.Date).Value = AiTime.CurrentMonth;
        try
        {
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
                return new AiConsumeResult(false, "ai.fail", 0, 0, 0, 0);
            var code = AiDb.Int(r, "Code");
            var fromFree = AiDb.Int(r, "FromFree");
            var used = AiDb.Int(r, "FreeUsed");
            var paid = AiDb.Int(r, "Paid");
            return code switch
            {
                1 => new AiConsumeResult(true, null, fromFree, quote.Credits - fromFree, used, paid),
                2 => new AiConsumeResult(false, "ai.schoolDisabled", 0, 0, used, paid),
                3 => new AiConsumeResult(false, "ai.noBalance", 0, 0, used, paid),
                4 => new AiConsumeResult(false, "ai.alreadyCharged", 0, 0, used, paid),
                _ => new AiConsumeResult(false, "ai.noWallet", 0, 0, used, paid)
            };
        }
        catch (SqlException ex) when (AiDb.IsDuplicateKey(ex))
        {
            return new AiConsumeResult(false, "ai.alreadyCharged", 0, 0, 0, 0);
        }
    }

    /// <summary>Refunds a Consume entry once (UNIQUE (ActionID, EntryType)). The free part is only returned within the same month.</summary>
    public async Task<bool> RefundAsync(int schoolId, int registrationId, long actionId, string note, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var tx = (SqlTransaction)await con.BeginTransactionAsync(ct);
        try
        {
            await using var cmd = new SqlCommand("""
DECLARE @FromFree INT, @FromPaid INT, @ConsumedAt DATETIME2;
SELECT @FromFree = -FreeDelta, @FromPaid = -PaidDelta, @ConsumedAt = CreatedAt
FROM dbo.AI_Credit_Ledger WITH (UPDLOCK, HOLDLOCK)
WHERE ActionID = @ActionID AND EntryType = N'Consume' AND SchoolID = @SchoolID;
IF @FromFree IS NULL BEGIN SELECT 0; RETURN; END;
IF EXISTS (SELECT 1 FROM dbo.AI_Credit_Ledger WITH (UPDLOCK, HOLDLOCK) WHERE ActionID = @ActionID AND EntryType = N'Refund')
BEGIN SELECT 2; RETURN; END;

DECLARE @Used INT, @Paid INT, @Period DATE;
SELECT @Used = FreeUsed, @Paid = PaidBalance, @Period = PeriodMonth
FROM dbo.AI_School_Wallet WITH (UPDLOCK, ROWLOCK, HOLDLOCK) WHERE SchoolID = @SchoolID;
IF @Period IS NULL BEGIN SELECT 0; RETURN; END;

DECLARE @BackFree INT = CASE WHEN @Period = @Month AND DATEFROMPARTS(YEAR(@ConsumedAt), MONTH(@ConsumedAt), 1) = @Month
                             THEN CASE WHEN @FromFree > @Used THEN @Used ELSE @FromFree END ELSE 0 END;

UPDATE dbo.AI_School_Wallet
SET FreeUsed = @Used - @BackFree, PaidBalance = @Paid + @FromPaid, UpdatedAt = SYSDATETIME()
WHERE SchoolID = @SchoolID;

INSERT INTO dbo.AI_Credit_Ledger (SchoolID, EntryType, FreeDelta, PaidDelta, FreeUsedAfter, PaidBalanceAfter, ActionID, RegistrationID, Note)
VALUES (@SchoolID, N'Refund', @BackFree, @FromPaid, @Used - @BackFree, @Paid + @FromPaid, @ActionID, @RegistrationID, @Note);

UPDATE dbo.AI_Agent_Action SET CreditsCharged = 0 WHERE ActionID = @ActionID AND SchoolID = @SchoolID;
SELECT 1;
""", con, tx);
            cmd.Parameters.AddWithValue("@SchoolID", schoolId);
            cmd.Parameters.AddWithValue("@RegistrationID", registrationId);
            cmd.Parameters.AddWithValue("@ActionID", actionId);
            cmd.Parameters.AddWithValue("@Note", Trim(note, 300));
            cmd.Parameters.Add("@Month", System.Data.SqlDbType.Date).Value = AiTime.CurrentMonth;
            var code = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
            await tx.CommitAsync(ct);
            return code is 1 or 2;
        }
        catch (SqlException ex) when (AiDb.IsDuplicateKey(ex))
        {
            await tx.RollbackAsync(ct);
            return true;
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    // ------------------------------------------------------------------ usage + notifications

    /// <summary>Records real LLM token usage and cost (USD) for the margin report. Never stores prompt text.</summary>
    public async Task LogUsageAsync(
        int schoolId, int registrationId, Guid? conversationId, AiModelRow model, int inputTokens, int outputTokens,
        bool succeeded, CancellationToken ct)
    {
        var today = AiTime.DhakaToday;
        var useNext = model.NextCostFrom is { } from && today >= from.Date;
        var costIn = useNext && model.NextCostInputPer1M is { } ni ? ni : model.CostInputPer1M;
        var costOut = useNext && model.NextCostOutputPer1M is { } no ? no : model.CostOutputPer1M;
        var cost = (inputTokens * costIn + outputTokens * costOut) / 1_000_000m;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("""
INSERT INTO dbo.AI_Agent_Usage (SchoolID, RegistrationID, ConversationID, ModelID, Model, InputTokens, OutputTokens, CostUsd, Succeeded)
VALUES (@SchoolID, @RegistrationID, @ConversationID, @ModelID, @Model, @In, @Out, @Cost, @Ok)
""", con);
            cmd.Parameters.AddWithValue("@SchoolID", schoolId);
            cmd.Parameters.AddWithValue("@RegistrationID", registrationId);
            cmd.Parameters.AddWithValue("@ConversationID", conversationId.HasValue ? conversationId.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("@ModelID", model.ModelID > 0 ? model.ModelID : DBNull.Value);
            cmd.Parameters.AddWithValue("@Model", Trim(model.ProviderModelId, 100));
            cmd.Parameters.AddWithValue("@In", Math.Max(0, inputTokens));
            cmd.Parameters.AddWithValue("@Out", Math.Max(0, outputTokens));
            cmd.Parameters.AddWithValue("@Cost", Math.Round(cost, 6));
            cmd.Parameters.AddWithValue("@Ok", succeeded);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (SqlException)
        {
            // usage logging must never break the user's request
        }
    }

    /// <summary>In-app only (no SMS): one "Low" and one "Zero" notice per month / per top-up.</summary>
    public async Task CheckThresholdsAsync(int schoolId, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            var settings = await LoadSettingsAsync(con, null, ct);
            var w = await GetWalletAsync(con, schoolId, settings, ct);
            if (w.Available <= 0)
            {
                await NotifyOnceAsync(con, schoolId, "ZeroNotifiedAt", "Zero",
                    "AI ক্রেডিট শেষ: এই মাসের ফ্রি কোটা ও কেনা ব্যালেন্স দুটোই শেষ। AI সহকারী চালু রাখতে ক্রেডিট কিনুন।", ct);
            }
            else if (IsLow(w, settings))
            {
                await NotifyOnceAsync(con, schoolId, "LowNotifiedAt", "Low",
                    $"AI ক্রেডিট কমে এসেছে: বাকি {w.Available} ক্রেডিট (ফ্রি {w.FreeLeft}, কেনা {w.PaidBalance})।", ct);
            }
        }
        catch (SqlException)
        {
        }
    }

    private static async Task NotifyOnceAsync(SqlConnection con, int schoolId, string column, string kind, string message, CancellationToken ct)
    {
        var col = column == "ZeroNotifiedAt" ? "ZeroNotifiedAt" : "LowNotifiedAt";
        await using var cmd = new SqlCommand($"""
UPDATE dbo.AI_School_Wallet SET {col} = SYSDATETIME() WHERE SchoolID = @SchoolID AND {col} IS NULL;
IF @@ROWCOUNT > 0
    INSERT INTO dbo.AI_Billing_Notification (SchoolID, Kind, Message) VALUES (@SchoolID, @Kind, @Message);
""", con);
        cmd.Parameters.AddWithValue("@SchoolID", schoolId);
        cmd.Parameters.AddWithValue("@Kind", kind);
        cmd.Parameters.AddWithValue("@Message", Trim(message, 300));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    internal static async Task AddNotificationAsync(
        SqlConnection con, SqlTransaction? tx, int schoolId, string kind, string message, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(
            "INSERT INTO dbo.AI_Billing_Notification (SchoolID, Kind, Message) VALUES (@SchoolID, @Kind, @Message)", con, tx);
        cmd.Parameters.AddWithValue("@SchoolID", schoolId);
        cmd.Parameters.AddWithValue("@Kind", kind);
        cmd.Parameters.AddWithValue("@Message", Trim(message, 300));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<List<AiNotificationDto>> GetNotificationsAsync(int schoolId, bool unreadOnly, int take, CancellationToken ct)
    {
        var list = new List<AiNotificationDto>();
        if (!await IsReadyAsync(ct))
            return list;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand($"""
SELECT TOP (@Take) NotificationID, Kind, Message, CreatedAt, ReadAt
FROM dbo.AI_Billing_Notification
WHERE SchoolID = @SchoolID {(unreadOnly ? "AND ReadAt IS NULL" : "")}
ORDER BY NotificationID DESC
""", con);
        cmd.Parameters.AddWithValue("@SchoolID", schoolId);
        cmd.Parameters.AddWithValue("@Take", Clamp(take, 1, 100));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new AiNotificationDto
            {
                NotificationID = AiDb.Long(r, "NotificationID"),
                Kind = AiDb.Str(r, "Kind"),
                Message = AiDb.Str(r, "Message"),
                CreatedAt = AiDb.Date(r, "CreatedAt"),
                Read = AiDb.NDate(r, "ReadAt").HasValue
            });
        }
        return list;
    }

    public async Task<AiResult> MarkNotificationsReadAsync(SessionSnapshot session, CancellationToken ct)
    {
        if (!await IsReadyAsync(ct))
            return new AiResult { Error = "ai.notReady" };
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand(
            "UPDATE dbo.AI_Billing_Notification SET ReadAt = SYSDATETIME() WHERE SchoolID = @SchoolID AND ReadAt IS NULL", con);
        cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
        await cmd.ExecuteNonQueryAsync(ct);
        return new AiResult { Succeeded = true };
    }

    // ------------------------------------------------------------------ helpers

    internal static int Clamp(int value, int min, int max) => Math.Min(max, Math.Max(min, value));

    internal static string Trim(string? text, int max)
    {
        var t = (text ?? "").Trim();
        return t.Length <= max ? t : t[..max];
    }
}