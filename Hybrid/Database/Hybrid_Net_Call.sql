/*
    নেট কল (in-app internet voice call) – call log for SyncApi NetCallService.
    Additive and idempotent: safe to run more than once. Run on the Edu (EduHybrid) database in SSMS.
    Without this table calls still work; they are only not logged.
*/
SET NOCOUNT ON;

IF OBJECT_ID(N'dbo.Hybrid_Net_Call', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hybrid_Net_Call (
        NetCallID       bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Hybrid_Net_Call PRIMARY KEY,
        CallKey         char(32)       NOT NULL,                 -- public call id (hex); never the secret keys
        SchoolID        int            NOT NULL,
        StudentID       int            NOT NULL,
        CallerUserName  nvarchar(100)  NOT NULL CONSTRAINT DF_Hybrid_Net_Call_User DEFAULT (N''),
        CallerRole      nvarchar(20)   NOT NULL CONSTRAINT DF_Hybrid_Net_Call_Role DEFAULT (N''),
        CallerName      nvarchar(150)  NOT NULL CONSTRAINT DF_Hybrid_Net_Call_Name DEFAULT (N''),
        Status          nvarchar(20)   NOT NULL CONSTRAINT DF_Hybrid_Net_Call_Status DEFAULT (N'ringing'),
                        -- ringing / accepted / ended / rejected / missed / cancelled / failed
        EndReason       nvarchar(40)   NULL,
        DeviceCount     int            NOT NULL CONSTRAINT DF_Hybrid_Net_Call_Dev DEFAULT (0),
        StartedAt       datetime       NOT NULL CONSTRAINT DF_Hybrid_Net_Call_Start DEFAULT (GETDATE()),
        AnsweredAt      datetime       NULL,
        EndedAt         datetime       NULL,
        DurationSec     int            NULL
    );
    PRINT 'Created dbo.Hybrid_Net_Call';
END
ELSE
    PRINT 'dbo.Hybrid_Net_Call already exists';

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Hybrid_Net_Call_Key' AND object_id = OBJECT_ID(N'dbo.Hybrid_Net_Call'))
    CREATE UNIQUE INDEX UX_Hybrid_Net_Call_Key ON dbo.Hybrid_Net_Call (CallKey);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Hybrid_Net_Call_School' AND object_id = OBJECT_ID(N'dbo.Hybrid_Net_Call'))
    CREATE INDEX IX_Hybrid_Net_Call_School ON dbo.Hybrid_Net_Call (SchoolID, StartedAt DESC) INCLUDE (StudentID, Status, DurationSec);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Hybrid_Net_Call_Student' AND object_id = OBJECT_ID(N'dbo.Hybrid_Net_Call'))
    CREATE INDEX IX_Hybrid_Net_Call_Student ON dbo.Hybrid_Net_Call (StudentID, StartedAt DESC);

/* check:
SELECT TOP 50 * FROM dbo.Hybrid_Net_Call ORDER BY NetCallID DESC;
*/
