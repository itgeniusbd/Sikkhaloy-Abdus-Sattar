/* =====================================================================================================================
   Face_Punch_Compress.sql  -  PAGE compression for dbo.Hybrid_Face_Punch (optional, safe to run more than once)

   WHY    The punch log is one small row per punch (about 0.4 KB with its indexes) and, at school scale, millions of rows.
          The rows are repetitive text and numbers (Source, Outcome, Reason, Flags, ReviewState, Attendance, hashes), so PAGE
          compression typically saves a third to a half of the table and its indexes at a small CPU cost. Nothing in the
          application changes: compression is transparent to every query and insert.

   WHAT   ALTER INDEX ALL ON dbo.Hybrid_Face_Punch REBUILD WITH (DATA_COMPRESSION = PAGE). The rebuild takes a lock on the table
          while it runs (offline), so run it outside school hours (a few seconds per million rows). The data is not changed.
          Needs SQL Server 2016 SP1 or later (any edition) or Enterprise 2008 R2+; the script checks this itself.

   HOW TO RUN (SSMS, on the target database - local EduHybrid first, then live Edu: you run it yourself, after a backup):
     1. Leave @Apply = 0 and execute: PREVIEW only. Prints the table / index sizes now and the estimated size after ROW and PAGE
        compression (sp_estimate_data_compression_savings samples the table into tempdb; it changes nothing).
     2. Set @Apply = 1 and execute: rebuilds every index of the table with PAGE compression. Running it again is harmless.
     To undo: ALTER INDEX ALL ON dbo.Hybrid_Face_Punch REBUILD WITH (DATA_COMPRESSION = NONE);
   ===================================================================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Apply bit = 0;   -- 0 = preview only, 1 = apply

IF OBJECT_ID(N'dbo.Hybrid_Face_Punch', N'U') IS NULL
BEGIN
    PRINT N'dbo.Hybrid_Face_Punch does not exist in this database: run Face_Attendance_Migration.sql first. Nothing to do.';
    RETURN;
END;

DECLARE @Version int = CAST(PARSENAME(CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(32)), 4) AS int);
DECLARE @Edition int = CAST(SERVERPROPERTY('EngineEdition') AS int);   -- 3 = Enterprise, 2 = Standard, 4 = Express, 5/8 = Azure
DECLARE @CanCompress bit = CASE WHEN @Version >= 14 OR (@Version = 13 AND CAST(SERVERPROPERTY('ProductLevel') AS nvarchar(20)) <> N'RTM') OR @Edition = 3 OR @Edition IN (5, 8) THEN 1 ELSE 0 END;

PRINT N'--- Hybrid_Face_Punch now (' + DB_NAME() + N') ---';
SELECT i.name AS IndexName, i.type_desc AS IndexType, p.data_compression_desc AS Compression,
       SUM(p.rows) AS Rows, CAST(SUM(au.pages) * 8 / 1024.0 AS decimal(12,2)) AS SizeMB
FROM sys.indexes AS i
INNER JOIN sys.partitions AS p ON p.object_id = i.object_id AND p.index_id = i.index_id
CROSS APPLY (SELECT SUM(a.total_pages) AS pages FROM sys.allocation_units AS a WHERE a.container_id = p.partition_id) AS au
WHERE i.object_id = OBJECT_ID(N'dbo.Hybrid_Face_Punch')
GROUP BY i.name, i.type_desc, p.data_compression_desc
ORDER BY SizeMB DESC;

IF @CanCompress = 0
BEGIN
    PRINT N'This SQL Server does not support compression in this edition / version: nothing to do.';
    RETURN;
END;

IF OBJECT_ID(N'tempdb..#Est') IS NOT NULL DROP TABLE #Est;
CREATE TABLE #Est
(
    ObjectName sysname, SchemaName sysname, IndexID int, PartitionNumber int,
    SizeNowKB bigint, SizeAfterKB bigint, SampleNowKB bigint, SampleAfterKB bigint, Mode nvarchar(10)
);
IF (SELECT SUM(p.rows) FROM sys.partitions AS p WHERE p.object_id = OBJECT_ID(N'dbo.Hybrid_Face_Punch') AND p.index_id IN (0, 1)) > 0
BEGIN
    INSERT #Est (ObjectName, SchemaName, IndexID, PartitionNumber, SizeNowKB, SizeAfterKB, SampleNowKB, SampleAfterKB)
        EXEC sys.sp_estimate_data_compression_savings N'dbo', N'Hybrid_Face_Punch', NULL, NULL, N'PAGE';
    PRINT N'--- estimated size after PAGE compression ---';
    SELECT CAST(SUM(SizeNowKB) / 1024.0 AS decimal(12,2)) AS NowMB, CAST(SUM(SizeAfterKB) / 1024.0 AS decimal(12,2)) AS AfterPageMB,
           CAST(100.0 * (1 - SUM(SizeAfterKB) * 1.0 / NULLIF(SUM(SizeNowKB), 0)) AS decimal(5,1)) AS SavedPercent
    FROM #Est;
END
ELSE
    PRINT N'The table is empty: nothing to estimate (compression can still be switched on now, it costs nothing).';

IF @Apply = 0
BEGIN
    PRINT N'PREVIEW only: nothing was changed. Set @Apply = 1 to compress.';
    RETURN;
END;

PRINT N'--- applying PAGE compression ---';
EXEC (N'ALTER INDEX ALL ON dbo.Hybrid_Face_Punch REBUILD WITH (DATA_COMPRESSION = PAGE);');
PRINT N'Done. Run with @Apply = 0 to see the sizes now.';