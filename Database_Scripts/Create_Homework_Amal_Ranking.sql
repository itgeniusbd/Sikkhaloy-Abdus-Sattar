-- =============================================================================
-- Homework + Guardian Amal + Institute Daily Report + Ranking (server deploy)
-- Database: Education (same as EducationConnectionString / SyncApi)
-- Safe to re-run. SyncApi also creates these on first homework-amal API call.
--
-- After this: publish SyncApi + Hybrid Web (code has the UI/API).
-- Optional: Hybrid\Database\Hybrid_Pages_Register.sql for Sub-Admin page access.
-- Attendance marks use existing dbo.Attendance_Record — no extra SQL.
-- =============================================================================

SET NOCOUNT ON;

IF OBJECT_ID(N'dbo.Hybrid_Homework_Assignment', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hybrid_Homework_Assignment (
        AssignmentID int IDENTITY(1,1) NOT NULL,
        SchoolID int NOT NULL,
        EducationYearID int NOT NULL,
        ClassID int NOT NULL,
        SubjectID int NOT NULL,
        SectionID int NULL,
        ShiftID int NULL,
        GroupID int NULL,
        Title nvarchar(200) NOT NULL,
        Body nvarchar(max) NOT NULL CONSTRAINT DF_HybridHw_Body DEFAULT (N''),
        AssignDate date NOT NULL,
        CreatedByRegistrationID int NOT NULL CONSTRAINT DF_HybridHw_Reg DEFAULT (0),
        CreatedByName nvarchar(200) NOT NULL CONSTRAINT DF_HybridHw_By DEFAULT (N''),
        CreatedAt datetime NOT NULL CONSTRAINT DF_HybridHw_At DEFAULT (GETDATE()),
        CONSTRAINT PK_Hybrid_Homework_Assignment PRIMARY KEY (AssignmentID)
    );
    CREATE INDEX IX_Hybrid_Homework_SchoolDate
        ON dbo.Hybrid_Homework_Assignment (SchoolID, EducationYearID, AssignDate DESC);
    CREATE INDEX IX_Hybrid_Homework_Class
        ON dbo.Hybrid_Homework_Assignment (SchoolID, ClassID, AssignDate DESC);
    PRINT 'Created Hybrid_Homework_Assignment';
END
ELSE
    PRINT 'OK Hybrid_Homework_Assignment';
GO

IF OBJECT_ID(N'dbo.Hybrid_Homework_Done', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hybrid_Homework_Done (
        AssignmentID int NOT NULL,
        StudentID int NOT NULL,
        StudentClassID int NOT NULL CONSTRAINT DF_HybridHwDone_SC DEFAULT (0),
        IsDone bit NOT NULL CONSTRAINT DF_HybridHwDone_Done DEFAULT (1),
        Note nvarchar(200) NULL,
        SubmittedBy nvarchar(100) NOT NULL CONSTRAINT DF_HybridHwDone_By DEFAULT (N''),
        SubmittedAt datetime NOT NULL CONSTRAINT DF_HybridHwDone_At DEFAULT (GETDATE()),
        CONSTRAINT PK_Hybrid_Homework_Done PRIMARY KEY (AssignmentID, StudentID)
    );
    CREATE INDEX IX_Hybrid_Homework_Done_Student
        ON dbo.Hybrid_Homework_Done (StudentID, SubmittedAt DESC);
    PRINT 'Created Hybrid_Homework_Done';
END
ELSE
    PRINT 'OK Hybrid_Homework_Done';
GO

IF OBJECT_ID(N'dbo.Hybrid_Daily_Guardian_Amal', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hybrid_Daily_Guardian_Amal (
        LogID int IDENTITY(1,1) NOT NULL,
        SchoolID int NOT NULL,
        EducationYearID int NOT NULL,
        StudentID int NOT NULL,
        StudentClassID int NOT NULL CONSTRAINT DF_HybridAmal_SC DEFAULT (0),
        ClassID int NOT NULL CONSTRAINT DF_HybridAmal_Class DEFAULT (0),
        LogDate date NOT NULL,
        Fajr bit NOT NULL CONSTRAINT DF_HybridAmal_Fajr DEFAULT (0),
        Zuhr bit NOT NULL CONSTRAINT DF_HybridAmal_Zuhr DEFAULT (0),
        Asr bit NOT NULL CONSTRAINT DF_HybridAmal_Asr DEFAULT (0),
        Maghrib bit NOT NULL CONSTRAINT DF_HybridAmal_Maghrib DEFAULT (0),
        Isha bit NOT NULL CONSTRAINT DF_HybridAmal_Isha DEFAULT (0),
        AkhlaqScore tinyint NOT NULL CONSTRAINT DF_HybridAmal_Akhlaq DEFAULT (0),
        Note nvarchar(500) NULL,
        SubmittedBy nvarchar(100) NOT NULL CONSTRAINT DF_HybridAmal_By DEFAULT (N''),
        SubmittedAt datetime NOT NULL CONSTRAINT DF_HybridAmal_At DEFAULT (GETDATE()),
        CONSTRAINT PK_Hybrid_Daily_Guardian_Amal PRIMARY KEY (LogID),
        CONSTRAINT UQ_Hybrid_Daily_Guardian_Amal UNIQUE (SchoolID, StudentID, LogDate)
    );
    CREATE INDEX IX_Hybrid_Amal_SchoolDate
        ON dbo.Hybrid_Daily_Guardian_Amal (SchoolID, EducationYearID, LogDate DESC);
    CREATE INDEX IX_Hybrid_Amal_ClassDate
        ON dbo.Hybrid_Daily_Guardian_Amal (SchoolID, ClassID, LogDate DESC);
    PRINT 'Created Hybrid_Daily_Guardian_Amal';
END
ELSE
    PRINT 'OK Hybrid_Daily_Guardian_Amal';
GO

IF OBJECT_ID(N'dbo.Hybrid_Daily_Institute_Report', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hybrid_Daily_Institute_Report (
        ReportID int IDENTITY(1,1) NOT NULL,
        SchoolID int NOT NULL,
        EducationYearID int NOT NULL,
        StudentID int NOT NULL,
        StudentClassID int NOT NULL CONSTRAINT DF_HybridInst_SC DEFAULT (0),
        ClassID int NOT NULL,
        ReportDate date NOT NULL,
        StudyOk bit NOT NULL CONSTRAINT DF_HybridInst_Study DEFAULT (0),
        StudyScore tinyint NOT NULL CONSTRAINT DF_HybridInst_StudyScore DEFAULT (0),
        AkhlaqScore tinyint NOT NULL CONSTRAINT DF_HybridInst_Akhlaq DEFAULT (0),
        Note nvarchar(500) NULL,
        EnteredByRegistrationID int NOT NULL CONSTRAINT DF_HybridInst_Reg DEFAULT (0),
        EnteredByName nvarchar(200) NOT NULL CONSTRAINT DF_HybridInst_By DEFAULT (N''),
        EnteredAt datetime NOT NULL CONSTRAINT DF_HybridInst_At DEFAULT (GETDATE()),
        CONSTRAINT PK_Hybrid_Daily_Institute_Report PRIMARY KEY (ReportID),
        CONSTRAINT UQ_Hybrid_Daily_Institute_Report UNIQUE (SchoolID, StudentID, ReportDate)
    );
    CREATE INDEX IX_Hybrid_Inst_SchoolDate
        ON dbo.Hybrid_Daily_Institute_Report (SchoolID, EducationYearID, ReportDate DESC);
    CREATE INDEX IX_Hybrid_Inst_ClassDate
        ON dbo.Hybrid_Daily_Institute_Report (SchoolID, ClassID, ReportDate DESC);
    PRINT 'Created Hybrid_Daily_Institute_Report';
END
ELSE
    PRINT 'OK Hybrid_Daily_Institute_Report';
GO

-- Existing servers that already had Institute Report without StudyScore
IF OBJECT_ID(N'dbo.Hybrid_Daily_Institute_Report', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.Hybrid_Daily_Institute_Report', N'StudyScore') IS NULL
BEGIN
    ALTER TABLE dbo.Hybrid_Daily_Institute_Report
        ADD StudyScore tinyint NOT NULL
            CONSTRAINT DF_HybridInst_StudyScore_Add DEFAULT (0);
    PRINT 'Added Hybrid_Daily_Institute_Report.StudyScore';
END
GO

IF OBJECT_ID(N'dbo.Hybrid_Daily_Institute_Report', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.Hybrid_Daily_Institute_Report', N'StudyScore') IS NOT NULL
BEGIN
    UPDATE dbo.Hybrid_Daily_Institute_Report
    SET StudyScore = 4
    WHERE StudyOk = 1 AND ISNULL(StudyScore, 0) = 0;
    PRINT 'Backfilled StudyScore from StudyOk where needed';
END
GO

PRINT 'Homework / Amal / Ranking schema ready.';
GO
