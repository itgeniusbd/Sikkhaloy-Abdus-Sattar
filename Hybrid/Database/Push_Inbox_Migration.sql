/* =====================================================================================================================
   Push_Inbox_Migration.sql  (guardian + teacher notification inbox)

   One row per person per push (not per phone), so the student portal and the teacher portal can list what was sent,
   with date/time, source and read/unread. The SyncApi also creates this table the first time the inbox is used;
   this script is the same change, for running it yourself on EduHybrid / Edu.

   HOW TO RUN (SSMS): @Apply = 0 previews, @Apply = 1 applies. Safe to run again.
   ROLLBACK: DROP TABLE dbo.Hybrid_Push_Inbox;
   ===================================================================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Apply bit = 0;

DECLARE @steps TABLE (N int IDENTITY(1,1), Step nvarchar(200), Needed bit, Sql nvarchar(max));

INSERT @steps (Step, Needed, Sql) VALUES
(N'Table dbo.Hybrid_Push_Inbox',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_Push_Inbox', N'U') IS NULL THEN 1 ELSE 0 END,
 N'CREATE TABLE dbo.Hybrid_Push_Inbox
   (
       InboxID         bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Hybrid_Push_Inbox PRIMARY KEY CLUSTERED,
       LogID           bigint         NOT NULL,
       SchoolID        int            NOT NULL,
       UserType        nvarchar(20)   NOT NULL,
       RegistrationID  int            NOT NULL CONSTRAINT DF_Hybrid_Push_Inbox_Reg DEFAULT (0),
       StudentID       int            NOT NULL CONSTRAINT DF_Hybrid_Push_Inbox_Student DEFAULT (0),
       TeacherID       int            NOT NULL CONSTRAINT DF_Hybrid_Push_Inbox_Teacher DEFAULT (0),
       Kind            nvarchar(20)   NOT NULL,
       Title           nvarchar(200)  NOT NULL CONSTRAINT DF_Hybrid_Push_Inbox_Title DEFAULT (N''''),
       Body            nvarchar(1000) NOT NULL CONSTRAINT DF_Hybrid_Push_Inbox_Body DEFAULT (N''''),
       Url             nvarchar(300)  NULL,
       CreatedAt       datetime       NOT NULL CONSTRAINT DF_Hybrid_Push_Inbox_Created DEFAULT (GETDATE()),
       ReadAt          datetime       NULL
   );'),
(N'UX_Hybrid_Push_Inbox_User',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_Push_Inbox', N'U') IS NOT NULL
        AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Push_Inbox') AND name = N'UX_Hybrid_Push_Inbox_User')
      THEN 1
      WHEN OBJECT_ID(N'dbo.Hybrid_Push_Inbox', N'U') IS NULL THEN 1
      ELSE 0 END,
 N'CREATE UNIQUE NONCLUSTERED INDEX UX_Hybrid_Push_Inbox_User
       ON dbo.Hybrid_Push_Inbox (LogID, SchoolID, UserType, RegistrationID, StudentID, TeacherID);'),
(N'IX_Hybrid_Push_Inbox_Lookup',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_Push_Inbox', N'U') IS NOT NULL
        AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Push_Inbox') AND name = N'IX_Hybrid_Push_Inbox_Lookup')
      THEN 1
      WHEN OBJECT_ID(N'dbo.Hybrid_Push_Inbox', N'U') IS NULL THEN 1
      ELSE 0 END,
 N'CREATE NONCLUSTERED INDEX IX_Hybrid_Push_Inbox_Lookup
       ON dbo.Hybrid_Push_Inbox (SchoolID, UserType, StudentID, TeacherID, RegistrationID, CreatedAt DESC)
       INCLUDE (ReadAt, Kind, LogID);');

SELECT N AS [#], Step, CASE WHEN Needed = 1 THEN N'MISSING - will be created' ELSE N'OK (exists)' END AS State
FROM @steps ORDER BY N;

IF @Apply = 0
BEGIN
    PRINT N'Preview only (@Apply = 0). Nothing was changed. Set @Apply = 1 to apply the MISSING steps.';
    RETURN;
END;

IF NOT EXISTS (SELECT 1 FROM @steps WHERE Needed = 1)
BEGIN
    PRINT N'Nothing to do - everything already exists.';
    RETURN;
END;

DECLARE @n int, @step nvarchar(200), @sql nvarchar(max);
BEGIN TRY
    BEGIN TRAN;
    DECLARE c CURSOR LOCAL FAST_FORWARD FOR SELECT N, Step, Sql FROM @steps WHERE Needed = 1 ORDER BY N;
    OPEN c;
    FETCH NEXT FROM c INTO @n, @step, @sql;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        PRINT CONCAT(N'Applying #', @n, N': ', @step);
        EXEC sys.sp_executesql @sql;
        FETCH NEXT FROM c INTO @n, @step, @sql;
    END;
    CLOSE c;
    DEALLOCATE c;
    COMMIT;
    PRINT N'Done. Run again with @Apply = 0 to verify (all steps must say OK).';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK;
    DECLARE @err nvarchar(2048) = CONCAT(N'FAILED at #', @n, N' (', @step, N'): ', ERROR_MESSAGE(), N' - nothing was changed.');
    RAISERROR(@err, 16, 1);
END CATCH;
