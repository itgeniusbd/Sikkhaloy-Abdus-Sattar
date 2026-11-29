/*
  Qr_Card_Cancel_Migration.sql - cancel ONE person's QR card (Hybrid). Idempotent; only a NEW table, nothing existing is changed.

  dbo.Hybrid_Qr_Card: one row per person whose card was cancelled at least once.
      Revision     raised by "Cancel & issue new card" on QR Attendance Settings; the card text becomes {CardVersion}R{Revision},
                   so only this person's old printed card is refused. No row = revision 0 = every card printed until now stays valid.
  Without this table the app works as before (single cancel is just not offered).

  RUN: EduHybrid first, then live Edu, yourself in SSMS. @Apply = 0 = preview only.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @Apply BIT = 0;

IF OBJECT_ID(N'dbo.Hybrid_Qr_Setting', N'U') IS NULL
    PRINT 'WARNING: dbo.Hybrid_Qr_Setting is missing - run Qr_Attendance_Migration.sql first.';

IF OBJECT_ID(N'dbo.Hybrid_Qr_Card', N'U') IS NOT NULL
    PRINT 'dbo.Hybrid_Qr_Card already exists: nothing to do.';
ELSE IF @Apply = 0
    PRINT 'Preview: dbo.Hybrid_Qr_Card will be created (set @Apply = 1 and run again).';
ELSE
BEGIN
    BEGIN TRAN;
    CREATE TABLE dbo.Hybrid_Qr_Card (
        SchoolID     int            NOT NULL,
        UserType     nvarchar(1)    NOT NULL,
        PersonID     int            NOT NULL,
        Revision     int            NOT NULL CONSTRAINT DF_Hybrid_Qr_Card_Revision DEFAULT (0),
        CancelledAt  datetime       NULL,
        CancelledBy  nvarchar(128)  NULL,
        CONSTRAINT PK_Hybrid_Qr_Card PRIMARY KEY (SchoolID, UserType, PersonID),
        CONSTRAINT CK_Hybrid_Qr_Card_Type CHECK (UserType IN (N'S', N'T')),
        CONSTRAINT CK_Hybrid_Qr_Card_Revision CHECK (Revision >= 0)
    );
    COMMIT;
    PRINT 'dbo.Hybrid_Qr_Card created.';
END

IF OBJECT_ID(N'dbo.Hybrid_Qr_Card', N'U') IS NOT NULL
    EXEC (N'SELECT TOP (50) SchoolID, UserType, PersonID, Revision, CancelledAt, CancelledBy FROM dbo.Hybrid_Qr_Card ORDER BY CancelledAt DESC;');