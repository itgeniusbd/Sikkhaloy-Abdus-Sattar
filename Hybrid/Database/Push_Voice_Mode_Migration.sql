/*
=====================================================================================================================
   Push_Voice_Mode_Migration.sql  (Hybrid push notifications: attendance / payment as text, voice, or both)

   WHAT IT DOES (idempotent; every step checks first). Only TWO NEW COLUMNS on dbo.Hybrid_Push_Setting, no row is
   changed (existing schools keep text-only because the default is 'text'):
     1. AttendanceMode  nvarchar(10) NOT NULL DEFAULT 'text'   text | voice | both   (entry, exit, late, absent push)
     2. PaymentMode     nvarchar(10) NOT NULL DEFAULT 'text'   text | voice | both   (fee receipt, sale, due push)
   Needs dbo.Hybrid_Push_Setting to exist (Push_Notification_Migration.sql).

   HOW TO RUN (SSMS, on the target database - EduHybrid first, then live Edu):
     1. Leave @Apply = 0 and execute: PREVIEW only, prints what is missing, changes nothing.
     2. Set   @Apply = 1 and execute: adds the missing columns in ONE transaction (all or nothing).
     3. Run again with @Apply = 0: both lines must say "OK (exists)".
   ORDER: run it BEFORE (or together with) deploying the new SyncApi. Without it the API keeps working: pushes stay
          text-only and the settings page says the voice choice cannot be saved yet.

   ROLLBACK (only if you want to remove the feature):
       ALTER TABLE dbo.Hybrid_Push_Setting DROP CONSTRAINT DF_Hybrid_Push_Setting_AttMode;
       ALTER TABLE dbo.Hybrid_Push_Setting DROP CONSTRAINT DF_Hybrid_Push_Setting_PayMode;
       ALTER TABLE dbo.Hybrid_Push_Setting DROP COLUMN AttendanceMode, PaymentMode;
=====================================================================================================================
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Apply bit = 0;   -- 0 = preview only, 1 = apply

IF OBJECT_ID(N'dbo.Hybrid_Push_Setting', N'U') IS NULL
BEGIN
    RAISERROR(N'dbo.Hybrid_Push_Setting does not exist. Run Push_Notification_Migration.sql first.', 16, 1);
    RETURN;
END;

DECLARE @steps TABLE (N int IDENTITY(1,1), Step nvarchar(200), Needed bit, Sql nvarchar(max));

INSERT @steps (Step, Needed, Sql) VALUES
(N'Column dbo.Hybrid_Push_Setting.AttendanceMode',
 CASE WHEN COL_LENGTH(N'dbo.Hybrid_Push_Setting', N'AttendanceMode') IS NULL THEN 1 ELSE 0 END,
 N'ALTER TABLE dbo.Hybrid_Push_Setting
       ADD AttendanceMode nvarchar(10) NOT NULL CONSTRAINT DF_Hybrid_Push_Setting_AttMode DEFAULT (N''text'');'),
(N'Column dbo.Hybrid_Push_Setting.PaymentMode',
 CASE WHEN COL_LENGTH(N'dbo.Hybrid_Push_Setting', N'PaymentMode') IS NULL THEN 1 ELSE 0 END,
 N'ALTER TABLE dbo.Hybrid_Push_Setting
       ADD PaymentMode nvarchar(10) NOT NULL CONSTRAINT DF_Hybrid_Push_Setting_PayMode DEFAULT (N''text'');');

-- Preview
SELECT N AS [#], Step, CASE WHEN Needed = 1 THEN N'MISSING - will be added' ELSE N'OK (exists)' END AS State
FROM @steps ORDER BY N;

IF @Apply = 0
BEGIN
    PRINT N'Preview only (@Apply = 0). Nothing was changed. Set @Apply = 1 to add the MISSING columns.';
    RETURN;
END;

IF NOT EXISTS (SELECT 1 FROM @steps WHERE Needed = 1)
BEGIN
    PRINT N'Nothing to do - both columns already exist.';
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
    PRINT N'Done. Run again with @Apply = 0 to verify (both steps must say OK).';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK;
    DECLARE @err nvarchar(2048) = CONCAT(N'FAILED at #', @n, N' (', @step, N'): ', ERROR_MESSAGE(), N' - nothing was changed.');
    RAISERROR(@err, 16, 1);
END CATCH;