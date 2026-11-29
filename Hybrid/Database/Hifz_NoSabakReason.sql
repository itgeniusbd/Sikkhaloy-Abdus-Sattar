/*
  Hifz_NoSabakReason.sql - skip-reason columns on dbo.Hifz_Daily_Entry:

    NoSabakReason      - day without sabak (দেয়নি, নাই, সবিনা ছিলো, ছবকের পারা চলে)
    NoAmukhtaReason    - day without amukhta (same four reasons)
    NoTilawatReason    - day without tilawat (same four reasons)

  So those items can be saved with a reason, without writing a fake para row.
  Notes stays a separate free-text field.

  Safe to re-run: guarded by COL_LENGTH / constraint name.
  Never drops tables or columns, never deletes rows.
  Widening NoSabakReason to allow SabinaChilo may drop and recreate only
  the CHECK constraint CK_Hifz_Daily_Entry_NoSabakReason (no data is lost).

  CHECK constraints that name these columns are added via EXEC(...) so the
  batch still compiles when the columns do not exist yet (SQL Server compiles
  the whole batch; IF @Apply = 0 RETURN would not skip that compile step).

  RUN YOURSELF in SSMS on local EduHybrid first (then local Edu if you use it).
  Do not run this on live Edu.
    1. Run as-is: @Apply = 0 -> READ-ONLY preview.
    2. Set @Apply = 1 and run again.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @Apply BIT = 0;   -- 0 = check only (default), 1 = create / alter

PRINT '== Current state ==';
SELECT
    CAST(CASE WHEN OBJECT_ID(N'dbo.Hifz_Daily_Entry', N'U') IS NULL THEN 0 ELSE 1 END AS BIT) AS DailyEntryExists,
    CAST(CASE WHEN COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoSabakReason') IS NULL THEN 0 ELSE 1 END AS BIT) AS NoSabakReasonExists,
    CAST(CASE WHEN COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoAmukhtaReason') IS NULL THEN 0 ELSE 1 END AS BIT) AS NoAmukhtaReasonExists,
    CAST(CASE WHEN COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoTilawatReason') IS NULL THEN 0 ELSE 1 END AS BIT) AS NoTilawatReasonExists;

IF OBJECT_ID(N'dbo.Hifz_Daily_Entry', N'U') IS NULL
BEGIN
    PRINT 'dbo.Hifz_Daily_Entry is missing. Run Hifz_Tables.sql first.';
    RETURN;
END

IF @Apply = 0
BEGIN
    PRINT 'READ-ONLY: nothing changed. Set @Apply = 1 to add or widen the skip-reason columns.';
    RETURN;
END

BEGIN TRAN;

IF COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoSabakReason') IS NULL
BEGIN
    ALTER TABLE dbo.Hifz_Daily_Entry ADD
        NoSabakReason NVARCHAR(40) NULL;
    PRINT 'Added dbo.Hifz_Daily_Entry.NoSabakReason';
END
ELSE
    PRINT 'dbo.Hifz_Daily_Entry.NoSabakReason already exists.';

IF COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoAmukhtaReason') IS NULL
BEGIN
    ALTER TABLE dbo.Hifz_Daily_Entry ADD
        NoAmukhtaReason NVARCHAR(40) NULL;
    PRINT 'Added dbo.Hifz_Daily_Entry.NoAmukhtaReason';
END
ELSE
    PRINT 'dbo.Hifz_Daily_Entry.NoAmukhtaReason already exists.';

IF COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoTilawatReason') IS NULL
BEGIN
    ALTER TABLE dbo.Hifz_Daily_Entry ADD
        NoTilawatReason NVARCHAR(40) NULL;
    PRINT 'Added dbo.Hifz_Daily_Entry.NoTilawatReason';
END
ELSE
    PRINT 'dbo.Hifz_Daily_Entry.NoTilawatReason already exists.';

-- Widen NoSabakReason to include SabinaChilo (drop CHECK only, never rows).
IF EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_Hifz_Daily_Entry_NoSabakReason'
      AND parent_object_id = OBJECT_ID(N'dbo.Hifz_Daily_Entry')
)
BEGIN
    ALTER TABLE dbo.Hifz_Daily_Entry DROP CONSTRAINT CK_Hifz_Daily_Entry_NoSabakReason;
    PRINT 'Dropped CK_Hifz_Daily_Entry_NoSabakReason so SabinaChilo can be allowed.';
END

-- Dynamic SQL: CHECK names the columns, so a static ALTER would fail to compile
-- when the columns are still missing (even if this branch is not executed).
EXEC(N'ALTER TABLE dbo.Hifz_Daily_Entry ADD CONSTRAINT CK_Hifz_Daily_Entry_NoSabakReason
    CHECK (NoSabakReason IS NULL OR NoSabakReason IN (N''Deyni'', N''Nai'', N''SabinaChilo'', N''ParaChole''));');
PRINT 'Added CK_Hifz_Daily_Entry_NoSabakReason (Deyni, Nai, SabinaChilo, ParaChole)';

IF NOT EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_Hifz_Daily_Entry_NoAmukhtaReason'
      AND parent_object_id = OBJECT_ID(N'dbo.Hifz_Daily_Entry')
)
BEGIN
    EXEC(N'ALTER TABLE dbo.Hifz_Daily_Entry ADD CONSTRAINT CK_Hifz_Daily_Entry_NoAmukhtaReason
        CHECK (NoAmukhtaReason IS NULL OR NoAmukhtaReason IN (N''Deyni'', N''Nai'', N''SabinaChilo'', N''ParaChole''));');
    PRINT 'Added CK_Hifz_Daily_Entry_NoAmukhtaReason';
END

IF NOT EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_Hifz_Daily_Entry_NoTilawatReason'
      AND parent_object_id = OBJECT_ID(N'dbo.Hifz_Daily_Entry')
)
BEGIN
    EXEC(N'ALTER TABLE dbo.Hifz_Daily_Entry ADD CONSTRAINT CK_Hifz_Daily_Entry_NoTilawatReason
        CHECK (NoTilawatReason IS NULL OR NoTilawatReason IN (N''Deyni'', N''Nai'', N''SabinaChilo'', N''ParaChole''));');
    PRINT 'Added CK_Hifz_Daily_Entry_NoTilawatReason';
END

COMMIT;
PRINT 'Done.';

SELECT
    CAST(CASE WHEN COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoSabakReason') IS NULL THEN 0 ELSE 1 END AS BIT) AS NoSabakReasonExists,
    CAST(CASE WHEN COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoAmukhtaReason') IS NULL THEN 0 ELSE 1 END AS BIT) AS NoAmukhtaReasonExists,
    CAST(CASE WHEN COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoTilawatReason') IS NULL THEN 0 ELSE 1 END AS BIT) AS NoTilawatReasonExists;
