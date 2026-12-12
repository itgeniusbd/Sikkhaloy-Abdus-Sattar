/*
  Daily_Amal_Teacher_Class.sql - which classes each teacher may use in
  "Daily Evaluation Entry" (teacher portal /teacher/daily-amal).

    One row = one teacher may view / enter the daily evaluation of one class.
    No row for a teacher = that teacher sees no class at all (strict allow-list).
    Admin / Sub-Admin always see every class and manage this list from the
    "Teacher Class Access" button on the Daily Evaluation Entry page.

    Safe to re-run: creates the table / index only when missing.
    Never drops tables or columns, never deletes rows.

  RUN YOURSELF in SSMS on local EduHybrid first (then local Edu if you use it).
  Do not run this on live Edu.
    1. Run as-is: @Apply = 0 -> READ-ONLY preview.
    2. Set @Apply = 1 and run again.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @Apply BIT = 0;   -- 0 = check only (default), 1 = create

PRINT '== Daily_Amal_Teacher_Class ==';
IF OBJECT_ID(N'dbo.Daily_Amal_Teacher_Class', N'U') IS NULL
    PRINT 'Table: missing';
ELSE
    PRINT 'Table: exists';

IF OBJECT_ID(N'dbo.Daily_Amal_Teacher_Class', N'U') IS NOT NULL
BEGIN
    EXEC(N'
        SELECT SchoolID, COUNT(DISTINCT TeacherID) AS TeacherCount, COUNT(*) AS AssignmentCount
        FROM dbo.Daily_Amal_Teacher_Class
        GROUP BY SchoolID
        ORDER BY SchoolID;
    ');
    IF @@ROWCOUNT = 0
        PRINT 'Rows: 0';
END

IF @Apply = 0
BEGIN
    PRINT 'Preview only. Set @Apply = 1 to create the table if it is missing.';
    RETURN;
END

IF OBJECT_ID(N'dbo.Daily_Amal_Teacher_Class', N'U') IS NULL
BEGIN
    EXEC(N'
        CREATE TABLE dbo.Daily_Amal_Teacher_Class
        (
            SchoolID                INT NOT NULL,
            TeacherID               INT NOT NULL,
            ClassID                 INT NOT NULL,
            UpdatedByRegistrationID INT NULL,
            UpdatedAt               DATETIME2(0) NOT NULL
                CONSTRAINT DF_Daily_Amal_Teacher_Class_UpdatedAt DEFAULT (SYSUTCDATETIME()),
            CONSTRAINT PK_Daily_Amal_Teacher_Class PRIMARY KEY (SchoolID, TeacherID, ClassID)
        );
    ');
    PRINT 'Created dbo.Daily_Amal_Teacher_Class.';
END
ELSE
    PRINT 'dbo.Daily_Amal_Teacher_Class already exists. No change.';

IF OBJECT_ID(N'dbo.Daily_Amal_Teacher_Class', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Daily_Amal_Teacher_Class_Class'
                   AND object_id = OBJECT_ID(N'dbo.Daily_Amal_Teacher_Class'))
BEGIN
    EXEC(N'
        CREATE INDEX IX_Daily_Amal_Teacher_Class_Class
            ON dbo.Daily_Amal_Teacher_Class (SchoolID, ClassID);
    ');
    PRINT 'Created index IX_Daily_Amal_Teacher_Class_Class.';
END
