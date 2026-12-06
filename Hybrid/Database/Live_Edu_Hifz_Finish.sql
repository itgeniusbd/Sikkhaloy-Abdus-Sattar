/*
  Live_Edu_Hifz_Finish.sql
  লাইভ Edu-তে Live_Edu_Hifz_All.sql Apply=1 চালানোর পর যে অংশটা হয়নি, শুধু সেটা।

  যা হয়ে গেছে (মেসেজ অনুযায়ী), এই ফাইল সেগুলো আবার করে না:
    টেবিল, পেজ রেজিস্টার, Hifz_Sabak_Page,
    NoSabakReason / NoAmukhtaReason / NoTilawatReason, তাদের ৪-মানের CHECK।

  যা হয়নি:
    5. NoSatReason কলাম + ছয় মানের CHECK (Deyni, Nai, SabinaChilo, ParaChole, Chhuti, Anuposthit)
       আগের ফাইলের প্রিভিউ EXEC-এ NoSatReason কলাম না থাকলে compile এরর হতো,
       আর XACT_ABORT-এর জন্য সেকশন ৫-এর বাকি অংশ চলেনি।
    6. dbo.Hybrid_Hifz_Teacher — আগের ফাইলের শেষ সেকশন এররের পরেও চালার কথা।
       না থাকলে এই ফাইল বানাবে।

  টেবিল ড্রপ করে না, কলাম ড্রপ করে না, রো ডিলিট করে না।
  শুধু এই চার CHECK নাম ধরে ড্রপ করে ছয় মানে আবার বানায়। বারবার চালানো নিরাপদ।

  1. যেমন আছে চালান (@Apply = 0) — শুধু দেখাবে।
  2. @Apply = 1 করে আবার চালান।
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @Apply BIT = 0;   -- 0 = check only, 1 = add column / widen CHECKs / create teacher table

PRINT '== TranCount (should be 0) ==';
SELECT @@TRANCOUNT AS TranCount;

PRINT '== Current columns (NULL = missing) ==';
SELECT
    COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoSabakReason') AS NoSabakReason,
    COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoAmukhtaReason') AS NoAmukhtaReason,
    COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoTilawatReason') AS NoTilawatReason,
    COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoSatReason') AS NoSatReason,
    CAST(CASE WHEN OBJECT_ID(N'dbo.Hybrid_Hifz_Teacher', N'U') IS NULL THEN 0 ELSE 1 END AS BIT) AS TeacherTableExists;

PRINT '== Current CHECK text ==';
SELECT c.name AS ConstraintName, c.definition AS DefinitionText
FROM sys.check_constraints AS c
WHERE c.parent_object_id = OBJECT_ID(N'dbo.Hifz_Daily_Entry')
  AND c.name IN (
        N'CK_Hifz_Daily_Entry_NoSabakReason',
        N'CK_Hifz_Daily_Entry_NoAmukhtaReason',
        N'CK_Hifz_Daily_Entry_NoTilawatReason',
        N'CK_Hifz_Daily_Entry_NoSatReason'
      )
ORDER BY c.name;

IF OBJECT_ID(N'dbo.Hifz_Daily_Entry', N'U') IS NULL
BEGIN
    PRINT 'dbo.Hifz_Daily_Entry is missing. Stop.';
    RETURN;
END

IF COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoSabakReason') IS NULL
    OR COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoAmukhtaReason') IS NULL
    OR COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoTilawatReason') IS NULL
BEGIN
    PRINT 'The three reason columns are missing. Stop.';
    RETURN;
END

IF @Apply = 0
BEGIN
    PRINT 'READ-ONLY: nothing changed. Set @Apply = 1 and run again.';
    RETURN;
END

BEGIN TRAN;

IF COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoSatReason') IS NULL
BEGIN
    ALTER TABLE dbo.Hifz_Daily_Entry ADD NoSatReason NVARCHAR(40) NULL;
    PRINT 'Added dbo.Hifz_Daily_Entry.NoSatReason';
END
ELSE
    PRINT 'dbo.Hifz_Daily_Entry.NoSatReason already exists.';

IF EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_Hifz_Daily_Entry_NoSabakReason'
      AND parent_object_id = OBJECT_ID(N'dbo.Hifz_Daily_Entry')
)
BEGIN
    ALTER TABLE dbo.Hifz_Daily_Entry DROP CONSTRAINT CK_Hifz_Daily_Entry_NoSabakReason;
    PRINT 'Dropped CK_Hifz_Daily_Entry_NoSabakReason';
END

IF EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_Hifz_Daily_Entry_NoAmukhtaReason'
      AND parent_object_id = OBJECT_ID(N'dbo.Hifz_Daily_Entry')
)
BEGIN
    ALTER TABLE dbo.Hifz_Daily_Entry DROP CONSTRAINT CK_Hifz_Daily_Entry_NoAmukhtaReason;
    PRINT 'Dropped CK_Hifz_Daily_Entry_NoAmukhtaReason';
END

IF EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_Hifz_Daily_Entry_NoTilawatReason'
      AND parent_object_id = OBJECT_ID(N'dbo.Hifz_Daily_Entry')
)
BEGIN
    ALTER TABLE dbo.Hifz_Daily_Entry DROP CONSTRAINT CK_Hifz_Daily_Entry_NoTilawatReason;
    PRINT 'Dropped CK_Hifz_Daily_Entry_NoTilawatReason';
END

IF EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_Hifz_Daily_Entry_NoSatReason'
      AND parent_object_id = OBJECT_ID(N'dbo.Hifz_Daily_Entry')
)
BEGIN
    ALTER TABLE dbo.Hifz_Daily_Entry DROP CONSTRAINT CK_Hifz_Daily_Entry_NoSatReason;
    PRINT 'Dropped CK_Hifz_Daily_Entry_NoSatReason';
END

-- Column already added above, so these CHECKs compile. Still EXEC so a re-run is obvious.
EXEC(N'ALTER TABLE dbo.Hifz_Daily_Entry ADD CONSTRAINT CK_Hifz_Daily_Entry_NoSabakReason
    CHECK (NoSabakReason IS NULL OR NoSabakReason IN (N''Deyni'', N''Nai'', N''SabinaChilo'', N''ParaChole'', N''Chhuti'', N''Anuposthit''));');
PRINT 'Added CK_Hifz_Daily_Entry_NoSabakReason (six values)';

EXEC(N'ALTER TABLE dbo.Hifz_Daily_Entry ADD CONSTRAINT CK_Hifz_Daily_Entry_NoAmukhtaReason
    CHECK (NoAmukhtaReason IS NULL OR NoAmukhtaReason IN (N''Deyni'', N''Nai'', N''SabinaChilo'', N''ParaChole'', N''Chhuti'', N''Anuposthit''));');
PRINT 'Added CK_Hifz_Daily_Entry_NoAmukhtaReason (six values)';

EXEC(N'ALTER TABLE dbo.Hifz_Daily_Entry ADD CONSTRAINT CK_Hifz_Daily_Entry_NoTilawatReason
    CHECK (NoTilawatReason IS NULL OR NoTilawatReason IN (N''Deyni'', N''Nai'', N''SabinaChilo'', N''ParaChole'', N''Chhuti'', N''Anuposthit''));');
PRINT 'Added CK_Hifz_Daily_Entry_NoTilawatReason (six values)';

EXEC(N'ALTER TABLE dbo.Hifz_Daily_Entry ADD CONSTRAINT CK_Hifz_Daily_Entry_NoSatReason
    CHECK (NoSatReason IS NULL OR NoSatReason IN (N''Deyni'', N''Nai'', N''SabinaChilo'', N''ParaChole'', N''Chhuti'', N''Anuposthit''));');
PRINT 'Added CK_Hifz_Daily_Entry_NoSatReason (six values)';

IF OBJECT_ID(N'dbo.Hybrid_Hifz_Teacher', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hybrid_Hifz_Teacher
    (
        SchoolID    INT NOT NULL,
        TeacherID   INT NOT NULL,
        AssignedBy  NVARCHAR(100) NULL,
        AssignedAt  DATETIME2 NOT NULL
            CONSTRAINT DF_Hybrid_Hifz_Teacher_AssignedAt DEFAULT (SYSDATETIME()),
        CONSTRAINT PK_Hybrid_Hifz_Teacher PRIMARY KEY (SchoolID, TeacherID)
    );
    CREATE INDEX IX_Hybrid_Hifz_Teacher_Teacher
        ON dbo.Hybrid_Hifz_Teacher (TeacherID, SchoolID);
    PRINT 'Created dbo.Hybrid_Hifz_Teacher.';
END
ELSE
    PRINT 'dbo.Hybrid_Hifz_Teacher already exists. No change.';

COMMIT;
PRINT 'Done.';

PRINT '== State after apply ==';
SELECT
    COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'NoSatReason') AS NoSatReason,
    CAST(CASE WHEN OBJECT_ID(N'dbo.Hybrid_Hifz_Teacher', N'U') IS NULL THEN 0 ELSE 1 END AS BIT) AS TeacherTableExists;
SELECT c.name AS ConstraintName, c.definition AS DefinitionText
FROM sys.check_constraints AS c
WHERE c.parent_object_id = OBJECT_ID(N'dbo.Hifz_Daily_Entry')
  AND c.name IN (
        N'CK_Hifz_Daily_Entry_NoSabakReason',
        N'CK_Hifz_Daily_Entry_NoAmukhtaReason',
        N'CK_Hifz_Daily_Entry_NoTilawatReason',
        N'CK_Hifz_Daily_Entry_NoSatReason'
      )
ORDER BY c.name;
