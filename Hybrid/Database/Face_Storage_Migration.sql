/* =====================================================================================================================
   Face_Storage_Migration.sql  -  keep the face pictures out of the database (optional, safe to run more than once)

   WHY    Old enrolments stored, per photo, a 320 px JPEG (Photo, ~25-35 KB, never read by anything) and a 96 px thumbnail
          (Thumb, ~3 KB) in dbo.Hybrid_Face_Enroll: ~100-150 KB per enrolled person. The new SyncApi / Web build stores only
          the 512-byte descriptor per photo in the database; the one small thumbnail per person is a file in
          SyncApi\App_Data\face-thumb, and punch proof pictures are files in SyncApi\App_Data\face-proof (deleted after
          FaceProof:RetentionDays, default 14, by a background job). This script frees what the OLD build left behind.

   NOTHING in the new code needs this script: without it everything keeps working, the old rows just stay big.
   The face descriptors (what matching uses) are never touched by this script.

   HOW TO RUN (SSMS, on the target database - local EduHybrid first, then live Edu: you run it yourself, after a backup):
     1. Leave every switch as it is (@Apply = 0) and execute: PREVIEW only. Prints how much space the pictures use, changes nothing.
     2. Set @Apply = 1 and execute: empties Photo (it is unused, so this is safe at any time) and creates the small
        proof index. Thumb is only emptied when @ClearThumb = 1 (see the order below).
     3. Optional: @Compact = 1 gives the freed space back to the data file's free space (LOB compaction, can take a while on a big table).

   ORDER for Thumb (so the gate keeps showing faces):
       a. deploy the new SyncApi (it reads the thumbnail from App_Data\face-thumb and falls back to the database column),
       b. run Hybrid\Tools\FaceStorageTool (first without --apply, then with --apply): it writes one thumbnail file per person
          and itself empties Photo and Thumb of every person whose file is safely on disk,
       c. this script with @ClearThumb = 1 only for what is left (people whose thumbnail could not be written stay in the
          database; do NOT use @ClearThumb = 1 before step b, those people would lose the picture on the gate screen).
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

DECLARE @Apply      bit = 0;   -- 0 = preview only, 1 = apply
DECLARE @ClearThumb bit = 0;   -- 1 = also empty Thumb (only after FaceStorageTool, see the ORDER above)
DECLARE @Compact    bit = 0;   -- 1 = LOB compaction after emptying (optional, slow on a big table)

IF OBJECT_ID(N'dbo.Hybrid_Face_Enroll', N'U') IS NULL OR OBJECT_ID(N'dbo.Hybrid_Face_Punch', N'U') IS NULL
BEGIN
    PRINT N'The face tables do not exist in this database: run Face_Attendance_Migration.sql first. Nothing to do.';
    RETURN;
END;

PRINT N'--- what the pictures use now (' + DB_NAME() + N') ---';
SELECT COUNT(*)                                                                   AS EnrolRows,
       COUNT(DISTINCT CONCAT(SchoolID, UserType, PersonID))                       AS People,
       SUM(CASE WHEN Photo IS NOT NULL THEN 1 ELSE 0 END)                         AS RowsWithPhoto,
       CAST(ISNULL(SUM(CAST(DATALENGTH(Photo) AS bigint)), 0) / 1048576.0 AS decimal(12,2)) AS PhotoMB,
       SUM(CASE WHEN Thumb IS NOT NULL THEN 1 ELSE 0 END)                         AS RowsWithThumb,
       CAST(ISNULL(SUM(CAST(DATALENGTH(Thumb) AS bigint)), 0) / 1048576.0 AS decimal(12,2)) AS ThumbMB,
       CAST(ISNULL(SUM(CAST(DATALENGTH(Descriptor) AS bigint)), 0) / 1048576.0 AS decimal(12,2)) AS DescriptorMB_kept
FROM dbo.Hybrid_Face_Enroll;

SELECT SUM(CASE WHEN ImagePath IS NOT NULL THEN 1 ELSE 0 END)  AS PunchesWithProofFile,
       COUNT(*)                                                 AS PunchRows,
       MIN(CASE WHEN ImagePath IS NOT NULL THEN ServerTime END) AS OldestProofFile
FROM dbo.Hybrid_Face_Punch;

IF @Apply = 0
BEGIN
    PRINT N'PREVIEW only (@Apply = 0): nothing was changed. Set @Apply = 1 to empty Photo' + CASE WHEN @ClearThumb = 1 THEN N' and Thumb' ELSE N'' END + N'.';
    RETURN;
END;

-- 1. Photo: never read by anything, emptied in batches (small transaction log)
DECLARE @done int = 1, @total int = 0;
WHILE @done > 0
BEGIN
    UPDATE TOP (2000) dbo.Hybrid_Face_Enroll SET Photo = NULL WHERE Photo IS NOT NULL;
    SET @done = @@ROWCOUNT;
    SET @total += @done;
END;
PRINT N'Photo emptied in ' + CAST(@total AS nvarchar(20)) + N' rows.';

-- 2. Thumb: only when asked for (the gate falls back to this column when a person has no file)
IF @ClearThumb = 1
BEGIN
    SET @done = 1; SET @total = 0;
    WHILE @done > 0
    BEGIN
        UPDATE TOP (2000) dbo.Hybrid_Face_Enroll SET Thumb = NULL WHERE Thumb IS NOT NULL;
        SET @done = @@ROWCOUNT;
        SET @total += @done;
    END;
    PRINT N'Thumb emptied in ' + CAST(@total AS nvarchar(20)) + N' rows.';
END;

-- 3. small index for the proof clean-up job (it only ever looks at rows that still have a picture, so the index stays tiny)
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Hybrid_Face_Punch_Proof' AND object_id = OBJECT_ID(N'dbo.Hybrid_Face_Punch'))
BEGIN
    EXEC (N'CREATE NONCLUSTERED INDEX IX_Hybrid_Face_Punch_Proof ON dbo.Hybrid_Face_Punch (PunchID) INCLUDE (ServerTime, ReviewState, ImagePath) WHERE ImagePath IS NOT NULL');
    PRINT N'Index IX_Hybrid_Face_Punch_Proof created.';
END
ELSE PRINT N'Index IX_Hybrid_Face_Punch_Proof OK (exists).';

-- 4. optional: return the freed LOB pages (the file itself does not shrink; the space is reused by new data)
IF @Compact = 1
BEGIN
    ALTER INDEX ALL ON dbo.Hybrid_Face_Enroll REORGANIZE WITH (LOB_COMPACTION = ON);
    PRINT N'LOB compaction done.';
END;

PRINT N'Done. Run again with @Apply = 0 to see the new sizes.';