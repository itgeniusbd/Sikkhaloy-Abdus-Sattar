/*
  Hifz_DailyReport_Register.sql - registers the "Daily Hifz Report" sidebar page (/hifz/daily-report) in the
  Hifz category, next to Daily Entry and Progress & Reports (run Hifz_Pages_Register.sql first).

  What it does (data rows only, no schema change beyond the two helper tables that Hifz_Pages_Register.sql
  already created):
      1. dbo.Link_Pages            one row: /hifz/daily-report  "Daily Hifz Report"  (Hifz category)
      2. dbo.Hybrid_Link_DefaultHidden   the new link is default-hidden, like the other Hifz pages
      3. dbo.Hybrid_School_Link_Shown    every school that already has the Hifz Daily Entry page shown
                                         (Authority > School links) also gets the new page shown, so schools that
                                         already use Hifz see it at once. Schools without Hifz stay hidden.

  It writes nothing to dbo.Link_Users: Admin sees the page right away; give a Sub-Admin access in
  Basic Settings > Sub-Admin Management > Manage Page Access ("Daily Hifz Report" under Hifz).

  The route is also in HybridMenuRoutes.HybridOnlyPages (MenuContracts.cs) - keep both in step.

  HOW TO USE (EduHybrid first, then live Edu - run it yourself in SSMS):
    1. Run as-is: @Apply = 0 -> READ-ONLY preview.
    2. Set @Apply = 1 and run again. Safe to re-run.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @Apply BIT = 0;
DECLARE @HybridBaseUrl NVARCHAR(64) = N'https://hybrid.sikkhaloy.com';
DECLARE @CategoryName NVARCHAR(128) = N'Hifz';
DECLARE @Route NVARCHAR(100) = N'/hifz/daily-report';
DECLARE @EntryRoute NVARCHAR(100) = N'/hifz/entry';
DECLARE @PageTitle NVARCHAR(128) = N'Daily Hifz Report';

SET @HybridBaseUrl = LTRIM(RTRIM(ISNULL(@HybridBaseUrl, N'')));
WHILE RIGHT(@HybridBaseUrl, 1) = N'/' SET @HybridBaseUrl = LEFT(@HybridBaseUrl, LEN(@HybridBaseUrl) - 1);

IF OBJECT_ID(N'dbo.Hybrid_Link_DefaultHidden', N'U') IS NULL OR OBJECT_ID(N'dbo.Hybrid_School_Link_Shown', N'U') IS NULL
BEGIN
    PRINT 'ERROR: run Hifz_Pages_Register.sql (with @Apply = 1) first - the Hifz default-hidden tables are missing.';
    RETURN;
END

DECLARE @Cat INT = (SELECT TOP (1) LinkCategoryID FROM dbo.Link_Category
                    WHERE LTRIM(RTRIM(Category)) = @CategoryName ORDER BY LinkCategoryID);
DECLARE @EntryLinkID INT = (SELECT TOP (1) x.LinkID FROM dbo.Link_Pages AS x
                            WHERE LTRIM(RTRIM(x.PageURL)) = @EntryRoute OR LTRIM(RTRIM(x.PageURL)) LIKE N'%' + @EntryRoute
                            ORDER BY x.LinkID);
DECLARE @ReportLinkID INT = (SELECT TOP (1) x.LinkID FROM dbo.Link_Pages AS x
                             WHERE LTRIM(RTRIM(x.PageURL)) = @Route OR LTRIM(RTRIM(x.PageURL)) LIKE N'%' + @Route
                             ORDER BY x.LinkID);

PRINT '== Current state ==';
SELECT @Cat AS HifzCategoryID,
       @EntryLinkID AS DailyEntryLinkID,
       @ReportLinkID AS DailyReportLinkID,
       CAST(CASE WHEN @ReportLinkID IS NULL THEN 0 ELSE 1 END AS BIT) AS AlreadyRegistered,
       (SELECT COUNT(*) FROM dbo.Hybrid_School_Link_Shown WHERE LinkID = @EntryLinkID) AS SchoolsWithHifzShown,
       (SELECT COUNT(*) FROM dbo.Hybrid_School_Link_Shown WHERE LinkID = @ReportLinkID) AS SchoolsWithReportShown;

IF @Cat IS NULL OR @EntryLinkID IS NULL
BEGIN
    PRINT 'ERROR: the Hifz category or the Daily Entry page is missing - run Hifz_Pages_Register.sql first.';
    RETURN;
END

IF @Apply = 0
BEGIN
    PRINT 'READ-ONLY: nothing changed. Set @Apply = 1 to register the page and show it for schools that already use Hifz.';
    RETURN;
END

BEGIN TRAN;

IF @ReportLinkID IS NULL
BEGIN
    INSERT INTO dbo.Link_Pages (LinkCategoryID, SubCategoryID, RoleId, PageURL, PageTitle, Ascending)
    SELECT @Cat, NULL, NULL,
           CASE WHEN @HybridBaseUrl = N'' THEN @Route ELSE @HybridBaseUrl + @Route END,
           @PageTitle,
           (SELECT ISNULL(MAX(x.Ascending), 0) FROM dbo.Link_Pages AS x WHERE x.LinkCategoryID = @Cat) + 1;
    PRINT 'Page registered: 1';
    SET @ReportLinkID = (SELECT TOP (1) x.LinkID FROM dbo.Link_Pages AS x
                         WHERE LTRIM(RTRIM(x.PageURL)) = @Route OR LTRIM(RTRIM(x.PageURL)) LIKE N'%' + @Route
                         ORDER BY x.LinkID);
END

IF @ReportLinkID IS NULL
BEGIN
    ROLLBACK;
    PRINT 'ERROR: the page could not be registered.';
    RETURN;
END

INSERT INTO dbo.Hybrid_Link_DefaultHidden (LinkID)
SELECT @ReportLinkID
WHERE NOT EXISTS (SELECT 1 FROM dbo.Hybrid_Link_DefaultHidden WHERE LinkID = @ReportLinkID);
PRINT CONCAT('Default-hidden rows added: ', @@ROWCOUNT);

INSERT INTO dbo.Hybrid_School_Link_Shown (SchoolID, LinkID, ShownBy)
SELECT s.SchoolID, @ReportLinkID, N'Hifz_DailyReport_Register.sql'
FROM dbo.Hybrid_School_Link_Shown AS s
WHERE s.LinkID = @EntryLinkID
  AND NOT EXISTS (SELECT 1 FROM dbo.Hybrid_School_Link_Shown AS x WHERE x.SchoolID = s.SchoolID AND x.LinkID = @ReportLinkID);
PRINT CONCAT('Schools shown the page: ', @@ROWCOUNT);

COMMIT;

PRINT '== After apply ==';
SELECT x.LinkID, x.PageURL, x.PageTitle,
       CAST(CASE WHEN d.LinkID IS NULL THEN 0 ELSE 1 END AS BIT) AS DefaultHidden,
       (SELECT COUNT(*) FROM dbo.Hybrid_School_Link_Shown AS sh WHERE sh.LinkID = x.LinkID) AS SchoolsShown
FROM dbo.Link_Pages AS x
LEFT JOIN dbo.Hybrid_Link_DefaultHidden AS d ON d.LinkID = x.LinkID
WHERE x.LinkID = @ReportLinkID;
