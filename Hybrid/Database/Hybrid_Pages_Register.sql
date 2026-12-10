/*
  Hybrid_Pages_Register.sql - registers the Hybrid-only sidebar pages in the school page-access tables, so they show in
  Basic Settings > Sub-Admin Management > Manage Page Access (/basic-settings/page-access) and can be given to a
  Sub-Admin one by one.

  WHY: these pages were added only in the new app and have no dbo.Link_Pages row, so Manage Page Access (which lists
  dbo.Link_Pages) never showed them. Until now the app added them to the menu by itself:
      Inventory (7 pages)              -> every user, even a Sub-Admin with no page access for it
      AI Balance & Packs (/ai/billing) -> whoever has SMS Recharge
      Student Reports                  -> whoever sees the Student Management group
      Guardian Contact                 -> whoever has the Student List (or Send SMS)
      Punch Guideline                  -> whoever has a student attendance page
      Sync Conflicts                   -> whoever has Payment Collection / Collect by date / Accounts Summary
      Income Expense Summary by user   -> whoever has Accounts Summary
      Push Notification (/sms/push)    -> whoever has Send SMS (free Web Push; Push_Notification_Migration.sql)
  Once a page is registered here the app (SyncApi menu, sidebar, MainLayout page check, AI assistant, the page's own
  API checks) treats it like every other page: Admin always, Sub-Admin only when ticked in Manage Page Access.
  A page that is not registered keeps the old automatic rule above (nothing changes until you run this).

  WHAT IT WRITES (only with @Apply = 1, one transaction, safe to re-run):
    - dbo.Link_Category "Inventory" if missing (Ascending = last + 1; the app still shows it right after Routines)
    - one dbo.Link_Pages row per missing page (RoleId NULL, like SMS Recharge). A page counts as registered when any
      Link_Pages.PageURL already ends with its route, so nothing is ever added twice.
    - NOTHING in dbo.Link_Users: no Sub-Admin gets a page by default (see @KeepCurrentAccess).
    It never updates or deletes anything.

  PageURL = @HybridBaseUrl + route (e.g. https://hybrid.sikkhaloy.com/inventory/items). The old V2 site builds its menu
  from the same dbo.Link_Pages table, so a full URL makes these links open the Hybrid page from V2 too instead of a
  V2 "page not found". Set @HybridBaseUrl = N'' to store only the route ("/inventory/items").

  HOW TO USE (EduHybrid first, then live Edu - run it yourself in SSMS):
    1. Run as-is: @Apply = 0 -> READ-ONLY. Shows each page, the category / sub category it goes to and whether it is
       already registered (and, with @KeepCurrentAccess = 1, how many Sub-Admins would keep it).
    2. Set @Apply = 1 and run again.
    3. Optional, with @Apply = 1: @KeepCurrentAccess = 1 also grants each page registered in THIS run to the valid
       Sub-Admins who get it automatically today (rules above; Inventory = every valid Sub-Admin), so nobody loses
       a page they use now. @KeepAccessSchoolID limits that to one school (0 = all schools). Default: off.
    4. Then publish the SyncApi/Web build that knows these registrations, and ask Sub-Admins to log in again
       (or wait for the next menu sync on the desktop).
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @Apply BIT = 1;                                          -- 0 = check only (default), 1 = register the missing pages
DECLARE @HybridBaseUrl NVARCHAR(64) = N'https://hybrid.sikkhaloy.com';  -- PageURL prefix (N'' = route only)
DECLARE @KeepCurrentAccess BIT = 0;                              -- 1 = (with @Apply = 1) grant new pages to today's implicit users
DECLARE @KeepAccessSchoolID INT = 0;                             -- @KeepCurrentAccess for this SchoolID only (0 = all)

SET @HybridBaseUrl = LTRIM(RTRIM(ISNULL(@HybridBaseUrl, N'')));
WHILE RIGHT(@HybridBaseUrl, 1) = N'/' SET @HybridBaseUrl = LEFT(@HybridBaseUrl, LEN(@HybridBaseUrl) - 1);

-- Same list as HybridMenuRoutes.HybridOnlyPages (Sikkhaloy.Shared/Menu/MenuContracts.cs) - keep both in step.
-- AfterUrl: LIKE pattern of the page (same category / sub category) the new page sorts right after; NULL = at the end.
-- ImpliedBy: today's automatic rule, used only by @KeepCurrentAccess.
DECLARE @Pages TABLE (
    Seq INT NOT NULL PRIMARY KEY,
    Route NVARCHAR(100) NOT NULL,
    PageTitle NVARCHAR(128) NOT NULL,
    Category NVARCHAR(128) NOT NULL,
    SubCategory NVARCHAR(128) NULL,
    AfterUrl NVARCHAR(128) NULL,
    ImpliedBy NVARCHAR(30) NOT NULL);
INSERT INTO @Pages (Seq, Route, PageTitle, Category, SubCategory, AfterUrl, ImpliedBy)
VALUES ( 1, N'/inventory/items',               N'Item Add',                       N'Inventory',           NULL,                  NULL,                              N'ALL'),
       ( 2, N'/inventory/suppliers',           N'Supplier',                       N'Inventory',           NULL,                  NULL,                              N'ALL'),
       ( 3, N'/inventory/purchase',            N'Purchase',                       N'Inventory',           NULL,                  NULL,                              N'ALL'),
       ( 4, N'/inventory/purchase-report',     N'Purchase Report',                N'Inventory',           NULL,                  NULL,                              N'ALL'),
       ( 5, N'/inventory/sale',                N'Sale',                           N'Inventory',           NULL,                  NULL,                              N'ALL'),
       ( 6, N'/inventory/sale-report',         N'Sale Report',                    N'Inventory',           NULL,                  NULL,                              N'ALL'),
       ( 7, N'/inventory/stock',               N'Stock Report',                   N'Inventory',           NULL,                  NULL,                              N'ALL'),
       ( 8, N'/ai/billing',                    N'AI Balance & Packs',             N'SMS',                 NULL,                  N'%/SMS_Recharge.aspx',            N'SMS_RECHARGE'),
       ( 9, N'/students/reports',              N'Student Reports',                N'Student Management',  NULL,                  NULL,                              N'STUDENT_MGMT'),
       (10, N'/student-mgmt/homework',         N'Homework',                       N'Student Management',  NULL,                  N'%/students/reports',             N'STUDENT_MGMT'),
       (11, N'/student-mgmt/ranking',          N'Homework Ranking',               N'Student Management',  NULL,                  N'%/student-mgmt/homework',        N'STUDENT_MGMT'),
       (12, N'/student-mgmt/daily-amal',       N'Daily Amal Report',              N'Student Management',  NULL,                  N'%/student-mgmt/ranking',         N'STUDENT_MGMT'),
       (13, N'/student-info/guardian-contact', N'Guardian Contact',               N'Student Information', NULL,                  N'%/Students_List.aspx',           N'STUDENT_LIST'),
       (14, N'/attendance/guideline',          N'Punch Guideline',                N'Attendances',         N'Student',            NULL,                              N'STUDENT_ATT'),
       (15, N'/accounts/sync-conflicts',       N'Sync Conflicts',                 N'Accounts',            N'Income',             N'%/Payment_Collection_By_Date.aspx', N'COLLECT'),
       (16, N'/accounts/reports/user-summary', N'Income Expense Summary by user', N'Accounts',            N'All Session Report', N'%/Final_Reports.aspx',           N'SUMMARY'),
       (17, N'/sms/push',                      N'Push Notification',              N'SMS',                 NULL,                  N'%/SMS/Send_SMS.aspx',            N'SEND_SMS');

-- category / sub category / existing row per page
DECLARE @Plan TABLE (
    Seq INT NOT NULL PRIMARY KEY,
    CategoryID INT NULL,
    SubCategoryID INT NULL,
    ExistingLinkID INT NULL);

INSERT INTO @Plan (Seq, CategoryID, SubCategoryID, ExistingLinkID)
SELECT p.Seq, c.LinkCategoryID, sc.SubCategoryID, l.LinkID
FROM @Pages AS p
OUTER APPLY (SELECT TOP (1) x.LinkCategoryID FROM dbo.Link_Category AS x
             WHERE LTRIM(RTRIM(x.Category)) = p.Category ORDER BY x.LinkCategoryID) AS c
OUTER APPLY (SELECT TOP (1) x.SubCategoryID FROM dbo.Link_SubCategory AS x
             WHERE p.SubCategory IS NOT NULL AND x.LinkCategoryID = c.LinkCategoryID
               AND LTRIM(RTRIM(x.SubCategory)) = p.SubCategory ORDER BY x.SubCategoryID) AS sc
OUTER APPLY (SELECT TOP (1) x.LinkID FROM dbo.Link_Pages AS x
             WHERE LTRIM(RTRIM(x.PageURL)) LIKE N'%' + p.Route
                OR LTRIM(RTRIM(x.PageURL)) = STUFF(p.Route, 1, 1, N'')
             ORDER BY x.LinkID) AS l;

------------------------------------------------------------------------------------------
-- 1) READ-ONLY checks
------------------------------------------------------------------------------------------
PRINT '== Hybrid-only pages (Registered = 1: already in Manage Page Access, nothing to do) ==';
SELECT p.Seq, p.Route, p.PageTitle, p.Category,
       ISNULL(CAST(pl.CategoryID AS NVARCHAR(20)), N'(will be created)') AS CategoryID,
       p.SubCategory,
       CASE WHEN p.SubCategory IS NULL THEN N''
            WHEN pl.SubCategoryID IS NULL THEN N'(not found - page goes under the category itself)'
            ELSE CAST(pl.SubCategoryID AS NVARCHAR(20)) END AS SubCategoryID,
       @HybridBaseUrl + p.Route AS PageURL_to_insert,
       pl.ExistingLinkID,
       CAST(CASE WHEN pl.ExistingLinkID IS NULL THEN 0 ELSE 1 END AS BIT) AS Registered,
       (SELECT COUNT(*) FROM dbo.Link_Users AS u WHERE u.LinkID = pl.ExistingLinkID) AS GrantedUsers
FROM @Pages AS p
INNER JOIN @Plan AS pl ON pl.Seq = p.Seq
ORDER BY p.Seq;

-- today's implicit users per page (only used with @KeepCurrentAccess = 1)
IF OBJECT_ID('tempdb..#Implied') IS NOT NULL DROP TABLE #Implied;
CREATE TABLE #Implied (Seq INT NOT NULL, SchoolID INT NULL, RegistrationID INT NOT NULL, UserName NVARCHAR(500) NOT NULL,
                       PRIMARY KEY (Seq, RegistrationID));
IF @KeepCurrentAccess = 1
BEGIN
    ;WITH Subs AS (
        SELECT r.RegistrationID, r.SchoolID, r.UserName
        FROM dbo.Registration AS r
        WHERE r.Category = N'Sub-Admin' AND r.Validation = N'Valid'
          AND r.SchoolID > 0 AND (@KeepAccessSchoolID = 0 OR r.SchoolID = @KeepAccessSchoolID)
    ),
    Held AS (   -- legacy pages each Sub-Admin holds, with the bits the rules need
        SELECT s.RegistrationID, s.SchoolID, s.UserName,
               LTRIM(RTRIM(ISNULL(lp.PageURL, N''))) AS PageURL,
               LTRIM(RTRIM(ISNULL(c.Category, N''))) AS Category,
               LTRIM(RTRIM(ISNULL(sc.SubCategory, N''))) AS SubCategory
        FROM Subs AS s
        INNER JOIN dbo.Link_Users AS u ON u.RegistrationID = s.RegistrationID
        INNER JOIN dbo.Link_Pages AS lp ON lp.LinkID = u.LinkID
        LEFT JOIN dbo.Link_Category AS c ON c.LinkCategoryID = lp.LinkCategoryID
        LEFT JOIN dbo.Link_SubCategory AS sc ON sc.SubCategoryID = lp.SubCategoryID
    ),
    Rules AS (
        SELECT p.Seq, h.SchoolID, h.RegistrationID, h.UserName
        FROM @Pages AS p
        INNER JOIN Held AS h ON
               (p.ImpliedBy = N'SMS_RECHARGE' AND h.PageURL LIKE N'%/SMS_Recharge.aspx')
            OR (p.ImpliedBy = N'STUDENT_MGMT' AND (h.Category = N'Student Management'
                                                  OR h.PageURL LIKE N'%/Students_List.aspx'
                                                  OR h.PageURL LIKE N'%/Find_Students.aspx'))
            OR (p.ImpliedBy = N'STUDENT_LIST' AND (h.PageURL LIKE N'%/Students_List.aspx'
                                                  OR h.PageURL LIKE N'%/Find_Students.aspx'
                                                  OR h.PageURL LIKE N'%/Total_Student_List.aspx'
                                                  OR h.PageURL LIKE N'%/SMS/Send_SMS.aspx'))
            OR (p.ImpliedBy = N'STUDENT_ATT'  AND h.Category = N'Attendances' AND h.SubCategory = N'Student')
            OR (p.ImpliedBy = N'COLLECT'      AND (h.PageURL LIKE N'%/Payment_Collection.aspx'
                                                  OR h.PageURL LIKE N'%/Payment_Collection_By_Date.aspx'
                                                  OR h.PageURL LIKE N'%/Final_Reports.aspx'))
            OR (p.ImpliedBy = N'SUMMARY'      AND h.PageURL LIKE N'%/Final_Reports.aspx')
            OR (p.ImpliedBy = N'SEND_SMS'     AND h.PageURL LIKE N'%/SMS/Send_SMS.aspx')
        UNION
        SELECT p.Seq, s.SchoolID, s.RegistrationID, s.UserName
        FROM @Pages AS p
        CROSS JOIN Subs AS s
        WHERE p.ImpliedBy = N'ALL'
    )
    INSERT INTO #Implied (Seq, SchoolID, RegistrationID, UserName)
    SELECT Seq, MIN(SchoolID), RegistrationID, MIN(UserName)
    FROM Rules
    GROUP BY Seq, RegistrationID;

    PRINT '== @KeepCurrentAccess: valid Sub-Admins who get each page automatically today ==';
    SELECT p.Seq, p.Route, p.ImpliedBy, COUNT(i.RegistrationID) AS SubAdmins,
           CAST(CASE WHEN pl.ExistingLinkID IS NULL THEN 1 ELSE 0 END AS BIT) AS WillBeGranted
    FROM @Pages AS p
    INNER JOIN @Plan AS pl ON pl.Seq = p.Seq
    LEFT JOIN #Implied AS i ON i.Seq = p.Seq
    GROUP BY p.Seq, p.Route, p.ImpliedBy, pl.ExistingLinkID
    ORDER BY p.Seq;
END

------------------------------------------------------------------------------------------
-- 2) APPLY (only with @Apply = 1)
------------------------------------------------------------------------------------------
IF @Apply = 1
BEGIN
    DECLARE @New TABLE (Seq INT NOT NULL PRIMARY KEY, LinkID INT NOT NULL);
    DECLARE @Seq INT, @Cat INT, @Sub INT, @Asc INT, @CatName NVARCHAR(128), @SubName NVARCHAR(128), @After NVARCHAR(128);

    BEGIN TRAN;

    -- missing categories (Inventory), each once, at the end
    INSERT INTO dbo.Link_Category (Category, Ascending)
    SELECT n.Category, (SELECT ISNULL(MAX(Ascending), 0) FROM dbo.Link_Category) + ROW_NUMBER() OVER (ORDER BY n.FirstSeq)
    FROM (SELECT p.Category, MIN(p.Seq) AS FirstSeq
          FROM @Pages AS p INNER JOIN @Plan AS pl ON pl.Seq = p.Seq
          WHERE pl.ExistingLinkID IS NULL AND pl.CategoryID IS NULL
          GROUP BY p.Category) AS n
    WHERE NOT EXISTS (SELECT 1 FROM dbo.Link_Category AS c WHERE LTRIM(RTRIM(c.Category)) = n.Category);
    PRINT CONCAT('Categories created: ', @@ROWCOUNT);

    SET @Seq = 0;
    WHILE 1 = 1
    BEGIN
        SELECT TOP (1) @Seq = p.Seq, @CatName = p.Category, @SubName = p.SubCategory, @After = p.AfterUrl
        FROM @Pages AS p INNER JOIN @Plan AS pl ON pl.Seq = p.Seq
        WHERE p.Seq > @Seq AND pl.ExistingLinkID IS NULL
        ORDER BY p.Seq;
        IF @@ROWCOUNT = 0 BREAK;

        -- re-check inside the transaction (re-run / added meanwhile)
        IF EXISTS (SELECT 1 FROM @Pages AS p CROSS APPLY (SELECT TOP (1) x.LinkID FROM dbo.Link_Pages AS x
                       WHERE LTRIM(RTRIM(x.PageURL)) LIKE N'%' + p.Route OR LTRIM(RTRIM(x.PageURL)) = STUFF(p.Route, 1, 1, N'')) AS l
                   WHERE p.Seq = @Seq)
            CONTINUE;

        SET @Cat = (SELECT TOP (1) LinkCategoryID FROM dbo.Link_Category
                    WHERE LTRIM(RTRIM(Category)) = @CatName ORDER BY LinkCategoryID);
        SET @Sub = (SELECT TOP (1) SubCategoryID FROM dbo.Link_SubCategory
                    WHERE @SubName IS NOT NULL AND LinkCategoryID = @Cat AND LTRIM(RTRIM(SubCategory)) = @SubName
                    ORDER BY SubCategoryID);
        IF @SubName IS NOT NULL AND @Sub IS NULL
            PRINT CONCAT('Note: sub category "', @SubName, '" not found under "', @CatName, '" - page ', @Seq, ' goes under the category itself.');

        -- right after the anchor page (same Ascending, a newer LinkID sorts after it), else at the end
        SET @Asc = (SELECT TOP (1) x.Ascending FROM dbo.Link_Pages AS x
                    WHERE @After IS NOT NULL AND x.LinkCategoryID = @Cat
                      AND ISNULL(x.SubCategoryID, -1) = ISNULL(@Sub, -1)
                      AND LTRIM(RTRIM(x.PageURL)) LIKE @After
                    ORDER BY x.LinkID);
        IF @Asc IS NULL
            SET @Asc = (SELECT ISNULL(MAX(x.Ascending), 0) + 1 FROM dbo.Link_Pages AS x
                        WHERE x.LinkCategoryID = @Cat AND ISNULL(x.SubCategoryID, -1) = ISNULL(@Sub, -1));

        INSERT INTO dbo.Link_Pages (LinkCategoryID, SubCategoryID, RoleId, PageURL, PageTitle, Ascending)
        SELECT @Cat, @Sub, NULL, @HybridBaseUrl + p.Route, p.PageTitle, @Asc
        FROM @Pages AS p WHERE p.Seq = @Seq;
        INSERT INTO @New (Seq, LinkID) VALUES (@Seq, CAST(SCOPE_IDENTITY() AS INT));
    END
    DECLARE @Registered INT = (SELECT COUNT(*) FROM @New);
    PRINT CONCAT('Pages registered: ', @Registered);

    IF @KeepCurrentAccess = 1
    BEGIN
        INSERT INTO dbo.Link_Users (SchoolID, RegistrationID, LinkID, UserName)
        SELECT i.SchoolID, i.RegistrationID, n.LinkID, i.UserName
        FROM @New AS n
        INNER JOIN #Implied AS i ON i.Seq = n.Seq
        WHERE NOT EXISTS (SELECT 1 FROM dbo.Link_Users AS u WHERE u.LinkID = n.LinkID AND u.UserName = i.UserName);
        PRINT CONCAT('Page grants kept for Sub-Admins (@KeepCurrentAccess): ', @@ROWCOUNT);
    END
    ELSE
        PRINT 'No Sub-Admin was given any page (tick them in Manage Page Access).';

    COMMIT;

    SELECT n.Seq, n.LinkID, p.Route, p.PageTitle FROM @New AS n INNER JOIN @Pages AS p ON p.Seq = n.Seq ORDER BY n.Seq;
END
ELSE
    PRINT 'Check only (@Apply = 0): nothing was changed.';

PRINT '== Hybrid pages in Link_Pages (as listed in Manage Page Access) ==';
SELECT lp.LinkID, LTRIM(RTRIM(c.Category)) AS Category, LTRIM(RTRIM(sc.SubCategory)) AS SubCategory,
       LTRIM(RTRIM(lp.PageTitle)) AS PageTitle, lp.PageURL, lp.Ascending,
       (SELECT COUNT(*) FROM dbo.Link_Users AS u WHERE u.LinkID = lp.LinkID) AS GrantedUsers
FROM dbo.Link_Pages AS lp
LEFT JOIN dbo.Link_Category AS c ON c.LinkCategoryID = lp.LinkCategoryID
LEFT JOIN dbo.Link_SubCategory AS sc ON sc.SubCategoryID = lp.SubCategoryID
WHERE EXISTS (SELECT 1 FROM @Pages AS p
              WHERE LTRIM(RTRIM(lp.PageURL)) LIKE N'%' + p.Route OR LTRIM(RTRIM(lp.PageURL)) = STUFF(p.Route, 1, 1, N''))
ORDER BY ISNULL(c.Ascending, 0), ISNULL(sc.Ascending, 0), ISNULL(lp.Ascending, 0), lp.LinkID;

IF OBJECT_ID('tempdb..#Implied') IS NOT NULL DROP TABLE #Implied;
