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
