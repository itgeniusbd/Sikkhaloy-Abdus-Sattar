/* =====================================================================================================================
   READ ONLY. Checks that the unique indexes the face / desktop attendance code relies on exist on THIS database:
     dbo.Attendance_Record           UQ_Attendance_Record_Student_Date_Schedule            (SchoolID, StudentID, AttendanceDate, Attendance_ScheduleID) WHERE Attendance_ScheduleID IS NOT NULL
     dbo.Employee_Attendance_Record  UQ_Employee_Attendance_Record_Employee_Date_Schedule  (SchoolID, EmployeeID, AttendanceDate, Attendance_ScheduleID) WHERE Attendance_ScheduleID IS NOT NULL
   Why it matters: it is the last guard against two writers (face server auto-absent / punch, desktop upload) inserting the same row
   for the same person, date and schedule, and the face server seeks the person's rows through it.
   Run it on the live server in SSMS: it only reads sys.* catalog views, writes nothing, takes no locks on the attendance tables.
   Expected: every line says OK. MISSING / WRONG means: do not enable auto-absent for schools until it is fixed.
   ===================================================================================================================== */
SET NOCOUNT ON;

DECLARE @Expect TABLE (TableName sysname, IndexName sysname, KeyColumns nvarchar(400), FilterText nvarchar(200) NULL);
INSERT @Expect VALUES
 (N'Attendance_Record',          N'UQ_Attendance_Record_Student_Date_Schedule',           N'SchoolID,StudentID,AttendanceDate,Attendance_ScheduleID',          N'([Attendance_ScheduleID] IS NOT NULL)'),
 (N'Employee_Attendance_Record', N'UQ_Employee_Attendance_Record_Employee_Date_Schedule', N'SchoolID,EmployeeID,AttendanceDate,Attendance_ScheduleID',         N'([Attendance_ScheduleID] IS NOT NULL)');

SELECT e.TableName, e.IndexName,
       CASE
         WHEN i.index_id IS NULL                                   THEN N'MISSING'
         WHEN i.is_unique = 0                                      THEN N'WRONG: not unique'
         WHEN i.is_disabled = 1                                    THEN N'WRONG: disabled'
         WHEN k.KeyColumns <> e.KeyColumns                         THEN N'WRONG: key columns are ' + k.KeyColumns
         WHEN ISNULL(i.filter_definition, N'') <> ISNULL(e.FilterText, N'') THEN N'WRONG: filter is ' + ISNULL(i.filter_definition, N'(none)')
         ELSE N'OK'
       END AS Status,
       i.is_unique AS IsUnique, i.is_disabled AS IsDisabled, i.filter_definition AS FilterDefinition, k.KeyColumns AS ActualKeyColumns
FROM @Expect AS e
LEFT JOIN sys.indexes AS i ON i.object_id = OBJECT_ID(N'dbo.' + e.TableName) AND i.name = e.IndexName
OUTER APPLY (
    SELECT STRING_AGG(CAST(c.name AS nvarchar(200)), N',') WITHIN GROUP (ORDER BY ic.key_ordinal) AS KeyColumns
    FROM sys.index_columns AS ic
    INNER JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
    WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0
) AS k;

-- every index on the two tables, for reference
SELECT OBJECT_NAME(i.object_id) AS TableName, i.name AS IndexName, i.is_unique AS IsUnique, i.filter_definition AS FilterDefinition,
       (SELECT STRING_AGG(CAST(c.name AS nvarchar(200)), N',') WITHIN GROUP (ORDER BY ic.key_ordinal)
        FROM sys.index_columns AS ic INNER JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0) AS KeyColumns
FROM sys.indexes AS i
WHERE i.object_id IN (OBJECT_ID(N'dbo.Attendance_Record'), OBJECT_ID(N'dbo.Employee_Attendance_Record')) AND i.index_id > 0
ORDER BY TableName, IndexName;

/* Optional, heavier (reads the whole table, run off-peak): are there already duplicates the index would have refused?
   A unique index cannot hold duplicates, so with the index OK this returns nothing. Only useful when the index is MISSING.
SELECT TOP (50) SchoolID, StudentID, AttendanceDate, Attendance_ScheduleID, COUNT(*) AS Rows
FROM dbo.Attendance_Record WHERE Attendance_ScheduleID IS NOT NULL
GROUP BY SchoolID, StudentID, AttendanceDate, Attendance_ScheduleID HAVING COUNT(*) > 1;
*/