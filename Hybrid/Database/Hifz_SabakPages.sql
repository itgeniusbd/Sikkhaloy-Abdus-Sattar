/*
  Hifz_SabakPages.sql - adds dbo.Hifz_Sabak_Page so a day's sabak can store
  individual pages of one para with a portion (Full, FirstHalf, SecondHalf).
  Non-contiguous pages and half pages cannot be represented by Start/End alone.
  Existing Hifz_Sabak start/end/TotalLines columns are kept and still filled
  as a derived range + accurate TotalLines (পূর্ণ=20, প্রথম=1–10, দ্বিতীয়=11–20).

  Safe to re-run: guarded by OBJECT_ID. Never drops tables, never deletes rows.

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
    CAST(CASE WHEN OBJECT_ID(N'dbo.Hifz_Sabak', N'U') IS NULL THEN 0 ELSE 1 END AS BIT) AS SabakExists,
    CAST(CASE WHEN OBJECT_ID(N'dbo.Hifz_Sabak_Page', N'U') IS NULL THEN 0 ELSE 1 END AS BIT) AS SabakPageExists;

IF OBJECT_ID(N'dbo.Hifz_Sabak', N'U') IS NULL
BEGIN
    PRINT 'dbo.Hifz_Sabak is missing. Run Hifz_Tables.sql first.';
    RETURN;
END

IF @Apply = 0
BEGIN
    PRINT 'READ-ONLY: nothing changed. Set @Apply = 1 to add dbo.Hifz_Sabak_Page.';
    RETURN;
END

BEGIN TRAN;

IF OBJECT_ID(N'dbo.Hifz_Sabak_Page', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hifz_Sabak_Page
    (
        SabakPageID INT IDENTITY(1, 1) NOT NULL
            CONSTRAINT PK_Hifz_Sabak_Page PRIMARY KEY CLUSTERED,
        SabakID     INT          NOT NULL,
        PageNo      TINYINT      NOT NULL,
        Portion     NVARCHAR(20) NOT NULL
            CONSTRAINT DF_Hifz_Sabak_Page_Portion DEFAULT (N'Full'),
        CONSTRAINT UQ_Hifz_Sabak_Page UNIQUE (SabakID, PageNo),
        CONSTRAINT FK_Hifz_Sabak_Page_Head
            FOREIGN KEY (SabakID) REFERENCES dbo.Hifz_Sabak (SabakID),
        CONSTRAINT CK_Hifz_Sabak_Page_PageNo
            CHECK (PageNo BETWEEN 1 AND 20),
        CONSTRAINT CK_Hifz_Sabak_Page_Portion
            CHECK (Portion IN (N'Full', N'FirstHalf', N'SecondHalf'))
    );
    CREATE INDEX IX_Hifz_Sabak_Page_Sabak
        ON dbo.Hifz_Sabak_Page (SabakID, PageNo);
    PRINT 'Created dbo.Hifz_Sabak_Page';
END
ELSE
    PRINT 'dbo.Hifz_Sabak_Page already exists.';

COMMIT;
PRINT 'Done.';

SELECT
    CAST(CASE WHEN OBJECT_ID(N'dbo.Hifz_Sabak_Page', N'U') IS NULL THEN 0 ELSE 1 END AS BIT) AS SabakPageExists;
