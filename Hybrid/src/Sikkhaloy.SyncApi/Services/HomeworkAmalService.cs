using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Students;
using Sikkhaloy.SyncApi.Services.Push;

namespace Sikkhaloy.SyncApi.Services;

/// <summary>
/// Subject homework, guardian namaz/amal, institute daily report, class + school ranking.
/// Weight: institute 60%, guardian 40%. Periods: day / week / month / year.
/// </summary>
public sealed class HomeworkAmalService
{
    private const decimal GuardianWeight = 0.40m;
    private const decimal InstituteWeight = 0.60m;
    private const int PointsPerHomework = 2;
    private const int PointsPerWaqt = 1;
    private const int MaxStudyScore = 4;
    private const int MaxInstituteAkhlaq = 4;
    private const int MaxAttendanceMark = 4;
    private const int MaxAkhlaq = 5; // stored guardian namaz/amal scale (0–5)
    private const int MaxGuardianAkhlaq = 4; // «ভালো» (the best guardian আমল/আখলাক card) = 4, so 4 counts as 100%

    private readonly EduConnectionFactory _connections;
    private readonly PushNotifier? _push;

    public HomeworkAmalService(EduConnectionFactory connections, PushNotifier? push = null)
    {
        _connections = connections;
        _push = push;
    }

    public async Task EnsureSchemaAsync(CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await EnsureSchemaAsync(con, ct);
    }

    public async Task<List<HomeworkSubjectOptionDto>> ListSubjectsAsync(
        SessionSnapshot session, int classId, CancellationToken ct)
    {
        if (classId <= 0)
            return [];

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await EnsureSchemaAsync(con, ct);

        var items = new List<HomeworkSubjectOptionDto>();
        if (IsTeacher(session) && session.TeacherID > 0)
        {
            try
            {
                await using var cmd = new SqlCommand("""
SELECT DISTINCT s.SubjectID, ISNULL(s.SubjectName, N'') AS SubjectName
FROM dbo.TecherSubject AS t
INNER JOIN dbo.Subject AS s ON s.SubjectID = t.SubjectID AND s.SchoolID = t.SchoolID
WHERE t.SchoolID = @SchoolID AND t.TeacherID = @TeacherID AND t.ClassID = @ClassID
ORDER BY SubjectName
""", con);
                cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
                cmd.Parameters.AddWithValue("@TeacherID", session.TeacherID);
                cmd.Parameters.AddWithValue("@ClassID", classId);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    items.Add(new HomeworkSubjectOptionDto
                    {
                        SubjectID = ToInt(reader["SubjectID"]),
                        SubjectName = Text(reader["SubjectName"])
                    });
                }
                if (items.Count > 0)
                    return items;
            }
            catch (SqlException)
            {
            }
        }

        try
        {
            await using var cmd = new SqlCommand("""
SELECT DISTINCT s.SubjectID, ISNULL(s.SubjectName, N'') AS SubjectName
FROM dbo.Subject AS s
INNER JOIN dbo.SubjectForGroup AS g
    ON g.SubjectID = s.SubjectID AND g.SchoolID = s.SchoolID AND g.ClassID = @ClassID
WHERE s.SchoolID = @SchoolID
ORDER BY SubjectName
""", con);
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            cmd.Parameters.AddWithValue("@ClassID", classId);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                items.Add(new HomeworkSubjectOptionDto
                {
                    SubjectID = ToInt(reader["SubjectID"]),
                    SubjectName = Text(reader["SubjectName"])
                });
            }
        }
        catch (SqlException)
        {
        }

        if (items.Count > 0)
            return items;

        // Whole-school subject list (class may have no SubjectForGroup rows yet)
        await using (var cmd = new SqlCommand("""
SELECT SubjectID, ISNULL(SubjectName, N'') AS SubjectName
FROM dbo.Subject
WHERE SchoolID = @SchoolID
ORDER BY SubjectName
""", con))
        {
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                items.Add(new HomeworkSubjectOptionDto
                {
                    SubjectID = ToInt(reader["SubjectID"]),
                    SubjectName = Text(reader["SubjectName"])
                });
            }
        }

        return items;
    }

    public async Task<List<HomeworkAssignmentDto>> ListAssignmentsAsync(
        SessionSnapshot session, int classId, DateTime? from, DateTime? to, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await EnsureSchemaAsync(con, ct);

        var sql = """
SELECT a.AssignmentID, a.ClassID, ISNULL(c.Class, N'') AS ClassName,
       a.SubjectID, ISNULL(s.SubjectName, N'') AS SubjectName,
       a.Title, a.Body, a.AssignDate, a.CreatedByName, a.CreatedAt
FROM dbo.Hybrid_Homework_Assignment AS a
LEFT JOIN dbo.CreateClass AS c ON c.ClassID = a.ClassID
LEFT JOIN dbo.Subject AS s ON s.SubjectID = a.SubjectID
WHERE a.SchoolID = @SchoolID AND a.EducationYearID = @EducationYearID
""";
        if (classId > 0)
            sql += " AND a.ClassID = @ClassID";
        if (from is not null)
            sql += " AND a.AssignDate >= @FromDate";
        if (to is not null)
            sql += " AND a.AssignDate <= @ToDate";
        if (IsTeacher(session))
            sql += """
 AND EXISTS (
    SELECT 1 FROM dbo.TecherSubject AS t
    WHERE t.SchoolID = a.SchoolID AND t.TeacherID = @TeacherID
      AND t.ClassID = a.ClassID AND t.SubjectID = a.SubjectID)
""";
        sql += " ORDER BY a.AssignDate DESC, a.AssignmentID DESC";

        var items = new List<HomeworkAssignmentDto>();
        await using var cmd = new SqlCommand(sql, con);
        cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
        cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
        if (classId > 0) cmd.Parameters.AddWithValue("@ClassID", classId);
        if (from is not null) cmd.Parameters.AddWithValue("@FromDate", from.Value.Date);
        if (to is not null) cmd.Parameters.AddWithValue("@ToDate", to.Value.Date);
        if (IsTeacher(session)) cmd.Parameters.AddWithValue("@TeacherID", session.TeacherID);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            items.Add(ReadAssignment(reader));
        return items;
    }

    public async Task<HomeworkAmalResult> SaveAssignmentAsync(
        SessionSnapshot session, SaveHomeworkAssignmentRequest? request, CancellationToken ct)
    {
        if (!CanOfficeOrTeacher(session))
            return HomeworkAmalResult.Fail("auth.forbidden");
        request ??= new SaveHomeworkAssignmentRequest();
        if (request.ClassID <= 0)
            return HomeworkAmalResult.Fail("hw.needClass");
        if (request.SubjectID <= 0)
            return HomeworkAmalResult.Fail("hw.needSubject");
        var title = (request.Title ?? "").Trim();
        if (title.Length == 0)
            title = "Homework";
        var body = (request.Body ?? "").Trim();
        if (body.Length == 0)
            return HomeworkAmalResult.Fail("hw.needBody");
        var date = (request.AssignDate ?? DateTime.Today).Date;

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await EnsureSchemaAsync(con, ct);

        if (!await OwnsClassAsync(con, session.SchoolID, request.ClassID, ct))
            return HomeworkAmalResult.Fail("hw.needClass");

        await using var cmd = new SqlCommand("""
INSERT INTO dbo.Hybrid_Homework_Assignment
    (SchoolID, EducationYearID, ClassID, SubjectID, SectionID, ShiftID, GroupID,
     Title, Body, AssignDate, CreatedByRegistrationID, CreatedByName)
OUTPUT INSERTED.AssignmentID
VALUES
    (@SchoolID, @EducationYearID, @ClassID, @SubjectID, @SectionID, @ShiftID, @GroupID,
     @Title, @Body, @AssignDate, @RegId, @ByName);
""", con);
        cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
        cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
        cmd.Parameters.AddWithValue("@ClassID", request.ClassID);
        cmd.Parameters.AddWithValue("@SubjectID", request.SubjectID);
        cmd.Parameters.AddWithValue("@SectionID", (object?)request.SectionID ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@ShiftID", (object?)request.ShiftID ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@GroupID", (object?)request.GroupID ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Title", title);
        cmd.Parameters.AddWithValue("@Body", body);
        cmd.Parameters.AddWithValue("@AssignDate", date);
        cmd.Parameters.AddWithValue("@RegId", session.RegistrationID);
        cmd.Parameters.AddWithValue("@ByName", string.IsNullOrWhiteSpace(session.DisplayName) ? session.UserName : session.DisplayName);
        var id = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));

        if (_push is not null)
        {
            try
            {
                _ = _push.NotifyNoticeAsync(session, id, title, body, homework: true, [request.ClassID]);
            }
            catch
            {
            }
        }

        return HomeworkAmalResult.Ok(id);
    }

    public async Task<StudentHomeworkHomeDto> GetStudentHomeAsync(
        SessionSnapshot session, DateTime? day, CancellationToken ct)
    {
        var dto = new StudentHomeworkHomeDto();
        if (!IsStudent(session) || session.StudentID <= 0)
            return dto;

        var date = (day ?? DateTime.Today).Date;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await EnsureSchemaAsync(con, ct);

        var classId = session.ClassID;
        if (classId <= 0)
            classId = await ResolveStudentClassIdAsync(con, session, ct);

        await using (var cmd = new SqlCommand("""
SELECT a.AssignmentID, a.ClassID, ISNULL(c.Class, N'') AS ClassName,
       a.SubjectID, ISNULL(s.SubjectName, N'') AS SubjectName,
       a.Title, a.Body, a.AssignDate, a.CreatedByName, a.CreatedAt,
       CAST(CASE WHEN d.IsDone = 1 THEN 1 ELSE 0 END AS bit) AS IsDone,
       d.SubmittedAt AS DoneAt
FROM dbo.Hybrid_Homework_Assignment AS a
LEFT JOIN dbo.CreateClass AS c ON c.ClassID = a.ClassID
LEFT JOIN dbo.Subject AS s ON s.SubjectID = a.SubjectID
LEFT JOIN dbo.Hybrid_Homework_Done AS d
    ON d.AssignmentID = a.AssignmentID AND d.StudentID = @StudentID
WHERE a.SchoolID = @SchoolID AND a.EducationYearID = @EducationYearID AND a.ClassID = @ClassID
ORDER BY a.AssignDate DESC, a.AssignmentID DESC
""", con))
        {
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
            cmd.Parameters.AddWithValue("@ClassID", classId);
            cmd.Parameters.AddWithValue("@StudentID", session.StudentID);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var row = ReadAssignment(reader);
                row.IsDone = reader["IsDone"] is true or 1 or "1";
                row.DoneAt = reader["DoneAt"] is DateTime dt ? dt : null;
                dto.Assignments.Add(row);
            }
        }

        // Old StudentNotice homework = archive only
        await using (var cmd = new SqlCommand("""
SELECT TOP 50 StudentNotice.StudentNoticeId, StudentNotice.NoticeTitle, StudentNotice.Notice,
       StudentNotice.InsertDate
FROM dbo.StudentNoticeClass
INNER JOIN dbo.StudentNotice ON StudentNoticeClass.StudentNoticeId = StudentNotice.StudentNoticeId
INNER JOIN dbo.StudentsClass ON StudentNoticeClass.ClassId = StudentsClass.ClassID
  AND StudentNotice.EducationYearId = StudentsClass.EducationYearID
WHERE StudentNotice.EducationYearId = @EducationYearID
  AND StudentNotice.SchoolId = @SchoolID
  AND StudentsClass.StudentID = @StudentID
  AND StudentNotice.IsHomeWork = 1
ORDER BY StudentNotice.InsertDate DESC
""", con))
        {
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
            cmd.Parameters.AddWithValue("@StudentID", session.StudentID);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                dto.ArchiveNotices.Add(new HomeworkAssignmentDto
                {
                    AssignmentID = -ToInt(reader["StudentNoticeId"]),
                    Title = Text(reader["NoticeTitle"]),
                    Body = Text(reader["Notice"]),
                    SubjectName = Text(reader["NoticeTitle"]),
                    AssignDate = reader["InsertDate"] is DateTime d ? d.Date : date,
                    CreatedAt = reader["InsertDate"] as DateTime?
                });
            }
        }

        dto.Amal = await ReadAmalAsync(con, session, date, ct) ?? new GuardianAmalDto { LogDate = date };

        var weekBoard = await BuildRankingAsync(con, session, "class", "week", classId, ct);
        dto.ClassRank = weekBoard.MyRank;
        dto.CombinedScore = weekBoard.MyScore;
        dto.ClassSize = weekBoard.Rows.Count;
        var schoolBoard = await BuildRankingAsync(con, session, "school", "week", 0, ct);
        dto.SchoolRank = schoolBoard.MyRank;
        dto.SchoolSize = schoolBoard.Rows.Count;
        return dto;
    }

    public async Task<HomeworkAmalResult> SaveHomeworkDoneAsync(
        SessionSnapshot session, HomeworkDoneRequest? request, CancellationToken ct)
    {
        if (!IsStudent(session) || session.StudentID <= 0)
            return HomeworkAmalResult.Fail("auth.forbidden");
        request ??= new HomeworkDoneRequest();
        if (request.AssignmentID <= 0)
            return HomeworkAmalResult.Fail("hw.needAssignment");

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await EnsureSchemaAsync(con, ct);

        await using (var check = new SqlCommand("""
SELECT ClassID FROM dbo.Hybrid_Homework_Assignment
WHERE AssignmentID = @Id AND SchoolID = @SchoolID AND EducationYearID = @EducationYearID
""", con))
        {
            check.Parameters.AddWithValue("@Id", request.AssignmentID);
            check.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            check.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
            var classObj = await check.ExecuteScalarAsync(ct);
            if (classObj is null or DBNull)
                return HomeworkAmalResult.Fail("hw.needAssignment");
        }

        await using var cmd = new SqlCommand("""
MERGE dbo.Hybrid_Homework_Done AS t
USING (SELECT @AssignmentID AS AssignmentID, @StudentID AS StudentID) AS s
ON t.AssignmentID = s.AssignmentID AND t.StudentID = s.StudentID
WHEN MATCHED THEN UPDATE SET
    IsDone = @IsDone, Note = @Note, SubmittedBy = @By, SubmittedAt = GETDATE(), StudentClassID = @StudentClassID
WHEN NOT MATCHED THEN INSERT (AssignmentID, StudentID, StudentClassID, IsDone, Note, SubmittedBy)
VALUES (@AssignmentID, @StudentID, @StudentClassID, @IsDone, @Note, @By);
""", con);
        cmd.Parameters.AddWithValue("@AssignmentID", request.AssignmentID);
        cmd.Parameters.AddWithValue("@StudentID", session.StudentID);
        cmd.Parameters.AddWithValue("@StudentClassID", session.StudentClassID);
        cmd.Parameters.AddWithValue("@IsDone", request.IsDone ? 1 : 0);
        cmd.Parameters.AddWithValue("@Note", (object?)request.Note?.Trim() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@By", session.UserName ?? "");
        await cmd.ExecuteNonQueryAsync(ct);
        return HomeworkAmalResult.Ok(request.AssignmentID);
    }

    public async Task<HomeworkAmalResult> SaveGuardianAmalAsync(
        SessionSnapshot session, SaveGuardianAmalRequest? request, CancellationToken ct)
    {
        if (!IsStudent(session) || session.StudentID <= 0)
            return HomeworkAmalResult.Fail("auth.forbidden");
        request ??= new SaveGuardianAmalRequest();
        var date = (request.LogDate ?? DateTime.Today).Date;
        var akhlaq = Math.Clamp(request.AkhlaqScore, 0, MaxAkhlaq);

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await EnsureSchemaAsync(con, ct);

        var classId = session.ClassID > 0 ? session.ClassID : await ResolveStudentClassIdAsync(con, session, ct);

        await using var cmd = new SqlCommand("""
MERGE dbo.Hybrid_Daily_Guardian_Amal AS t
USING (SELECT @SchoolID AS SchoolID, @StudentID AS StudentID, @LogDate AS LogDate) AS s
ON t.SchoolID = s.SchoolID AND t.StudentID = s.StudentID AND t.LogDate = s.LogDate
WHEN MATCHED THEN UPDATE SET
    EducationYearID = @EducationYearID, StudentClassID = @StudentClassID, ClassID = @ClassID,
    Fajr = @Fajr, Zuhr = @Zuhr, Asr = @Asr, Maghrib = @Maghrib, Isha = @Isha,
    AkhlaqScore = @Akhlaq, Note = @Note, SubmittedBy = @By, SubmittedAt = GETDATE()
WHEN NOT MATCHED THEN INSERT
    (SchoolID, EducationYearID, StudentID, StudentClassID, ClassID, LogDate,
     Fajr, Zuhr, Asr, Maghrib, Isha, AkhlaqScore, Note, SubmittedBy)
VALUES
    (@SchoolID, @EducationYearID, @StudentID, @StudentClassID, @ClassID, @LogDate,
     @Fajr, @Zuhr, @Asr, @Maghrib, @Isha, @Akhlaq, @Note, @By);
""", con);
        cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
        cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
        cmd.Parameters.AddWithValue("@StudentID", session.StudentID);
        cmd.Parameters.AddWithValue("@StudentClassID", session.StudentClassID);
        cmd.Parameters.AddWithValue("@ClassID", classId);
        cmd.Parameters.AddWithValue("@LogDate", date);
        cmd.Parameters.AddWithValue("@Fajr", request.Fajr ? 1 : 0);
        cmd.Parameters.AddWithValue("@Zuhr", request.Zuhr ? 1 : 0);
        cmd.Parameters.AddWithValue("@Asr", request.Asr ? 1 : 0);
        cmd.Parameters.AddWithValue("@Maghrib", request.Maghrib ? 1 : 0);
        cmd.Parameters.AddWithValue("@Isha", request.Isha ? 1 : 0);
        cmd.Parameters.AddWithValue("@Akhlaq", akhlaq);
        cmd.Parameters.AddWithValue("@Note", (object?)request.Note?.Trim() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@By", session.UserName ?? "");
        await cmd.ExecuteNonQueryAsync(ct);
        return HomeworkAmalResult.Ok();
    }

    public async Task<InstituteDailySheetDto> GetInstituteSheetAsync(
        SessionSnapshot session, int classId, DateTime? day, CancellationToken ct)
    {
        var dto = new InstituteDailySheetDto
        {
            ClassID = classId,
            ReportDate = (day ?? DateTime.Today).Date
        };
        if (!CanOfficeOrTeacher(session) || classId <= 0)
            return dto;

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await EnsureSchemaAsync(con, ct);

        await using (var nameCmd = new SqlCommand(
            "SELECT ISNULL(Class, N'') FROM dbo.CreateClass WHERE ClassID = @ClassID AND SchoolID = @SchoolID", con))
        {
            nameCmd.Parameters.AddWithValue("@ClassID", classId);
            nameCmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            dto.ClassName = Text(await nameCmd.ExecuteScalarAsync(ct));
        }

        // Every attendance record of the day (one per schedule): a student with 2 schedules has 2 records, the day's
        // mark is their average (see DayAttendance), not just the last schedule.
        var dayAttendance = new Dictionary<int, List<string>>();
        await using (var attCmd = new SqlCommand("""
SELECT sc.StudentID, LTRIM(RTRIM(ISNULL(ar.Attendance, N''))) AS Attendance
FROM dbo.Attendance_Record AS ar
INNER JOIN dbo.StudentsClass AS sc
    ON sc.StudentClassID = ar.StudentClassID AND sc.SchoolID = ar.SchoolID
WHERE ar.SchoolID = @SchoolID
  AND sc.EducationYearID = @EducationYearID
  AND sc.ClassID = @ClassID
  AND CAST(ar.AttendanceDate AS date) = @ReportDate
""", con))
        {
            attCmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            attCmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
            attCmd.Parameters.AddWithValue("@ClassID", classId);
            attCmd.Parameters.AddWithValue("@ReportDate", dto.ReportDate);
            await using var attReader = await attCmd.ExecuteReaderAsync(ct);
            while (await attReader.ReadAsync(ct))
            {
                var sid = ToInt(attReader["StudentID"]);
                if (!dayAttendance.TryGetValue(sid, out var list))
                    dayAttendance[sid] = list = [];
                list.Add(Text(attReader["Attendance"]));
            }
        }

        await using var cmd = new SqlCommand("""
SELECT sc.StudentID, sc.StudentClassID,
       ISNULL(st.ID, N'') AS StudentCode,
       ISNULL(st.StudentsName, N'') AS StudentsName,
       ISNULL(CONVERT(nvarchar(20), sc.RollNo), N'') AS RollNo,
       CAST(CASE WHEN r.ReportID IS NULL THEN 0 ELSE 1 END AS bit) AS HasEntry,
       CAST(ISNULL(r.StudyOk, 0) AS bit) AS StudyOk,
       ISNULL(r.StudyScore, CASE WHEN ISNULL(r.StudyOk, 0) = 1 THEN 4 ELSE 0 END) AS StudyScore,
       ISNULL(r.AkhlaqScore, 0) AS AkhlaqScore,
       r.Note,
       N'' AS Attendance
FROM dbo.StudentsClass AS sc
INNER JOIN dbo.Student AS st ON st.StudentID = sc.StudentID
LEFT JOIN dbo.Hybrid_Daily_Institute_Report AS r
    ON r.SchoolID = sc.SchoolID AND r.StudentID = sc.StudentID AND r.ReportDate = @ReportDate
WHERE sc.SchoolID = @SchoolID AND sc.EducationYearID = @EducationYearID
  AND sc.ClassID = @ClassID AND st.Status = N'Active'
ORDER BY TRY_CONVERT(int, sc.RollNo), st.StudentsName
""", con);
        cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
        cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
        cmd.Parameters.AddWithValue("@ClassID", classId);
        cmd.Parameters.AddWithValue("@ReportDate", dto.ReportDate);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var records = dayAttendance.GetValueOrDefault(ToInt(reader["StudentID"])) ?? [];
            var (attendance, attendanceMark, isAbsent) = DayAttendance(records);
            var study = Math.Clamp(ToInt(reader["StudyScore"]), 0, MaxStudyScore);
            var akhlaq = Math.Clamp(ToInt(reader["AkhlaqScore"]), 0, MaxInstituteAkhlaq);
            if (isAbsent)
            {
                study = 0;
                akhlaq = 0;
            }

            dto.Students.Add(new InstituteDailyRowDto
            {
                StudentID = ToInt(reader["StudentID"]),
                StudentClassID = ToInt(reader["StudentClassID"]),
                StudentCode = Text(reader["StudentCode"]),
                StudentsName = Text(reader["StudentsName"]),
                RollNo = Text(reader["RollNo"]),
                HasEntry = reader["HasEntry"] is true or 1,
                StudyScore = study,
                StudyOk = study >= MaxStudyScore,
                AkhlaqScore = akhlaq,
                Note = reader["Note"] is DBNull ? null : Text(reader["Note"]),
                Attendance = attendance,
                IsAbsent = isAbsent,
                AttendanceMark = attendanceMark
            });
        }
        return dto;
    }

    public async Task<HomeworkAmalResult> SaveInstituteSheetAsync(
        SessionSnapshot session, SaveInstituteDailyRequest? request, CancellationToken ct)
    {
        if (!CanOfficeOrTeacher(session))
            return HomeworkAmalResult.Fail("auth.forbidden");
        request ??= new SaveInstituteDailyRequest();
        if (request.ClassID <= 0)
            return HomeworkAmalResult.Fail("hw.needClass");
        if (request.Entries.Count == 0)
            return HomeworkAmalResult.Fail("hw.needStudents");

        var date = (request.ReportDate ?? DateTime.Today).Date;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await EnsureSchemaAsync(con, ct);

        var byName = string.IsNullOrWhiteSpace(session.DisplayName) ? session.UserName : session.DisplayName;
        var saved = 0;
        foreach (var entry in request.Entries)
        {
            if (entry.StudentID <= 0)
                continue;
            var study = ResolveStudyScore(entry);
            var akhlaq = Math.Clamp(entry.AkhlaqScore, 0, MaxInstituteAkhlaq);
            await using var cmd = new SqlCommand("""
MERGE dbo.Hybrid_Daily_Institute_Report AS t
USING (SELECT @SchoolID AS SchoolID, @StudentID AS StudentID, @ReportDate AS ReportDate) AS s
ON t.SchoolID = s.SchoolID AND t.StudentID = s.StudentID AND t.ReportDate = s.ReportDate
WHEN MATCHED THEN UPDATE SET
    EducationYearID = @EducationYearID, StudentClassID = @StudentClassID, ClassID = @ClassID,
    StudyOk = @StudyOk, StudyScore = @StudyScore, AkhlaqScore = @Akhlaq, Note = @Note,
    EnteredByRegistrationID = @RegId, EnteredByName = @ByName, EnteredAt = GETDATE()
WHEN NOT MATCHED THEN INSERT
    (SchoolID, EducationYearID, StudentID, StudentClassID, ClassID, ReportDate,
     StudyOk, StudyScore, AkhlaqScore, Note, EnteredByRegistrationID, EnteredByName)
VALUES
    (@SchoolID, @EducationYearID, @StudentID, @StudentClassID, @ClassID, @ReportDate,
     @StudyOk, @StudyScore, @Akhlaq, @Note, @RegId, @ByName);
""", con);
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
            cmd.Parameters.AddWithValue("@StudentID", entry.StudentID);
            cmd.Parameters.AddWithValue("@StudentClassID", entry.StudentClassID);
            cmd.Parameters.AddWithValue("@ClassID", request.ClassID);
            cmd.Parameters.AddWithValue("@ReportDate", date);
            cmd.Parameters.AddWithValue("@StudyOk", study >= MaxStudyScore ? 1 : 0);
            cmd.Parameters.AddWithValue("@StudyScore", study);
            cmd.Parameters.AddWithValue("@Akhlaq", akhlaq);
            cmd.Parameters.AddWithValue("@Note", (object?)entry.Note?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@RegId", session.RegistrationID);
            cmd.Parameters.AddWithValue("@ByName", byName ?? "");
            await cmd.ExecuteNonQueryAsync(ct);
            saved++;
        }

        return HomeworkAmalResult.Ok(saved);
    }

    private static int ResolveStudyScore(InstituteDailyEntryDto entry)
    {
        if (entry.StudyScore > 0)
            return Math.Clamp(entry.StudyScore, 0, MaxStudyScore);
        return entry.StudyOk ? MaxStudyScore : 0;
    }

    /// <summary>Own class rank, institution rank and scores for one period. Only the caller's own numbers are returned.</summary>
    public async Task<StudentMyRankDto> GetStudentMyRankAsync(SessionSnapshot session, string period, CancellationToken ct)
    {
        var dto = new StudentMyRankDto();
        if (!IsStudent(session) || session.StudentID <= 0)
            return dto;

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await EnsureSchemaAsync(con, ct);

        var classId = session.ClassID;
        if (classId <= 0)
            classId = await ResolveStudentClassIdAsync(con, session, ct);

        var classBoard = await BuildRankingAsync(con, session, "class", period, classId, ct);
        var schoolBoard = await BuildRankingAsync(con, session, "school", period, 0, ct);
        dto.Period = classBoard.Period;
        dto.ClassRank = classBoard.MyRank;
        dto.ClassSize = classBoard.Rows.Count;
        dto.SchoolRank = schoolBoard.MyRank;
        dto.SchoolSize = schoolBoard.Rows.Count;

        var me = classBoard.Rows.FirstOrDefault(x => x.IsMe) ?? schoolBoard.Rows.FirstOrDefault(x => x.IsMe);
        if (me is not null)
        {
            dto.StudentName = me.StudentsName;
            dto.ClassName = me.ClassName;
            dto.CombinedScore = me.CombinedScore;
            dto.GuardianScore = me.GuardianScore;
            dto.InstituteScore = me.InstituteScore;
        }
        return dto;
    }

    public async Task<RankingBoardDto> GetRankingAsync(
        SessionSnapshot session, string scope, string period, int classId, CancellationToken ct,
        DateTime? fromDate = null, DateTime? toDate = null)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await EnsureSchemaAsync(con, ct);
        return await BuildRankingAsync(con, session, scope, period, classId, ct, fromDate, toDate);
    }

    private async Task<RankingBoardDto> BuildRankingAsync(
        SqlConnection con, SessionSnapshot session, string scope, string period, int classId, CancellationToken ct,
        DateTime? fromDate = null, DateTime? toDate = null)
    {
        scope = (scope ?? "class").Trim().ToLowerInvariant();
        if (scope is not ("class" or "school"))
            scope = "class";
        period = (period ?? "week").Trim().ToLowerInvariant();
        if (period is not ("day" or "week" or "month" or "year"))
            period = "week";

        var (from, to) = PeriodRange(period, DateTime.Today);
        if (fromDate is { } fd || toDate is { } td)
        {
            // Explicit date range (admin ranking: from – to). One side alone = that single day.
            from = (fromDate ?? toDate)!.Value.Date;
            to = (toDate ?? fromDate)!.Value.Date;
            if (to < from)
                (from, to) = (to, from);
            if ((to - from).Days > 366)
                from = to.AddDays(-366);
            period = "custom";
        }
        var board = new RankingBoardDto
        {
            Scope = scope,
            Period = period,
            FromDate = from,
            ToDate = to,
            ClassID = scope == "class" ? classId : null,
            MyStudentID = session.StudentID
        };

        if (scope == "class" && classId <= 0 && IsStudent(session))
            classId = session.ClassID > 0 ? session.ClassID : await ResolveStudentClassIdAsync(con, session, ct);
        if (scope == "class" && classId <= 0)
            return board;
        board.ClassID = scope == "class" ? classId : null;

        if (scope == "class")
        {
            await using var nameCmd = new SqlCommand(
                "SELECT ISNULL(Class, N'') FROM dbo.CreateClass WHERE ClassID = @ClassID AND SchoolID = @SchoolID", con);
            nameCmd.Parameters.AddWithValue("@ClassID", classId);
            nameCmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            board.ClassName = Text(await nameCmd.ExecuteScalarAsync(ct));
        }

        var students = new List<(int StudentID, int StudentClassID, int ClassID, string Code, string Name, string ClassName, string Roll)>();
        var studentSql = """
SELECT sc.StudentID, sc.StudentClassID, sc.ClassID,
       ISNULL(st.ID, N'') AS StudentCode,
       ISNULL(st.StudentsName, N'') AS StudentsName,
       ISNULL(c.Class, N'') AS ClassName,
       ISNULL(CONVERT(nvarchar(20), sc.RollNo), N'') AS RollNo
FROM dbo.StudentsClass AS sc
INNER JOIN dbo.Student AS st ON st.StudentID = sc.StudentID
LEFT JOIN dbo.CreateClass AS c ON c.ClassID = sc.ClassID
WHERE sc.SchoolID = @SchoolID AND sc.EducationYearID = @EducationYearID AND st.Status = N'Active'
""";
        if (scope == "class")
            studentSql += " AND sc.ClassID = @ClassID";
        studentSql += " ORDER BY c.Class, TRY_CONVERT(int, sc.RollNo), st.StudentsName";

        await using (var cmd = new SqlCommand(studentSql, con))
        {
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
            if (scope == "class")
                cmd.Parameters.AddWithValue("@ClassID", classId);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                students.Add((
                    ToInt(reader["StudentID"]),
                    ToInt(reader["StudentClassID"]),
                    ToInt(reader["ClassID"]),
                    Text(reader["StudentCode"]),
                    Text(reader["StudentsName"]),
                    Text(reader["ClassName"]),
                    Text(reader["RollNo"])));
            }
        }

        if (students.Count == 0)
            return board;

        var hwTotals = new Dictionary<int, int>(); // classId -> assignment count in period
        await using (var cmd = new SqlCommand("""
SELECT ClassID, COUNT(*) AS Cnt
FROM dbo.Hybrid_Homework_Assignment
WHERE SchoolID = @SchoolID AND EducationYearID = @EducationYearID
  AND AssignDate >= @FromDate AND AssignDate <= @ToDate
GROUP BY ClassID
""", con))
        {
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
            cmd.Parameters.AddWithValue("@FromDate", from);
            cmd.Parameters.AddWithValue("@ToDate", to);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                hwTotals[ToInt(reader["ClassID"])] = ToInt(reader["Cnt"]);
        }

        var hwDone = new Dictionary<int, int>();
        await using (var cmd = new SqlCommand("""
SELECT d.StudentID, COUNT(*) AS Cnt
FROM dbo.Hybrid_Homework_Done AS d
INNER JOIN dbo.Hybrid_Homework_Assignment AS a ON a.AssignmentID = d.AssignmentID
WHERE a.SchoolID = @SchoolID AND a.EducationYearID = @EducationYearID
  AND a.AssignDate >= @FromDate AND a.AssignDate <= @ToDate AND d.IsDone = 1
GROUP BY d.StudentID
""", con))
        {
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
            cmd.Parameters.AddWithValue("@FromDate", from);
            cmd.Parameters.AddWithValue("@ToDate", to);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                hwDone[ToInt(reader["StudentID"])] = ToInt(reader["Cnt"]);
        }

        var amalPts = new Dictionary<int, (int Namaz, int Akhlaq, int Days)>();
        await using (var cmd = new SqlCommand("""
SELECT StudentID,
       SUM(CASE WHEN Fajr = 1 THEN 1 ELSE 0 END + CASE WHEN Zuhr = 1 THEN 1 ELSE 0 END
             + CASE WHEN Asr = 1 THEN 1 ELSE 0 END + CASE WHEN Maghrib = 1 THEN 1 ELSE 0 END
             + CASE WHEN Isha = 1 THEN 1 ELSE 0 END) AS Namaz,
       SUM(CASE WHEN AkhlaqScore > 4 THEN 4 ELSE AkhlaqScore END) AS Akhlaq,
       COUNT(*) AS Days
FROM dbo.Hybrid_Daily_Guardian_Amal
WHERE SchoolID = @SchoolID AND EducationYearID = @EducationYearID
  AND LogDate >= @FromDate AND LogDate <= @ToDate
GROUP BY StudentID
""", con))
        {
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
            cmd.Parameters.AddWithValue("@FromDate", from);
            cmd.Parameters.AddWithValue("@ToDate", to);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                amalPts[ToInt(reader["StudentID"])] = (
                    ToInt(reader["Namaz"]),
                    ToInt(reader["Akhlaq"]),
                    ToInt(reader["Days"]));
            }
        }

        var instPts = new Dictionary<int, (int Study, int Akhlaq, int Days)>();
        await using (var cmd = new SqlCommand("""
SELECT StudentID,
       SUM(ISNULL(StudyScore, CASE WHEN StudyOk = 1 THEN 4 ELSE 0 END)) AS StudyPts,
       SUM(AkhlaqScore) AS Akhlaq,
       COUNT(*) AS Days
FROM dbo.Hybrid_Daily_Institute_Report
WHERE SchoolID = @SchoolID AND EducationYearID = @EducationYearID
  AND ReportDate >= @FromDate AND ReportDate <= @ToDate
GROUP BY StudentID
""", con))
        {
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
            cmd.Parameters.AddWithValue("@FromDate", from);
            cmd.Parameters.AddWithValue("@ToDate", to);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                instPts[ToInt(reader["StudentID"])] = (
                    ToInt(reader["StudyPts"]),
                    ToInt(reader["Akhlaq"]),
                    ToInt(reader["Days"]));
            }
        }

        // Attendance: each day's mark is the AVERAGE over that day's records (one per schedule), max 4 per day, so a
        // student with 2 schedules present in both still gets 4, not 8. Per-day averages are summed over the range.
        var attPts = new Dictionary<int, decimal>();
        var attDays = new Dictionary<(int StudentID, DateTime Day), (int Sum, int Count)>();
        await using (var cmd = new SqlCommand("""
SELECT sc.StudentID, CAST(ar.AttendanceDate AS date) AS AttDate, LTRIM(RTRIM(ISNULL(ar.Attendance, N''))) AS Attendance
FROM dbo.Attendance_Record AS ar
INNER JOIN dbo.StudentsClass AS sc
    ON sc.StudentClassID = ar.StudentClassID AND sc.SchoolID = ar.SchoolID
WHERE ar.SchoolID = @SchoolID
  AND sc.EducationYearID = @EducationYearID
  AND CAST(ar.AttendanceDate AS date) >= @FromDate
  AND CAST(ar.AttendanceDate AS date) <= @ToDate
""", con))
        {
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
            cmd.Parameters.AddWithValue("@FromDate", from);
            cmd.Parameters.AddWithValue("@ToDate", to);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var key = (ToInt(reader["StudentID"]), Convert.ToDateTime(reader["AttDate"]).Date);
                var have = attDays.GetValueOrDefault(key);
                attDays[key] = (have.Sum + AttendanceMarkOf(Text(reader["Attendance"])), have.Count + 1);
            }
        }

        foreach (var ((sid, _), day) in attDays)
            attPts[sid] = attPts.GetValueOrDefault(sid) + Math.Min((decimal)MaxAttendanceMark, (decimal)day.Sum / day.Count);

        var dayCount = Math.Max(1, (to - from).Days + 1);
        var rows = new List<RankingRowDto>();
        foreach (var s in students)
        {
            var totalHw = hwTotals.GetValueOrDefault(s.ClassID);
            var doneHw = hwDone.GetValueOrDefault(s.StudentID);
            amalPts.TryGetValue(s.StudentID, out var amal);
            instPts.TryGetValue(s.StudentID, out var inst);
            var attendance = attPts.GetValueOrDefault(s.StudentID);

            var gRaw = doneHw * PointsPerHomework
                       + amal.Namaz * PointsPerWaqt
                       + amal.Akhlaq;
            var gMax = totalHw * PointsPerHomework
                       + dayCount * 5 * PointsPerWaqt
                       + dayCount * MaxGuardianAkhlaq;
            var gScore = gMax > 0 ? Math.Round(100m * gRaw / gMax, 2) : 0m;

            var iRaw = inst.Study + inst.Akhlaq + attendance;
            var iMax = dayCount * (MaxStudyScore + MaxInstituteAkhlaq + MaxAttendanceMark);
            var iScore = iMax > 0 ? Math.Round(100m * iRaw / iMax, 2) : 0m;

            var combined = Math.Round(gScore * GuardianWeight + iScore * InstituteWeight, 2);
            rows.Add(new RankingRowDto
            {
                StudentID = s.StudentID,
                StudentCode = s.Code,
                StudentsName = s.Name,
                ClassName = s.ClassName,
                RollNo = s.Roll,
                GuardianScore = gScore,
                InstituteScore = iScore,
                CombinedScore = combined,
                HomeworkDone = doneHw,
                HomeworkTotal = totalHw,
                NamazCount = amal.Namaz,
                IsMe = session.StudentID > 0 && session.StudentID == s.StudentID
            });
        }

        rows = rows
            .OrderByDescending(x => x.CombinedScore)
            .ThenByDescending(x => x.InstituteScore)
            .ThenByDescending(x => x.GuardianScore)
            .ThenBy(x => x.StudentsName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        for (var i = 0; i < rows.Count; i++)
            rows[i].Rank = i + 1;

        board.Rows = rows;
        var me = rows.FirstOrDefault(x => x.IsMe);
        if (me is not null)
        {
            board.MyRank = me.Rank;
            board.MyScore = me.CombinedScore;
        }
        return board;
    }

    private static async Task EnsureSchemaAsync(SqlConnection con, CancellationToken ct)
    {
        const string sql = """
IF OBJECT_ID(N'dbo.Hybrid_Homework_Assignment', N'U') IS NULL
CREATE TABLE dbo.Hybrid_Homework_Assignment (
    AssignmentID int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    SchoolID int NOT NULL,
    EducationYearID int NOT NULL,
    ClassID int NOT NULL,
    SubjectID int NOT NULL,
    SectionID int NULL,
    ShiftID int NULL,
    GroupID int NULL,
    Title nvarchar(200) NOT NULL,
    Body nvarchar(max) NOT NULL CONSTRAINT DF_HybridHw_Body2 DEFAULT (N''),
    AssignDate date NOT NULL,
    CreatedByRegistrationID int NOT NULL CONSTRAINT DF_HybridHw_Reg2 DEFAULT (0),
    CreatedByName nvarchar(200) NOT NULL CONSTRAINT DF_HybridHw_By2 DEFAULT (N''),
    CreatedAt datetime NOT NULL CONSTRAINT DF_HybridHw_At2 DEFAULT (GETDATE())
);
IF OBJECT_ID(N'dbo.Hybrid_Homework_Done', N'U') IS NULL
CREATE TABLE dbo.Hybrid_Homework_Done (
    AssignmentID int NOT NULL,
    StudentID int NOT NULL,
    StudentClassID int NOT NULL CONSTRAINT DF_HybridHwDone_SC2 DEFAULT (0),
    IsDone bit NOT NULL CONSTRAINT DF_HybridHwDone_Done2 DEFAULT (1),
    Note nvarchar(200) NULL,
    SubmittedBy nvarchar(100) NOT NULL CONSTRAINT DF_HybridHwDone_By2 DEFAULT (N''),
    SubmittedAt datetime NOT NULL CONSTRAINT DF_HybridHwDone_At2 DEFAULT (GETDATE()),
    CONSTRAINT PK_Hybrid_Homework_Done2 PRIMARY KEY (AssignmentID, StudentID)
);
IF OBJECT_ID(N'dbo.Hybrid_Daily_Guardian_Amal', N'U') IS NULL
CREATE TABLE dbo.Hybrid_Daily_Guardian_Amal (
    LogID int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    SchoolID int NOT NULL,
    EducationYearID int NOT NULL,
    StudentID int NOT NULL,
    StudentClassID int NOT NULL CONSTRAINT DF_HybridAmal_SC2 DEFAULT (0),
    ClassID int NOT NULL CONSTRAINT DF_HybridAmal_Class2 DEFAULT (0),
    LogDate date NOT NULL,
    Fajr bit NOT NULL CONSTRAINT DF_HybridAmal_Fajr2 DEFAULT (0),
    Zuhr bit NOT NULL CONSTRAINT DF_HybridAmal_Zuhr2 DEFAULT (0),
    Asr bit NOT NULL CONSTRAINT DF_HybridAmal_Asr2 DEFAULT (0),
    Maghrib bit NOT NULL CONSTRAINT DF_HybridAmal_Maghrib2 DEFAULT (0),
    Isha bit NOT NULL CONSTRAINT DF_HybridAmal_Isha2 DEFAULT (0),
    AkhlaqScore tinyint NOT NULL CONSTRAINT DF_HybridAmal_Akhlaq2 DEFAULT (0),
    Note nvarchar(500) NULL,
    SubmittedBy nvarchar(100) NOT NULL CONSTRAINT DF_HybridAmal_By2 DEFAULT (N''),
    SubmittedAt datetime NOT NULL CONSTRAINT DF_HybridAmal_At2 DEFAULT (GETDATE()),
    CONSTRAINT UQ_Hybrid_Daily_Guardian_Amal2 UNIQUE (SchoolID, StudentID, LogDate)
);
IF OBJECT_ID(N'dbo.Hybrid_Daily_Institute_Report', N'U') IS NULL
CREATE TABLE dbo.Hybrid_Daily_Institute_Report (
    ReportID int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    SchoolID int NOT NULL,
    EducationYearID int NOT NULL,
    StudentID int NOT NULL,
    StudentClassID int NOT NULL CONSTRAINT DF_HybridInst_SC2 DEFAULT (0),
    ClassID int NOT NULL,
    ReportDate date NOT NULL,
    StudyOk bit NOT NULL CONSTRAINT DF_HybridInst_Study2 DEFAULT (0),
    StudyScore tinyint NOT NULL CONSTRAINT DF_HybridInst_StudyScore2 DEFAULT (0),
    AkhlaqScore tinyint NOT NULL CONSTRAINT DF_HybridInst_Akhlaq2 DEFAULT (0),
    Note nvarchar(500) NULL,
    EnteredByRegistrationID int NOT NULL CONSTRAINT DF_HybridInst_Reg2 DEFAULT (0),
    EnteredByName nvarchar(200) NOT NULL CONSTRAINT DF_HybridInst_By2 DEFAULT (N''),
    EnteredAt datetime NOT NULL CONSTRAINT DF_HybridInst_At2 DEFAULT (GETDATE()),
    CONSTRAINT UQ_Hybrid_Daily_Institute_Report2 UNIQUE (SchoolID, StudentID, ReportDate)
);
IF COL_LENGTH(N'dbo.Hybrid_Daily_Institute_Report', N'StudyScore') IS NULL
    ALTER TABLE dbo.Hybrid_Daily_Institute_Report ADD StudyScore tinyint NOT NULL
        CONSTRAINT DF_HybridInst_StudyScore_Add DEFAULT (0);
""";
        await using var cmd = new SqlCommand(sql, con);
        await cmd.ExecuteNonQueryAsync(ct);

        // Backfill StudyScore from legacy StudyOk once.
        await using var backfill = new SqlCommand("""
UPDATE dbo.Hybrid_Daily_Institute_Report
SET StudyScore = 4
WHERE StudyOk = 1 AND ISNULL(StudyScore, 0) = 0
""", con);
        await backfill.ExecuteNonQueryAsync(ct);
    }

    private static bool IsAbsentStatus(string? status)
    {
        var key = (status ?? "").Trim();
        return key.Equals("Abs", StringComparison.OrdinalIgnoreCase)
            || key.Equals("Late Abs", StringComparison.OrdinalIgnoreCase)
            || key.Equals("LateAbs", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// One day's attendance from all of the student's records that day (one per schedule): the mark is the average of
    /// the schedules' marks rounded to 0..4 (1 schedule Present = 4; 2 schedules both Present = 4; Present + Absent = 2;
    /// Present + Late = 3), and the student counts as absent only when every record is absent.
    /// </summary>
    private static (string Attendance, int Mark, bool IsAbsent) DayAttendance(IReadOnlyList<string> records)
    {
        if (records.Count == 0)
            return ("", 0, false);
        var average = (decimal)records.Sum(AttendanceMarkOf) / records.Count;
        var mark = Math.Clamp((int)Math.Round(average, MidpointRounding.AwayFromZero), 0, MaxAttendanceMark);
        var label = string.Join("/", records.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
        return (label, mark, records.All(IsAbsentStatus));
    }

    private static int AttendanceMarkOf(string? status)
    {
        var key = (status ?? "").Trim();
        if (key.Length == 0)
            return 0;
        if (IsAbsentStatus(key) || key.Equals("Bunk", StringComparison.OrdinalIgnoreCase))
            return 0;
        if (key.Equals("Leave", StringComparison.OrdinalIgnoreCase))
            return 1;
        if (key.Equals("Late", StringComparison.OrdinalIgnoreCase))
            return 2;
        if (key.Equals("Pre", StringComparison.OrdinalIgnoreCase)
            || key.Equals("Present", StringComparison.OrdinalIgnoreCase))
            return MaxAttendanceMark;
        return 0;
    }

    private static async Task<GuardianAmalDto?> ReadAmalAsync(
        SqlConnection con, SessionSnapshot session, DateTime date, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("""
SELECT LogDate, Fajr, Zuhr, Asr, Maghrib, Isha, AkhlaqScore, Note
FROM dbo.Hybrid_Daily_Guardian_Amal
WHERE SchoolID = @SchoolID AND StudentID = @StudentID AND LogDate = @LogDate
""", con);
        cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
        cmd.Parameters.AddWithValue("@StudentID", session.StudentID);
        cmd.Parameters.AddWithValue("@LogDate", date);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return new GuardianAmalDto { LogDate = date, Saved = false };
        return new GuardianAmalDto
        {
            LogDate = date,
            Fajr = reader["Fajr"] is true or 1,
            Zuhr = reader["Zuhr"] is true or 1,
            Asr = reader["Asr"] is true or 1,
            Maghrib = reader["Maghrib"] is true or 1,
            Isha = reader["Isha"] is true or 1,
            AkhlaqScore = ToInt(reader["AkhlaqScore"]),
            Note = reader["Note"] is DBNull ? null : Text(reader["Note"]),
            Saved = true
        };
    }

    private static async Task<int> ResolveStudentClassIdAsync(
        SqlConnection con, SessionSnapshot session, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("""
SELECT TOP 1 sc.ClassID
FROM dbo.StudentsClass AS sc
INNER JOIN dbo.Student AS st ON st.StudentID = sc.StudentID
WHERE sc.SchoolID = @SchoolID AND sc.EducationYearID = @EducationYearID AND sc.StudentID = @StudentID
ORDER BY CASE WHEN st.Status = N'Active' THEN 0 ELSE 1 END, sc.StudentClassID DESC
""", con);
        cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
        cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
        cmd.Parameters.AddWithValue("@StudentID", session.StudentID);
        return ToInt(await cmd.ExecuteScalarAsync(ct));
    }

    private static async Task<bool> OwnsClassAsync(SqlConnection con, int schoolId, int classId, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(
            "SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.CreateClass WHERE ClassID=@ClassID AND SchoolID=@SchoolID) THEN 1 ELSE 0 END", con);
        cmd.Parameters.AddWithValue("@ClassID", classId);
        cmd.Parameters.AddWithValue("@SchoolID", schoolId);
        return ToInt(await cmd.ExecuteScalarAsync(ct)) == 1;
    }

    private static (DateTime From, DateTime To) PeriodRange(string period, DateTime today)
    {
        today = today.Date;
        return period switch
        {
            "day" => (today, today),
            "month" => (new DateTime(today.Year, today.Month, 1), today),
            "year" => (new DateTime(today.Year, 1, 1), today),
            _ => (today.AddDays(-(int)today.DayOfWeek), today) // week: Sunday start
        };
    }

    private static HomeworkAssignmentDto ReadAssignment(SqlDataReader reader) => new()
    {
        AssignmentID = ToInt(reader["AssignmentID"]),
        ClassID = ToInt(reader["ClassID"]),
        ClassName = Text(reader["ClassName"]),
        SubjectID = ToInt(reader["SubjectID"]),
        SubjectName = Text(reader["SubjectName"]),
        Title = Text(reader["Title"]),
        Body = Text(reader["Body"]),
        AssignDate = reader["AssignDate"] is DateTime d ? d.Date : DateTime.Today,
        CreatedByName = Text(reader["CreatedByName"]),
        CreatedAt = reader["CreatedAt"] as DateTime?
    };

    private static bool IsStudent(SessionSnapshot session) =>
        string.Equals(session.Role, "Student", StringComparison.OrdinalIgnoreCase)
        || string.Equals(session.Role, "Guardian", StringComparison.OrdinalIgnoreCase);

    private static bool IsTeacher(SessionSnapshot session) =>
        string.Equals(session.Role, "Teacher", StringComparison.OrdinalIgnoreCase);

    private static bool CanOfficeOrTeacher(SessionSnapshot session) =>
        IsTeacher(session)
        || string.Equals(session.Role, "Admin", StringComparison.OrdinalIgnoreCase)
        || string.Equals(session.Role, "Sub-Admin", StringComparison.OrdinalIgnoreCase);

    private static int ToInt(object? value) =>
        value is null or DBNull ? 0 : Convert.ToInt32(value);

    private static string Text(object? value) =>
        value is null or DBNull ? "" : Convert.ToString(value)?.Trim() ?? "";
}
