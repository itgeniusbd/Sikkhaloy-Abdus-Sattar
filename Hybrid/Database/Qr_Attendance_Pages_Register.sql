/*
  Qr_Attendance_Pages_Register.sql - registers the 3 QR card attendance pages in the school page-access tables (dbo.Link_Pages),
  in the existing sub category "Face Attendance" of the category "Attendances" (next to the 4 face pages), so the sidebar shows
  Attendances > Face Attendance > QR ... and Basic Settings > Sub-Admin Management > Manage Page Access lists them.

      /attendance/qr-scan       QR Attendance Scan      (the scanner: ONLY users holding this page can take QR attendance)
      /attendance/qr-settings   QR Attendance Settings  (on / off, cool-down, cancel all printed cards)
      /attendance/qr-cards      QR ID Cards             (new CR80 card with a large QR, students + teachers / staff)

  The gate tablet QR mode (/attendance/gate-kiosk-qr) is not a menu page: it uses the tablet's device token.
  Same rules as Face_Attendance_Pages_Register.sql: one transaction, safe to re-run, nothing deleted, the sub category is made
  when missing, already registered pages are only MOVED (LinkID and grants stay), dbo.Link_Users is never written
  (Admin sees the pages, a Sub-Admin only after you grant them). The same routes are in HybridMenuRoutes.HybridOnlyPages.

  RUN ORDER: Qr_Attendance_Migration.sql first, then this script, then publish SyncApi + Web.
  HOW TO USE (EduHybrid first, then live Edu - run it yourself in SSMS):
    1. Run as-is: @Apply = 0 -> READ-ONLY preview.
    2. Set @Apply = 1 and run again.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @Apply BIT = 0;                                          -- 0 = check only (default), 1 = register / move the pages
DECLARE @HybridBaseUrl NVARCHAR(64) = N'https://hybrid.sikkhaloy.com';  -- PageURL prefix (N'' = route only)
DECLARE @CategoryName NVARCHAR(128) = N'Attendances';
DECLARE @SubName NVARCHAR(128) = N'Face Attendance';

SET @HybridBaseUrl = LTRIM(RTRIM(ISNULL(@HybridBaseUrl, N'')));
WHILE RIGHT(@HybridBaseUrl, 1) = N'/' SET @HybridBaseUrl = LEFT(@HybridBaseUrl, LEN(@HybridBaseUrl) - 1);

DECLARE @Pages TABLE (
    Seq INT NOT NULL PRIMARY KEY,
    Route NVARCHAR(100) NOT NULL,
    PageTitle NVARCHAR(128) NOT NULL);
INSERT INTO @Pages (Seq, Route, PageTitle)
VALUES (5, N'/attendance/qr-scan',     N'QR Attendance Scan'),
       (6, N'/attendance/qr-settings', N'QR Attendance Settings'),
       (7, N'/attendance/qr-cards',    N'QR ID Cards');

DECLARE @Cat INT = (SELECT TOP (1) x.LinkCategoryID FROM dbo.Link_Category AS x
                    WHERE LTRIM(RTRIM(x.Category)) = @CategoryName ORDER BY x.LinkCategoryID);
DECLARE @Sub INT = (SELECT TOP (1) s.SubCategoryID FROM dbo.Link_SubCategory AS s
                    WHERE s.LinkCategoryID = @Cat AND LTRIM(RTRIM(s.SubCategory)) = @SubName ORDER BY s.SubCategoryID);

DECLARE @Plan TABLE (Seq INT NOT NULL PRIMARY KEY, ExistingLinkID INT NULL, CurrentCategoryID INT NULL, CurrentSubID INT NULL);
INSERT INTO @Plan (Seq, ExistingLinkID, CurrentCategoryID, CurrentSubID)
SELECT p.Seq, l.LinkID, l.LinkCategoryID, l.SubCategoryID
FROM @Pages AS p
OUTER APPLY (SELECT TOP (1) x.LinkID, x.LinkCategoryID, x.SubCategoryID FROM dbo.Link_Pages AS x
             WHERE LTRIM(RTRIM(x.PageURL)) LIKE N'%' + p.Route
                OR LTRIM(RTRIM(x.PageURL)) = STUFF(p.Route, 1, 1, N'')
             ORDER BY x.LinkID) AS l;

DECLARE @CatText NVARCHAR(100) = ISNULL(CAST(@Cat AS NVARCHAR(20)), N'(missing - nothing will be changed)');
DECLARE @SubText NVARCHAR(100) = ISNULL(CAST(@Sub AS NVARCHAR(20)), N'(missing - will be created)');
PRINT '== QR attendance pages: category ' + @CategoryName + ' = ' + @CatText + ', sub category ' + @SubName + ' = ' + @SubText + ' ==';
PRINT 'Action: INSERT = page not registered yet, MOVE = registered but not in the sub category (LinkID and grants stay), OK = nothing to do.';
SELECT p.Seq, p.Route, p.PageTitle,
       @HybridBaseUrl + p.Route AS PageURL_to_insert,
       pl.ExistingLinkID,
       CASE WHEN @Cat IS NULL THEN N'SKIP (category missing)'
            WHEN pl.ExistingLinkID IS NULL THEN N'INSERT'
            WHEN @Sub IS NULL OR pl.CurrentSubID IS NULL OR pl.CurrentSubID <> @Sub OR pl.CurrentCategoryID <> @Cat THEN N'MOVE'
            ELSE N'OK' END AS Action
FROM @Pages AS p
INNER JOIN @Plan AS pl ON pl.Seq = p.Seq
ORDER BY p.Seq;

IF @Apply = 1 AND @Cat IS NOT NULL
BEGIN
    DECLARE @Inserted INT = 0, @Moved INT = 0;

    BEGIN TRAN;

    -- 1. the sub category (re-checked inside the transaction)
    SET @Sub = (SELECT TOP (1) s.SubCategoryID FROM dbo.Link_SubCategory AS s
                WHERE s.LinkCategoryID = @Cat AND LTRIM(RTRIM(s.SubCategory)) = @SubName ORDER BY s.SubCategoryID);
    IF @Sub IS NULL
    BEGIN
        INSERT INTO dbo.Link_SubCategory (LinkCategoryID, SubCategory, Ascending)
        SELECT @Cat, @SubName, ISNULL(MAX(s.Ascending), 0) + 1
        FROM dbo.Link_SubCategory AS s WHERE s.LinkCategoryID = @Cat;
        SET @Sub = CAST(SCOPE_IDENTITY() AS INT);
        PRINT CONCAT('Sub category created: SubCategoryID ', @Sub);
    END

    -- 2. already registered pages: move into the sub category (UPDATE only, LinkID unchanged -> Link_Users untouched)
    UPDATE lp
    SET lp.LinkCategoryID = @Cat, lp.SubCategoryID = @Sub, lp.Ascending = p.Seq
    FROM dbo.Link_Pages AS lp
    INNER JOIN (SELECT p0.Seq, l.LinkID FROM @Pages AS p0
                CROSS APPLY (SELECT TOP (1) x.LinkID FROM dbo.Link_Pages AS x
                             WHERE LTRIM(RTRIM(x.PageURL)) LIKE N'%' + p0.Route
                                OR LTRIM(RTRIM(x.PageURL)) = STUFF(p0.Route, 1, 1, N'')
                             ORDER BY x.LinkID) AS l) AS p ON p.LinkID = lp.LinkID
    WHERE ISNULL(lp.SubCategoryID, 0) <> @Sub OR ISNULL(lp.LinkCategoryID, 0) <> @Cat OR ISNULL(lp.Ascending, 0) <> p.Seq;
    SET @Moved = @@ROWCOUNT;

    -- 3. pages that are not registered yet
    INSERT INTO dbo.Link_Pages (LinkCategoryID, SubCategoryID, RoleId, PageURL, PageTitle, Ascending)
    SELECT @Cat, @Sub, NULL, @HybridBaseUrl + p.Route, p.PageTitle, p.Seq
    FROM @Pages AS p
    WHERE NOT EXISTS (SELECT 1 FROM dbo.Link_Pages AS x
                      WHERE LTRIM(RTRIM(x.PageURL)) LIKE N'%' + p.Route OR LTRIM(RTRIM(x.PageURL)) = STUFF(p.Route, 1, 1, N''))
    ORDER BY p.Seq;
    SET @Inserted = @@ROWCOUNT;

    PRINT CONCAT('Pages inserted: ', @Inserted, ', pages moved into the sub category: ', @Moved);
    PRINT 'Link_Users was not touched (grants stay on the same LinkID); no Sub-Admin was given a new page.';
    COMMIT;
END
ELSE IF @Apply = 1
    PRINT 'Category not found: nothing was changed.';
ELSE
    PRINT 'Check only (@Apply = 0): nothing was changed.';

PRINT '== QR attendance pages in Link_Pages ==';
SELECT lp.LinkID, LTRIM(RTRIM(c.Category)) AS Category, LTRIM(RTRIM(sc.SubCategory)) AS SubCategory,
       LTRIM(RTRIM(lp.PageTitle)) AS PageTitle, lp.PageURL, lp.Ascending,
       (SELECT COUNT(*) FROM dbo.Link_Users AS u WHERE u.LinkID = lp.LinkID) AS GrantedUsers
FROM dbo.Link_Pages AS lp
LEFT JOIN dbo.Link_Category AS c ON c.LinkCategoryID = lp.LinkCategoryID
LEFT JOIN dbo.Link_SubCategory AS sc ON sc.SubCategoryID = lp.SubCategoryID
WHERE EXISTS (SELECT 1 FROM @Pages AS p
              WHERE LTRIM(RTRIM(lp.PageURL)) LIKE N'%' + p.Route OR LTRIM(RTRIM(lp.PageURL)) = STUFF(p.Route, 1, 1, N''))
ORDER BY lp.LinkID;
