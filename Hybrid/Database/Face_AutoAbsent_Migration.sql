/* =====================================================================================================================
   Face attendance: per-school OPT-IN switch for the server-side auto-absent job (FaceAutoAbsentWorker in SyncApi).

   BEHAVIOUR (changed): auto-absent is OFF for a school unless Hybrid_Face_Setting.AutoAbsent = 1.
   A missing column or NULL counts as "not set" = OFF (unless SyncApi config FaceAutoAbsent:DefaultForFaceSchools = true, which turns
   "not set" ON only for face schools WITHOUT desktop / hardware device activity). The earlier version of this file added the
   column with DEFAULT (1) = on for every face school; this version adds it with DEFAULT (0).

   PREVIEW ONLY by default: @Apply = 0 prints what it would do and changes nothing. Set @Apply = 1 to run it.
     1) adds dbo.Hybrid_Face_Setting.AutoAbsent bit NOT NULL DEFAULT (0)  (when the column exists with the old DEFAULT (1) it is switched to 0;
        existing values are not touched unless @ResetAllToOff = 1)
     2) prints, per face school: the switch, and whether desktop / hardware device attendance was seen in the last @LookbackDays days
        (the same signals the job uses: a device punch row no face punch points to, Attendance_Record_Device rows, an active device in
        Device_Institution_Mapping that pushed recently). A school with desktop activity should only be enabled when the school agrees:
        its absent rows then come from two places (the job waits 10 minutes instead of 60 seconds there).
     3) enables ONE school when @EnableSchoolID is set (and @Apply = 1): UPDATE ... SET AutoAbsent = 1.
   Turn a school off again:  UPDATE dbo.Hybrid_Face_Setting SET AutoAbsent = 0 WHERE SchoolID = <id>;
   ===================================================================================================================== */
SET NOCOUNT ON;
DECLARE @Apply bit = 0;                   -- 0 = preview, 1 = apply
DECLARE @EnableSchoolID int = NULL;       -- set a SchoolID to opt that school in (applied only with @Apply = 1)
DECLARE @ResetAllToOff bit = 0;           -- 1 = also set every school to 0 (only useful if the old DEFAULT (1) column was already added)
DECLARE @LookbackDays int = 7;

IF OBJECT_ID(N'dbo.Hybrid_Face_Setting', N'U') IS NULL
BEGIN
    PRINT N'dbo.Hybrid_Face_Setting is missing: run Face_Attendance_Migration.sql first.';
    RETURN;
END

DECLARE @HasColumn bit = CASE WHEN COL_LENGTH(N'dbo.Hybrid_Face_Setting', N'AutoAbsent') IS NULL THEN 0 ELSE 1 END;

-- ---- 1) the column
IF @HasColumn = 0
BEGIN
    IF @Apply = 0
        PRINT N'PREVIEW: would add dbo.Hybrid_Face_Setting.AutoAbsent bit NOT NULL DEFAULT (0) (every school stays OFF until opted in). Set @Apply = 1 to run.';
    ELSE
    BEGIN
        EXEC (N'ALTER TABLE dbo.Hybrid_Face_Setting ADD AutoAbsent bit NOT NULL CONSTRAINT DF_Hybrid_Face_Setting_AutoAbsent DEFAULT (0)');
        SET @HasColumn = 1;
        PRINT N'Added dbo.Hybrid_Face_Setting.AutoAbsent (default 0 = OFF, opt in per school).';
    END
END
ELSE
BEGIN
    DECLARE @DefName sysname, @DefText nvarchar(100);
    SELECT @DefName = dc.name, @DefText = dc.definition
    FROM sys.default_constraints AS dc
    WHERE dc.parent_object_id = OBJECT_ID(N'dbo.Hybrid_Face_Setting')
      AND dc.parent_column_id = COLUMNPROPERTY(OBJECT_ID(N'dbo.Hybrid_Face_Setting'), N'AutoAbsent', 'ColumnId');
    IF @DefText IS NOT NULL AND @DefText NOT IN (N'((0))', N'(0)')
    BEGIN
        IF @Apply = 0
            PRINT N'PREVIEW: the column exists with the OLD default ' + @DefText + N'; would change the default to 0 (existing values stay). Set @Apply = 1 to run.';
        ELSE
        BEGIN
            EXEC (N'ALTER TABLE dbo.Hybrid_Face_Setting DROP CONSTRAINT ' + @DefName);
            EXEC (N'ALTER TABLE dbo.Hybrid_Face_Setting ADD CONSTRAINT DF_Hybrid_Face_Setting_AutoAbsent DEFAULT (0) FOR AutoAbsent');
            PRINT N'Changed the default of dbo.Hybrid_Face_Setting.AutoAbsent to 0.';
        END
    END
    ELSE
        PRINT N'Column dbo.Hybrid_Face_Setting.AutoAbsent exists with default 0.';

    IF @ResetAllToOff = 1
    BEGIN
        IF @Apply = 0
            EXEC (N'PRINT N''PREVIEW: would set AutoAbsent = 0 for '' + CAST((SELECT COUNT(*) FROM dbo.Hybrid_Face_Setting WHERE ISNULL(AutoAbsent, 0) <> 0) AS nvarchar(20)) + N'' school(s).''');
        ELSE
            EXEC (N'UPDATE dbo.Hybrid_Face_Setting SET AutoAbsent = 0 WHERE ISNULL(AutoAbsent, 0) <> 0');
    END
END

-- ---- 2) readiness per face school (read only)
DECLARE @From datetime = DATEADD(DAY, -@LookbackDays, CAST(GETDATE() AS date));
DECLARE @To datetime = CAST(GETDATE() AS date);
DECLARE @Report nvarchar(max) = N'
SELECT fs.SchoolID,
       ' + CASE WHEN @HasColumn = 1 THEN N'fs.AutoAbsent' ELSE N'CAST(NULL AS bit)' END + N' AS AutoAbsent,
       CAST(CASE
            WHEN EXISTS (SELECT 1 FROM dbo.Device_Institution_Mapping WHERE SchoolID = fs.SchoolID AND ISNULL(IsActive, 1) = 1 AND LastPushTime >= @From) THEN 1
            WHEN EXISTS (SELECT 1 FROM dbo.Attendance_Record_Device WHERE SchoolID = fs.SchoolID AND Insert_Date >= @From) THEN 1
            WHEN EXISTS (SELECT 1 FROM dbo.Attendance_Record AS r WHERE r.SchoolID = fs.SchoolID AND r.AttendanceDate >= @From AND r.AttendanceDate <= @To
                           AND r.IsFromDevice = 1 AND r.Attendance IN (N''Pre'', N''Late'', N''Late Abs'')
                           AND NOT EXISTS (SELECT 1 FROM dbo.Hybrid_Face_Punch AS p WHERE p.SchoolID = fs.SchoolID AND p.UserType = ''S'' AND p.RecordID = r.AttendanceRecordID)) THEN 1
            WHEN EXISTS (SELECT 1 FROM dbo.Employee_Attendance_Record AS r WHERE r.SchoolID = fs.SchoolID AND r.AttendanceDate >= @From AND r.AttendanceDate <= @To
                           AND r.IsFromDevice = 1 AND r.AttendanceStatus IN (N''Pre'', N''Late'', N''Late Abs'')
                           AND NOT EXISTS (SELECT 1 FROM dbo.Hybrid_Face_Punch AS p WHERE p.SchoolID = fs.SchoolID AND p.UserType = ''E'' AND p.RecordID = r.Employee_Attendance_RecordID)) THEN 1
            ELSE 0 END AS bit) AS DesktopOrDeviceActivity,
       fs.KioskEnabled, fs.TeacherPhoneEnabled
FROM dbo.Hybrid_Face_Setting AS fs
ORDER BY fs.SchoolID';
EXEC sp_executesql @Report, N'@From datetime, @To datetime', @From = @From, @To = @To;

-- ---- 3) opt one school in
IF @EnableSchoolID IS NOT NULL
BEGIN
    IF @HasColumn = 0
        PRINT N'Cannot enable: the AutoAbsent column does not exist yet (run with @Apply = 1 first, or in the same run).';
    ELSE IF NOT EXISTS (SELECT 1 FROM dbo.Hybrid_Face_Setting WHERE SchoolID = @EnableSchoolID)
        PRINT N'School ' + CAST(@EnableSchoolID AS nvarchar(20)) + N' has no Hybrid_Face_Setting row.';
    ELSE IF @Apply = 0
        PRINT N'PREVIEW: would set AutoAbsent = 1 for school ' + CAST(@EnableSchoolID AS nvarchar(20)) + N'. Set @Apply = 1 to run.';
    ELSE
    BEGIN
        DECLARE @Enable nvarchar(200) = N'UPDATE dbo.Hybrid_Face_Setting SET AutoAbsent = 1 WHERE SchoolID = ' + CAST(@EnableSchoolID AS nvarchar(20));
        EXEC (@Enable);
        PRINT N'AutoAbsent = 1 for school ' + CAST(@EnableSchoolID AS nvarchar(20)) + N'.';
    END
END