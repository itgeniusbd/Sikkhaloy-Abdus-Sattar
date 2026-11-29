/*
    Sikkhaloy Hybrid - AI credits update (custom credit purchase + action tiers + 20 free credits).
    Plan: Hybrid/docs/AI-Agent-Plan.md (section "Credits v2").

    WHAT IT DOES (only when @Apply = 1)
      1. dbo.AI_Billing_Settings: adds PricePerCredit DECIMAL(10,2) (default 1), MinPurchaseCredits INT (default 10),
         MaxPurchaseCredits INT (default 100000) when missing.
      2. Monthly free credits (DefaultMonthlyFreeQuota) = @FreeQuota (20; was 100) and the column default = 20.
      3. ToolWeightsJson = the action tier map below (1 = message, 2-5 = actions; unknown action = 2) when it is not a
         tier map yet (no "answer" key) or @ResetTiers = 1. Edits made later in Authority > AI Billing are kept on re-run.
         3b. An existing tier map only gets the keys it does not have yet (e.g. routine_photo / exam_routine_photo,
             added for routines read from a photo); values already stored (edited) are never overwritten.
      4. Per-model AI_Model.TaskWeightsJson (old weight scheme, would override the tiers) is cleared when
         @ClearModelWeights = 1.
      5. Price per credit = @PricePerCredit and minimum purchase = @MinPurchase only when the columns are added now
         (later edits in the Authority panel are kept on re-run).

    QUOTA TAKES EFFECT IMMEDIATELY (this month): free credits left = max(0, quota - FreeUsed). A school that already
    used more than 20 free credits this month has 0 free credits left until the next month (purchased credits are not
    touched). Schools with their own FreeQuotaOverride keep it. The preview lists both.

    HOW TO RUN (on the database the SyncApi uses: EduHybrid, then live Edu)
      1. Run as is (@Apply = 0): read-only preview (SELECTs only, nothing is changed).
      2. Set @Apply = 1 and run again. Safe to run more than once (idempotent).
    Run order for a new install: AI_Agent_Tables.sql -> AI_Agent_Seed.sql -> (Authority_Pages_Register.sql) -> this file.
    The app works before this script (code defaults); Authority > AI Billing shows a reminder until it is run.
*/
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

DECLARE @Apply             BIT           = 0;      -- 0 = preview only, 1 = apply
DECLARE @FreeQuota         INT           = 20;     -- monthly free credits for every school (no override)
DECLARE @PricePerCredit    DECIMAL(10,2) = 1.00;   -- ৳ per purchased credit (used when the column is added)
DECLARE @MinPurchase       INT           = 10;     -- minimum credits per purchase (used when the column is added)
DECLARE @MaxPurchase       INT           = 100000; -- maximum credits per purchase (used when the column is added)
DECLARE @ResetTiers        BIT           = 0;      -- 1 = overwrite ToolWeightsJson even if it already is a tier map
DECLARE @ClearModelWeights BIT           = 1;      -- 1 = clear per-model TaskWeightsJson (old weights override tiers)

-- Action tiers (total credits per task; every message = "answer"; must match Sikkhaloy.Shared.Agent.AgentActionTiers)
DECLARE @Tiers NVARCHAR(1000) = N'{"answer":1,"notice":2,"homework":2,"fee":2,"exam_name":2,"receipt_print":2,"setting":2,"page_action":2,'
    + N'"sms":3,"marks_distribution":3,"admit_card":3,"seat_plan":3,"collect_paper":3,"result_card":3,'
    + N'"marks":4,"routine":4,"exam_routine":4,"routine_photo":4,"exam_routine_photo":4,"ocr_marks":5,"result_publish":5}';

IF OBJECT_ID(N'dbo.AI_Billing_Settings', N'U') IS NULL OR OBJECT_ID(N'dbo.AI_School_Wallet', N'U') IS NULL
BEGIN
    RAISERROR(N'AI tables are missing. Run AI_Agent_Tables.sql and AI_Agent_Seed.sql first.', 16, 1);
    RETURN;
END;
IF ISJSON(@Tiers) <> 1 OR @FreeQuota < 0 OR @PricePerCredit <= 0 OR @MinPurchase < 1 OR @MaxPurchase < @MinPurchase
BEGIN
    RAISERROR(N'Check the variables at the top (tiers JSON, quota, price, min/max).', 16, 1);
    RETURN;
END;

DECLARE @HasPrice BIT = CASE WHEN COL_LENGTH(N'dbo.AI_Billing_Settings', N'PricePerCredit') IS NULL THEN 0 ELSE 1 END;
DECLARE @HasMin   BIT = CASE WHEN COL_LENGTH(N'dbo.AI_Billing_Settings', N'MinPurchaseCredits') IS NULL THEN 0 ELSE 1 END;
DECLARE @HasMax   BIT = CASE WHEN COL_LENGTH(N'dbo.AI_Billing_Settings', N'MaxPurchaseCredits') IS NULL THEN 0 ELSE 1 END;
DECLARE @OldQuota INT, @OldTiers NVARCHAR(1000);
SELECT @OldQuota = DefaultMonthlyFreeQuota, @OldTiers = ToolWeightsJson FROM dbo.AI_Billing_Settings WHERE SettingsID = 1;
DECLARE @TiersNeeded BIT = CASE WHEN @ResetTiers = 1 OR ISJSON(@OldTiers) <> 1 OR JSON_VALUE(@OldTiers, N'$.answer') IS NULL THEN 1 ELSE 0 END;
-- keys of @Tiers missing from the stored tier map (added on apply, stored values kept). Plain string scan of the
-- "key":n pairs above, so it also works on old compatibility levels (no OPENJSON / variable JSON paths).
DECLARE @MissingKeys NVARCHAR(1000) = NULL, @MissingPairs NVARCHAR(1000) = N'';
IF @TiersNeeded = 0
BEGIN
    DECLARE @scan NVARCHAR(1000) = SUBSTRING(@Tiers, 2, LEN(@Tiers) - 2) + N',', @pair NVARCHAR(200), @pk NVARCHAR(100);
    WHILE CHARINDEX(N',', @scan) > 0
    BEGIN
        SET @pair = LTRIM(RTRIM(LEFT(@scan, CHARINDEX(N',', @scan) - 1)));
        SET @scan = STUFF(@scan, 1, CHARINDEX(N',', @scan), N'');
        IF CHARINDEX(N':', @pair) = 0
            CONTINUE;
        SET @pk = REPLACE(LTRIM(RTRIM(LEFT(@pair, CHARINDEX(N':', @pair) - 1))), N'"', N'');
        IF CHARINDEX(N'"' + @pk + N'"', @OldTiers) = 0
        BEGIN
            SET @MissingKeys = CONCAT(@MissingKeys + N', ', @pk);
            SET @MissingPairs = @MissingPairs + N',' + @pair;
        END;
    END;
END;
DECLARE @Month DATE = DATEFROMPARTS(YEAR(DATEADD(HOUR, 6, SYSUTCDATETIME())), MONTH(DATEADD(HOUR, 6, SYSUTCDATETIME())), 1); -- Asia/Dhaka

DECLARE @QuotaDefault NVARCHAR(400) = (
    SELECT TOP (1) dc.definition FROM sys.default_constraints AS dc
    INNER JOIN sys.columns AS c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
    WHERE dc.parent_object_id = OBJECT_ID(N'dbo.AI_Billing_Settings') AND c.name = N'DefaultMonthlyFreeQuota');
DECLARE @WeightsDefault NVARCHAR(MAX) = (
    SELECT TOP (1) dc.definition FROM sys.default_constraints AS dc
    INNER JOIN sys.columns AS c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
    WHERE dc.parent_object_id = OBJECT_ID(N'dbo.AI_Billing_Settings') AND c.name = N'ToolWeightsJson');

/* ---------------- preview (always; read-only) ---------------- */
SELECT N'mode' AS Item, CASE WHEN @Apply = 1 THEN N'APPLY' ELSE N'PREVIEW (nothing changed)' END AS Value
UNION ALL SELECT N'database', DB_NAME()
UNION ALL SELECT N'free quota now -> new', CONCAT(@OldQuota, N' -> ', @FreeQuota)
UNION ALL SELECT N'quota column default', CONCAT(ISNULL(@QuotaDefault, N'(none)'), CASE WHEN ISNULL(@QuotaDefault, N'') IN (N'((20))', N'(20)') THEN N' (ok)' ELSE N' -> (20)' END)
UNION ALL SELECT N'tier map', CASE WHEN @TiersNeeded = 1 THEN N'will be set (current: ' + ISNULL(@OldTiers, N'NULL') + N')' ELSE N'already a tier map (kept): ' + @OldTiers END
UNION ALL SELECT N'tier keys to add (existing values kept)', CASE WHEN @TiersNeeded = 1 THEN N'(whole map is set)' ELSE ISNULL(@MissingKeys, N'none (ok)') END
UNION ALL SELECT N'weights column default', CASE WHEN ISNULL(@WeightsDefault, N'') LIKE N'%"exam_routine_photo"%' THEN N'tier map (ok)' ELSE N'-> tier map' END
UNION ALL SELECT N'PricePerCredit column', CASE WHEN @HasPrice = 1 THEN N'exists (value kept)' ELSE CONCAT(N'will be added = ', @PricePerCredit) END
UNION ALL SELECT N'MinPurchaseCredits column', CASE WHEN @HasMin = 1 THEN N'exists (value kept)' ELSE CONCAT(N'will be added = ', @MinPurchase) END
UNION ALL SELECT N'MaxPurchaseCredits column', CASE WHEN @HasMax = 1 THEN N'exists (value kept)' ELSE CONCAT(N'will be added = ', @MaxPurchase) END
UNION ALL SELECT N'models with own TaskWeightsJson', CONCAT((SELECT COUNT(*) FROM dbo.AI_Model WHERE NULLIF(LTRIM(RTRIM(TaskWeightsJson)), N'') IS NOT NULL),
                                                          CASE WHEN @ClearModelWeights = 1 THEN N' (will be cleared)' ELSE N' (kept; they override the tiers)' END)
UNION ALL SELECT N'current month (Dhaka)', CONVERT(NVARCHAR(10), @Month, 23)
UNION ALL SELECT N'schools using AI this month', CONVERT(NVARCHAR(20), (SELECT COUNT(*) FROM dbo.AI_School_Wallet WHERE PeriodMonth = @Month))
UNION ALL SELECT N'... already used >= new quota (0 free left after apply)', CONVERT(NVARCHAR(20),
    (SELECT COUNT(*) FROM dbo.AI_School_Wallet WHERE PeriodMonth = @Month AND FreeQuotaOverride IS NULL AND FreeUsed >= @FreeQuota))
UNION ALL SELECT N'schools with own FreeQuotaOverride (kept)', CONVERT(NVARCHAR(20), (SELECT COUNT(*) FROM dbo.AI_School_Wallet WHERE FreeQuotaOverride IS NOT NULL));

IF @HasPrice = 1 AND @HasMin = 1 AND @HasMax = 1
    EXEC sys.sp_executesql N'SELECT PricePerCredit, MinPurchaseCredits, MaxPurchaseCredits FROM dbo.AI_Billing_Settings WHERE SettingsID = 1;';

-- this month's free usage per school (default quota only): free left now -> after
SELECT TOP (50) w.SchoolID, w.FreeUsed, w.PaidBalance,
       FreeLeftNow   = CASE WHEN ISNULL(@OldQuota, 0) - w.FreeUsed > 0 THEN ISNULL(@OldQuota, 0) - w.FreeUsed ELSE 0 END,
       FreeLeftAfter = CASE WHEN @FreeQuota - w.FreeUsed > 0 THEN @FreeQuota - w.FreeUsed ELSE 0 END
FROM dbo.AI_School_Wallet AS w
WHERE w.PeriodMonth = @Month AND w.FreeQuotaOverride IS NULL
ORDER BY w.FreeUsed DESC, w.SchoolID;

SELECT w.SchoolID, w.FreeQuotaOverride, w.FreeUsed, w.PeriodMonth
FROM dbo.AI_School_Wallet AS w
WHERE w.FreeQuotaOverride IS NOT NULL
ORDER BY w.SchoolID;

SELECT ModelID, Provider, ProviderModelId, Multiplier, TaskWeightsJson
FROM dbo.AI_Model
WHERE NULLIF(LTRIM(RTRIM(TaskWeightsJson)), N'') IS NOT NULL
ORDER BY ModelID;

IF @Apply = 0
BEGIN
    PRINT N'Preview only. Set @Apply = 1 to apply.';
    RETURN;
END;

/* ---------------- apply ---------------- */
BEGIN TRANSACTION;

IF @HasPrice = 0
BEGIN
    DECLARE @sqlPrice NVARCHAR(MAX) = N'ALTER TABLE dbo.AI_Billing_Settings ADD PricePerCredit DECIMAL(10,2) NOT NULL '
        + N'CONSTRAINT DF_AI_BS_Price DEFAULT (1.00) WITH VALUES;';
    EXEC sys.sp_executesql @sqlPrice;
    EXEC sys.sp_executesql N'UPDATE dbo.AI_Billing_Settings SET PricePerCredit = @P WHERE SettingsID = 1;', N'@P DECIMAL(10,2)', @P = @PricePerCredit;
END;
IF @HasMin = 0
BEGIN
    EXEC sys.sp_executesql N'ALTER TABLE dbo.AI_Billing_Settings ADD MinPurchaseCredits INT NOT NULL CONSTRAINT DF_AI_BS_MinBuy DEFAULT (10) WITH VALUES;';
    EXEC sys.sp_executesql N'UPDATE dbo.AI_Billing_Settings SET MinPurchaseCredits = @M WHERE SettingsID = 1;', N'@M INT', @M = @MinPurchase;
END;
IF @HasMax = 0
BEGIN
    EXEC sys.sp_executesql N'ALTER TABLE dbo.AI_Billing_Settings ADD MaxPurchaseCredits INT NOT NULL CONSTRAINT DF_AI_BS_MaxBuy DEFAULT (100000) WITH VALUES;';
    EXEC sys.sp_executesql N'UPDATE dbo.AI_Billing_Settings SET MaxPurchaseCredits = @M WHERE SettingsID = 1;', N'@M INT', @M = @MaxPurchase;
END;
IF OBJECT_ID(N'dbo.CK_AI_BS_Price', N'C') IS NULL
    EXEC sys.sp_executesql N'ALTER TABLE dbo.AI_Billing_Settings WITH CHECK ADD CONSTRAINT CK_AI_BS_Price CHECK (PricePerCredit > 0);';
IF OBJECT_ID(N'dbo.CK_AI_BS_Buy', N'C') IS NULL
    EXEC sys.sp_executesql N'ALTER TABLE dbo.AI_Billing_Settings WITH CHECK ADD CONSTRAINT CK_AI_BS_Buy CHECK (MinPurchaseCredits >= 1 AND MaxPurchaseCredits >= MinPurchaseCredits);';

-- free quota (immediate for this month) + column default
UPDATE dbo.AI_Billing_Settings
SET DefaultMonthlyFreeQuota = @FreeQuota, UpdatedAt = SYSDATETIME()
WHERE SettingsID = 1 AND DefaultMonthlyFreeQuota <> @FreeQuota;

IF ISNULL(@QuotaDefault, N'') NOT IN (N'((20))', N'(20)')
BEGIN
    DECLARE @dq SYSNAME = (
        SELECT TOP (1) dc.name FROM sys.default_constraints AS dc
        INNER JOIN sys.columns AS c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
        WHERE dc.parent_object_id = OBJECT_ID(N'dbo.AI_Billing_Settings') AND c.name = N'DefaultMonthlyFreeQuota');
    IF @dq IS NOT NULL
    BEGIN
        DECLARE @dropQ NVARCHAR(400) = N'ALTER TABLE dbo.AI_Billing_Settings DROP CONSTRAINT ' + QUOTENAME(@dq) + N';';
        EXEC sys.sp_executesql @dropQ;
    END;
    EXEC sys.sp_executesql N'ALTER TABLE dbo.AI_Billing_Settings ADD CONSTRAINT DF_AI_BS_Quota DEFAULT (20) FOR DefaultMonthlyFreeQuota;';
END;

-- action tiers
IF @TiersNeeded = 1
    UPDATE dbo.AI_Billing_Settings SET ToolWeightsJson = @Tiers, UpdatedAt = SYSDATETIME() WHERE SettingsID = 1;

-- new keys into an existing (possibly edited) tier map: ,"key":n pairs inserted before the closing brace
IF @TiersNeeded = 0 AND @MissingKeys IS NOT NULL
BEGIN
    DECLARE @Merged NVARCHAR(MAX) = LTRIM(RTRIM(@OldTiers));
    SET @Merged = STUFF(@Merged, DATALENGTH(@Merged) / 2 - CHARINDEX(N'}', REVERSE(@Merged)) + 1, 1, @MissingPairs + N'}');
    IF ISJSON(@Merged) <> 1 OR (COL_LENGTH(N'dbo.AI_Billing_Settings', N'ToolWeightsJson') <> -1
                                AND DATALENGTH(@Merged) > COL_LENGTH(N'dbo.AI_Billing_Settings', N'ToolWeightsJson'))
    BEGIN
        ROLLBACK TRANSACTION;
        RAISERROR(N'Could not add the new tier keys (invalid JSON or too long). Nothing was changed.', 16, 1);
        RETURN;
    END;
    UPDATE dbo.AI_Billing_Settings SET ToolWeightsJson = @Merged, UpdatedAt = SYSDATETIME() WHERE SettingsID = 1;
END;

IF ISNULL(@WeightsDefault, N'') NOT LIKE N'%"exam_routine_photo"%'
BEGIN
    DECLARE @dw SYSNAME = (
        SELECT TOP (1) dc.name FROM sys.default_constraints AS dc
        INNER JOIN sys.columns AS c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
        WHERE dc.parent_object_id = OBJECT_ID(N'dbo.AI_Billing_Settings') AND c.name = N'ToolWeightsJson');
    IF @dw IS NOT NULL
    BEGIN
        DECLARE @dropW NVARCHAR(400) = N'ALTER TABLE dbo.AI_Billing_Settings DROP CONSTRAINT ' + QUOTENAME(@dw) + N';';
        EXEC sys.sp_executesql @dropW;
    END;
    DECLARE @addW NVARCHAR(MAX) = N'ALTER TABLE dbo.AI_Billing_Settings ADD CONSTRAINT DF_AI_BS_Weights DEFAULT (N'''
        + REPLACE(@Tiers, N'''', N'''''') + N''') FOR ToolWeightsJson;';
    EXEC sys.sp_executesql @addW;
END;

IF @ClearModelWeights = 1
    UPDATE dbo.AI_Model SET TaskWeightsJson = NULL WHERE NULLIF(LTRIM(RTRIM(TaskWeightsJson)), N'') IS NOT NULL;

COMMIT TRANSACTION;

/* ---------------- result ---------------- */
SELECT SettingsID, DefaultMonthlyFreeQuota, ToolWeightsJson FROM dbo.AI_Billing_Settings WHERE SettingsID = 1;
EXEC sys.sp_executesql N'SELECT PricePerCredit, MinPurchaseCredits, MaxPurchaseCredits FROM dbo.AI_Billing_Settings WHERE SettingsID = 1;';
PRINT N'AI credits update applied.';
GO
