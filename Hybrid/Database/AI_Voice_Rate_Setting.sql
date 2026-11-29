/* =====================================================================================================================
   ElevenLabs voice rate, editable in the Authority panel (/authority/ai-billing > Settings > Cost & margin).

   Until now the rate lived in the server file appsettings.Secrets.json (FaceVoice:ElevenLabs:CreditsPer1000Chars / LowCredits). This script adds the two settings to the
   existing single row of dbo.AI_Billing_Settings, so the platform owner changes them on the page. The SyncApi reads them (cached about 1 minute; saving on the page applies at once)
   and falls back to the server file, then to 75 / 100, when the columns are missing - so running this script is optional and an old database keeps working.

   Adds (idempotent, existing rows get the default, nothing else is touched; running it twice is a no-op):
     dbo.AI_Billing_Settings.VoiceCreditsPer1000   decimal(10,2) NOT NULL DEFAULT 75    AI credits a school pays for 1000 characters of NEW ElevenLabs text
                                                                                       (1 credit = 1 Tk by default; ElevenLabs costs about 37 Tk per 1000 characters, 75 = about 2x)
     dbo.AI_Billing_Settings.VoiceLowCredits       int           NOT NULL DEFAULT 100   the school's Face / Push pages warn "credits low" below this balance

   Needs AI_Agent_Tables.sql (dbo.AI_Billing_Settings).
   PREVIEW by default: @Apply = 0 prints what would be added and changes nothing. Set @Apply = 1 to run it.
   ===================================================================================================================== */
SET NOCOUNT ON;
DECLARE @Apply bit = 0;                   -- 0 = preview, 1 = apply

IF OBJECT_ID(N'dbo.AI_Billing_Settings', N'U') IS NULL
BEGIN
    PRINT N'dbo.AI_Billing_Settings is missing: run AI_Agent_Tables.sql first.';
    RETURN;
END

DECLARE @Cols TABLE (Name sysname, Def nvarchar(200));
INSERT INTO @Cols (Name, Def) VALUES
    (N'VoiceCreditsPer1000', N'decimal(10,2) NOT NULL CONSTRAINT DF_AI_BS_VoiceRate DEFAULT (75)'),
    (N'VoiceLowCredits',     N'int NOT NULL CONSTRAINT DF_AI_BS_VoiceLow DEFAULT (100)');

DECLARE @Name sysname, @Def nvarchar(200), @Sql nvarchar(max);
DECLARE c CURSOR LOCAL FAST_FORWARD FOR SELECT Name, Def FROM @Cols;
OPEN c;
FETCH NEXT FROM c INTO @Name, @Def;
WHILE @@FETCH_STATUS = 0
BEGIN
    IF COL_LENGTH(N'dbo.AI_Billing_Settings', @Name) IS NULL
    BEGIN
        SET @Sql = N'ALTER TABLE dbo.AI_Billing_Settings ADD ' + QUOTENAME(@Name) + N' ' + @Def + N';';
        IF @Apply = 1
        BEGIN
            EXEC (@Sql);
            PRINT N'added  dbo.AI_Billing_Settings.' + @Name;
        END
        ELSE
            PRINT N'WOULD ADD  dbo.AI_Billing_Settings.' + @Name + N'   (set @Apply = 1 to run)';
    END
    ELSE
        PRINT N'exists dbo.AI_Billing_Settings.' + @Name;
    FETCH NEXT FROM c INTO @Name, @Def;
END
CLOSE c;
DEALLOCATE c;

IF @Apply = 0
    PRINT N'PREVIEW only: nothing was changed. Set @Apply = 1 and run again to apply.';
