/*
  Qr_Attendance_Migration.sql - QR card attendance (Hybrid). Idempotent; only a NEW table, no existing table is changed.

  dbo.Hybrid_Qr_Setting: one row per school (made by the app on first use, switched OFF):
      Enabled          QR attendance on / off
      CooldownMinutes  the same card is not taken again within this many minutes (device + server)
      CardVersion      raised by "Cancel all printed cards"; a card with another version is refused
      Secret           32 random bytes, HMAC-SHA256 key of the card signature (never sent to any browser)
  QR punches are written like face punches: dbo.Hybrid_Face_Punch (Source = QrScan | QrKiosk, Flags contains Qr, small camera photo)
  and the existing attendance tables (Attendance_Record / Employee_Attendance_Record) - no change needed there.

  RUN: EduHybrid first, then live Edu, yourself in SSMS. @Apply = 0 = preview only.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @Apply BIT = 0;

IF OBJECT_ID(N'dbo.Hybrid_Qr_Setting', N'U') IS NOT NULL
    PRINT 'dbo.Hybrid_Qr_Setting already exists: nothing to do.';
ELSE IF @Apply = 0
    PRINT 'Preview: dbo.Hybrid_Qr_Setting will be created (set @Apply = 1 and run again).';
ELSE
BEGIN
    BEGIN TRAN;
    CREATE TABLE dbo.Hybrid_Qr_Setting (
        SchoolID        int            NOT NULL CONSTRAINT PK_Hybrid_Qr_Setting PRIMARY KEY,
        Enabled         bit            NOT NULL CONSTRAINT DF_Hybrid_Qr_Setting_Enabled DEFAULT (0),
        CooldownMinutes int            NOT NULL CONSTRAINT DF_Hybrid_Qr_Setting_Cool DEFAULT (2),
        CardVersion     int            NOT NULL CONSTRAINT DF_Hybrid_Qr_Setting_Version DEFAULT (1),
        Secret          varbinary(32)  NOT NULL,
        RotatedAt       datetime       NULL,
        UpdatedAt       datetime       NOT NULL CONSTRAINT DF_Hybrid_Qr_Setting_Updated DEFAULT (GETDATE()),
        UpdatedBy       nvarchar(128)  NULL,
        CONSTRAINT CK_Hybrid_Qr_Setting_Cool CHECK (CooldownMinutes BETWEEN 0 AND 120),
        CONSTRAINT CK_Hybrid_Qr_Setting_Secret CHECK (DATALENGTH(Secret) = 32)
    );
    COMMIT;
    PRINT 'dbo.Hybrid_Qr_Setting created.';
END

-- the QR cool-down check reads recent applied punches of one person (the face tables index them already by school / person / time)
IF OBJECT_ID(N'dbo.Hybrid_Face_Punch', N'U') IS NULL
    PRINT 'WARNING: dbo.Hybrid_Face_Punch is missing - run Face_Attendance_Migration.sql first.';

IF OBJECT_ID(N'dbo.Hybrid_Qr_Setting', N'U') IS NOT NULL
    EXEC (N'SELECT SchoolID, Enabled, CooldownMinutes, CardVersion, RotatedAt, UpdatedAt, UpdatedBy FROM dbo.Hybrid_Qr_Setting;');
