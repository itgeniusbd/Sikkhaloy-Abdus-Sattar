/*
=====================================================================================================================
   Push_Auto_Due_Migration.sql  (Hybrid push: automatic due push after a fee's end date has passed)

   WHAT IT DOES (idempotent). ONE NEW COLUMN on dbo.Hybrid_Push_Setting, no row is changed (every school stays OFF):
     AutoDueOn  bit NOT NULL DEFAULT 0   1 = after a fee's end date passes, the guardian of every student who still owes gets the
                                         due push once per end date (text / voice / both by PaymentMode).
   No other table is needed: "already sent" is the existing dbo.Hybrid_Push_Log row with RefKey 'dueauto:{StudentID}:{yyyyMMdd}'.
   Needs dbo.Hybrid_Push_Setting (Push_Notification_Migration.sql).

   HOW TO RUN (SSMS, target database - EduHybrid first, then live Edu):
     1. @Apply = 0, execute: PREVIEW, prints what is missing, changes nothing.
     2. @Apply = 1, execute: adds the column in one transaction.
     3. @Apply = 0 again: the line must say "OK (exists)".
   ORDER: run it BEFORE (or together with) deploying the new SyncApi. Without it the API keeps working; the switch just cannot be saved.

   ROLLBACK:
       ALTER TABLE dbo.Hybrid_Push_Setting DROP CONSTRAINT DF_Hybrid_Push_Setting_AutoDue;
       ALTER TABLE dbo.Hybrid_Push_Setting DROP COLUMN AutoDueOn;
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

DECLARE @needed bit = CASE WHEN COL_LENGTH(N'dbo.Hybrid_Push_Setting', N'AutoDueOn') IS NULL THEN 1 ELSE 0 END;

SELECT N'Column dbo.Hybrid_Push_Setting.AutoDueOn' AS Step,
       CASE WHEN @needed = 1 THEN N'MISSING - will be added' ELSE N'OK (exists)' END AS State;

IF @Apply = 0
BEGIN
    PRINT N'Preview only (@Apply = 0). Nothing was changed. Set @Apply = 1 to add the missing column.';
    RETURN;
END;

IF @needed = 0
BEGIN
    PRINT N'Nothing to do - the column already exists.';
    RETURN;
END;

BEGIN TRY
    BEGIN TRAN;
    EXEC sys.sp_executesql N'ALTER TABLE dbo.Hybrid_Push_Setting
        ADD AutoDueOn bit NOT NULL CONSTRAINT DF_Hybrid_Push_Setting_AutoDue DEFAULT (0);';
    COMMIT;
    PRINT N'Done. Run again with @Apply = 0 to verify.';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK;
    DECLARE @err nvarchar(2048) = CONCAT(N'FAILED: ', ERROR_MESSAGE(), N' - nothing was changed.');
    RAISERROR(@err, 16, 1);
END CATCH;
