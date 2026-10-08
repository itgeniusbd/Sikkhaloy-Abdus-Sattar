using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Students;

namespace Sikkhaloy.SyncApi.Services;

/// <summary>
/// "শিক্ষার্থীর রিপোর্ট" page (/students/reports): the same dbo.Student_Fault rows the student details tab, the
/// teacher portal and the V2 site use (no new table). Every query is scoped to the JWT school and education year.
/// </summary>
public sealed partial class StudentInfoService
{
    private const int FaultSearchDefaultTake = 300;
    private const int FaultSearchMaxTake = 2000;
    private const int FaultStudentsMaxTake = 1000;
    /// <summary>One save may write to at most this many students (a whole class) ...</summary>
    public const int FaultMultiMaxStudents = 1000;
    /// <summary>... with at most this many report lines each (daily report rows).</summary>
    public const int FaultMultiMaxLines = 30;

    /// <summary>
    /// Reports of the current session filtered by class (+ group / section / shift), a student search
    /// (ID / roll / name), a date range and an exact report title. Newest first, then class / section / roll.
    /// </summary>
    public async Task<StudentFaultReportPageDto> SearchFaultReportsAsync(
        SessionSnapshot session, int classId, int groupId, int sectionId, int shiftId, string? q, string? title,
        DateTime? from, DateTime? to, int skip, int take, CancellationToken cancellationToken)
    {
        var page = new StudentFaultReportPageDto();
        if (session.SchoolID <= 0 || session.EducationYearID <= 0)
            return page;
        if (skip < 0) skip = 0;
        if (take <= 0) take = FaultSearchDefaultTake;
        if (take > FaultSearchMaxTake) take = FaultSearchMaxTake;
        var search = FaultSearchText(q);
        var titleText = (title ?? "").Trim();
        if (titleText.Length > 200) titleText = titleText[..200];

        await using var con = _connections.Create();
        await con.OpenAsync(cancellationToken);

        var sql = """
SELECT sf.StudentFaultID, sf.Fault_Title, sf.Fault, sf.Fault_Date,
       st.ID, st.StudentsName, sc.RollNo, cc.Class, cs.Section,
       COALESCE(NULLIF(t.Name, N''), NULLIF(a.Name, N''), ISNULL(r.UserName, N'')) AS UserName,
       COUNT(*) OVER () AS TotalRows
FROM dbo.Student_Fault AS sf
INNER JOIN dbo.StudentsClass AS sc ON sc.StudentClassID = sf.StudentClassID
INNER JOIN dbo.Student AS st ON st.StudentID = sc.StudentID
LEFT JOIN dbo.CreateClass AS cc ON cc.ClassID = sc.ClassID
LEFT JOIN dbo.CreateSection AS cs ON cs.SectionID = TRY_CONVERT(int, sc.SectionID)
LEFT JOIN dbo.Registration AS r ON sf.RegistrationID = r.RegistrationID
OUTER APPLY (
    SELECT TOP 1 LTRIM(RTRIM(ISNULL(FirstName, N'') + N' ' + ISNULL(LastName, N''))) AS Name
    FROM dbo.Teacher
    WHERE SchoolID = sf.SchoolID
      AND (TeacherRegistrationID = r.RegistrationID OR RegistrationID = r.RegistrationID)
) AS t
OUTER APPLY (
    SELECT TOP 1 LTRIM(RTRIM(ISNULL(FirstName, N'') + N' ' + ISNULL(LastName, N''))) AS Name
    FROM dbo.Admin
    WHERE SchoolID = sf.SchoolID AND RegistrationID = r.RegistrationID
) AS a
WHERE sf.SchoolID = @SchoolID
  AND sf.EducationYearID = @EducationYearID
  AND CAST(sf.Fault_Date AS date) BETWEEN @FromDate AND @ToDate
""";
        await using var cmd = new SqlCommand { Connection = con, CommandTimeout = 30 };
        cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
        cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
        cmd.Parameters.AddWithValue("@FromDate", from?.Date ?? new DateTime(1753, 1, 1));
        cmd.Parameters.AddWithValue("@ToDate", to?.Date ?? new DateTime(9999, 12, 31));
        sql += FaultPlacementFilter(cmd, classId, groupId, sectionId, shiftId);
        sql += FaultSearchFilter(cmd, search);
        if (titleText.Length > 0)
        {
            sql += "\n  AND LTRIM(RTRIM(sf.Fault_Title)) = @Title";
            cmd.Parameters.Add("@Title", System.Data.SqlDbType.NVarChar, 200).Value = titleText;
        }
        sql += "\n" + """
ORDER BY CAST(sf.Fault_Date AS date) DESC, ISNULL(cc.SN, 2147483647), cc.Class, ISNULL(cs.Section, N''),
         CASE WHEN TRY_CONVERT(float, sc.RollNo) IS NULL THEN 1 ELSE 0 END,
         TRY_CONVERT(float, sc.RollNo), sc.RollNo, st.ID, sf.StudentFaultID
OFFSET @Skip ROWS FETCH NEXT @Take ROWS ONLY;
""";
        cmd.Parameters.AddWithValue("@Skip", skip);
        cmd.Parameters.AddWithValue("@Take", take);
        cmd.CommandText = sql;

        await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                page.Total = ToInt(reader["TotalRows"]);
                page.Rows.Add(new StudentFaultReportRowDto
                {
                    StudentFaultID = ToInt(reader["StudentFaultID"]),
                    StudentCode = NullString(reader["ID"]) ?? "",
                    StudentsName = NullString(reader["StudentsName"]) ?? "",
                    RollNo = NullString(reader["RollNo"]),
                    ClassName = NullString(reader["Class"]),
                    SectionName = NullString(reader["Section"]),
                    Title = NullString(reader["Fault_Title"]) ?? "",
                    Body = NullString(reader["Fault"]) ?? "",
                    Date = ReadDate(reader["Fault_Date"]),
                    PostBy = NullString(reader["UserName"]) ?? ""
                });
            }
        }

        if (skip == 0)
            page.Titles = await FaultTitlesAsync(con, session, cancellationToken);
        return page;
    }

    /// <summary>Report titles already used this session (most used first): the page's "report type" filter.</summary>
    private static async Task<List<string>> FaultTitlesAsync(SqlConnection con, SessionSnapshot session, CancellationToken cancellationToken)
    {
        var titles = new List<string>();
        await using var cmd = new SqlCommand("""
SELECT TOP (60) LTRIM(RTRIM(Fault_Title)) AS Title
FROM dbo.Student_Fault
WHERE SchoolID = @SchoolID AND EducationYearID = @EducationYearID
  AND LTRIM(RTRIM(ISNULL(Fault_Title, N''))) <> N''
GROUP BY LTRIM(RTRIM(Fault_Title))
ORDER BY COUNT(1) DESC, LTRIM(RTRIM(Fault_Title))
""", con) { CommandTimeout = 20 };
        cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
        cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var text = NullString(reader["Title"]);
            if (!string.IsNullOrWhiteSpace(text))
                titles.Add(text);
        }
        return titles;
    }

    /// <summary>Active students of the current session for the page's "add report" picker (no phone numbers).</summary>
    public async Task<List<StudentFaultStudentDto>> ListFaultReportStudentsAsync(
        SessionSnapshot session, int classId, int groupId, int sectionId, int shiftId, string? q, int take,
        CancellationToken cancellationToken)
    {
        var items = new List<StudentFaultStudentDto>();
        var search = FaultSearchText(q);
        if (session.SchoolID <= 0 || session.EducationYearID <= 0 || (classId <= 0 && search.Length == 0))
            return items;
        if (take <= 0 || take > FaultStudentsMaxTake) take = FaultStudentsMaxTake;

        await using var con = _connections.Create();
        await con.OpenAsync(cancellationToken);
        var sql = """
SELECT TOP (@Take) st.StudentID, st.ID, st.StudentsName, st.Gender, sc.RollNo, cc.Class, cs.Section,
       csg.SubjectGroup, csh.Shift
FROM dbo.StudentsClass AS sc
INNER JOIN dbo.Student AS st ON st.StudentID = sc.StudentID
LEFT JOIN dbo.CreateClass AS cc ON cc.ClassID = sc.ClassID
LEFT JOIN dbo.CreateSection AS cs ON cs.SectionID = TRY_CONVERT(int, sc.SectionID)
LEFT JOIN dbo.CreateSubjectGroup AS csg ON csg.SubjectGroupID = TRY_CONVERT(int, sc.SubjectGroupID)
LEFT JOIN dbo.CreateShift AS csh ON csh.ShiftID = TRY_CONVERT(int, sc.ShiftID)
WHERE st.Status = N'Active'
  AND sc.SchoolID = @SchoolID
  AND sc.EducationYearID = @EducationYearID
""";
        await using var cmd = new SqlCommand { Connection = con, CommandTimeout = 30 };
        cmd.Parameters.AddWithValue("@Take", take);
        cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
        cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
        sql += FaultPlacementFilter(cmd, classId, groupId, sectionId, shiftId);
        sql += FaultSearchFilter(cmd, search);
        sql += "\n" + """
ORDER BY ISNULL(cc.SN, 2147483647), cc.Class, ISNULL(cs.Section, N''),
         CASE WHEN TRY_CONVERT(float, sc.RollNo) IS NULL THEN 1 ELSE 0 END,
         TRY_CONVERT(float, sc.RollNo), sc.RollNo, st.ID;
""";
        cmd.CommandText = sql;
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var code = NullString(reader["ID"]);
            if (string.IsNullOrWhiteSpace(code))
                continue;
            items.Add(new StudentFaultStudentDto
            {
                StudentID = ToInt(reader["StudentID"]),
                StudentCode = code.Trim(),
                Name = NullString(reader["StudentsName"]) ?? "",
                RollNo = NullString(reader["RollNo"]),
                ClassName = NullString(reader["Class"]),
                SectionName = NullString(reader["Section"]),
                GroupName = NullString(reader["SubjectGroup"]),
                ShiftName = NullString(reader["Shift"]),
                Gender = NullString(reader["Gender"])
            });
        }
        return items;
    }

    /// <summary>
    /// Same report line(s) for one or many students (single report, daily report rows, or a whole class), in one
    /// transaction. Rows are the same as <see cref="SaveFaultReportAsync"/> / <see cref="SaveFaultReportsBulkAsync"/> write.
    /// </summary>
    public async Task<StudentInfoResult> SaveFaultReportsMultiAsync(
        SessionSnapshot session, SaveStudentFaultReportsMultiRequest? request, CancellationToken cancellationToken)
    {
        if (request is null)
            return Fail("report.faultNeedBody");
        var raw = (request.Items ?? [])
            .Select(x => new { Title = (x.Title ?? "").Trim(), Body = (x.Body ?? "").Trim() })
            .Where(x => x.Title.Length > 0 || x.Body.Length > 0)
            .ToList();
        if (raw.Count == 0)
            return Fail("report.faultNeedBody");
        if (raw.Any(x => x.Title.Length == 0))
            return Fail("report.faultNeedTitle");
        if (raw.Any(x => x.Body.Length == 0))
            return Fail("report.faultNeedBody");
        if (raw.Count > FaultMultiMaxLines)
            return Fail("report.tooManyLines");
        var lines = raw.Select(x => (Title: FaultCut(x.Title, 200), Body: x.Body)).ToList();

        var codes = (request.StudentCodes ?? [])
            .Select(x => (x ?? "").Trim())
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (codes.Count == 0)
            return Fail("report.pickStudent");
        if (codes.Count > FaultMultiMaxStudents)
            return Fail("report.tooManyStudents");

        var faultDate = request.Date?.Date ?? DateTime.Today;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(cancellationToken);
            var found = new List<(int StudentID, int StudentClassID, int ClassID)>();
            var missing = new List<string>();
            foreach (var code in codes)
            {
                var placement = await ResolveStudentByCodeAsync(con, session, code, cancellationToken);
                if (placement is null)
                    missing.Add(code);
                else
                    found.Add(placement.Value);
            }
            if (missing.Count > 0)
                return new StudentInfoResult { Succeeded = false, Error = "report.notFound", Detail = string.Join(", ", missing.Take(20)) };

            await using var tx = (SqlTransaction)await con.BeginTransactionAsync(cancellationToken);
            var count = 0;
            try
            {
                foreach (var student in found)
                {
                    var registrationId = session.RegistrationID > 0 ? session.RegistrationID : student.StudentID;
                    foreach (var line in lines)
                    {
                        await using var cmd = new SqlCommand("""
INSERT INTO dbo.Student_Fault
    (SchoolID, RegistrationID, EducationYearID, StudentID, StudentClassID, ClassID, Fault_Title, Fault, Fault_Date, InsertDate)
VALUES
    (@SchoolID, @RegistrationID, @EducationYearID, @StudentID, @StudentClassID, @ClassID, @Fault_Title, @Fault, @Fault_Date, @InsertDate)
""", con, tx);
                        cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
                        cmd.Parameters.AddWithValue("@RegistrationID", registrationId);
                        cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
                        cmd.Parameters.AddWithValue("@StudentID", student.StudentID);
                        cmd.Parameters.AddWithValue("@StudentClassID", student.StudentClassID);
                        cmd.Parameters.AddWithValue("@ClassID", student.ClassID);
                        cmd.Parameters.AddWithValue("@Fault_Title", line.Title);
                        cmd.Parameters.AddWithValue("@Fault", line.Body);
                        cmd.Parameters.AddWithValue("@Fault_Date", faultDate);
                        cmd.Parameters.AddWithValue("@InsertDate", DateTime.Today);
                        await cmd.ExecuteNonQueryAsync(cancellationToken);
                        count++;
                    }
                }

                await tx.CommitAsync(cancellationToken);
                return new StudentInfoResult { Succeeded = true, Count = count };
            }
            catch
            {
                await tx.RollbackAsync(cancellationToken);
                throw;
            }
        }
        catch (SqlException)
        {
            return Fail("report.faultFailed");
        }
    }

    private static string FaultCut(string value, int max) => value.Length > max ? value[..max] : value;

    /// <summary>Class (+ group / section / shift) filter on StudentsClass "sc" (ids are nvarchar there).</summary>
    private static string FaultPlacementFilter(SqlCommand cmd, int classId, int groupId, int sectionId, int shiftId)
    {
        if (classId <= 0)
            return "";
        cmd.Parameters.AddWithValue("@ClassID", classId);
        cmd.Parameters.AddWithValue("@SectionID", Math.Max(0, sectionId));
        cmd.Parameters.AddWithValue("@SubjectGroupID", Math.Max(0, groupId));
        cmd.Parameters.AddWithValue("@ShiftID", Math.Max(0, shiftId));
        return "\n" + """
  AND sc.ClassID = @ClassID
  AND (@SectionID = 0 OR sc.SectionID = CONVERT(nvarchar(50), @SectionID))
  AND (@SubjectGroupID = 0 OR sc.SubjectGroupID = CONVERT(nvarchar(50), @SubjectGroupID))
  AND (@ShiftID = 0 OR sc.ShiftID = CONVERT(nvarchar(50), @ShiftID))
""";
    }

    /// <summary>Student search: exact / leading ID, exact roll, or part of the name.</summary>
    private static string FaultSearchFilter(SqlCommand cmd, string search)
    {
        if (search.Length == 0)
            return "";
        var like = search.Replace("[", "[[]", StringComparison.Ordinal)
                         .Replace("%", "[%]", StringComparison.Ordinal)
                         .Replace("_", "[_]", StringComparison.Ordinal);
        cmd.Parameters.Add("@Q", System.Data.SqlDbType.NVarChar, 100).Value = search;
        cmd.Parameters.Add("@QStart", System.Data.SqlDbType.NVarChar, 210).Value = like + "%";
        cmd.Parameters.Add("@QAny", System.Data.SqlDbType.NVarChar, 210).Value = "%" + like + "%";
        return "\n" + """
  AND (st.ID = @Q OR st.ID LIKE @QStart OR sc.RollNo = @Q OR st.StudentsName LIKE @QAny)
""";
    }

    private static string FaultSearchText(string? q)
    {
        var text = (q ?? "").Trim();
        if (text.Length == 0)
            return "";
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] is >= '\u09E6' and <= '\u09EF')   // Bangla digits -> 0-9 (IDs / rolls are stored in ASCII)
                chars[i] = (char)('0' + (chars[i] - '\u09E6'));
        }
        text = new string(chars);
        return text.Length > 100 ? text[..100] : text;
    }
}
