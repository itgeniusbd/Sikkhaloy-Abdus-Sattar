/*
  Hifz_Tables.sql - creates the Hifz module tables (opening balance, daily entry, sabak, sat sabak, revisions).

  Safe to re-run: every step is guarded by OBJECT_ID / COL_LENGTH / IF NOT EXISTS.
  It never drops tables, never deletes rows, and does not register menu pages
  (see Hifz_Pages_Register.sql for pages + default-hidden / assign).

  RUN ORDER (EduHybrid first, then live Edu — run it yourself in SSMS):
    1. This script, then Hifz_Pages_Register.sql.
    2. Run as-is: @Apply = 0 -> READ-ONLY preview.
    3. Set @Apply = 1 and run again.
    4. Publish the SyncApi / Web build that contains the Hifz module.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @Apply BIT = 0;   -- 0 = check only (default), 1 = create / alter

PRINT '== Current state ==';
SELECT
    CAST(CASE WHEN OBJECT_ID(N'dbo.Hifz_OpeningBalance', N'U') IS NULL THEN 0 ELSE 1 END AS BIT) AS OpeningBalanceExists,
    CAST(CASE WHEN OBJECT_ID(N'dbo.Hifz_OpeningPara', N'U') IS NULL THEN 0 ELSE 1 END AS BIT) AS OpeningParaExists,
    CAST(CASE WHEN OBJECT_ID(N'dbo.Hifz_Daily_Entry', N'U') IS NULL THEN 0 ELSE 1 END AS BIT) AS DailyEntryExists,
    CAST(CASE WHEN OBJECT_ID(N'dbo.Hifz_Sabak', N'U') IS NULL THEN 0 ELSE 1 END AS BIT) AS SabakExists,
    CAST(CASE WHEN OBJECT_ID(N'dbo.Hifz_SatSabak', N'U') IS NULL THEN 0 ELSE 1 END AS BIT) AS SatSabakExists,
    CAST(CASE WHEN OBJECT_ID(N'dbo.Hifz_SatSabak_Page', N'U') IS NULL THEN 0 ELSE 1 END AS BIT) AS SatSabakPageExists,
    CAST(CASE WHEN OBJECT_ID(N'dbo.Hifz_ParaRevision', N'U') IS NULL THEN 0 ELSE 1 END AS BIT) AS ParaRevisionExists;

IF @Apply = 0
BEGIN
    PRINT 'READ-ONLY: nothing changed. Set @Apply = 1 to create the tables.';
    RETURN;
END

BEGIN TRAN;

IF OBJECT_ID(N'dbo.Hifz_OpeningBalance', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hifz_OpeningBalance
    (
        OpeningID        INT IDENTITY(1, 1) NOT NULL
            CONSTRAINT PK_Hifz_OpeningBalance PRIMARY KEY CLUSTERED,
        SchoolID         INT           NOT NULL,
        EducationYearID  INT           NOT NULL,
        StudentID        INT           NOT NULL,
        CurrentPara      TINYINT       NULL,
        CurrentPage      TINYINT       NULL,
        CurrentLine      TINYINT       NULL,
        Notes            NVARCHAR(500) NULL,
        SetBy            NVARCHAR(256) NOT NULL
            CONSTRAINT DF_Hifz_OpeningBalance_SetBy DEFAULT (N''),
        SetAt            DATETIME2(0)  NOT NULL
            CONSTRAINT DF_Hifz_OpeningBalance_SetAt DEFAULT (SYSDATETIME()),
        UpdatedBy        NVARCHAR(256) NULL,
        UpdatedAt        DATETIME2(0)  NULL,
        CONSTRAINT UQ_Hifz_OpeningBalance UNIQUE (SchoolID, EducationYearID, StudentID)
    );
    CREATE INDEX IX_Hifz_OpeningBalance_Student
        ON dbo.Hifz_OpeningBalance (SchoolID, StudentID, EducationYearID);
    PRINT 'Created dbo.Hifz_OpeningBalance';
END

IF OBJECT_ID(N'dbo.Hifz_OpeningPara', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hifz_OpeningPara
    (
        OpeningParaID INT IDENTITY(1, 1) NOT NULL
            CONSTRAINT PK_Hifz_OpeningPara PRIMARY KEY CLUSTERED,
        OpeningID     INT     NOT NULL,
        ParaNo        TINYINT NOT NULL,
        CONSTRAINT UQ_Hifz_OpeningPara UNIQUE (OpeningID, ParaNo),
        CONSTRAINT FK_Hifz_OpeningPara_Balance
            FOREIGN KEY (OpeningID) REFERENCES dbo.Hifz_OpeningBalance (OpeningID)
    );
    PRINT 'Created dbo.Hifz_OpeningPara';
END

IF OBJECT_ID(N'dbo.Hifz_Daily_Entry', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hifz_Daily_Entry
    (
        HifzEntryID      INT IDENTITY(1, 1) NOT NULL
            CONSTRAINT PK_Hifz_Daily_Entry PRIMARY KEY CLUSTERED,
        SchoolID         INT           NOT NULL,
        EducationYearID  INT           NOT NULL,
        StudentID        INT           NOT NULL,
        StudentClassID   INT           NULL,
        ClassID          INT           NULL,
        EntryDate        DATE          NOT NULL,
        RegistrationID   INT           NOT NULL,
        Notes            NVARCHAR(500) NULL,
        InsertDate       DATETIME2(0)  NOT NULL
            CONSTRAINT DF_Hifz_Daily_Entry_Insert DEFAULT (SYSDATETIME()),
        UpdatedAt        DATETIME2(0)  NULL,
        CONSTRAINT UQ_Hifz_Daily_Entry UNIQUE (SchoolID, StudentID, EntryDate)
    );
    CREATE INDEX IX_Hifz_Daily_Entry_Month
        ON dbo.Hifz_Daily_Entry (SchoolID, EducationYearID, EntryDate, StudentID);
    PRINT 'Created dbo.Hifz_Daily_Entry';
END

IF OBJECT_ID(N'dbo.Hifz_Sabak', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hifz_Sabak
    (
        SabakID      INT IDENTITY(1, 1) NOT NULL
            CONSTRAINT PK_Hifz_Sabak PRIMARY KEY CLUSTERED,
        HifzEntryID  INT          NOT NULL,
        StartPara    TINYINT      NOT NULL,
        StartPage    TINYINT      NOT NULL,
        StartLine    TINYINT      NOT NULL,
        EndPara      TINYINT      NOT NULL,
        EndPage      TINYINT      NOT NULL,
        EndLine      TINYINT      NOT NULL,
        TotalLines   INT          NOT NULL,
        Quality      NVARCHAR(20) NOT NULL,
        CONSTRAINT UQ_Hifz_Sabak UNIQUE (HifzEntryID),
        CONSTRAINT FK_Hifz_Sabak_Entry
            FOREIGN KEY (HifzEntryID) REFERENCES dbo.Hifz_Daily_Entry (HifzEntryID),
        CONSTRAINT CK_Hifz_Sabak_Quality
            CHECK (Quality IN (N'Uttam', N'Madhyam', N'Punorabritti'))
    );
    PRINT 'Created dbo.Hifz_Sabak';
END

IF OBJECT_ID(N'dbo.Hifz_SatSabak', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hifz_SatSabak
    (
        SatSabakID   INT IDENTITY(1, 1) NOT NULL
            CONSTRAINT PK_Hifz_SatSabak PRIMARY KEY CLUSTERED,
        HifzEntryID  INT          NOT NULL,
        ParaNo       TINYINT      NOT NULL,
        Quality      NVARCHAR(20) NOT NULL,
        CONSTRAINT UQ_Hifz_SatSabak UNIQUE (HifzEntryID),
        CONSTRAINT FK_Hifz_SatSabak_Entry
            FOREIGN KEY (HifzEntryID) REFERENCES dbo.Hifz_Daily_Entry (HifzEntryID),
        CONSTRAINT CK_Hifz_SatSabak_Quality
            CHECK (Quality IN (N'Uttam', N'Madhyam', N'Punorabritti'))
    );
    PRINT 'Created dbo.Hifz_SatSabak';
END

IF OBJECT_ID(N'dbo.Hifz_SatSabak_Page', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hifz_SatSabak_Page
    (
        SatSabakPageID INT IDENTITY(1, 1) NOT NULL
            CONSTRAINT PK_Hifz_SatSabak_Page PRIMARY KEY CLUSTERED,
        SatSabakID     INT     NOT NULL,
        PageNo         TINYINT NOT NULL,
        CONSTRAINT UQ_Hifz_SatSabak_Page UNIQUE (SatSabakID, PageNo),
        CONSTRAINT FK_Hifz_SatSabak_Page_Head
            FOREIGN KEY (SatSabakID) REFERENCES dbo.Hifz_SatSabak (SatSabakID)
    );
    PRINT 'Created dbo.Hifz_SatSabak_Page';
END

IF OBJECT_ID(N'dbo.Hifz_ParaRevision', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hifz_ParaRevision
    (
        RevisionID   INT IDENTITY(1, 1) NOT NULL
            CONSTRAINT PK_Hifz_ParaRevision PRIMARY KEY CLUSTERED,
        HifzEntryID  INT          NOT NULL,
        Kind         NVARCHAR(20) NOT NULL,
        ParaNo       TINYINT      NOT NULL,
        Portion      NVARCHAR(20) NOT NULL
            CONSTRAINT DF_Hifz_ParaRevision_Portion DEFAULT (N'Full'),
        CONSTRAINT UQ_Hifz_ParaRevision UNIQUE (HifzEntryID, Kind, ParaNo),
        CONSTRAINT FK_Hifz_ParaRevision_Entry
            FOREIGN KEY (HifzEntryID) REFERENCES dbo.Hifz_Daily_Entry (HifzEntryID),
        CONSTRAINT CK_Hifz_ParaRevision_Kind
            CHECK (Kind IN (N'Amukhta', N'Tilawat', N'Sabina')),
        CONSTRAINT CK_Hifz_ParaRevision_Portion
            CHECK (Portion IN (N'Full', N'FirstHalf', N'SecondHalf'))
    );
    CREATE INDEX IX_Hifz_ParaRevision_Entry
        ON dbo.Hifz_ParaRevision (HifzEntryID, Kind);
    PRINT 'Created dbo.Hifz_ParaRevision';
END

COMMIT;
PRINT 'Hifz tables are ready.';
