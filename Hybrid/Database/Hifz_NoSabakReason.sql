/*
  Hifz_NoSabakReason.sql - adds NoSabakReason to dbo.Hifz_Daily_Entry
  so a day without sabak can be saved with a reason (দেয়নি, নাই, ছবকের পারা চলে)
  without writing a fake 1-1-1 sabak row. Notes stays a separate free-text field.

  Safe to re-run: guarded by COL_LENGTH. Never drops columns, never deletes rows.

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
    CAST(CASE WHEN COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoSabakReason') IS NULL THEN 0 ELSE 1 END AS BIT) AS NoSabakReasonExists;

IF OBJECT_ID(N'dbo.Hifz_Daily_Entry', N'U') IS NULL
BEGIN
    PRINT 'dbo.Hifz_Daily_Entry is missing. Run Hifz_Tables.sql first.';
    RETURN;
END

IF @Apply = 0
BEGIN
    PRINT 'READ-ONLY: nothing changed. Set @Apply = 1 to add NoSabakReason.';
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

IF NOT EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_Hifz_Daily_Entry_NoSabakReason'
      AND parent_object_id = OBJECT_ID(N'dbo.Hifz_Daily_Entry')
)
BEGIN
    ALTER TABLE dbo.Hifz_Daily_Entry ADD CONSTRAINT CK_Hifz_Daily_Entry_NoSabakReason
        CHECK (NoSabakReason IS NULL OR NoSabakReason IN (N'Deyni', N'Nai', N'ParaChole'));
    PRINT 'Added CK_Hifz_Daily_Entry_NoSabakReason';
END

COMMIT;
PRINT 'Done.';

SELECT
    CAST(CASE WHEN COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoSabakReason') IS NULL THEN 0 ELSE 1 END AS BIT) AS NoSabakReasonExists;
