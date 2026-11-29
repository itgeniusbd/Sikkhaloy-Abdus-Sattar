/* =====================================================================================================================
   Push_Notification_Migration.sql  (Hybrid free Web Push notifications - VAPID, no OneSignal / Firebase account)

   WHAT IT DOES (idempotent; safe to run again - every step checks first). Only NEW tables + indexes, no existing
   table or row is touched:
     1. dbo.Hybrid_Push_Subscription  one row per (browser device x signed-in user). The same phone can hold several
                                      users (siblings on one guardian phone). Endpoint = the browser push service URL,
                                      P256dh / Auth = the browser's encryption keys (not secrets of ours, but keep the
                                      table private: anybody holding them plus our VAPID private key can push).
          + UX_Hybrid_Push_Subscription_User (EndpointHash, SchoolID, UserType, RegistrationID, StudentID, TeacherID)
          + IX_Hybrid_Push_Subscription_Student (SchoolID, StudentID, IsActive)
          + IX_Hybrid_Push_Subscription_School (SchoolID, UserType, IsActive)
     2. dbo.Hybrid_Push_Setting       per school: push on/off, per event on/off, "পুশ গেলে SMS পাঠাবে না".
                                      No row = defaults (push ON for every event, SMS skipping OFF).
     3. dbo.Hybrid_Push_Log           one row per send job (manual send, notice, result, one student's attendance /
                                      receipt) with target / sent / failed / expired counts.
          + IX_Hybrid_Push_Log_School (SchoolID, CreatedAt DESC), IX_Hybrid_Push_Log_Ref (SchoolID, Kind, RefKey)

   HOW TO RUN (SSMS, on the target database - EduHybrid first, then live Edu):
     1. Leave @Apply = 0 and execute: PREVIEW only, prints what is missing, changes nothing.
     2. Set   @Apply = 1 and execute: applies the missing steps in ONE transaction (all or nothing).
     3. Run again with @Apply = 0: every line must say "OK (exists)".
   ORDER: run this BEFORE (or together with) deploying the new SyncApi. Without it the API keeps working: no banner,
          no pushes, the /sms/push page says the database is not ready.

   ROLLBACK (only if you want to remove the feature completely):
       DROP TABLE dbo.Hybrid_Push_Log; DROP TABLE dbo.Hybrid_Push_Setting; DROP TABLE dbo.Hybrid_Push_Subscription;
   ===================================================================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;

DECLARE @Apply bit = 1;   -- 0 = preview only, 1 = apply

DECLARE @steps TABLE (N int IDENTITY(1,1), Step nvarchar(200), Needed bit, Sql nvarchar(max));

INSERT @steps (Step, Needed, Sql) VALUES
(N'Table dbo.Hybrid_Push_Subscription',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_Push_Subscription', N'U') IS NULL THEN 1 ELSE 0 END,
 N'CREATE TABLE dbo.Hybrid_Push_Subscription
   (
       SubscriptionID  bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Hybrid_Push_Subscription PRIMARY KEY CLUSTERED,
       SchoolID        int            NOT NULL,
       UserType        nvarchar(20)   NOT NULL,   -- Admin | Sub-Admin | Teacher | Student (student = guardian login)
       RegistrationID  int            NOT NULL CONSTRAINT DF_Hybrid_Push_Subscription_Reg DEFAULT (0),
       StudentID       int            NOT NULL CONSTRAINT DF_Hybrid_Push_Subscription_Student DEFAULT (0),
       TeacherID       int            NOT NULL CONSTRAINT DF_Hybrid_Push_Subscription_Teacher DEFAULT (0),
       Endpoint        nvarchar(2000) NOT NULL,   -- browser push service URL (fcm.googleapis.com, web.push.apple.com, ...)
       EndpointHash    binary(32)     NOT NULL,   -- SHA-256 of Endpoint (UTF-8), set by the SyncApi; unique key part
       P256dh          nvarchar(200)  NOT NULL,   -- browser public key (base64url)
       Auth            nvarchar(100)  NOT NULL,   -- browser auth secret (base64url)
       UserAgent       nvarchar(400)  NULL,
       CreatedAt       datetime       NOT NULL CONSTRAINT DF_Hybrid_Push_Subscription_Created DEFAULT (GETDATE()),
       LastSeen        datetime       NOT NULL CONSTRAINT DF_Hybrid_Push_Subscription_Seen DEFAULT (GETDATE()),
       LastSuccessAt   datetime       NULL,
       FailCount       int            NOT NULL CONSTRAINT DF_Hybrid_Push_Subscription_Fail DEFAULT (0),
       LastError       nvarchar(400)  NULL,
       IsActive        bit            NOT NULL CONSTRAINT DF_Hybrid_Push_Subscription_Active DEFAULT (1)
   );'),
(N'UX_Hybrid_Push_Subscription_User (one row per device x user)',
 CASE WHEN NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Push_Subscription')
                       AND name = N'UX_Hybrid_Push_Subscription_User') THEN 1 ELSE 0 END,
 N'CREATE UNIQUE NONCLUSTERED INDEX UX_Hybrid_Push_Subscription_User
       ON dbo.Hybrid_Push_Subscription (EndpointHash, SchoolID, UserType, RegistrationID, StudentID, TeacherID);'),
(N'IX_Hybrid_Push_Subscription_Student',
 CASE WHEN NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Push_Subscription')
                       AND name = N'IX_Hybrid_Push_Subscription_Student') THEN 1 ELSE 0 END,
 N'CREATE NONCLUSTERED INDEX IX_Hybrid_Push_Subscription_Student
       ON dbo.Hybrid_Push_Subscription (SchoolID, StudentID, IsActive);'),
(N'IX_Hybrid_Push_Subscription_School',
 CASE WHEN NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Push_Subscription')
                       AND name = N'IX_Hybrid_Push_Subscription_School') THEN 1 ELSE 0 END,
 N'CREATE NONCLUSTERED INDEX IX_Hybrid_Push_Subscription_School
       ON dbo.Hybrid_Push_Subscription (SchoolID, UserType, IsActive);'),
(N'Table dbo.Hybrid_Push_Setting',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_Push_Setting', N'U') IS NULL THEN 1 ELSE 0 END,
 N'CREATE TABLE dbo.Hybrid_Push_Setting
   (
       SchoolID           int      NOT NULL CONSTRAINT PK_Hybrid_Push_Setting PRIMARY KEY CLUSTERED,
       Enabled            bit      NOT NULL CONSTRAINT DF_Hybrid_Push_Setting_Enabled DEFAULT (1),
       NoticeOn           bit      NOT NULL CONSTRAINT DF_Hybrid_Push_Setting_Notice DEFAULT (1),
       HomeworkOn         bit      NOT NULL CONSTRAINT DF_Hybrid_Push_Setting_Homework DEFAULT (1),
       AttendanceOn       bit      NOT NULL CONSTRAINT DF_Hybrid_Push_Setting_Attendance DEFAULT (1),
       PaymentOn          bit      NOT NULL CONSTRAINT DF_Hybrid_Push_Setting_Payment DEFAULT (1),
       ResultOn           bit      NOT NULL CONSTRAINT DF_Hybrid_Push_Setting_Result DEFAULT (1),
       SkipSmsWhenPushed  bit      NOT NULL CONSTRAINT DF_Hybrid_Push_Setting_SkipSms DEFAULT (0),  -- fee receipt SMS
       SkipAttendanceSms  bit      NOT NULL CONSTRAINT DF_Hybrid_Push_Setting_SkipAtt DEFAULT (0),  -- absent / late SMS
       UpdatedAt          datetime NOT NULL CONSTRAINT DF_Hybrid_Push_Setting_Updated DEFAULT (GETDATE()),
       UpdatedBy          int      NULL         -- RegistrationID
   );'),
(N'Table dbo.Hybrid_Push_Log',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_Push_Log', N'U') IS NULL THEN 1 ELSE 0 END,
 N'CREATE TABLE dbo.Hybrid_Push_Log
   (
       LogID          bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Hybrid_Push_Log PRIMARY KEY CLUSTERED,
       SchoolID       int            NOT NULL,
       Kind           nvarchar(20)   NOT NULL,   -- manual | test | notice | homework | result | attendance | payment
       RefKey         nvarchar(100)  NULL,       -- de-duplication key (e.g. att:StudentID:yyyyMMdd)
       Title          nvarchar(200)  NOT NULL CONSTRAINT DF_Hybrid_Push_Log_Title DEFAULT (N''''),
       Body           nvarchar(1000) NOT NULL CONSTRAINT DF_Hybrid_Push_Log_Body DEFAULT (N''''),
       Url            nvarchar(300)  NULL,
       Audience       nvarchar(200)  NULL,
       Targets        int            NOT NULL CONSTRAINT DF_Hybrid_Push_Log_Targets DEFAULT (0),
       Sent           int            NOT NULL CONSTRAINT DF_Hybrid_Push_Log_Sent DEFAULT (0),
       Failed         int            NOT NULL CONSTRAINT DF_Hybrid_Push_Log_Failed DEFAULT (0),
       Expired        int            NOT NULL CONSTRAINT DF_Hybrid_Push_Log_Expired DEFAULT (0),
       Status         nvarchar(20)   NOT NULL CONSTRAINT DF_Hybrid_Push_Log_Status DEFAULT (N''queued''),
       CreatedAt      datetime       NOT NULL CONSTRAINT DF_Hybrid_Push_Log_Created DEFAULT (GETDATE()),
       FinishedAt     datetime       NULL,
       CreatedBy      int            NULL,       -- RegistrationID (manual send)
       CreatedByName  nvarchar(100)  NULL
   );'),
(N'IX_Hybrid_Push_Log_School',
 CASE WHEN NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Push_Log')
                       AND name = N'IX_Hybrid_Push_Log_School') THEN 1 ELSE 0 END,
 N'CREATE NONCLUSTERED INDEX IX_Hybrid_Push_Log_School ON dbo.Hybrid_Push_Log (SchoolID, CreatedAt DESC);'),
(N'IX_Hybrid_Push_Log_Ref',
 CASE WHEN NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Push_Log')
                       AND name = N'IX_Hybrid_Push_Log_Ref') THEN 1 ELSE 0 END,
 N'CREATE NONCLUSTERED INDEX IX_Hybrid_Push_Log_Ref ON dbo.Hybrid_Push_Log (SchoolID, Kind, RefKey);');

-- Preview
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
