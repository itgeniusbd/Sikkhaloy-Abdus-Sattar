/* =====================================================================================================================
   Device_Push_UserSync_Migration.sql  -  server -> device USER SYNC for the device push (ZKTeco ADMS / iclock) path

   WHAT   Two new tables and ONE new column (nothing in the old / desktop tables is altered, nothing is deleted):
            dbo.Hybrid_DevicePush_Command    per-device command queue. The server hands Pending commands to the device when it polls
                                             (GET /iclock/getrequest -> "C:<CommandID>:<command>"), the device reports the result
                                             (POST /iclock/devicecmd -> "ID=<CommandID>&Return=<code>&CMD=..."). Status Pending | Sent | Done | Failed | Cancelled.
            dbo.Hybrid_DevicePush_UserState  per device + PIN: the name / card the server last sent (so the automatic sync only sends what changed)
                                             and Excluded = 1 when the office removed the person from that device on purpose (not re-added automatically).
            column Hybrid_DevicePush_Device.AutoSyncUsers  bit, default 0: 1 = keep this device's users in step with Sikkhaloy automatically
                                             (new / renamed / new card -> update, deactivated -> delete). Switched on per device on the Device push page.
          Needs Device_Push_Migration.sql first (the device table). The server works without this script: the poll then answers "OK" (no commands)
          exactly as before and the "Device users" window says the script is missing.

   WHY    New students / staff (name + RFID card) had to be uploaded with the old desktop software, which cannot connect while the device uses DHCP.
          With this the server sends them over the same ADMS connection the punches already use.

   PRIVACY  The queue holds the device user number (PIN), the device name text (max 24 ASCII characters) and the card number; no photos, no fingerprints.

   HOW TO RUN (SSMS on the target database - local EduHybrid first, then live Edu: you run it yourself, after a backup):
     1. Leave @Apply = 0 and execute: PREVIEW only (prints what is missing, creates nothing).
     2. Set @Apply = 1 and execute: creates the missing tables / indexes / column. Safe to run more than once.
     To undo: DROP TABLE dbo.Hybrid_DevicePush_Command; DROP TABLE dbo.Hybrid_DevicePush_UserState;
              ALTER TABLE dbo.Hybrid_DevicePush_Device DROP CONSTRAINT DF_Hybrid_DevicePush_Device_AutoSync; ALTER TABLE dbo.Hybrid_DevicePush_Device DROP COLUMN AutoSyncUsers;
   ===================================================================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Apply bit = 0;   -- 0 = preview only (default), 1 = create

IF OBJECT_ID(N'dbo.Hybrid_DevicePush_Device', N'U') IS NULL
BEGIN
    PRINT N'dbo.Hybrid_DevicePush_Device is missing: run Device_Push_Migration.sql (@Apply = 1) first. Nothing was changed.';
    RETURN;
END;

DECLARE @Plan TABLE (Seq int NOT NULL PRIMARY KEY, Item nvarchar(80) NOT NULL, Missing bit NOT NULL, Ddl nvarchar(max) NOT NULL);

INSERT INTO @Plan (Seq, Item, Missing, Ddl) VALUES
(1, N'table Hybrid_DevicePush_Command',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_DevicePush_Command', N'U') IS NULL THEN 1 ELSE 0 END,
 N'CREATE TABLE dbo.Hybrid_DevicePush_Command
   (
       CommandID    bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Hybrid_DevicePush_Command PRIMARY KEY CLUSTERED,
       SchoolID     int            NOT NULL,
       DeviceID     int            NOT NULL,          -- Hybrid_DevicePush_Device.DeviceID
       SerialNumber nvarchar(50)   NOT NULL,          -- the device SN when the command was made (information)
       Pin          int            NULL,              -- the device user number the command is about (Student.DeviceID / Employee_Info.DeviceID)
       Kind         varchar(12)    NOT NULL,          -- UserUpdate | UserDelete
       CommandText  nvarchar(400)  NOT NULL,          -- exactly what the device gets after "C:<CommandID>:"
       Status       varchar(10)    NOT NULL CONSTRAINT DF_Hybrid_DevicePush_Command_Status DEFAULT (''Pending''),   -- Pending | Sent | Done | Failed | Cancelled
       Attempts     tinyint        NOT NULL CONSTRAINT DF_Hybrid_DevicePush_Command_Attempts DEFAULT (0),
       ReturnCode   int            NULL,              -- Return= of the device (0 = done)
       Error        varchar(24)    NULL,              -- Timeout (no answer after the last attempt) | Device (Return <> 0)
       Source       varchar(8)     NOT NULL CONSTRAINT DF_Hybrid_DevicePush_Command_Source DEFAULT (''Manual''),    -- Manual | Auto
       CreatedAt    datetime       NOT NULL CONSTRAINT DF_Hybrid_DevicePush_Command_Created DEFAULT (GETDATE()),
       CreatedBy    nvarchar(100)  NULL,
       SentAt       datetime       NULL,
       DoneAt       datetime       NULL
   );'),
(2, N'index IX_Hybrid_DevicePush_Command_Queue (device, status)',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_DevicePush_Command', N'U') IS NULL OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_DevicePush_Command') AND name = N'IX_Hybrid_DevicePush_Command_Queue') THEN 1 ELSE 0 END,
 N'CREATE NONCLUSTERED INDEX IX_Hybrid_DevicePush_Command_Queue ON dbo.Hybrid_DevicePush_Command (DeviceID, Status, CommandID) INCLUDE (Pin, SentAt, Attempts);'),
(3, N'index IX_Hybrid_DevicePush_Command_School',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_DevicePush_Command', N'U') IS NULL OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_DevicePush_Command') AND name = N'IX_Hybrid_DevicePush_Command_School') THEN 1 ELSE 0 END,
 N'CREATE NONCLUSTERED INDEX IX_Hybrid_DevicePush_Command_School ON dbo.Hybrid_DevicePush_Command (SchoolID, DeviceID, CommandID DESC);'),
(4, N'table Hybrid_DevicePush_UserState',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_DevicePush_UserState', N'U') IS NULL THEN 1 ELSE 0 END,
 N'CREATE TABLE dbo.Hybrid_DevicePush_UserState
   (
       DeviceID   int           NOT NULL,
       Pin        int           NOT NULL,
       SchoolID   int           NOT NULL,
       UserType   char(1)       NULL,                 -- S student | E staff
       PersonID   int           NULL,
       Name       nvarchar(24)  NULL,                 -- the name text last sent to the device
       Card       nvarchar(20)  NULL,                 -- the card number last sent (NULL = none)
       Excluded   bit           NOT NULL CONSTRAINT DF_Hybrid_DevicePush_UserState_Excluded DEFAULT (0),   -- removed by the office: the automatic sync leaves it off the device
       UpdatedAt  datetime      NOT NULL CONSTRAINT DF_Hybrid_DevicePush_UserState_Updated DEFAULT (GETDATE()),
       CONSTRAINT PK_Hybrid_DevicePush_UserState PRIMARY KEY CLUSTERED (DeviceID, Pin)
   );'),
(5, N'column Hybrid_DevicePush_Device.AutoSyncUsers',
 CASE WHEN COL_LENGTH(N'dbo.Hybrid_DevicePush_Device', N'AutoSyncUsers') IS NULL THEN 1 ELSE 0 END,
 N'ALTER TABLE dbo.Hybrid_DevicePush_Device ADD AutoSyncUsers bit NOT NULL CONSTRAINT DF_Hybrid_DevicePush_Device_AutoSync DEFAULT (0);');

PRINT N'--- Device push user sync (' + DB_NAME() + N') ---';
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
