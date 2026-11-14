/* Hybrid_Push_Fcm_Migration.sql
   FCM device tokens for branded school Android apps (AL-FOUAD and others).
   Run on the Edu database when you are ready. Do not run until you mean to.
   The SyncApi process can also create this table on first use; this script is the
   official one-time migration.

   Safe to run more than once.
*/

IF OBJECT_ID(N'dbo.Hybrid_Push_Fcm', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hybrid_Push_Fcm (
        FcmID           bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Hybrid_Push_Fcm PRIMARY KEY,
        SchoolID        int            NOT NULL,
        UserType        nvarchar(20)   NOT NULL,
        RegistrationID  int            NOT NULL CONSTRAINT DF_Hybrid_Push_Fcm_Reg DEFAULT (0),
        StudentID       int            NOT NULL CONSTRAINT DF_Hybrid_Push_Fcm_St DEFAULT (0),
        TeacherID       int            NOT NULL CONSTRAINT DF_Hybrid_Push_Fcm_Te DEFAULT (0),
        Token           nvarchar(512)  NOT NULL,
        TokenHash       binary(32)     NOT NULL,
        IsActive        bit            NOT NULL CONSTRAINT DF_Hybrid_Push_Fcm_On DEFAULT (1),
        FailCount       int            NOT NULL CONSTRAINT DF_Hybrid_Push_Fcm_Fail DEFAULT (0),
        LastError       nvarchar(300)  NULL,
        LastSeen        datetime       NOT NULL CONSTRAINT DF_Hybrid_Push_Fcm_Seen DEFAULT (GETDATE())
    );
END
GO

IF OBJECT_ID(N'dbo.Hybrid_Push_Fcm', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Hybrid_Push_Fcm_User' AND object_id = OBJECT_ID(N'dbo.Hybrid_Push_Fcm'))
    CREATE UNIQUE INDEX UX_Hybrid_Push_Fcm_User
        ON dbo.Hybrid_Push_Fcm (TokenHash, SchoolID, UserType, RegistrationID, StudentID, TeacherID);
GO
