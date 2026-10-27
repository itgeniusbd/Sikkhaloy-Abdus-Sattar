/* =====================================================================================================================
   Device_Push_Migration.sql  -  tables for the THIRD attendance path: devices that push punches straight to the server

   WHAT   Two tables (nothing in the old / desktop tables is altered, nothing is deleted):
            dbo.Hybrid_DevicePush_Device  one row per registered device: serial number (SN) -> school, hashed secret, clock offset, last seen
            dbo.Hybrid_DevicePush_Log     raw log of every punch a device pushed (nothing is lost; also the replay / duplicate guard)
          The old V2 table dbo.Device_Institution_Mapping is NOT used or changed (see Hybrid\docs\device-push-design.md).
          Item 7 (added later) adds ONE column to dbo.Hybrid_DevicePush_Device: TakeAttendance (per device: 1 = pushed punches become attendance, 0 = kept in
          the log only, status Disabled / DeviceOff). Default 1. It is independent of the desktop switch 'Is_Device_Attendance_Enable' (attendance settings page),
          so a school can keep desktop-software attendance OFF and still take attendance from pushed punches. The server works without this column (all
          devices then take attendance); run this script only to be able to switch a single device's attendance off on the Device push page.
          Deleting a device on the Device push page needs NO SQL: the device row is removed (its serial number is free for another school at once), the raw punch
          log rows stay (they carry SchoolID, so the history of the school is intact).
          Item 8 (added later) adds ONE nullable column to dbo.Hybrid_DevicePush_Device: ShortCodeHash binary(32) = the salted SHA-256 of an optional SHORT device
          code (10 easy symbols) that can be typed on the device keypad instead of the long secret (the address /dp/{code}/iclock/cdata ...). Only needed for that option: the
          server and the long secret work without it; 'Serial number only' needs neither the column nor any code. Existing rows get NULL (no short code).

   WHY    Attendance devices (ZKTeco ADMS / "cloud server" push) send punches to SyncApi (/iclock/cdata) without the tablet kiosk and
          without the desktop software. The punch then goes through the same decision, attendance rows, push + SMS code as the
          face path; only the way in is different.

   HOW TO RUN (SSMS on the target database - local EduHybrid first, then live Edu: you run it yourself, after a backup):
     1. Leave @Apply = 0 and execute: PREVIEW only (prints what is missing, creates nothing).
     2. Set @Apply = 1 and execute: creates the missing tables / indexes. Safe to run more than once.
     To undo: DROP TABLE dbo.Hybrid_DevicePush_Log; DROP TABLE dbo.Hybrid_DevicePush_Device;  (only these two, in this order)
              (only the new column: ALTER TABLE dbo.Hybrid_DevicePush_Device DROP CONSTRAINT DF_Hybrid_DevicePush_Device_Take; ALTER TABLE dbo.Hybrid_DevicePush_Device DROP COLUMN TakeAttendance;)
               (only the short code column: ALTER TABLE dbo.Hybrid_DevicePush_Device DROP COLUMN ShortCodeHash;)

   PRIVACY  The log holds the device user number (PIN) and the times only: no names, no photos, no fingerprints.
   ===================================================================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Apply bit = 0;   -- 0 = preview only (default), 1 = create

DECLARE @Plan TABLE (Seq int NOT NULL PRIMARY KEY, Item nvarchar(80) NOT NULL, Missing bit NOT NULL, Ddl nvarchar(max) NOT NULL);

INSERT INTO @Plan (Seq, Item, Missing, Ddl) VALUES
(1, N'table Hybrid_DevicePush_Device',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_DevicePush_Device', N'U') IS NULL THEN 1 ELSE 0 END,
 N'CREATE TABLE dbo.Hybrid_DevicePush_Device
   (
       DeviceID       int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Hybrid_DevicePush_Device PRIMARY KEY CLUSTERED,
       SchoolID       int           NOT NULL,
       SerialNumber   nvarchar(50)  NOT NULL,   -- the SN the device sends (?SN=...); one SN belongs to one school
       Name           nvarchar(100) NOT NULL,
       Location       nvarchar(200) NULL,
       IsActive       bit           NOT NULL CONSTRAINT DF_Hybrid_DevicePush_Device_Active DEFAULT (1),
       AuthMode       tinyint       NOT NULL CONSTRAINT DF_Hybrid_DevicePush_Device_Auth DEFAULT (0),  -- 0 = secret token required, 1 = serial number only (explicit opt-in)
       TokenHash      binary(32)    NULL,      -- SHA-256 of the device secret (shown once when made, never stored)
       AllowedIps     nvarchar(200) NULL,      -- optional: comma separated IPv4 / IPv6 addresses the device may call from
       ClockOffsetMin smallint      NOT NULL CONSTRAINT DF_Hybrid_DevicePush_Device_Offset DEFAULT (0), -- device clock minus school clock, minutes (device in UTC = -360)
       AttStamp       nvarchar(40)  NULL,      -- last ATTLOG Stamp the server accepted (echoed in the handshake so the device sends only newer logs)
       CreatedAt      datetime      NOT NULL CONSTRAINT DF_Hybrid_DevicePush_Device_Created DEFAULT (GETDATE()),
       CreatedBy      nvarchar(100) NULL,
       LastSeenAt     datetime      NULL,      -- any request (handshake, poll, push)
       LastSeenIp     nvarchar(45)  NULL,
       LastPushAt     datetime      NULL,      -- last request that carried punches
       LastPushCount  int           NOT NULL CONSTRAINT DF_Hybrid_DevicePush_Device_LastCount DEFAULT (0),
       TotalPushed    bigint        NOT NULL CONSTRAINT DF_Hybrid_DevicePush_Device_Total DEFAULT (0),
       ClockSkewSec   int           NULL       -- newest punch of the last push minus the server clock (after the offset): shows a wrong device clock
   );'),
(2, N'unique index UX_Hybrid_DevicePush_Device_SN',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_DevicePush_Device', N'U') IS NULL OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_DevicePush_Device') AND name = N'UX_Hybrid_DevicePush_Device_SN') THEN 1 ELSE 0 END,
 N'CREATE UNIQUE NONCLUSTERED INDEX UX_Hybrid_DevicePush_Device_SN ON dbo.Hybrid_DevicePush_Device (SerialNumber);'),
(3, N'index IX_Hybrid_DevicePush_Device_School',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_DevicePush_Device', N'U') IS NULL OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_DevicePush_Device') AND name = N'IX_Hybrid_DevicePush_Device_School') THEN 1 ELSE 0 END,
 N'CREATE NONCLUSTERED INDEX IX_Hybrid_DevicePush_Device_School ON dbo.Hybrid_DevicePush_Device (SchoolID, IsActive) INCLUDE (LastPushAt);'),
(4, N'table Hybrid_DevicePush_Log',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_DevicePush_Log', N'U') IS NULL THEN 1 ELSE 0 END,
 N'CREATE TABLE dbo.Hybrid_DevicePush_Log
   (
       LogID       bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Hybrid_DevicePush_Log PRIMARY KEY CLUSTERED,
       SchoolID    int         NOT NULL,
       DeviceID    int         NOT NULL,          -- Hybrid_DevicePush_Device.DeviceID
       Pin         int         NOT NULL,          -- the device user number = Student.DeviceID / Employee_Info.DeviceID of the school
       DeviceTime  datetime    NOT NULL,          -- the time exactly as the device sent it (its own clock)
       SchoolTime  datetime    NOT NULL,          -- DeviceTime minus the device clock offset = the time the attendance decision used
       VerifyType  tinyint     NULL,              -- 0 password, 1 finger, 2 card, 15 face (as sent)
       InOut       tinyint     NULL,              -- the device key state (0 in / 1 out); informational only, the schedule decides entry / exit
       ReceivedAt  datetime    NOT NULL CONSTRAINT DF_Hybrid_DevicePush_Log_Received DEFAULT (GETDATE()),
       Result      varchar(16) NOT NULL,          -- Applied | Duplicate | Rejected | Unmapped | Disabled | TooOld | Future
       Reason      varchar(24) NULL,              -- OK | Exit | NoSchedule | OffDay | SessionOver | OnLeave | PersonNotFound | Ambiguous | ...
       UserType    char(1)     NULL,              -- S student | E staff, when the PIN was mapped
       PersonID    int         NULL,
       RecordID    int         NULL               -- the attendance row that was written
   );'),
(5, N'unique index UX_Hybrid_DevicePush_Log_Dedupe (device, PIN, time)',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_DevicePush_Log', N'U') IS NULL OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_DevicePush_Log') AND name = N'UX_Hybrid_DevicePush_Log_Dedupe') THEN 1 ELSE 0 END,
 N'CREATE UNIQUE NONCLUSTERED INDEX UX_Hybrid_DevicePush_Log_Dedupe ON dbo.Hybrid_DevicePush_Log (DeviceID, Pin, DeviceTime);'),
(6, N'index IX_Hybrid_DevicePush_Log_School',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_DevicePush_Log', N'U') IS NULL OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_DevicePush_Log') AND name = N'IX_Hybrid_DevicePush_Log_School') THEN 1 ELSE 0 END,
 N'CREATE NONCLUSTERED INDEX IX_Hybrid_DevicePush_Log_School ON dbo.Hybrid_DevicePush_Log (SchoolID, Result, Pin) INCLUDE (DeviceID, SchoolTime);'),
(7, N'column Hybrid_DevicePush_Device.TakeAttendance',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_DevicePush_Device', N'U') IS NULL OR COL_LENGTH(N'dbo.Hybrid_DevicePush_Device', N'TakeAttendance') IS NULL THEN 1 ELSE 0 END,
 N'ALTER TABLE dbo.Hybrid_DevicePush_Device ADD TakeAttendance bit NOT NULL CONSTRAINT DF_Hybrid_DevicePush_Device_Take DEFAULT (1);'),
(8, N'column Hybrid_DevicePush_Device.ShortCodeHash',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_DevicePush_Device', N'U') IS NULL OR COL_LENGTH(N'dbo.Hybrid_DevicePush_Device', N'ShortCodeHash') IS NULL THEN 1 ELSE 0 END,
 N'ALTER TABLE dbo.Hybrid_DevicePush_Device ADD ShortCodeHash binary(32) NULL;');

PRINT N'--- Device push tables (' + DB_NAME() + N') ---';
SELECT Seq, Item, CASE WHEN Missing = 1 THEN N'MISSING - will be created with @Apply = 1' ELSE N'OK' END AS State FROM @Plan ORDER BY Seq;

IF @Apply = 0
BEGIN
    PRINT N'PREVIEW only: nothing was changed. Set @Apply = 1 to create what is missing.';
    RETURN;
END;

DECLARE @Seq int = 0, @Ddl nvarchar(max), @Item nvarchar(80);
WHILE 1 = 1
BEGIN
    SELECT TOP (1) @Seq = Seq, @Item = Item, @Ddl = Ddl FROM @Plan WHERE Missing = 1 AND Seq > @Seq ORDER BY Seq;
    IF @@ROWCOUNT = 0 BREAK;
    EXEC sys.sp_executesql @Ddl;
    PRINT N'created: ' + @Item;
END;
PRINT N'Done. Re-run with @Apply = 0 to see everything OK.';