/*
  Authority_Pages_Register.sql - registers the authority pages that exist only in the new app, so they can be
  granted to Sub-Authority accounts in Sub-Authority > Page Access (/authority/page-access):

      AI Billing  -> PageURL /authority/ai-billing   (category "Accounts")
      Messages    -> PageURL /authority/messages     (category "Basic Option")

  The app (SyncApi AuthorityPageGuard) allows these pages to the main Authority account always and to a
  Sub-Authority only when the page is granted to it. Until this script has been applied neither page can be
  granted, so both stay main-Authority only.

  It only INSERTs missing rows (dbo.Authority_Link_Pages, and dbo.Authority_Link_Category if a category is
  missing). It never updates or deletes anything and grants nothing by itself (see @GrantMessagesToAll).

  HOW TO USE (EduHybrid and live Edu - run it yourself):
    1. Run as-is: @Apply = 0 -> READ-ONLY. Shows the categories, whether each page is already registered
       and the current authority page list.
    2. Set @Apply = 1 and run again. Safe to re-run (IF NOT EXISTS by PageURL).
    3. Optional, with @Apply = 1: @GrantMessagesToAll = 1 also grants Messages to every valid Sub-Authority,
       i.e. keeps today's behaviour where every authority login saw the inbox. AI Billing is never granted
       automatically: tick it per user in Page Access.
  Same rows are created for new installs by AI_Agent_Seed.sql.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @Apply BIT = 0;               -- 0 = check only (default), 1 = register the missing pages
DECLARE @GrantMessagesToAll BIT = 0;  -- 1 = (with @Apply = 1) grant Messages to every valid Sub-Authority

DECLARE @Pages TABLE (PageURL NVARCHAR(128) NOT NULL PRIMARY KEY, PageTitle NVARCHAR(128) NOT NULL, Category NVARCHAR(128) NOT NULL);
INSERT INTO @Pages (PageURL, PageTitle, Category)
VALUES (N'/authority/ai-billing', N'AI Billing', N'Accounts'),
       (N'/authority/messages',   N'Messages',   N'Basic Option');

------------------------------------------------------------------------------------------
-- 1) READ-ONLY checks
------------------------------------------------------------------------------------------
PRINT '== Authority page categories ==';
SELECT LinkCategoryID, Category, Ascending
FROM dbo.Authority_Link_Category
ORDER BY ISNULL(Ascending, 0), LinkCategoryID;

PRINT '== Pages this script registers (Registered = 1: already there, nothing to do) ==';
SELECT p.PageURL, p.PageTitle, p.Category,
       c.LinkCategoryID AS CategoryID,
       l.LinkID,
       CAST(CASE WHEN l.LinkID IS NULL THEN 0 ELSE 1 END AS BIT) AS Registered,
       (SELECT COUNT(*) FROM dbo.Authority_Link_Users u WHERE u.LinkID = l.LinkID) AS GrantedUsers
FROM @Pages AS p
OUTER APPLY (SELECT TOP (1) x.LinkCategoryID FROM dbo.Authority_Link_Category AS x
             WHERE LTRIM(RTRIM(x.Category)) = p.Category ORDER BY x.LinkCategoryID) AS c
OUTER APPLY (SELECT TOP (1) x.LinkID FROM dbo.Authority_Link_Pages AS x
             WHERE LTRIM(RTRIM(x.PageURL)) = p.PageURL ORDER BY x.LinkID) AS l;

------------------------------------------------------------------------------------------
-- 2) APPLY (only with @Apply = 1)
------------------------------------------------------------------------------------------
IF @Apply = 1
BEGIN
    BEGIN TRAN;

    INSERT INTO dbo.Authority_Link_Category (Category, Ascending)
    SELECT DISTINCT p.Category, (SELECT ISNULL(MAX(Ascending), 0) + 1 FROM dbo.Authority_Link_Category)
    FROM @Pages AS p
    WHERE NOT EXISTS (SELECT 1 FROM dbo.Authority_Link_Category AS c WHERE LTRIM(RTRIM(c.Category)) = p.Category)
      AND NOT EXISTS (SELECT 1 FROM dbo.Authority_Link_Pages AS x WHERE LTRIM(RTRIM(x.PageURL)) = p.PageURL);

    INSERT INTO dbo.Authority_Link_Pages (LinkCategoryID, SubCategoryID, RoleId, PageURL, PageTitle, Ascending)
    SELECT c.LinkCategoryID, NULL, NULL, p.PageURL, p.PageTitle,
           (SELECT ISNULL(MAX(x.Ascending), 0) + 1 FROM dbo.Authority_Link_Pages AS x WHERE x.LinkCategoryID = c.LinkCategoryID)
    FROM @Pages AS p
    CROSS APPLY (SELECT TOP (1) x.LinkCategoryID FROM dbo.Authority_Link_Category AS x
                 WHERE LTRIM(RTRIM(x.Category)) = p.Category ORDER BY x.LinkCategoryID) AS c
    WHERE NOT EXISTS (SELECT 1 FROM dbo.Authority_Link_Pages AS x WHERE LTRIM(RTRIM(x.PageURL)) = p.PageURL);
    PRINT CONCAT('Pages registered: ', @@ROWCOUNT);

    IF @GrantMessagesToAll = 1
    BEGIN
        INSERT INTO dbo.Authority_Link_Users (SchoolID, RegistrationID, LinkID, UserName)
        SELECT 0, r.RegistrationID, l.LinkID, r.UserName
        FROM dbo.Registration AS r
        CROSS APPLY (SELECT TOP (1) x.LinkID FROM dbo.Authority_Link_Pages AS x
                     WHERE LTRIM(RTRIM(x.PageURL)) = N'/authority/messages' ORDER BY x.LinkID) AS l
        WHERE r.SchoolID = 0
          AND r.Category = N'Sub-Authority'
          AND r.Validation = N'Valid'
          AND NOT EXISTS (SELECT 1 FROM dbo.Authority_Link_Users AS u WHERE u.LinkID = l.LinkID AND u.UserName = r.UserName);
        PRINT CONCAT('Messages granted to Sub-Authority accounts: ', @@ROWCOUNT);
    END

    COMMIT;
END
ELSE
    PRINT 'Check only (@Apply = 0): nothing was changed.';

PRINT '== Authority pages (as listed in Page Access) ==';
SELECT p.LinkID, LTRIM(RTRIM(c.Category)) AS Category, LTRIM(RTRIM(p.PageTitle)) AS PageTitle, p.PageURL, p.Ascending
FROM dbo.Authority_Link_Pages AS p
LEFT JOIN dbo.Authority_Link_Category AS c ON c.LinkCategoryID = p.LinkCategoryID
ORDER BY ISNULL(c.Ascending, 0), ISNULL(p.Ascending, 0), p.LinkID;
