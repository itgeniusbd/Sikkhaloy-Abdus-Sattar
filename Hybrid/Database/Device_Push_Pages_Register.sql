/*
  Device_Push_Pages_Register.sql - registers the ONE page "Device Push Setup" (/attendance/device-push) in the school
  page-access table (dbo.Link_Pages), flat under the existing category "Attendances" (like the other attendance pages;
  no sub category is created). Admin always sees it once registered; a Sub-Admin gets it only when granted
  (Basic Settings > Sub-Admin Management > Manage Page Access).

  What it does (one transaction, safe to re-run, nothing is deleted, dbo.Link_Users is never written):
    - inserts the page when no Link_Pages.PageURL already ends with the route; otherwise reports OK.
  The same entry is in HybridMenuRoutes.HybridOnlyPages (Sikkhaloy.Shared/Menu/MenuContracts.cs); the app also shows the
  page for Admin before this script has run, so the script only makes the database match.

  RUN ORDER: Device_Push_Migration.sql (tables) first, then this script, then publish SyncApi + Web.
  HOW TO USE (EduHybrid first, then live Edu - run it yourself in SSMS):
    1. Run as-is: @Apply = 0 -> READ-ONLY preview.
    2. Set @Apply = 1 and run again.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @Apply BIT = 0;                                          -- 0 = check only (default), 1 = register the page
DECLARE @HybridBaseUrl NVARCHAR(64) = N'https://hybrid.sikkhaloy.com';  -- PageURL prefix (N'' = route only)
DECLARE @CategoryName NVARCHAR(128) = N'Attendances';
DECLARE @Route NVARCHAR(100) = N'/attendance/device-push';
DECLARE @PageTitle NVARCHAR(128) = N'Device Push Setup';

SET @HybridBaseUrl = LTRIM(RTRIM(ISNULL(@HybridBaseUrl, N'')));
WHILE RIGHT(@HybridBaseUrl, 1) = N'/' SET @HybridBaseUrl = LEFT(@HybridBaseUrl, LEN(@HybridBaseUrl) - 1);

DECLARE @Cat INT = (SELECT TOP (1) x.LinkCategoryID FROM dbo.Link_Category AS x
                    WHERE LTRIM(RTRIM(x.Category)) = @CategoryName ORDER BY x.LinkCategoryID);
DECLARE @Existing INT = (SELECT TOP (1) x.LinkID FROM dbo.Link_Pages AS x
                         WHERE LTRIM(RTRIM(x.PageURL)) LIKE N'%' + @Route
                            OR LTRIM(RTRIM(x.PageURL)) = STUFF(@Route, 1, 1, N'') ORDER BY x.LinkID);

DECLARE @CatText NVARCHAR(100) = ISNULL(CAST(@Cat AS NVARCHAR(20)), N'(missing - nothing will be changed)');
PRINT '== Device push page: category ' + @CategoryName + ' = ' + @CatText + ' ==';
SELECT @Route AS Route, @PageTitle AS PageTitle, @HybridBaseUrl + @Route AS PageURL_to_insert, @Existing AS ExistingLinkID,
       CASE WHEN @Cat IS NULL THEN N'SKIP (category missing)'
            WHEN @Existing IS NULL THEN N'INSERT'
            ELSE N'OK' END AS Action;

IF @Apply = 1 AND @Cat IS NOT NULL
BEGIN
    BEGIN TRAN;
    IF NOT EXISTS (SELECT 1 FROM dbo.Link_Pages AS x
                   WHERE LTRIM(RTRIM(x.PageURL)) LIKE N'%' + @Route OR LTRIM(RTRIM(x.PageURL)) = STUFF(@Route, 1, 1, N''))
    BEGIN
        INSERT INTO dbo.Link_Pages (LinkCategoryID, SubCategoryID, RoleId, PageURL, PageTitle, Ascending)
        SELECT @Cat, NULL, NULL, @HybridBaseUrl + @Route, @PageTitle, ISNULL(MAX(p.Ascending), 0) + 1
        FROM dbo.Link_Pages AS p WHERE p.LinkCategoryID = @Cat AND p.SubCategoryID IS NULL;
        PRINT 'Page inserted.';
    END
    ELSE
        PRINT 'Page already registered: nothing to do.';
    PRINT 'Link_Users was not touched; no Sub-Admin was given the page.';
    COMMIT;
END
ELSE IF @Apply = 1
    PRINT 'Category not found: nothing was changed.';
ELSE
    PRINT 'Check only (@Apply = 0): nothing was changed.';

PRINT '== Device push page in Link_Pages ==';
SELECT lp.LinkID, LTRIM(RTRIM(c.Category)) AS Category, LTRIM(RTRIM(lp.PageTitle)) AS PageTitle, lp.PageURL, lp.Ascending,
       (SELECT COUNT(*) FROM dbo.Link_Users AS u WHERE u.LinkID = lp.LinkID) AS GrantedUsers
FROM dbo.Link_Pages AS lp
LEFT JOIN dbo.Link_Category AS c ON c.LinkCategoryID = lp.LinkCategoryID
WHERE LTRIM(RTRIM(lp.PageURL)) LIKE N'%' + @Route OR LTRIM(RTRIM(lp.PageURL)) = STUFF(@Route, 1, 1, N'')
ORDER BY lp.LinkID;