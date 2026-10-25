/*
  Face_Attendance_Pages_Register.sql - registers the 4 face + GPS attendance admin pages in the school page-access tables
  (dbo.Link_Pages, category "Attendances"), so they show in Basic Settings > Sub-Admin Management > Manage Page Access
  and can be given to a Sub-Admin one by one. Admin always sees them once registered.

      /attendance/face-settings   Face Attendance Settings   (school location, switches, match rules)
      /attendance/face-enroll     Face Enrollment            (enrol students / teachers)
      /attendance/face-devices    Face Gate Devices          (gate tablets: create / revoke token)
      /attendance/face-review     Face Attendance Review     (suspicious punches: approve / reject)

  The teacher's own page (/attendance/my-punch) and the gate kiosk (/attendance/gate-kiosk) are NOT menu pages for the
  office: the kiosk is opened by link on the tablet, my-punch is in the teacher's own menu.

  Same rules as Hybrid_Pages_Register.sql: one transaction, only INSERTs, safe to re-run (a page counts as registered when a
  Link_Pages.PageURL already ends with its route), nothing is written to dbo.Link_Users (no Sub-Admin gets a page by default).
  The same route list is HybridMenuRoutes.HybridOnlyPages in Sikkhaloy.Shared/Menu/MenuContracts.cs - keep both in step.

  RUN ORDER: Face_Attendance_Migration.sql (tables) first, then this script, then publish SyncApi + Web.
  HOW TO USE (EduHybrid first, then live Edu - run it yourself in SSMS):
    1. Run as-is: @Apply = 0 -> READ-ONLY preview.
    2. Set @Apply = 1 and run again.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @Apply BIT = 0;                                          -- 0 = check only (default), 1 = register the missing pages
DECLARE @HybridBaseUrl NVARCHAR(64) = N'https://hybrid.sikkhaloy.com';  -- PageURL prefix (N'' = route only)

SET @HybridBaseUrl = LTRIM(RTRIM(ISNULL(@HybridBaseUrl, N'')));
WHILE RIGHT(@HybridBaseUrl, 1) = N'/' SET @HybridBaseUrl = LEFT(@HybridBaseUrl, LEN(@HybridBaseUrl) - 1);

DECLARE @Pages TABLE (
    Seq INT NOT NULL PRIMARY KEY,
    Route NVARCHAR(100) NOT NULL,
    PageTitle NVARCHAR(128) NOT NULL,
    Category NVARCHAR(128) NOT NULL,
    AfterUrl NVARCHAR(128) NULL);
INSERT INTO @Pages (Seq, Route, PageTitle, Category, AfterUrl)
VALUES (1, N'/attendance/face-settings', N'Face Attendance Settings', N'Attendances', N'%/Attendances/Attendance_Settings.aspx'),
       (2, N'/attendance/face-enroll',    N'Face Enrollment',          N'Attendances', NULL),
       (3, N'/attendance/face-devices',   N'Face Gate Devices',        N'Attendances', NULL),
       (4, N'/attendance/face-review',    N'Face Attendance Review',   N'Attendances', NULL);

DECLARE @Plan TABLE (Seq INT NOT NULL PRIMARY KEY, CategoryID INT NULL, ExistingLinkID INT NULL);
INSERT INTO @Plan (Seq, CategoryID, ExistingLinkID)
SELECT p.Seq, c.LinkCategoryID, l.LinkID
FROM @Pages AS p
OUTER APPLY (SELECT TOP (1) x.LinkCategoryID FROM dbo.Link_Category AS x
             WHERE LTRIM(RTRIM(x.Category)) = p.Category ORDER BY x.LinkCategoryID) AS c
OUTER APPLY (SELECT TOP (1) x.LinkID FROM dbo.Link_Pages AS x
             WHERE LTRIM(RTRIM(x.PageURL)) LIKE N'%' + p.Route
                OR LTRIM(RTRIM(x.PageURL)) = STUFF(p.Route, 1, 1, N'')
             ORDER BY x.LinkID) AS l;

PRINT '== Face attendance pages (Registered = 1: already in Manage Page Access, nothing to do) ==';
SELECT p.Seq, p.Route, p.PageTitle, p.Category,
       ISNULL(CAST(pl.CategoryID AS NVARCHAR(20)), N'(category missing - nothing will be registered)') AS CategoryID,
       @HybridBaseUrl + p.Route AS PageURL_to_insert,
       pl.ExistingLinkID,
       CAST(CASE WHEN pl.ExistingLinkID IS NULL THEN 0 ELSE 1 END AS BIT) AS Registered
FROM @Pages AS p
INNER JOIN @Plan AS pl ON pl.Seq = p.Seq
ORDER BY p.Seq;

IF @Apply = 1
BEGIN
    DECLARE @New TABLE (Seq INT NOT NULL PRIMARY KEY, LinkID INT NOT NULL);
    DECLARE @Seq INT = 0, @Cat INT, @Asc INT, @After NVARCHAR(128);

    BEGIN TRAN;
    WHILE 1 = 1
    BEGIN
        SELECT TOP (1) @Seq = p.Seq, @Cat = pl.CategoryID, @After = p.AfterUrl
        FROM @Pages AS p INNER JOIN @Plan AS pl ON pl.Seq = p.Seq
        WHERE p.Seq > @Seq AND pl.ExistingLinkID IS NULL AND pl.CategoryID IS NOT NULL
        ORDER BY p.Seq;
        IF @@ROWCOUNT = 0 BREAK;

        -- re-check inside the transaction (re-run / added meanwhile)
        IF EXISTS (SELECT 1 FROM @Pages AS p CROSS APPLY (SELECT TOP (1) x.LinkID FROM dbo.Link_Pages AS x
                       WHERE LTRIM(RTRIM(x.PageURL)) LIKE N'%' + p.Route OR LTRIM(RTRIM(x.PageURL)) = STUFF(p.Route, 1, 1, N'')) AS l
                   WHERE p.Seq = @Seq)
            CONTINUE;

        -- no sub category (like Attendance Settings); right after the anchor page when it exists, else at the end
        SET @Asc = (SELECT TOP (1) x.Ascending FROM dbo.Link_Pages AS x
                    WHERE @After IS NOT NULL AND x.LinkCategoryID = @Cat AND x.SubCategoryID IS NULL
                      AND LTRIM(RTRIM(x.PageURL)) LIKE @After
                    ORDER BY x.LinkID);
        IF @Asc IS NULL
            SET @Asc = (SELECT ISNULL(MAX(x.Ascending), 0) + 1 FROM dbo.Link_Pages AS x
                        WHERE x.LinkCategoryID = @Cat AND x.SubCategoryID IS NULL);

        INSERT INTO dbo.Link_Pages (LinkCategoryID, SubCategoryID, RoleId, PageURL, PageTitle, Ascending)
        SELECT @Cat, NULL, NULL, @HybridBaseUrl + p.Route, p.PageTitle, @Asc
        FROM @Pages AS p WHERE p.Seq = @Seq;
        INSERT INTO @New (Seq, LinkID) VALUES (@Seq, CAST(SCOPE_IDENTITY() AS INT));
    END
    DECLARE @NewCount INT = (SELECT COUNT(*) FROM @New);
    PRINT CONCAT('Pages registered: ', @NewCount);
    PRINT 'No Sub-Admin was given any page (tick them in Manage Page Access).';
    COMMIT;

    SELECT n.Seq, n.LinkID, p.Route, p.PageTitle FROM @New AS n INNER JOIN @Pages AS p ON p.Seq = n.Seq ORDER BY n.Seq;
END
ELSE
    PRINT 'Check only (@Apply = 0): nothing was changed.';

PRINT '== Face attendance pages in Link_Pages ==';
SELECT lp.LinkID, LTRIM(RTRIM(c.Category)) AS Category, LTRIM(RTRIM(lp.PageTitle)) AS PageTitle, lp.PageURL, lp.Ascending,
       (SELECT COUNT(*) FROM dbo.Link_Users AS u WHERE u.LinkID = lp.LinkID) AS GrantedUsers
FROM dbo.Link_Pages AS lp
LEFT JOIN dbo.Link_Category AS c ON c.LinkCategoryID = lp.LinkCategoryID
WHERE EXISTS (SELECT 1 FROM @Pages AS p
              WHERE LTRIM(RTRIM(lp.PageURL)) LIKE N'%' + p.Route OR LTRIM(RTRIM(lp.PageURL)) = STUFF(p.Route, 1, 1, N''))
ORDER BY lp.LinkID;
