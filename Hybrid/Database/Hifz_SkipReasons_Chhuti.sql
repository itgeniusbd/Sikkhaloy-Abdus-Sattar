/*
  Hifz_SkipReasons_Chhuti.sql - extend daily skip reasons and add sat-sabak skip:

    Adds Chhuti (on leave / ছুটিতে) and Anuposthit (absent / অনুপস্থিত)
    to the allowed values of:
      NoSabakReason, NoAmukhtaReason, NoTilawatReason
    and adds:
      NoSatReason - day without sat sabak (same six reasons)

    The existing four reasons stay: Deyni, Nai, SabinaChilo, ParaChole.
    Notes stays a separate free-text field.

    Safe to re-run: guarded by COL_LENGTH / constraint name.
    Never drops tables or columns, never deletes rows.
    Widening the CHECKs may drop and recreate only
    CK_Hifz_Daily_Entry_NoSabakReason, CK_Hifz_Daily_Entry_NoAmukhtaReason,
    CK_Hifz_Daily_Entry_NoTilawatReason, and CK_Hifz_Daily_Entry_NoSatReason
    (no data is lost).

    CHECK constraints that name these columns are added via EXEC(...) so the
    batch still compiles when a column does not exist yet (SQL Server compiles
    the whole batch; IF @Apply = 0 RETURN would not skip that compile step).

  RUN YOURSELF in SSMS on local EduHybrid first (then local Edu if you use it).
  Do not run this on live Edu.
    1. Run as-is: @Apply = 0 -> READ-ONLY preview.
    2. Set @Apply = 1 and run again.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @Apply BIT = 0;   -- 0 = check only (default), 1 = create / alter
DECLARE @Allowed NVARCHAR(200) = N'Deyni, Nai, SabinaChilo, ParaChole, Chhuti, Anuposthit';

IF OBJECT_ID(N'dbo.Hifz_Daily_Entry', N'U') IS NULL
BEGIN
    PRINT 'dbo.Hifz_Daily_Entry is missing. Run Hifz_Tables.sql first.';
    RETURN;
END

PRINT '== Column lengths (bytes; NULL means the column is missing) ==';
SELECT
    COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoSabakReason') AS NoSabakReason,
    COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoAmukhtaReason') AS NoAmukhtaReason,
    COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoTilawatReason') AS NoTilawatReason,
    COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoSatReason') AS NoSatReason;

PRINT '== Current CHECK definition text ==';
SELECT c.name AS ConstraintName, c.definition AS DefinitionText
FROM sys.check_constraints AS c
WHERE c.parent_object_id = OBJECT_ID(N'dbo.Hifz_Daily_Entry')
  AND c.name IN (
        N'CK_Hifz_Daily_Entry_NoSabakReason',
        N'CK_Hifz_Daily_Entry_NoAmukhtaReason',
        N'CK_Hifz_Daily_Entry_NoTilawatReason',
        N'CK_Hifz_Daily_Entry_NoSatReason'
      )
ORDER BY c.name;

IF NOT EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE parent_object_id = OBJECT_ID(N'dbo.Hifz_Daily_Entry')
      AND name IN (
            N'CK_Hifz_Daily_Entry_NoSabakReason',
            N'CK_Hifz_Daily_Entry_NoAmukhtaReason',
            N'CK_Hifz_Daily_Entry_NoTilawatReason',
            N'CK_Hifz_Daily_Entry_NoSatReason'
          )
)
    PRINT 'No skip-reason CHECK constraints found.';

PRINT '== Rows whose current reason would fail the new six-value list ==';
PRINT 'Allowed: ' + @Allowed;
DECLARE @InvSql nvarchar(max) = N'
DECLARE @NoSabakInvalid INT = 0, @NoAmukhtaInvalid INT = 0, @NoTilawatInvalid INT = 0, @NoSatInvalid INT = 0;
';
IF COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoSabakReason') IS NOT NULL
    SET @InvSql += N'SELECT @NoSabakInvalid = COUNT(*) FROM dbo.Hifz_Daily_Entry WHERE NoSabakReason IS NOT NULL AND NoSabakReason NOT IN (N''Deyni'', N''Nai'', N''SabinaChilo'', N''ParaChole'', N''Chhuti'', N''Anuposthit'');
';
IF COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoAmukhtaReason') IS NOT NULL
    SET @InvSql += N'SELECT @NoAmukhtaInvalid = COUNT(*) FROM dbo.Hifz_Daily_Entry WHERE NoAmukhtaReason IS NOT NULL AND NoAmukhtaReason NOT IN (N''Deyni'', N''Nai'', N''SabinaChilo'', N''ParaChole'', N''Chhuti'', N''Anuposthit'');
';
IF COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoTilawatReason') IS NOT NULL
    SET @InvSql += N'SELECT @NoTilawatInvalid = COUNT(*) FROM dbo.Hifz_Daily_Entry WHERE NoTilawatReason IS NOT NULL AND NoTilawatReason NOT IN (N''Deyni'', N''Nai'', N''SabinaChilo'', N''ParaChole'', N''Chhuti'', N''Anuposthit'');
';
IF COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoSatReason') IS NOT NULL
    SET @InvSql += N'SELECT @NoSatInvalid = COUNT(*) FROM dbo.Hifz_Daily_Entry WHERE NoSatReason IS NOT NULL AND NoSatReason NOT IN (N''Deyni'', N''Nai'', N''SabinaChilo'', N''ParaChole'', N''Chhuti'', N''Anuposthit'');
';
SET @InvSql += N'SELECT @NoSabakInvalid AS NoSabakInvalid, @NoAmukhtaInvalid AS NoAmukhtaInvalid, @NoTilawatInvalid AS NoTilawatInvalid, @NoSatInvalid AS NoSatInvalid;';
EXEC(@InvSql);

IF @Apply = 0
BEGIN
    PRINT 'READ-ONLY: nothing changed. Set @Apply = 1 to add NoSatReason and widen the CHECKs.';
    RETURN;
END

IF COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoSabakReason') IS NULL
    OR COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoAmukhtaReason') IS NULL
    OR COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoTilawatReason') IS NULL
BEGIN
    PRINT 'The original skip-reason columns are missing. Run Hifz_NoSabakReason.sql first, then re-run this script.';
    RETURN;
END

BEGIN TRAN;

IF COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoSatReason') IS NULL
BEGIN
    ALTER TABLE dbo.Hifz_Daily_Entry ADD
        NoSatReason NVARCHAR(40) NULL;
    PRINT 'Added dbo.Hifz_Daily_Entry.NoSatReason';
END
ELSE
    PRINT 'dbo.Hifz_Daily_Entry.NoSatReason already exists.';

-- Drop CHECKs only (never columns, never rows) so the six-value list can be applied.
IF EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_Hifz_Daily_Entry_NoSabakReason'
      AND parent_object_id = OBJECT_ID(N'dbo.Hifz_Daily_Entry')
)
BEGIN
    ALTER TABLE dbo.Hifz_Daily_Entry DROP CONSTRAINT CK_Hifz_Daily_Entry_NoSabakReason;
    PRINT 'Dropped CK_Hifz_Daily_Entry_NoSabakReason';
END

IF EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_Hifz_Daily_Entry_NoAmukhtaReason'
      AND parent_object_id = OBJECT_ID(N'dbo.Hifz_Daily_Entry')
)
BEGIN
    ALTER TABLE dbo.Hifz_Daily_Entry DROP CONSTRAINT CK_Hifz_Daily_Entry_NoAmukhtaReason;
    PRINT 'Dropped CK_Hifz_Daily_Entry_NoAmukhtaReason';
END

IF EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_Hifz_Daily_Entry_NoTilawatReason'
      AND parent_object_id = OBJECT_ID(N'dbo.Hifz_Daily_Entry')
)
BEGIN
    ALTER TABLE dbo.Hifz_Daily_Entry DROP CONSTRAINT CK_Hifz_Daily_Entry_NoTilawatReason;
    PRINT 'Dropped CK_Hifz_Daily_Entry_NoTilawatReason';
END

IF EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_Hifz_Daily_Entry_NoSatReason'
      AND parent_object_id = OBJECT_ID(N'dbo.Hifz_Daily_Entry')
)
BEGIN
    ALTER TABLE dbo.Hifz_Daily_Entry DROP CONSTRAINT CK_Hifz_Daily_Entry_NoSatReason;
    PRINT 'Dropped CK_Hifz_Daily_Entry_NoSatReason';
END

-- Dynamic SQL: CHECK names the columns, so a static ALTER would fail to compile
-- when a column is still missing (even if this branch is not executed).
EXEC(N'ALTER TABLE dbo.Hifz_Daily_Entry ADD CONSTRAINT CK_Hifz_Daily_Entry_NoSabakReason
    CHECK (NoSabakReason IS NULL OR NoSabakReason IN (N''Deyni'', N''Nai'', N''SabinaChilo'', N''ParaChole'', N''Chhuti'', N''Anuposthit''));');
PRINT 'Added CK_Hifz_Daily_Entry_NoSabakReason (Deyni, Nai, SabinaChilo, ParaChole, Chhuti, Anuposthit)';

EXEC(N'ALTER TABLE dbo.Hifz_Daily_Entry ADD CONSTRAINT CK_Hifz_Daily_Entry_NoAmukhtaReason
    CHECK (NoAmukhtaReason IS NULL OR NoAmukhtaReason IN (N''Deyni'', N''Nai'', N''SabinaChilo'', N''ParaChole'', N''Chhuti'', N''Anuposthit''));');
PRINT 'Added CK_Hifz_Daily_Entry_NoAmukhtaReason (Deyni, Nai, SabinaChilo, ParaChole, Chhuti, Anuposthit)';

EXEC(N'ALTER TABLE dbo.Hifz_Daily_Entry ADD CONSTRAINT CK_Hifz_Daily_Entry_NoTilawatReason
    CHECK (NoTilawatReason IS NULL OR NoTilawatReason IN (N''Deyni'', N''Nai'', N''SabinaChilo'', N''ParaChole'', N''Chhuti'', N''Anuposthit''));');
PRINT 'Added CK_Hifz_Daily_Entry_NoTilawatReason (Deyni, Nai, SabinaChilo, ParaChole, Chhuti, Anuposthit)';

EXEC(N'ALTER TABLE dbo.Hifz_Daily_Entry ADD CONSTRAINT CK_Hifz_Daily_Entry_NoSatReason
    CHECK (NoSatReason IS NULL OR NoSatReason IN (N''Deyni'', N''Nai'', N''SabinaChilo'', N''ParaChole'', N''Chhuti'', N''Anuposthit''));');
PRINT 'Added CK_Hifz_Daily_Entry_NoSatReason (Deyni, Nai, SabinaChilo, ParaChole, Chhuti, Anuposthit)';

COMMIT;
PRINT 'Done.';

PRINT '== State after apply ==';
SELECT
    CAST(CASE WHEN COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoSabakReason') IS NULL THEN 0 ELSE 1 END AS BIT) AS NoSabakReasonExists,
    CAST(CASE WHEN COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoAmukhtaReason') IS NULL THEN 0 ELSE 1 END AS BIT) AS NoAmukhtaReasonExists,
    CAST(CASE WHEN COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoTilawatReason') IS NULL THEN 0 ELSE 1 END AS BIT) AS NoTilawatReasonExists,
    CAST(CASE WHEN COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoSatReason') IS NULL THEN 0 ELSE 1 END AS BIT) AS NoSatReasonExists;

SELECT c.name AS ConstraintName, c.definition AS DefinitionText
FROM sys.check_constraints AS c
WHERE c.parent_object_id = OBJECT_ID(N'dbo.Hifz_Daily_Entry')
  AND c.name IN (
        N'CK_Hifz_Daily_Entry_NoSabakReason',
        N'CK_Hifz_Daily_Entry_NoAmukhtaReason',
        N'CK_Hifz_Daily_Entry_NoTilawatReason',
        N'CK_Hifz_Daily_Entry_NoSatReason'
      )
ORDER BY c.name;
