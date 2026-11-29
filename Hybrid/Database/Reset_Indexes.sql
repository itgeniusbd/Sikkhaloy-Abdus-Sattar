/*
  Reset_Indexes.sql — optional speed-up for Authority > Reset Data (FULL / SESSION / PURGE).

  The reset job deletes per table with:  DELETE TOP (n) FROM dbo.<T> WHERE SchoolID = @SchoolID [AND EducationYearID = @Year]
  Without an index that starts with SchoolID every batch scans the whole table (slow on big tables,
  and the last "nothing left" check scans it again). This script only ADDS nonclustered indexes.
  It never deletes or changes data.

  HOW TO USE (run it yourself, off-peak, on EduHybrid or Edu):
    1. Run as-is: @Apply = 0 -> READ-ONLY. It lists the tables without a SchoolID index and prints
       the CREATE INDEX statements it would run.
    2. Review the list. Then set @Apply = 1 and run again to create them (IF NOT EXISTS, safe to re-run).
*/
SET NOCOUNT ON;
DECLARE @Apply BIT = 0;            -- 0 = check only (default), 1 = create the missing indexes
DECLARE @MinRows BIGINT = 20000;   -- ignore small tables

------------------------------------------------------------------------------------------
-- 1) READ-ONLY checks
------------------------------------------------------------------------------------------
PRINT '== Disabled triggers (should be empty) ==';
SELECT OBJECT_NAME(parent_id) AS TableName, name AS TriggerName
FROM sys.triggers
WHERE parent_class = 1 AND is_disabled = 1;

PRINT '== Reset jobs (last state per institution) ==';
IF OBJECT_ID(N'dbo.Institution_Reset_Progress', N'U') IS NOT NULL
    SELECT SchoolID, Mode, EducationYearID, Status, DeletedRows, TotalRows, Message, UpdatedAt AS UpdatedAtUtc
    FROM dbo.Institution_Reset_Progress
    ORDER BY UpdatedAt DESC;

PRINT '== Big tables with SchoolID but no index that starts with SchoolID ==';
IF OBJECT_ID('tempdb..#Missing') IS NOT NULL DROP TABLE #Missing;
SELECT t.name AS TableName,
       sc.name AS SchoolCol,
       yc.name AS YearCol,
       SUM(p.rows) AS RowsApprox
INTO #Missing
FROM sys.tables t
INNER JOIN sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0, 1)
INNER JOIN sys.columns sc ON sc.object_id = t.object_id AND sc.name = N'SchoolID'
LEFT JOIN sys.columns yc ON yc.object_id = t.object_id AND yc.name = N'EducationYearID'
WHERE t.schema_id = SCHEMA_ID(N'dbo') AND t.is_ms_shipped = 0
  AND NOT EXISTS (
        SELECT 1
        FROM sys.indexes i
        INNER JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal = 1
        WHERE i.object_id = t.object_id AND ic.column_id = sc.column_id AND i.is_disabled = 0)
GROUP BY t.name, sc.name, yc.name
HAVING SUM(p.rows) >= @MinRows;

SELECT TableName, SchoolCol, YearCol, RowsApprox,
       N'IX_' + TableName + N'_SchoolID' AS IndexName
FROM #Missing
ORDER BY RowsApprox DESC;

PRINT '== Account_Log: index on (SchoolID, Log_SN) for the ledger triggers (Account_Log_SerialNumber) ==';
SELECT CASE WHEN EXISTS (
    SELECT 1 FROM sys.indexes i
    INNER JOIN sys.index_columns k1 ON k1.object_id = i.object_id AND k1.index_id = i.index_id AND k1.key_ordinal = 1
    INNER JOIN sys.index_columns k2 ON k2.object_id = i.object_id AND k2.index_id = i.index_id AND k2.key_ordinal = 2
    WHERE i.object_id = OBJECT_ID(N'dbo.Account_Log')
      AND COL_NAME(k1.object_id, k1.column_id) = N'SchoolID'
      AND COL_NAME(k2.object_id, k2.column_id) = N'Log_SN') THEN 'present' ELSE 'missing' END AS Account_Log_SchoolID_LogSN;

------------------------------------------------------------------------------------------
-- 2) Create the missing indexes (only when @Apply = 1)
------------------------------------------------------------------------------------------
DECLARE @online NVARCHAR(40) =
    CASE WHEN CONVERT(INT, SERVERPROPERTY('EngineEdition')) IN (3, 5, 8) THEN N' WITH (ONLINE = ON)' ELSE N'' END;
DECLARE @sql NVARCHAR(MAX), @t SYSNAME, @s SYSNAME, @y SYSNAME;

DECLARE c CURSOR LOCAL FAST_FORWARD FOR SELECT TableName, SchoolCol, YearCol FROM #Missing ORDER BY RowsApprox DESC;
OPEN c;
FETCH NEXT FROM c INTO @t, @s, @y;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @sql = N'IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N''dbo.' + REPLACE(@t, N'''', N'''''')
             + N''') AND name = N''IX_' + REPLACE(@t, N'''', N'''''') + N'_SchoolID'')' + CHAR(10)
             + N'    CREATE NONCLUSTERED INDEX ' + QUOTENAME(N'IX_' + @t + N'_SchoolID') + N' ON dbo.' + QUOTENAME(@t)
             + N' (' + QUOTENAME(@s) + ISNULL(N', ' + QUOTENAME(@y), N'') + N')' + @online + N';';
    PRINT @sql;
    IF @Apply = 1
    BEGIN
        EXEC sys.sp_executesql @sql;
        PRINT N'   -> created';
    END
    FETCH NEXT FROM c INTO @t, @s, @y;
END
CLOSE c;
DEALLOCATE c;

IF OBJECT_ID(N'dbo.Account_Log', N'U') IS NOT NULL AND NOT EXISTS (
    SELECT 1 FROM sys.indexes i
    INNER JOIN sys.index_columns k1 ON k1.object_id = i.object_id AND k1.index_id = i.index_id AND k1.key_ordinal = 1
    INNER JOIN sys.index_columns k2 ON k2.object_id = i.object_id AND k2.index_id = i.index_id AND k2.key_ordinal = 2
    WHERE i.object_id = OBJECT_ID(N'dbo.Account_Log')
      AND COL_NAME(k1.object_id, k1.column_id) = N'SchoolID'
      AND COL_NAME(k2.object_id, k2.column_id) = N'Log_SN')
BEGIN
    SET @sql = N'CREATE NONCLUSTERED INDEX [IX_Account_Log_SchoolID_LogSN] ON dbo.[Account_Log] ([SchoolID], [Log_SN])' + @online + N';';
    PRINT @sql;
    IF @Apply = 1
    BEGIN
        EXEC sys.sp_executesql @sql;
        PRINT N'   -> created';
    END
END

IF @Apply = 0
    PRINT N'Check only. Set @Apply = 1 to create the indexes listed above.';

/*
  3) Permissions on live (Edu) for the API app-pool login, e.g. [IIS APPPOOL\HybridApi] — review, do not run blindly:
     - Deleting rows needs DELETE on the tables (db_datawriter has it). Check:
         SELECT dp.name, r.name AS RoleName
         FROM sys.database_role_members m
         JOIN sys.database_principals r  ON r.principal_id  = m.role_principal_id
         JOIN sys.database_principals dp ON dp.principal_id = m.member_principal_id
         WHERE dp.name = N'IIS APPPOOL\HybridApi';
     - The job keeps triggers ON. Only if a legacy DELETE trigger itself fails (FULL/PURGE) does it try to switch that
       one trigger off for the rest of that institution's rows; that needs ALTER on the table. Without it the step
       stops at that table with the trigger's error message; the later steps wait. Fix the data (or grant) and run the
       same action again: it continues from where it stopped.
     - dbo.sp_ResetInstitutionData is no longer called by the app (it can stay).
*/
