/* =====================================================================================================================
   Repair_DevicePush_WrongYear.sql  -  fixes attendance rows that a device punch stamped with LAST year's education year

   WHY   Until this release the device / face attendance used the school's legacy Education_Year.Status = 'True' flag first. A school that moved on
         to the next session but still had last year's flag got every punch stamped with last year: the students admitted this year were refused
         ("person not found"), the others were stamped with last year's EducationYearID, StudentClassID and ClassID. The online attendance display
         showed them, the student attendance records page (session = this year) said "no record", and the year based reports missed them.
         The code is fixed (the current year is the one whose date range holds today). This script repairs the rows already stored.

   SAFE  Nothing changes unless @Apply = 1. With @Apply = 0 it only lists what it would change, then rolls back. Only rows with IsFromDevice = 1,
         dated inside the target year's date range, stamped with another year, of a student that has a class in the target year.
         The unique key of Attendance_Record (school, student, date, schedule) holds no year, so the update cannot collide.

   HOW   Set @SchoolID (and @Apply = 1 once the list looks right), run it in SSMS on the live Edu database.
   ===================================================================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
DECLARE @SchoolID int = 1263;
DECLARE @Apply bit = 0;

DECLARE @Today date = CONVERT(date, GETDATE());
DECLARE @TargetYear int =
    (SELECT TOP (1) EducationYearID FROM dbo.Education_Year
     WHERE SchoolID = @SchoolID AND StartDate <= @Today AND ISNULL(EndDate, '9999-12-31') >= @Today
     ORDER BY StartDate DESC, EducationYearID DESC);
IF @TargetYear IS NULL
    SET @TargetYear = (SELECT TOP (1) EducationYearID FROM dbo.Education_Year WHERE SchoolID = @SchoolID AND IsActive = 1 ORDER BY EducationYearID DESC);

SELECT N'target year' AS Info, EducationYearID, EducationYear, Status, IsActive, StartDate, EndDate
FROM dbo.Education_Year WHERE EducationYearID = @TargetYear;

IF OBJECT_ID('tempdb..#Fix') IS NOT NULL DROP TABLE #Fix;
SELECT ar.AttendanceRecordID, ar.StudentID, ar.AttendanceDate, ar.Attendance,
       ar.EducationYearID AS OldYear, ar.StudentClassID AS OldStudentClassID, ar.ClassID AS OldClassID,
       sc.StudentClassID AS NewStudentClassID, sc.ClassID AS NewClassID
INTO #Fix
FROM dbo.Attendance_Record AS ar
INNER JOIN dbo.Education_Year AS y ON y.EducationYearID = @TargetYear
CROSS APPLY (SELECT TOP (1) x.StudentClassID, x.ClassID FROM dbo.StudentsClass AS x
             WHERE x.StudentID = ar.StudentID AND x.SchoolID = ar.SchoolID AND x.EducationYearID = @TargetYear
             ORDER BY x.StudentClassID DESC) AS sc
WHERE ar.SchoolID = @SchoolID AND ISNULL(ar.IsFromDevice, 0) = 1
  AND ar.EducationYearID <> @TargetYear
  AND ar.AttendanceDate >= y.StartDate AND ar.AttendanceDate <= ISNULL(y.EndDate, '9999-12-31');

SELECT N'rows to repair' AS Info, COUNT(*) AS Rows_, MIN(AttendanceDate) AS FirstDay, MAX(AttendanceDate) AS LastDay FROM #Fix;
SELECT TOP (200) * FROM #Fix ORDER BY AttendanceDate DESC, StudentID;

BEGIN TRANSACTION;
UPDATE ar
SET EducationYearID = @TargetYear, StudentClassID = f.NewStudentClassID, ClassID = f.NewClassID
FROM dbo.Attendance_Record AS ar
INNER JOIN #Fix AS f ON f.AttendanceRecordID = ar.AttendanceRecordID;
SELECT N'updated' AS Info, @@ROWCOUNT AS Rows_;
IF @Apply = 1
    COMMIT TRANSACTION;
ELSE
BEGIN
    ROLLBACK TRANSACTION;
    PRINT N'@Apply = 0: nothing was changed. Set @Apply = 1 and run again to repair.';
END
DROP TABLE #Fix;