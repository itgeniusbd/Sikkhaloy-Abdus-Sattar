/*
  Hifz_Class_Config.sql - lets each school's Admin / Sub-Admin choose WHICH classes are Hifz classes
  Set them with the "Hifz Classes" button on /hifz/entry, /hifz/progress or /hifz/daily-report.

  Creates ONE table:
      dbo.Hifz_Class_Config (SchoolID, ClassID, UpdatedAtUtc, UpdatedByRegistrationID)   PK (SchoolID, ClassID)

  How the app uses it
      * School has 1 or more rows: ONLY those classes are Hifz classes. Hifz Daily Entry / Progress student search,
        the Daily Hifz Report class dropdown and the student-portal Hifz link (menu, dashboard marquee, More page)
        are limited to students of those classes.
      * School has 0 rows (or this script was never run): the old class-name detection is used, so nothing breaks.

  The app checks OBJECT_ID('dbo.Hifz_Class_Config') first, so it keeps working before this script is applied.
  Never drops tables or columns, never deletes rows. Safe to re-run.

  HOW TO USE (EduHybrid first, then live Edu - run it yourself in SSMS):
    1. Run as-is: @Apply = 0 -> READ-ONLY preview.
    2. Set @Apply = 1 and run again.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @Apply BIT = 0;   -- 0 = check only (default), 1 = create

PRINT '== Hifz_Class_Config ==';
IF OBJECT_ID(N'dbo.Hifz_Class_Config', N'U') IS NULL
    PRINT 'Table: missing';
ELSE
    PRINT 'Table: exists';

IF OBJECT_ID(N'dbo.Hifz_Class_Config', N'U') IS NOT NULL
BEGIN
    EXEC(N'
        SELECT SchoolID, COUNT(*) AS HifzClassCount
        FROM dbo.Hifz_Class_Config
        GROUP BY SchoolID
        ORDER BY SchoolID;
    ');
    IF @@ROWCOUNT = 0
        PRINT 'Rows: 0 (every school uses the default class-name detection)';
END

IF @Apply = 0
BEGIN
    PRINT 'Preview only. Set @Apply = 1 to create the table if it is missing.';
    RETURN;
END

IF OBJECT_ID(N'dbo.Hifz_Class_Config', N'U') IS NULL
BEGIN
    EXEC(N'
        CREATE TABLE dbo.Hifz_Class_Config
        (
            SchoolID                 INT       NOT NULL,
            ClassID                  INT       NOT NULL,
            UpdatedAtUtc             DATETIME2 NOT NULL
                CONSTRAINT DF_Hifz_Class_Config_UpdatedAtUtc DEFAULT (SYSUTCDATETIME()),
            UpdatedByRegistrationID  INT       NULL,
            CONSTRAINT PK_Hifz_Class_Config PRIMARY KEY (SchoolID, ClassID)
        );
        CREATE INDEX IX_Hifz_Class_Config_Class
            ON dbo.Hifz_Class_Config (ClassID, SchoolID);
    ');
    PRINT 'Created dbo.Hifz_Class_Config.';
END
ELSE
    PRINT 'dbo.Hifz_Class_Config already exists. No change.';
