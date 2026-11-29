/* =====================================================================================================================
   AI credits for ElevenLabs voice (Face kiosk voice + push voice).

   A school that uses the ElevenLabs voice pays with the SAME prepaid AI credits as the AI assistant (dbo.AI_School_Wallet.PaidBalance, recharged on the AI billing page).
   Every NEW ElevenLabs line (a cached line is free) deducts credits = characters x FaceVoice:ElevenLabs:CreditsPer1000Chars / 1000, and is written to dbo.AI_Credit_Ledger
   with EntryType 'VoiceConsume' (the AI margin report only sums 'Consume' / 'Refund', so it is not mixed into the LLM numbers).

   Adds (all idempotent, existing rows and values are never touched; running it twice is a no-op):
     dbo.AI_School_Wallet.VoiceCarryMilli   int NOT NULL DEFAULT 0   the part of a credit not deducted yet (1000 = one credit), so short lines are not rounded up each time
     dbo.AI_Credit_Ledger.VoiceKey          nvarchar(64) NULL        idempotency key of ONE ElevenLabs call (the same key is never charged twice)
     dbo.AI_Credit_Ledger.VoiceChars        int NULL                 characters sent to ElevenLabs
     dbo.AI_Credit_Ledger.VoiceSource       nvarchar(12) NULL        kiosk | push | test
     UX_AI_Credit_Ledger_VoiceKey           unique (SchoolID, VoiceKey) WHERE VoiceKey IS NOT NULL

   Needs AI_Agent_Tables.sql (dbo.AI_School_Wallet, dbo.AI_Credit_Ledger). Without this script ElevenLabs cannot be paid for, so the school's voice simply falls back to the normal
   voice (nothing breaks, nothing is charged).

   PREVIEW by default: @Apply = 0 prints what would be added and changes nothing. Set @Apply = 1 to run it.
   ===================================================================================================================== */
SET NOCOUNT ON;
DECLARE @Apply bit = 0;                   -- 0 = preview, 1 = apply

IF OBJECT_ID(N'dbo.AI_School_Wallet', N'U') IS NULL OR OBJECT_ID(N'dbo.AI_Credit_Ledger', N'U') IS NULL
BEGIN
    PRINT N'dbo.AI_School_Wallet / dbo.AI_Credit_Ledger are missing: run AI_Agent_Tables.sql first.';
    RETURN;
END

DECLARE @Cols TABLE (Tbl sysname, Name sysname, Def nvarchar(200));
INSERT INTO @Cols (Tbl, Name, Def) VALUES
    (N'AI_School_Wallet', N'VoiceCarryMilli', N'int NOT NULL CONSTRAINT DF_AI_SW_VoiceCarry DEFAULT (0)'),
    (N'AI_Credit_Ledger', N'VoiceKey',        N'nvarchar(64) NULL'),
    (N'AI_Credit_Ledger', N'VoiceChars',      N'int NULL'),
    (N'AI_Credit_Ledger', N'VoiceSource',     N'nvarchar(12) NULL');

DECLARE @Tbl sysname, @Name sysname, @Def nvarchar(200), @Sql nvarchar(max);
DECLARE c CURSOR LOCAL FAST_FORWARD FOR SELECT Tbl, Name, Def FROM @Cols;
OPEN c;
FETCH NEXT FROM c INTO @Tbl, @Name, @Def;
WHILE @@FETCH_STATUS = 0
BEGIN
    IF COL_LENGTH(N'dbo.' + @Tbl, @Name) IS NULL
    BEGIN
        SET @Sql = N'ALTER TABLE dbo.' + QUOTENAME(@Tbl) + N' ADD ' + QUOTENAME(@Name) + N' ' + @Def + N';';
        IF @Apply = 1
        BEGIN
            EXEC (@Sql);
            PRINT N'added  dbo.' + @Tbl + N'.' + @Name;
        END
        ELSE
            PRINT N'WOULD ADD  dbo.' + @Tbl + N'.' + @Name + N'   (set @Apply = 1 to run)';
    END
    ELSE
        PRINT N'exists dbo.' + @Tbl + N'.' + @Name;
    FETCH NEXT FROM c INTO @Tbl, @Name, @Def;
END
CLOSE c;
DEALLOCATE c;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_AI_Credit_Ledger_VoiceKey' AND object_id = OBJECT_ID(N'dbo.AI_Credit_Ledger'))
BEGIN
    IF @Apply = 1 AND COL_LENGTH(N'dbo.AI_Credit_Ledger', N'VoiceKey') IS NOT NULL
    BEGIN
        EXEC (N'CREATE UNIQUE INDEX UX_AI_Credit_Ledger_VoiceKey ON dbo.AI_Credit_Ledger (SchoolID, VoiceKey) WHERE VoiceKey IS NOT NULL;');
        PRINT N'added  index UX_AI_Credit_Ledger_VoiceKey';
    END
    ELSE
        PRINT N'WOULD ADD  index UX_AI_Credit_Ledger_VoiceKey   (set @Apply = 1 to run)';
END
ELSE
    PRINT N'exists index UX_AI_Credit_Ledger_VoiceKey';

IF @Apply = 0
    PRINT N'PREVIEW only - nothing was changed. Set @Apply = 1 and run again.';
