/* =====================================================================================================================
   Device_Push_DeviceData_Migration.sql  -  what the DEVICE has, on the server: "Compare with device" and the FINGERPRINT BACKUP
                                            for the device push (ZKTeco ADMS / iclock) user sync

   WHAT   One new table, one widened column, nine new columns on our own device table, one index (nothing old is deleted or changed):
            dbo.Hybrid_DevicePush_DeviceUser   per device + PIN: the users the device reported (device user number, name, card, privilege) and when.
                                               Filled by "Compare with device"; kept current by the server's own Done add / remove commands.
            Hybrid_DevicePush_Command.CommandText  nvarchar(400) -> nvarchar(max): a fingerprint command is about 1.5 - 2.5 KB.
            Hybrid_DevicePush_Device columns (all NULL-able or with a default):
              UserListAskedAt / UserListAt   datetime: compare asked / device last sent its list
              FpVersion / FaceVersion        varchar(10): the device's fingerprint / face algorithm version (from its INFO / options)
              AutoBackupBio                  bit, default 0: 1 = the device sends new enrolments by itself (backed up as they arrive)
              BioAskedAt / BioAt             datetime: backup asked / device last sent fingerprints
              BioReceived                    int: fingerprints received from the device since the last backup ask
              BioFormat                      varchar(10): FINGERTMP or BIODATA - the record type the device sent (restore uses the same)
            IX_Device_Finger_Print_Record_Pin  (SchoolID, DeviceID, Finger_Index) on the EXISTING dbo.Device_Finger_Print_Record (not unique: old
                                               duplicate rows stay). The fingerprints themselves are stored in that existing table, in the same
                                               format the desktop attendance software uses (Temp_Data = the ZK template string, Flag = 0/1/3), so
                                               backups from either side can be restored by the other. No column is added to it.
          Needs Device_Push_Migration.sql and Device_Push_UserSync_Migration.sql first. The server works without this script: the compare and
          backup buttons then say the script is missing; sending users works as before.

   HOW TO RUN (SSMS on the target database - local EduHybrid first, then live Edu: you run it yourself, after a backup):
     1. Leave @Apply = 0 and execute: PREVIEW only (prints what is missing, creates nothing).
     2. Set @Apply = 1 and execute: creates / widens what is missing. Safe to run more than once.
     To undo: DROP TABLE dbo.Hybrid_DevicePush_DeviceUser; DROP INDEX IX_Device_Finger_Print_Record_Pin ON dbo.Device_Finger_Print_Record;
              ALTER TABLE dbo.Hybrid_DevicePush_Device DROP CONSTRAINT DF_Hybrid_DevicePush_Device_AutoBio;
              ALTER TABLE dbo.Hybrid_DevicePush_Device DROP COLUMN UserListAskedAt, UserListAt, FpVersion, FaceVersion, AutoBackupBio, BioAskedAt, BioAt,
                                                                   BioReceived, BioFormat;
              (CommandText can stay nvarchar(max).)
   ===================================================================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Apply bit = 0;   -- 0 = preview only (default), 1 = create

IF OBJECT_ID(N'dbo.Hybrid_DevicePush_Device', N'U') IS NULL OR OBJECT_ID(N'dbo.Hybrid_DevicePush_Command', N'U') IS NULL
   OR OBJECT_ID(N'dbo.Device_Finger_Print_Record', N'U') IS NULL
BEGIN
    PRINT N'Run Device_Push_Migration.sql and Device_Push_UserSync_Migration.sql (@Apply = 1) first (and dbo.Device_Finger_Print_Record must exist). Nothing was changed.';
    RETURN;
END;

DECLARE @Plan TABLE (Seq int NOT NULL PRIMARY KEY, Item nvarchar(80) NOT NULL, Missing bit NOT NULL, Ddl nvarchar(max) NOT NULL);
DECLARE @Dev sysname = N'dbo.Hybrid_DevicePush_Device';

INSERT INTO @Plan (Seq, Item, Missing, Ddl) VALUES
(1, N'table Hybrid_DevicePush_DeviceUser',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_DevicePush_DeviceUser', N'U') IS NULL THEN 1 ELSE 0 END,
 N'CREATE TABLE dbo.Hybrid_DevicePush_DeviceUser
   (
       DeviceID  int           NOT NULL,          -- Hybrid_DevicePush_Device.DeviceID
       Pin       int           NOT NULL,          -- the device user number (= Student.DeviceID / Employee_Info.DeviceID when it is one of ours)
       SchoolID  int           NOT NULL,
       Name      nvarchar(40)  NULL,              -- the name text on the device
       Card      nvarchar(20)  NULL,              -- the card number on the device (NULL = none)
       Pri       int           NULL,              -- device privilege (0 = user, > 0 = a device administrator)
       SeenAt    datetime      NOT NULL CONSTRAINT DF_Hybrid_DevicePush_DeviceUser_Seen DEFAULT (GETDATE()),
       CONSTRAINT PK_Hybrid_DevicePush_DeviceUser PRIMARY KEY CLUSTERED (DeviceID, Pin)
   );'),
(3, N'column Hybrid_DevicePush_Command.CommandText nvarchar(max)',
 CASE WHEN COL_LENGTH(N'dbo.Hybrid_DevicePush_Command', N'CommandText') = -1 THEN 0 ELSE 1 END,
 N'ALTER TABLE dbo.Hybrid_DevicePush_Command ALTER COLUMN CommandText nvarchar(max) NOT NULL;'),
(4, N'column Hybrid_DevicePush_Device.UserListAskedAt',
 CASE WHEN COL_LENGTH(@Dev, N'UserListAskedAt') IS NULL THEN 1 ELSE 0 END, N'ALTER TABLE dbo.Hybrid_DevicePush_Device ADD UserListAskedAt datetime NULL;'),
(5, N'column Hybrid_DevicePush_Device.UserListAt',
 CASE WHEN COL_LENGTH(@Dev, N'UserListAt') IS NULL THEN 1 ELSE 0 END, N'ALTER TABLE dbo.Hybrid_DevicePush_Device ADD UserListAt datetime NULL;'),
(6, N'column Hybrid_DevicePush_Device.FpVersion',
 CASE WHEN COL_LENGTH(@Dev, N'FpVersion') IS NULL THEN 1 ELSE 0 END, N'ALTER TABLE dbo.Hybrid_DevicePush_Device ADD FpVersion varchar(10) NULL;'),
(7, N'column Hybrid_DevicePush_Device.FaceVersion',
 CASE WHEN COL_LENGTH(@Dev, N'FaceVersion') IS NULL THEN 1 ELSE 0 END, N'ALTER TABLE dbo.Hybrid_DevicePush_Device ADD FaceVersion varchar(10) NULL;'),
(8, N'column Hybrid_DevicePush_Device.AutoBackupBio',
 CASE WHEN COL_LENGTH(@Dev, N'AutoBackupBio') IS NULL THEN 1 ELSE 0 END,
 N'ALTER TABLE dbo.Hybrid_DevicePush_Device ADD AutoBackupBio bit NOT NULL CONSTRAINT DF_Hybrid_DevicePush_Device_AutoBio DEFAULT (0);'),
(9, N'column Hybrid_DevicePush_Device.BioAskedAt',
 CASE WHEN COL_LENGTH(@Dev, N'BioAskedAt') IS NULL THEN 1 ELSE 0 END, N'ALTER TABLE dbo.Hybrid_DevicePush_Device ADD BioAskedAt datetime NULL;'),
(10, N'column Hybrid_DevicePush_Device.BioAt',
 CASE WHEN COL_LENGTH(@Dev, N'BioAt') IS NULL THEN 1 ELSE 0 END, N'ALTER TABLE dbo.Hybrid_DevicePush_Device ADD BioAt datetime NULL;'),
(11, N'column Hybrid_DevicePush_Device.BioReceived',
 CASE WHEN COL_LENGTH(@Dev, N'BioReceived') IS NULL THEN 1 ELSE 0 END, N'ALTER TABLE dbo.Hybrid_DevicePush_Device ADD BioReceived int NULL;'),
(12, N'column Hybrid_DevicePush_Device.BioFormat',
 CASE WHEN COL_LENGTH(@Dev, N'BioFormat') IS NULL THEN 1 ELSE 0 END, N'ALTER TABLE dbo.Hybrid_DevicePush_Device ADD BioFormat varchar(10) NULL;'),
(13, N'index IX_Device_Finger_Print_Record_Pin (existing fingerprint table)',
 CASE WHEN EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Device_Finger_Print_Record') AND name = N'IX_Device_Finger_Print_Record_Pin') THEN 0 ELSE 1 END,
 N'CREATE NONCLUSTERED INDEX IX_Device_Finger_Print_Record_Pin ON dbo.Device_Finger_Print_Record (SchoolID, DeviceID, Finger_Index);');

PRINT N'--- Device push device data: compare + fingerprint backup (' + DB_NAME() + N') ---';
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
