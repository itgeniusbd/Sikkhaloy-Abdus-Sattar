/* =====================================================================================================================
   Face attendance: natural kiosk voice (Azure neural / ElevenLabs incl. a cloned voice / VoiceStudio) - per-school choice.

   Adds to dbo.Hybrid_Face_Setting (all optional; no column = the tablet keeps speaking with its own browser voice):
     VoiceProvider   nvarchar(20)  NULL   browser | azure | elevenlabs | voicestudio       (NULL = browser)
     VoiceId         nvarchar(100) NULL   azure: voice name (NULL = server default bn-BD-NabanitaNeural)
                                          elevenlabs: the voice id of this school's (cloned) voice
                                          voicestudio: the voice profile id (NULL = "default")
     VoiceConsent    bit           NOT NULL DEFAULT 0   the admin confirmed that the speaker of a cloned voice gave permission
     VoiceConsentBy  nvarchar(100) NULL   who confirmed
     VoiceConsentAt  datetime      NULL   when
     VoiceWarm       bit           NOT NULL DEFAULT 0   pre-generate "thank you, name" for everybody once, in the background

   IDEMPOTENT: every column is added only when it is missing, existing values are never touched, running it twice is a no-op.
   The API keys are NOT stored here: they live only in the SyncApi config (appsettings.Secrets.json / environment, section FaceVoice).
   The settings page works without this script for the browser voice; choosing a natural voice needs it ("run Face_Voice_Migration.sql").

   PREVIEW by default: @Apply = 0 prints what would be added and changes nothing. Set @Apply = 1 to run it.
   ===================================================================================================================== */
SET NOCOUNT ON;
DECLARE @Apply bit = 0;                   -- 0 = preview, 1 = apply

IF OBJECT_ID(N'dbo.Hybrid_Face_Setting', N'U') IS NULL
BEGIN
    PRINT N'dbo.Hybrid_Face_Setting is missing: run Face_Attendance_Migration.sql first.';
    RETURN;
END

DECLARE @Cols TABLE (Name sysname, Def nvarchar(200));
INSERT INTO @Cols (Name, Def) VALUES
    (N'VoiceProvider',  N'nvarchar(20) NULL'),
    (N'VoiceId',        N'nvarchar(100) NULL'),
    (N'VoiceConsent',   N'bit NOT NULL CONSTRAINT DF_Hybrid_Face_Setting_VoiceConsent DEFAULT (0)'),
    (N'VoiceConsentBy', N'nvarchar(100) NULL'),
    (N'VoiceConsentAt', N'datetime NULL'),
    (N'VoiceWarm',      N'bit NOT NULL CONSTRAINT DF_Hybrid_Face_Setting_VoiceWarm DEFAULT (0)');

DECLARE @Name sysname, @Def nvarchar(200), @Sql nvarchar(max);
DECLARE c CURSOR LOCAL FAST_FORWARD FOR SELECT Name, Def FROM @Cols;
OPEN c;
FETCH NEXT FROM c INTO @Name, @Def;
WHILE @@FETCH_STATUS = 0
BEGIN
    IF COL_LENGTH(N'dbo.Hybrid_Face_Setting', @Name) IS NULL
    BEGIN
        SET @Sql = N'ALTER TABLE dbo.Hybrid_Face_Setting ADD ' + QUOTENAME(@Name) + N' ' + @Def + N';';
        IF @Apply = 1
        BEGIN
            EXEC (@Sql);
            PRINT N'added  dbo.Hybrid_Face_Setting.' + @Name;
        END
        ELSE
            PRINT N'WOULD ADD  dbo.Hybrid_Face_Setting.' + @Name + N'   (set @Apply = 1 to run)';
    END
    ELSE
        PRINT N'exists dbo.Hybrid_Face_Setting.' + @Name;
    FETCH NEXT FROM c INTO @Name, @Def;
END
CLOSE c;
DEALLOCATE c;

-- the schools that already chose a natural voice (dynamic SQL: the columns may not exist yet in a preview run)
IF COL_LENGTH(N'dbo.Hybrid_Face_Setting', N'VoiceProvider') IS NOT NULL AND COL_LENGTH(N'dbo.Hybrid_Face_Setting', N'VoiceConsent') IS NOT NULL AND COL_LENGTH(N'dbo.Hybrid_Face_Setting', N'VoiceWarm') IS NOT NULL
    EXEC (N'SELECT SchoolID, ISNULL(VoiceProvider, N''browser'') AS VoiceProvider, VoiceId, VoiceConsent, VoiceWarm FROM dbo.Hybrid_Face_Setting WHERE VoiceProvider IS NOT NULL AND VoiceProvider <> N''browser''');