/* =====================================================================================================================
   Diagnose_DevicePush_PersonNotFound.sql  -  READ ONLY (SELECT only, changes nothing)

   WHY   Punches of some device user IDs show "Not applied: person not found" on the Device push page although the same users were
         uploaded to the device by the desktop software. The device ID (PIN) IS found in the school (otherwise the row would say
         "ID not found"), but the person cannot take attendance in Hybrid. Hybrid needs:
            student : Student.Status = 'Active'  AND  a StudentsClass row in the school's CURRENT education year (Education_Year.Status = 'True', else IsActive = 1)
            staff   : Employee_Info.Job_Status = 'Active'
         The desktop user list is wider (Active student with a class in ANY year where Education_Year.IsActive = 1).

   HOW   Run on live Edu (SSMS). Change @SchoolID and the ID list. Result set 1 = what each ID is (verdict column), 2 = the education years,
         3 = IDs used more than once (would be Ambiguous).
   ===================================================================================================================== */
SET NOCOUNT ON;
DECLARE @SchoolID int = 1263;
DECLARE @Ids TABLE (DeviceID int PRIMARY KEY);
INSERT INTO @Ids (DeviceID) VALUES (47), (48), (49), (50), (51), (52);

-- the year Hybrid uses as "current": the one whose date range holds today, else IsActive = 1, else the legacy Status = 'True' one, else the newest started one.
-- (Older builds used Status = 'True' FIRST: a school that moved to the next session with last year's flag still set had every punch stamped with last year,
-- and students admitted this year were refused. If your server is not yet on the new build, result set 2 shows both years.)
DECLARE @Today date = CONVERT(date, GETDATE());
DECLARE @CurrentYear int = (SELECT TOP (1) EducationYearID FROM dbo.Education_Year
                            WHERE SchoolID = @SchoolID AND (Status = N'True' OR IsActive = 1 OR StartDate <= @Today)
                            ORDER BY CASE WHEN StartDate <= @Today AND ISNULL(EndDate, '9999-12-31') >= @Today THEN 0
                                          WHEN IsActive = 1 THEN 1 WHEN Status = N'True' THEN 2 ELSE 3 END,
                                     StartDate DESC, EducationYearID DESC);
DECLARE @LegacyYear int = (SELECT TOP (1) EducationYearID FROM dbo.Education_Year
                           WHERE SchoolID = @SchoolID AND (Status = N'True' OR IsActive = 1)
                           ORDER BY CASE WHEN Status = N'True' THEN 0 ELSE 1 END, EducationYearID DESC);

-- 1) every student / staff row that carries one of the IDs, with the facts Hybrid checks
SELECT i.DeviceID AS DeviceID_on_device,
       CASE WHEN s.StudentID IS NULL AND e.EmployeeID IS NULL THEN 'NOT FOUND: no student/staff has this DeviceID in this school (Unmapped / PinUnknown)' END AS NotFound,
       'Student' AS Kind, s.StudentID AS PersonID, s.ID AS Code, s.StudentsName AS Name, s.Status AS Status_Student_or_Job,
       sc.StudentClassID, sc.EducationYearID, ey.EducationYear AS YearName, ey.Status AS Year_Status, ey.IsActive AS Year_IsActive, sc.Class_Status,
       CASE WHEN sc.EducationYearID = @CurrentYear THEN 'yes' ELSE 'NO' END AS In_Hybrid_Current_Year,
       CASE
           WHEN s.Status <> N'Active' OR s.Status IS NULL THEN 'REFUSED: student is not Active (StuInactive)'
           WHEN NOT EXISTS (SELECT 1 FROM dbo.StudentsClass x WHERE x.StudentID = s.StudentID) THEN 'REFUSED: no class record at all (StuNoClass)'
           WHEN NOT EXISTS (SELECT 1 FROM dbo.StudentsClass x WHERE x.StudentID = s.StudentID AND x.EducationYearID = @CurrentYear) THEN 'REFUSED: class only in another session (StuOtherYear)'
           ELSE 'OK for Hybrid (should apply; if it did not, look at the schedule / switches)'
       END AS Verdict
FROM @Ids i
INNER JOIN dbo.Student s ON s.SchoolID = @SchoolID AND s.DeviceID = i.DeviceID
LEFT JOIN dbo.StudentsClass sc ON sc.StudentID = s.StudentID AND sc.SchoolID = s.SchoolID
LEFT JOIN dbo.Education_Year ey ON ey.EducationYearID = sc.EducationYearID
LEFT JOIN dbo.Employee_Info e ON 1 = 0
UNION ALL
SELECT i.DeviceID, NULL, 'Staff', e.EmployeeID, e.ID, ISNULL(t.FirstName, si.FirstName) + N' ' + ISNULL(t.LastName, si.LastName), e.Job_Status,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       CASE WHEN e.Job_Status <> N'Active' OR e.Job_Status IS NULL THEN 'REFUSED: staff is not Active (EmpInactive)' ELSE 'OK for Hybrid' END
FROM @Ids i
INNER JOIN dbo.Employee_Info e ON e.SchoolID = @SchoolID AND e.DeviceID = i.DeviceID
LEFT JOIN dbo.Teacher t ON t.EmployeeID = e.EmployeeID
LEFT JOIN dbo.Staff_Info si ON si.EmployeeID = e.EmployeeID
UNION ALL
SELECT i.DeviceID, 'NOT FOUND: no student/staff has this DeviceID in this school (Unmapped / PinUnknown)', NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL
FROM @Ids i
WHERE NOT EXISTS (SELECT 1 FROM dbo.Student s WHERE s.SchoolID = @SchoolID AND s.DeviceID = i.DeviceID)
  AND NOT EXISTS (SELECT 1 FROM dbo.Employee_Info e WHERE e.SchoolID = @SchoolID AND e.DeviceID = i.DeviceID)
ORDER BY DeviceID_on_device, Kind;

-- 2) the education years of the school (Hybrid current = the row flagged below)
SELECT EducationYearID, EducationYear, Status, IsActive,
       CASE WHEN EducationYearID = @CurrentYear THEN '<== Hybrid current year (new build)' ELSE '' END AS Hybrid,
       CASE WHEN EducationYearID = @LegacyYear THEN '<== year the OLD build used (Status = True first)' ELSE '' END AS Old_Build,
       StartDate, EndDate
FROM dbo.Education_Year WHERE SchoolID = @SchoolID ORDER BY EducationYearID;

-- 3) the same DeviceID on two people (student + staff, or two students) = Ambiguous, nothing is applied
SELECT DeviceID, COUNT(*) AS People
FROM (SELECT DeviceID FROM dbo.Student WHERE SchoolID = @SchoolID AND DeviceID IN (SELECT DeviceID FROM @Ids)
      UNION ALL SELECT DeviceID FROM dbo.Employee_Info WHERE SchoolID = @SchoolID AND DeviceID IN (SELECT DeviceID FROM @Ids)) x
GROUP BY DeviceID HAVING COUNT(*) > 1;