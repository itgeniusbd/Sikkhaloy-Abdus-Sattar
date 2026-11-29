/* =====================================================================================================================
   Face attendance: per-school switch for the server-side auto-absent job (FaceAutoAbsentWorker in SyncApi).

   Hybrid_Face_Setting.AutoAbsent  (bit, NULLABLE, no default)
     NULL (or no column) = AUTO  : ON for a school with face attendance on and NO desktop / device attendance activity TODAY (@LookbackDays = 0),
                                   OFF from the first desktop / device attendance of today (re-checked every minute); tomorrow starts fresh
     1                   = FORCED ON  (a school that also runs desktop devices then waits 10 minutes instead of 60 seconds)
     0                   = FORCED OFF (always)
   A brand-new face school with no history is tablet-only, so AUTO = ON for it.
   The SyncApi config FaceAutoAbsent:DefaultForFaceSchools (default true) is the AUTO switch: false makes AUTO mean OFF.
   (Earlier drafts of this file added the column NOT NULL with DEFAULT (1) or DEFAULT (0); this version replaces that.)

   The same choice is on the face settings page (Attendance > Face settings > Auto absent: Auto / Always on / Always off). The page adds this
   column by itself the first time somebody saves Always on / Always off, so running this file is optional (it is still the way to see all schools at once).

   PREVIEW ONLY by default: @Apply = 0 prints what it would do and changes nothing. Set @Apply = 1 to run it.
     1) adds dbo.Hybrid_Face_Setting.AutoAbsent bit NULL (or, when an earlier draft column exists, drops its default and makes it NULL;
        existing values stay unless @ResetAllToAuto = 1)
     2) prints, per face school: the stored value, whether desktop / device attendance was seen (the same signals the job uses: a device punch
        row no face punch points to, Attendance_Record_Device rows, an active device in Device_Institution_Mapping that pushed recently)
        and the RESOLVED MODE: forced-on / forced-off / auto-on / auto-off
     3) sets ONE school when @SchoolID and @Mode are given: 'on' (1), 'off' (0) or 'auto' (NULL); applied only with @Apply = 1.
   ===================================================================================================================== */
SET NOCOUNT ON;
DECLARE @Apply bit = 0;                   -- 0 = preview, 1 = apply
DECLARE @SchoolID int = NULL;             -- set a SchoolID together with @Mode to change that one school
DECLARE @Mode nvarchar(10) = NULL;        -- 'on' | 'off' | 'auto'
DECLARE @ResetAllToAuto bit = 0;          -- 1 = also set every school back to NULL (AUTO)
DECLARE @LookbackDays int = 0;           -- 0 = today only (what AUTO uses); e.g. 7 to also see recent activity (what makes a forced-on school "mixed")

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
        PRINT N'PREVIEW: would add dbo.Hybrid_Face_Setting.AutoAbsent bit NULL (NULL = AUTO: on for tablet-only schools, off where desktop devices are used). Set @Apply = 1 to run.';
    ELSE
    BEGIN
        EXEC (N'ALTER TABLE dbo.Hybrid_Face_Setting ADD AutoAbsent bit NULL');
        SET @HasColumn = 1;
        PRINT N'Added dbo.Hybrid_Face_Setting.AutoAbsent (NULL = AUTO).';
    END
END
ELSE
BEGIN
    DECLARE @DefName sysname;
    DECLARE @Nullable bit = COLUMNPROPERTY(OBJECT_ID(N'dbo.Hybrid_Face_Setting'), N'AutoAbsent', 'AllowsNull');
    SELECT @DefName = dc.name
    FROM sys.default_constraints AS dc
    WHERE dc.parent_object_id = OBJECT_ID(N'dbo.Hybrid_Face_Setting')
      AND dc.parent_column_id = COLUMNPROPERTY(OBJECT_ID(N'dbo.Hybrid_Face_Setting'), N'AutoAbsent', 'ColumnId');
    IF @DefName IS NULL AND @Nullable = 1
        PRINT N'Column dbo.Hybrid_Face_Setting.AutoAbsent already exists (nullable, no default): nothing to change.';
    ELSE IF @Apply = 0
        PRINT N'PREVIEW: the column exists from an earlier draft (default constraint: ' + ISNULL(@DefName, N'none') + N', nullable: ' + CAST(@Nullable AS nvarchar(1))
            + N'); would drop the default and make it nullable (existing values stay). Set @Apply = 1 to run.';
    ELSE
    BEGIN
        IF @DefName IS NOT NULL
            EXEC (N'ALTER TABLE dbo.Hybrid_Face_Setting DROP CONSTRAINT ' + @DefName);
        EXEC (N'ALTER TABLE dbo.Hybrid_Face_Setting ALTER COLUMN AutoAbsent bit NULL');
        PRINT N'AutoAbsent is now nullable without a default.';
    END

    IF @ResetAllToAuto = 1
    BEGIN
        IF @Apply = 0
            EXEC (N'PRINT N''PREVIEW: would set AutoAbsent = NULL (AUTO) for '' + CAST((SELECT COUNT(*) FROM dbo.Hybrid_Face_Setting WHERE AutoAbsent IS NOT NULL) AS nvarchar(20)) + N'' school(s).''');
        ELSE
            EXEC (N'UPDATE dbo.Hybrid_Face_Setting SET AutoAbsent = NULL WHERE AutoAbsent IS NOT NULL');
    END
END

-- ---- 2) the resolved mode per face school (read only)
DECLARE @From datetime = DATEADD(DAY, -@LookbackDays, CAST(GETDATE() AS date));
DECLARE @To datetime = CAST(GETDATE() AS date);
DECLARE @Report nvarchar(max) = N'
SELECT x.SchoolID, x.AutoAbsent, x.DesktopOrDeviceActivity,
       CASE WHEN x.AutoAbsent = 0 THEN N''forced-off''
            WHEN x.AutoAbsent = 1 THEN N''forced-on''
            WHEN x.DesktopOrDeviceActivity = 1 THEN N''auto-off (desktop / device activity)''
            ELSE N''auto-on (tablet-only)'' END AS ResolvedMode,
       x.KioskEnabled, x.TeacherPhoneEnabled
FROM (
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
) AS x
ORDER BY x.SchoolID';
EXEC sp_executesql @Report, N'@From datetime, @To datetime', @From = @From, @To = @To;

-- ---- 3) change one school
IF @SchoolID IS NOT NULL
BEGIN
    IF @Mode IS NULL OR @Mode NOT IN (N'on', N'off', N'auto')
        PRINT N'Set @Mode to ''on'', ''off'' or ''auto''.';
    ELSE IF @HasColumn = 0
        PRINT N'Cannot change a school: the AutoAbsent column does not exist yet (run with @Apply = 1 first, or in the same run).';
    ELSE IF NOT EXISTS (SELECT 1 FROM dbo.Hybrid_Face_Setting WHERE SchoolID = @SchoolID)
        PRINT N'School ' + CAST(@SchoolID AS nvarchar(20)) + N' has no Hybrid_Face_Setting row.';
    ELSE IF @Apply = 0
        PRINT N'PREVIEW: would set school ' + CAST(@SchoolID AS nvarchar(20)) + N' to ' + @Mode + N'. Set @Apply = 1 to run.';
    ELSE
    BEGIN
        DECLARE @Set nvarchar(200) = N'UPDATE dbo.Hybrid_Face_Setting SET AutoAbsent = '
            + CASE @Mode WHEN N'on' THEN N'1' WHEN N'off' THEN N'0' ELSE N'NULL' END
            + N' WHERE SchoolID = ' + CAST(@SchoolID AS nvarchar(20));
        EXEC (@Set);
        PRINT N'School ' + CAST(@SchoolID AS nvarchar(20)) + N' set to ' + @Mode + N'.';
    END
END