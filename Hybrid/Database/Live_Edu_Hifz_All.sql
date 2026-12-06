/*
  Live_Edu_Hifz_All.sql
  লাইভ ডাটাবেজ: Edu (LOOPS-IT-VM-1). নিজে SSMS-এ চালাবেন। এই ফাইল এখানে চালানো হয়নি।

  origin/main-এর পরে লোকাল main-এ যা আছে (c7ab8a9 পর্যন্ত), তার মধ্যে সার্ভারে SQL লাগে
  শুধু হিফজ মডিউলের। নিচেরগুলোর কোনোটারই SQL লাগে না:
    - কর্মচারী মাসিক হাজিরা (0dc4029)
    - শিক্ষক/শিক্ষার্থী হাজিরা ক্যালেন্ডার ও হোমওয়ার্ক রিস্টাইল (db87097)
    - টিচার প্রোফাইলে হিফজ 403 ফিক্স (11a9e81) — শুধু SyncApi কোড
    - ড্যাশবোর্ডে একটা «হিফজ রিপোর্ট» বাটন (f0fd9c4)
    - বাল্ক/দৈনিক রিপোর্ট বাদ (c7ab8a9)

  এই ফাইলে আগের ছয়টা স্ক্রিপ্ট হুবহু আছে, শুধু ক্রম আর GO দিয়ে আলাদা করা।
  প্রতিটা সেকশনে Apply বন্ধ রাখা আছে, তাই যেমন আছে চালালে কিছু লেখা হবে না।

  কীভাবে চালাবেন:
    1. লাইভ Edu-র ব্যাকআপ নিন।
    2. ফাইলটা যেমন আছে পুরোটা Execute করুন। ছয়টা সেকশনই শুধু প্রিভিউ দেখাবে।
    3. ফাইলে Apply-এর যে ছয়টা DECLARE আছে, সবকটাতে 0-এর জায়গায় 1 বসিয়ে
       আবার পুরো ফাইল Execute করুন।
    4. সেকশনের ভিতরের পুরনো নোটে «Do not run this on live Edu» লেখা আছে।
       সেটা আগে লোকাল টেস্টের সময় লেখা। এই একত্র ফাইলটাই লাইভের জন্য।

  ক্রম:
    1. Hifz_Tables.sql              হিফজ টেবিল
    2. Hifz_Pages_Register.sql      /hifz/entry, /hifz/progress পেজ + ডিফল্ট হাইড
    3. Hifz_SabakPages.sql          dbo.Hifz_Sabak_Page
    4. Hifz_NoSabakReason.sql       NoSabak / NoAmukhta / NoTilawat
    5. Hifz_SkipReasons_Chhuti.sql  ছুটি, অনুপস্থিত + NoSatReason
    6. Hifz_Teacher_Access.sql      dbo.Hybrid_Hifz_Teacher (খালি টেবিল)

  এই ফাইলে কোন স্কুলের হিফজ অন করা নেই, কোন টিচারের টিকও নেই।
  পেজ রেজিস্টারের পর Authority > School links থেকে স্কুল অন করতে হবে,
  তারপর সেই স্কুলের /hifz/settings থেকে টিচার সিলেক্ট করতে হবে।
  PageURL বানাবে: https://hybrid.sikkhaloy.com/hifz/entry এবং /hifz/progress

  টেবিল ড্রপ করে না, রো ডিলিট করে না। বারবার চালানো নিরাপদ।
*/


/* ========== Hifz_Tables.sql ========== */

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

GO

/* ========== Hifz_Pages_Register.sql ========== */

/*
  Hifz_Pages_Register.sql - registers the Hifz module sidebar pages and makes them DEFAULT-HIDDEN
  for every school until the Authority assigns the module (Authority > School links, /authority/school-links).

  Pages (new category "Hifz", no sub category):
      /hifz/entry      Daily Entry
      /hifz/progress   Progress & Reports

  Also creates (if missing):
      dbo.Hybrid_Link_DefaultHidden  (LinkID) = this Link_Pages row is hidden unless the school has a Shown row.
      dbo.Hybrid_School_Link_Shown   (SchoolID, LinkID) = Authority assigned / showed a default-hidden link.

  Unassign does not delete Hifz entry data — it only hides the menu, profile tab, guardian view and API.

  The same routes are listed in HybridMenuRoutes.HybridOnlyPages (MenuContracts.cs) — keep both in step.

  RUN ORDER: Hifz_Tables.sql first, then this script (EduHybrid first, then live Edu — run it yourself in SSMS).
  HOW TO USE:
    1. Run as-is: @Apply = 0 -> READ-ONLY preview.
    2. Set @Apply = 1 and run again. Safe to re-run (IF NOT EXISTS / PageURL already ending with the route).
    3. It writes nothing to dbo.Link_Users (no Sub-Admin gets the pages by default).
       Grant them in Basic Settings > Sub-Admin Management > Manage Page Access after you assign the module.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @Apply BIT = 0;
DECLARE @HybridBaseUrl NVARCHAR(64) = N'https://hybrid.sikkhaloy.com';
DECLARE @CategoryName NVARCHAR(128) = N'Hifz';

SET @HybridBaseUrl = LTRIM(RTRIM(ISNULL(@HybridBaseUrl, N'')));
WHILE RIGHT(@HybridBaseUrl, 1) = N'/' SET @HybridBaseUrl = LEFT(@HybridBaseUrl, LEN(@HybridBaseUrl) - 1);

DECLARE @Pages TABLE (
    Seq INT NOT NULL PRIMARY KEY,
    Route NVARCHAR(100) NOT NULL,
    PageTitle NVARCHAR(128) NOT NULL
);
INSERT INTO @Pages (Seq, Route, PageTitle)
VALUES (1, N'/hifz/entry',    N'Daily Entry'),
       (2, N'/hifz/progress', N'Progress & Reports');

PRINT '== Current state ==';
SELECT
    CAST(CASE WHEN OBJECT_ID(N'dbo.Hybrid_Link_DefaultHidden', N'U') IS NULL THEN 0 ELSE 1 END AS BIT) AS DefaultHiddenExists,
    CAST(CASE WHEN OBJECT_ID(N'dbo.Hybrid_School_Link_Shown', N'U') IS NULL THEN 0 ELSE 1 END AS BIT) AS ShownExists,
    (SELECT TOP (1) LinkCategoryID FROM dbo.Link_Category WHERE LTRIM(RTRIM(Category)) = @CategoryName) AS HifzCategoryID;

PRINT '== Pages this script registers (Registered = 1: already there) ==';
IF OBJECT_ID(N'dbo.Hybrid_Link_DefaultHidden', N'U') IS NOT NULL
    SELECT p.Seq, p.Route, p.PageTitle,
           CAST(CASE WHEN existing.LinkID IS NULL THEN 0 ELSE 1 END AS BIT) AS Registered,
           existing.LinkID,
           CAST(CASE WHEN d.LinkID IS NULL THEN 0 ELSE 1 END AS BIT) AS DefaultHidden
    FROM @Pages AS p
    OUTER APPLY (
        SELECT TOP (1) x.LinkID
        FROM dbo.Link_Pages AS x
        WHERE LTRIM(RTRIM(x.PageURL)) = p.Route
           OR LTRIM(RTRIM(x.PageURL)) LIKE N'%' + p.Route
        ORDER BY x.LinkID
    ) AS existing
    LEFT JOIN dbo.Hybrid_Link_DefaultHidden AS d ON d.LinkID = existing.LinkID;
ELSE
    SELECT p.Seq, p.Route, p.PageTitle,
           CAST(CASE WHEN existing.LinkID IS NULL THEN 0 ELSE 1 END AS BIT) AS Registered,
           existing.LinkID,
           CAST(0 AS BIT) AS DefaultHidden
    FROM @Pages AS p
    OUTER APPLY (
        SELECT TOP (1) x.LinkID
        FROM dbo.Link_Pages AS x
        WHERE LTRIM(RTRIM(x.PageURL)) = p.Route
           OR LTRIM(RTRIM(x.PageURL)) LIKE N'%' + p.Route
        ORDER BY x.LinkID
    ) AS existing;

IF @Apply = 0
BEGIN
    PRINT 'READ-ONLY: nothing changed. Set @Apply = 1 to register the pages and default-hide them.';
    RETURN;
END

BEGIN TRAN;

IF OBJECT_ID(N'dbo.Hybrid_Link_DefaultHidden', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hybrid_Link_DefaultHidden
    (
        LinkID INT NOT NULL
            CONSTRAINT PK_Hybrid_Link_DefaultHidden PRIMARY KEY CLUSTERED
    );
    PRINT 'Created dbo.Hybrid_Link_DefaultHidden';
END

IF OBJECT_ID(N'dbo.Hybrid_School_Link_Shown', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hybrid_School_Link_Shown
    (
        SchoolID INT           NOT NULL,
        LinkID   INT           NOT NULL,
        ShownBy  NVARCHAR(256) NOT NULL
            CONSTRAINT DF_Hybrid_School_Link_Shown_By DEFAULT (N''),
        ShownAt  DATETIME2(0)  NOT NULL
            CONSTRAINT DF_Hybrid_School_Link_Shown_At DEFAULT (SYSDATETIME()),
        CONSTRAINT PK_Hybrid_School_Link_Shown PRIMARY KEY CLUSTERED (SchoolID, LinkID)
    );
    PRINT 'Created dbo.Hybrid_School_Link_Shown';
END

IF NOT EXISTS (SELECT 1 FROM dbo.Link_Category WHERE LTRIM(RTRIM(Category)) = @CategoryName)
BEGIN
    INSERT INTO dbo.Link_Category (Category, Ascending)
    SELECT @CategoryName, ISNULL(MAX(Ascending), 0) + 1 FROM dbo.Link_Category;
    PRINT 'Created Link_Category Hifz';
END

DECLARE @Cat INT = (SELECT TOP (1) LinkCategoryID FROM dbo.Link_Category
                    WHERE LTRIM(RTRIM(Category)) = @CategoryName ORDER BY LinkCategoryID);

IF @Cat IS NULL
BEGIN
    ROLLBACK;
    PRINT 'ERROR: Hifz category could not be created.';
    RETURN;
END

INSERT INTO dbo.Link_Pages (LinkCategoryID, SubCategoryID, RoleId, PageURL, PageTitle, Ascending)
SELECT @Cat, NULL, NULL,
       CASE WHEN @HybridBaseUrl = N'' THEN p.Route ELSE @HybridBaseUrl + p.Route END,
       p.PageTitle,
       (SELECT ISNULL(MAX(x.Ascending), 0) FROM dbo.Link_Pages AS x WHERE x.LinkCategoryID = @Cat) + p.Seq
FROM @Pages AS p
WHERE NOT EXISTS (
    SELECT 1 FROM dbo.Link_Pages AS x
    WHERE LTRIM(RTRIM(x.PageURL)) = p.Route
       OR LTRIM(RTRIM(x.PageURL)) LIKE N'%' + p.Route
);
PRINT CONCAT('Pages registered: ', @@ROWCOUNT);

INSERT INTO dbo.Hybrid_Link_DefaultHidden (LinkID)
SELECT existing.LinkID
FROM @Pages AS p
CROSS APPLY (
    SELECT TOP (1) x.LinkID
    FROM dbo.Link_Pages AS x
    WHERE LTRIM(RTRIM(x.PageURL)) = p.Route
       OR LTRIM(RTRIM(x.PageURL)) LIKE N'%' + p.Route
    ORDER BY x.LinkID
) AS existing
WHERE NOT EXISTS (SELECT 1 FROM dbo.Hybrid_Link_DefaultHidden AS d WHERE d.LinkID = existing.LinkID);
PRINT CONCAT('Default-hidden rows added: ', @@ROWCOUNT);

COMMIT;

PRINT '== After apply ==';
SELECT p.Route, p.PageTitle, existing.LinkID, existing.PageURL,
       CAST(CASE WHEN d.LinkID IS NULL THEN 0 ELSE 1 END AS BIT) AS DefaultHidden
FROM @Pages AS p
OUTER APPLY (
    SELECT TOP (1) x.LinkID, x.PageURL
    FROM dbo.Link_Pages AS x
    WHERE LTRIM(RTRIM(x.PageURL)) = p.Route
       OR LTRIM(RTRIM(x.PageURL)) LIKE N'%' + p.Route
    ORDER BY x.LinkID
) AS existing
LEFT JOIN dbo.Hybrid_Link_DefaultHidden AS d ON d.LinkID = existing.LinkID;

GO

/* ========== Hifz_SabakPages.sql ========== */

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

GO

/* ========== Hifz_NoSabakReason.sql ========== */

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

GO

/* ========== Hifz_SkipReasons_Chhuti.sql ========== */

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

GO

/* ========== Hifz_Teacher_Access.sql ========== */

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
