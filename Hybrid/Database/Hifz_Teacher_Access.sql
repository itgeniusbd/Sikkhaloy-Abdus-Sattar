/*
  Hifz_Teacher_Access.sql - allow-list of teachers who may use the Hifz module.

    When a school's main account has Hifz enabled (Hybrid_School_Link_Hidden /
    school-link assignment), this table says which teachers of that school
    can open Hifz entry and Hifz progress in the teacher portal.

    No row for a school = no teacher of that school can use Hifz
    (admins still can). The table is not created until @Apply = 1.

    Safe to re-run: creates the table only when it is missing.
    Never drops tables or columns, never deletes rows.

    Column names that may not exist yet are referenced only inside
    EXEC(N'...') so a preview batch still compiles.

  RUN YOURSELF in SSMS on local EduHybrid first (then local Edu if you use it).
  Do not run this on live Edu.
    1. Run as-is: @Apply = 0 -> READ-ONLY preview.
    2. Set @Apply = 1 and run again.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @Apply BIT = 0;   -- 0 = check only (default), 1 = create

PRINT '== Hybrid_Hifz_Teacher ==';
IF OBJECT_ID(N'dbo.Hybrid_Hifz_Teacher', N'U') IS NULL
    PRINT 'Table: missing';
ELSE
    PRINT 'Table: exists';

IF OBJECT_ID(N'dbo.Hybrid_Hifz_Teacher', N'U') IS NOT NULL
BEGIN
    EXEC(N'
        SELECT SchoolID, COUNT(*) AS TeacherCount
        FROM dbo.Hybrid_Hifz_Teacher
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

IF OBJECT_ID(N'dbo.Hybrid_Hifz_Teacher', N'U') IS NULL
BEGIN
    EXEC(N'
        CREATE TABLE dbo.Hybrid_Hifz_Teacher
        (
            SchoolID    INT NOT NULL,
            TeacherID   INT NOT NULL,
            AssignedBy  NVARCHAR(100) NULL,
            AssignedAt  DATETIME2 NOT NULL
                CONSTRAINT DF_Hybrid_Hifz_Teacher_AssignedAt DEFAULT (SYSDATETIME()),
            CONSTRAINT PK_Hybrid_Hifz_Teacher PRIMARY KEY (SchoolID, TeacherID)
        );
        CREATE INDEX IX_Hybrid_Hifz_Teacher_Teacher
            ON dbo.Hybrid_Hifz_Teacher (TeacherID, SchoolID);
    ');
    PRINT 'Created dbo.Hybrid_Hifz_Teacher.';
END
ELSE
    PRINT 'dbo.Hybrid_Hifz_Teacher already exists. No change.';
