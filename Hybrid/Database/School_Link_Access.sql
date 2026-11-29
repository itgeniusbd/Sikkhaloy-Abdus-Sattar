/*
  School_Link_Access.sql - per-school show / hide of the Admin sidebar links (Authority > School links, /authority/school-links).

  Creates (only if missing):
    dbo.Hybrid_School_Link_Hidden  (SchoolID, LinkID) = that dbo.Link_Pages link is hidden for that school, for all its users incl. the Admin.
                                   No row = visible, so every existing school stays exactly as it is.
    dbo.Hybrid_School_Link_Audit   every hide / show with who and when.
  Registers the new authority page in dbo.Authority_Link_Pages (PageURL /authority/school-links, category "Page Link"
  or the first existing category) so it can be granted to a Sub-Authority in Page Access. The main Authority always has it.

  It never deletes or changes existing rows, hides nothing by itself and grants nothing.

  HOW TO USE (EduHybrid and live Edu - run it yourself):
    1. Run as-is: @Apply = 0 -> READ-ONLY report (what exists, what would be created).
    2. Set @Apply = 1 and run again. Safe to re-run (every step is guarded by IF NOT EXISTS / OBJECT_ID / COL_LENGTH).
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @Apply BIT = 0;   -- 0 = check only (default), 1 = create

PRINT '== Current state ==';
SELECT
    CAST(CASE WHEN OBJECT_ID(N'dbo.Hybrid_School_Link_Hidden', N'U') IS NULL THEN 0 ELSE 1 END AS BIT) AS HiddenTableExists,
    CAST(CASE WHEN OBJECT_ID(N'dbo.Hybrid_School_Link_Audit', N'U') IS NULL THEN 0 ELSE 1 END AS BIT) AS AuditTableExists,
    (SELECT COUNT(*) FROM dbo.Link_Pages) AS AdminLinks,
    (SELECT TOP (1) LinkID FROM dbo.Authority_Link_Pages WHERE LTRIM(RTRIM(PageURL)) = N'/authority/school-links') AS AuthorityPageLinkID;

IF @Apply = 0
BEGIN
    PRINT 'READ-ONLY: nothing changed. Set @Apply = 1 to create the tables and register the page.';
    RETURN;
END

BEGIN TRAN;

IF OBJECT_ID(N'dbo.Hybrid_School_Link_Hidden', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hybrid_School_Link_Hidden
    (
        SchoolID INT           NOT NULL,
        LinkID   INT           NOT NULL,
        HiddenBy NVARCHAR(256) NOT NULL CONSTRAINT DF_Hybrid_School_Link_Hidden_By DEFAULT (N''),
        HiddenAt DATETIME2(0)  NOT NULL CONSTRAINT DF_Hybrid_School_Link_Hidden_At DEFAULT (SYSDATETIME()),
        CONSTRAINT PK_Hybrid_School_Link_Hidden PRIMARY KEY CLUSTERED (SchoolID, LinkID)
    );
    PRINT 'Created dbo.Hybrid_School_Link_Hidden';
END
IF COL_LENGTH(N'dbo.Hybrid_School_Link_Hidden', N'HiddenBy') IS NULL
    ALTER TABLE dbo.Hybrid_School_Link_Hidden ADD HiddenBy NVARCHAR(256) NOT NULL CONSTRAINT DF_Hybrid_School_Link_Hidden_By2 DEFAULT (N'');
IF COL_LENGTH(N'dbo.Hybrid_School_Link_Hidden', N'HiddenAt') IS NULL
    ALTER TABLE dbo.Hybrid_School_Link_Hidden ADD HiddenAt DATETIME2(0) NOT NULL CONSTRAINT DF_Hybrid_School_Link_Hidden_At2 DEFAULT (SYSDATETIME());

IF OBJECT_ID(N'dbo.Hybrid_School_Link_Audit', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hybrid_School_Link_Audit
    (
        AuditID   BIGINT IDENTITY(1, 1) NOT NULL CONSTRAINT PK_Hybrid_School_Link_Audit PRIMARY KEY CLUSTERED,
        SchoolID  INT           NOT NULL,
        LinkID    INT           NOT NULL,
        Action    NVARCHAR(10)  NOT NULL,   -- Hide / Show
        ChangedBy NVARCHAR(256) NOT NULL,
        ChangedAt DATETIME2(0)  NOT NULL CONSTRAINT DF_Hybrid_School_Link_Audit_At DEFAULT (SYSDATETIME())
    );
    CREATE INDEX IX_Hybrid_School_Link_Audit_School ON dbo.Hybrid_School_Link_Audit (SchoolID, AuditID DESC);
    PRINT 'Created dbo.Hybrid_School_Link_Audit';
END

IF NOT EXISTS (SELECT 1 FROM dbo.Authority_Link_Pages WHERE LTRIM(RTRIM(PageURL)) = N'/authority/school-links')
BEGIN
    DECLARE @Cat INT = (SELECT TOP (1) LinkCategoryID FROM dbo.Authority_Link_Category
                        WHERE LTRIM(RTRIM(Category)) IN (N'Page Link', N'Page Links', N'Basic Option')
                        ORDER BY CASE WHEN LTRIM(RTRIM(Category)) LIKE N'Page Link%' THEN 0 ELSE 1 END, LinkCategoryID);
    IF @Cat IS NULL
        SET @Cat = (SELECT TOP (1) LinkCategoryID FROM dbo.Authority_Link_Category ORDER BY ISNULL(Ascending, 0), LinkCategoryID);
    IF @Cat IS NOT NULL
    BEGIN
        INSERT INTO dbo.Authority_Link_Pages (LinkCategoryID, SubCategoryID, RoleId, PageURL, PageTitle, Ascending)
        VALUES (@Cat, NULL, NULL, N'/authority/school-links', N'School Links',
                (SELECT ISNULL(MAX(x.Ascending), 0) + 1 FROM dbo.Authority_Link_Pages AS x WHERE x.LinkCategoryID = @Cat));
        PRINT 'Registered /authority/school-links in dbo.Authority_Link_Pages';
    END
    ELSE
        PRINT 'No authority category found: the page stays main-Authority only (nothing registered).';
END

COMMIT;

SELECT
    CAST(CASE WHEN OBJECT_ID(N'dbo.Hybrid_School_Link_Hidden', N'U') IS NULL THEN 0 ELSE 1 END AS BIT) AS HiddenTableExists,
    CAST(CASE WHEN OBJECT_ID(N'dbo.Hybrid_School_Link_Audit', N'U') IS NULL THEN 0 ELSE 1 END AS BIT) AS AuditTableExists,
    (SELECT TOP (1) LinkID FROM dbo.Authority_Link_Pages WHERE LTRIM(RTRIM(PageURL)) = N'/authority/school-links') AS AuthorityPageLinkID;
