/* =====================================================================================================================
   Face_Attendance_Migration.sql  (Hybrid: face + GPS attendance for students and teachers/staff)

   WHAT IT DOES (idempotent; safe to run again - every step checks first). Only NEW tables + indexes. No existing table,
   trigger or row is touched: the punches themselves are written by the SyncApi into the EXISTING attendance tables
   (dbo.Attendance_Record / dbo.Employee_Attendance_Record, IsFromDevice = 1), so fines, leave, SMS and reports keep
   working. The tables below only hold the settings, the enrolled faces, the registered devices and the proof / score /
   GPS side record of every punch.
     1. dbo.Hybrid_Face_Setting   per school: institution latitude / longitude / radius (default 50 m), enable flags
                                  (gate tablet, teacher phone), liveness (blink / head-turn) per user type, match
                                  threshold, "reject mock location".
     2. dbo.Hybrid_Face_Enroll    enrolled faces: several rows (photos) per student / employee. Descriptor = 128 float32
                                  (512 bytes, computed in the browser), small JPEG photo + thumbnail (proof of who the
                                  face belongs to), consent date + the office user who took the consent.
          + IX_Hybrid_Face_Enroll_Person (SchoolID, UserType, PersonID, IsActive)
     3. dbo.Hybrid_Face_Device    registered gate tablets / teacher phones. Only the SHA-256 of the device token is stored.
          + UX_Hybrid_Face_Device_Token (TokenHash)
          + IX_Hybrid_Face_Device_School (SchoolID, IsActive)
     4. dbo.Hybrid_Face_Punch     one row per punch attempt: outcome, reason, flags, review state, face distance, GPS,
                                  distance to the institution, device time vs SERVER receive time, proof image path
                                  (the image file is kept in SyncApi\App_Data\face-proof, not under wwwroot), link to the
                                  attendance row it created.
          + UX_Hybrid_Face_Punch_Client (SchoolID, ClientPunchId) WHERE ClientPunchId IS NOT NULL  (offline queue retry)
          + IX_Hybrid_Face_Punch_Review (SchoolID, ReviewState, ServerTime DESC)
          + IX_Hybrid_Face_Punch_Person (SchoolID, UserType, PersonID, ServerTime DESC)

   HOW TO RUN (SSMS, on the target database - local EduHybrid first, then live Edu: you run it yourself):
     1. Leave @Apply = 0 and execute: PREVIEW only, prints what is missing, changes nothing.
     2. Set   @Apply = 1 and execute: applies the missing steps in ONE transaction (all or nothing).
     3. Run again with @Apply = 0: every line must say "OK (exists)".
   ORDER: run this BEFORE deploying the new SyncApi / Web build. Without it the API keeps working: the face pages
          just say the database is not ready. Then run Face_Attendance_Pages_Register.sql (optional, Page Access).

   ROLLBACK (only if you want to remove the feature completely):
       DROP TABLE dbo.Hybrid_Face_Punch; DROP TABLE dbo.Hybrid_Face_Device;
       DROP TABLE dbo.Hybrid_Face_Enroll; DROP TABLE dbo.Hybrid_Face_Setting;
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

DECLARE @Apply bit = 0;   -- 0 = preview only, 1 = apply

DECLARE @steps TABLE (N int IDENTITY(1,1), Step nvarchar(200), Needed bit, Sql nvarchar(max));

INSERT @steps (Step, Needed, Sql) VALUES
(N'Table dbo.Hybrid_Face_Setting',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_Face_Setting', N'U') IS NULL THEN 1 ELSE 0 END,
 N'CREATE TABLE dbo.Hybrid_Face_Setting
   (
       SchoolID            int           NOT NULL CONSTRAINT PK_Hybrid_Face_Setting PRIMARY KEY CLUSTERED,
       Latitude            decimal(9,6)  NULL,        -- institution point (WGS84)
       Longitude           decimal(9,6)  NULL,
       RadiusMeters        int           NOT NULL CONSTRAINT DF_Hybrid_Face_Setting_Radius DEFAULT (50),
       KioskEnabled        bit           NOT NULL CONSTRAINT DF_Hybrid_Face_Setting_Kiosk DEFAULT (0),
       TeacherPhoneEnabled bit           NOT NULL CONSTRAINT DF_Hybrid_Face_Setting_Phone DEFAULT (0),
       StudentLiveness     bit           NOT NULL CONSTRAINT DF_Hybrid_Face_Setting_StuLive DEFAULT (0),
       TeacherLiveness     bit           NOT NULL CONSTRAINT DF_Hybrid_Face_Setting_TchLive DEFAULT (1),
       LivenessMode        nvarchar(10)  NOT NULL CONSTRAINT DF_Hybrid_Face_Setting_Mode DEFAULT (N''Blink''),   -- Blink | Turn
       MaxDistance         float         NOT NULL CONSTRAINT DF_Hybrid_Face_Setting_MaxDist DEFAULT (0.50),     -- face distance accepted (lower = stricter)
       LowScoreMargin      float         NOT NULL CONSTRAINT DF_Hybrid_Face_Setting_Margin DEFAULT (0.08),      -- accepted but flagged for review inside MaxDistance - margin
       RejectMock          bit           NOT NULL CONSTRAINT DF_Hybrid_Face_Setting_Mock DEFAULT (1),
       UpdatedAt           datetime      NOT NULL CONSTRAINT DF_Hybrid_Face_Setting_Upd DEFAULT (GETDATE()),
       UpdatedBy           nvarchar(100) NULL
   );'),
(N'Table dbo.Hybrid_Face_Enroll',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_Face_Enroll', N'U') IS NULL THEN 1 ELSE 0 END,
 N'CREATE TABLE dbo.Hybrid_Face_Enroll
   (
       EnrollID    bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Hybrid_Face_Enroll PRIMARY KEY CLUSTERED,
       SchoolID    int            NOT NULL,
       UserType    char(1)        NOT NULL,   -- S = student (PersonID = StudentID), T = teacher / staff (PersonID = EmployeeID)
       PersonID    int            NOT NULL,
       Descriptor  varbinary(512) NOT NULL,   -- 128 x float32 little endian (face-api.js descriptor)
       Photo       varbinary(max) NULL,       -- small JPEG of the enrolled face
       Thumb       varbinary(max) NULL,       -- ~96 px JPEG shown on the gate screen
       ConsentAt   datetime       NOT NULL,   -- consent of the person (or guardian) to keep the face for attendance
       ConsentBy   nvarchar(100)  NULL,       -- office user who recorded the consent
       CreatedAt   datetime       NOT NULL CONSTRAINT DF_Hybrid_Face_Enroll_Created DEFAULT (GETDATE()),
       IsActive    bit            NOT NULL CONSTRAINT DF_Hybrid_Face_Enroll_Active DEFAULT (1)
   );'),
(N'IX_Hybrid_Face_Enroll_Person',
 CASE WHEN NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Face_Enroll')
                       AND name = N'IX_Hybrid_Face_Enroll_Person') THEN 1 ELSE 0 END,
 N'CREATE NONCLUSTERED INDEX IX_Hybrid_Face_Enroll_Person ON dbo.Hybrid_Face_Enroll (SchoolID, UserType, PersonID, IsActive);'),
(N'Table dbo.Hybrid_Face_Device',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_Face_Device', N'U') IS NULL THEN 1 ELSE 0 END,
 N'CREATE TABLE dbo.Hybrid_Face_Device
   (
       DeviceID    int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Hybrid_Face_Device PRIMARY KEY CLUSTERED,
       SchoolID    int           NOT NULL,
       Name        nvarchar(100) NOT NULL,
       Kind        nvarchar(10)  NOT NULL,    -- Kiosk (gate tablet) | Phone
       TokenHash   binary(32)    NOT NULL,    -- SHA-256 of the device token (the token itself is shown once, never stored)
       CreatedAt   datetime      NOT NULL CONSTRAINT DF_Hybrid_Face_Device_Created DEFAULT (GETDATE()),
       CreatedBy   nvarchar(100) NULL,
       LastSeen    datetime      NULL,
       LastLat     float         NULL,
       LastLon     float         NULL,
       LastInside  bit           NULL,
       IsActive    bit           NOT NULL CONSTRAINT DF_Hybrid_Face_Device_Active DEFAULT (1),
       RevokedAt   datetime      NULL
   );'),
(N'UX_Hybrid_Face_Device_Token',
 CASE WHEN NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Face_Device')
                       AND name = N'UX_Hybrid_Face_Device_Token') THEN 1 ELSE 0 END,
 N'CREATE UNIQUE NONCLUSTERED INDEX UX_Hybrid_Face_Device_Token ON dbo.Hybrid_Face_Device (TokenHash);'),
(N'IX_Hybrid_Face_Device_School',
 CASE WHEN NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Face_Device')
                       AND name = N'IX_Hybrid_Face_Device_School') THEN 1 ELSE 0 END,
 N'CREATE NONCLUSTERED INDEX IX_Hybrid_Face_Device_School ON dbo.Hybrid_Face_Device (SchoolID, IsActive);'),
(N'Table dbo.Hybrid_Face_Punch',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_Face_Punch', N'U') IS NULL THEN 1 ELSE 0 END,
 N'CREATE TABLE dbo.Hybrid_Face_Punch
   (
       PunchID        bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Hybrid_Face_Punch PRIMARY KEY CLUSTERED,
       SchoolID       int           NOT NULL,
       UserType       char(1)       NOT NULL,   -- S | T
       PersonID       int           NOT NULL,
       DeviceID       int           NULL,       -- NULL = teacher''s own logged-in phone / browser
       Source         nvarchar(10)  NOT NULL,   -- Kiosk | Phone
       Outcome        nvarchar(12)  NOT NULL,   -- Applied | Duplicate | Rejected
       Reason         nvarchar(60)  NULL,       -- OK | NoMatch | Outside | NoGps | Mock | Liveness | NoSchedule | OffDay | Disabled ...
       Flags          nvarchar(120) NULL,       -- comma list: LowScore, RepeatImage, LateArrived, Mock, ConstantFix, NoLiveness
       ReviewState    nvarchar(10)  NOT NULL CONSTRAINT DF_Hybrid_Face_Punch_Review DEFAULT (N''None''),  -- None | Pending | Approved | Rejected
       ReviewedBy     nvarchar(100) NULL,
       ReviewedAt     datetime      NULL,
       Score          float         NULL,       -- face distance recomputed by the server (lower = better)
       Threshold      float         NULL,       -- MaxDistance in force when the punch was made
       LivenessPassed bit           NULL,
       Latitude       float         NULL,
       Longitude      float         NULL,
       AccuracyM      float         NULL,
       DistanceM      float         NULL,       -- haversine distance to the institution point, computed by the server
       IsMock         bit           NOT NULL CONSTRAINT DF_Hybrid_Face_Punch_Mock DEFAULT (0),
       ImageSha256    binary(32)    NULL,
       FaceHash       char(64)      NULL,       -- 256-bit gradient hash of the face crop (repeat-image check)
       ImagePath      nvarchar(260) NULL,       -- relative to SyncApi\App_Data\face-proof
       DeviceTime     datetime      NULL,       -- capture time reported by the device (NOT trusted)
       QueueAgeSec    int           NULL,       -- seconds the punch waited in the offline queue (device clock difference)
       ServerTime     datetime      NOT NULL CONSTRAINT DF_Hybrid_Face_Punch_Server DEFAULT (GETDATE()),  -- server receive time
       EffectiveTime  datetime      NULL,       -- time used for the attendance row (server time - queue age)
       ClientPunchId  uniqueidentifier NULL,    -- idempotency key from the device (offline queue retries)
       Attendance     nvarchar(20)  NULL,       -- Pre | Late | Late Abs written to the attendance row
       RecordID       int           NULL        -- AttendanceRecordID (S) or Employee_Attendance_RecordID (T)
   );'),
(N'UX_Hybrid_Face_Punch_Client',
 CASE WHEN NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Face_Punch')
                       AND name = N'UX_Hybrid_Face_Punch_Client') THEN 1 ELSE 0 END,
 N'CREATE UNIQUE NONCLUSTERED INDEX UX_Hybrid_Face_Punch_Client ON dbo.Hybrid_Face_Punch (SchoolID, ClientPunchId) WHERE ClientPunchId IS NOT NULL;'),
(N'IX_Hybrid_Face_Punch_Review',
 CASE WHEN NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Face_Punch')
                       AND name = N'IX_Hybrid_Face_Punch_Review') THEN 1 ELSE 0 END,
 N'CREATE NONCLUSTERED INDEX IX_Hybrid_Face_Punch_Review ON dbo.Hybrid_Face_Punch (SchoolID, ReviewState, ServerTime DESC);'),
(N'IX_Hybrid_Face_Punch_Person',
 CASE WHEN NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Face_Punch')
                       AND name = N'IX_Hybrid_Face_Punch_Person') THEN 1 ELSE 0 END,
 N'CREATE NONCLUSTERED INDEX IX_Hybrid_Face_Punch_Person ON dbo.Hybrid_Face_Punch (SchoolID, UserType, PersonID, ServerTime DESC);');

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
