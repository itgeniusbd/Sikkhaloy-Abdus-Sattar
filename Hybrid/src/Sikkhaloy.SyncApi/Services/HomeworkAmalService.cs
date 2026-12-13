using System.Data;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Students;
using Sikkhaloy.SyncApi.Services.Push;

namespace Sikkhaloy.SyncApi.Services;

/// <summary>
/// Subject homework, guardian namaz/amal, institute daily report, class + school ranking.
/// Direct marks, no percentages: institute 60 marks/day (attendance 20 + studies 20 + amal 20) and guardian
/// 40 marks/day, 100 marks/day in total, summed over the chosen date range. The database keeps the 1–4 levels
/// (StudyScore / AkhlaqScore); marks are computed here.
/// </summary>
public sealed class HomeworkAmalService
{
    private const decimal InstituteMarksPerDay = 60m;
    private const decimal GuardianMarksPerDay = 40m;
    private const int MaxStudyScore = 4;
    private const int MaxInstituteAkhlaq = 4;
    private const decimal MarksPerLevel = 5m; // study / institute amal: level 1..4 = 5 / 10 / 15 / 20 marks
    private const decimal MaxAttendanceMark = 20m;
    private const int MaxAkhlaq = 5; // stored guardian namaz/amal scale (0–5)
    private const int MaxGuardianAkhlaq = 4; // «ভালো» (the best guardian আমল/আখলাক card) = 4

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
        if (IsTeacher(session))
        {
            // Strict: only the subjects assigned to this teacher for this class in dbo.TecherSubject. No fallback.
            if (session.TeacherID <= 0)
                return items;
            await using var tcmd = new SqlCommand("""
SELECT DISTINCT s.SubjectID, ISNULL(s.SubjectName, N'') AS SubjectName
FROM dbo.TecherSubject AS t
INNER JOIN dbo.Subject AS s ON s.SubjectID = t.SubjectID AND s.SchoolID = t.SchoolID
WHERE t.SchoolID = @SchoolID AND t.TeacherID = @TeacherID AND t.ClassID = @ClassID
ORDER BY SubjectName
""", con);
            tcmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            tcmd.Parameters.AddWithValue("@TeacherID", session.TeacherID);
            tcmd.Parameters.AddWithValue("@ClassID", classId);
            await using var tr = await tcmd.ExecuteReaderAsync(ct);
            while (await tr.ReadAsync(ct))
            {
                items.Add(new HomeworkSubjectOptionDto
                {
                    SubjectID = ToInt(tr["SubjectID"]),
                    SubjectName = Text(tr["SubjectName"])
                });
            }
            return items;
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
        if (IsStudent(session) || (IsTeacher(session) && session.TeacherID <= 0))
            return [];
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

        // Teacher: only a (class, subject) assigned to them in dbo.TecherSubject.
        if (IsTeacher(session) && !await TeacherOwnsClassSubjectAsync(con, session, request.ClassID, request.SubjectID, ct))
            return HomeworkAmalResult.Fail("hw.noSubjectAccess");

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
        dto.MaxTotalScore = weekBoard.MaxTotalScore;
        dto.ClassSize = weekBoard.Rows.Count;
        var schoolBoard = await BuildRankingAsync(con, session, "school", "week", 0, ct);
        dto.SchoolRank = schoolBoard.MyRank;
        dto.SchoolSize = schoolBoard.Rows.Count;
        var homeMe = weekBoard.Rows.FirstOrDefault(x => x.IsMe) ?? schoolBoard.Rows.FirstOrDefault(x => x.IsMe);
        dto.Grade = homeMe?.Grade ?? GradeOf(0m, weekBoard.MaxTotalScore);
        dto.ClassTopPosition = TopPositionOf(session.StudentID, weekBoard.TopOfClass);
        dto.SchoolTopPosition = TopPositionOf(session.StudentID, schoolBoard.TopOfInstitute);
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

        // A teacher only ever sees a class assigned to them in dbo.Daily_Amal_Teacher_Class (no fallback).
        if (IsTeacher(session) && !await TeacherHasClassAsync(con, session, classId, ct))
            return dto;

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

        var hifzStudy = await LoadHifzStudyAsync(con, session.SchoolID, dto.ReportDate, dto.ReportDate, ct);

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

            var hifz = isAbsent ? null : hifzStudy.GetValueOrDefault((ToInt(reader["StudentID"]), dto.ReportDate.Date));
            dto.Students.Add(new InstituteDailyRowDto
            {
                HasHifzEntry = hifz is not null,
                HifzStudyMark = hifz?.Total,
                HifzSabakMark = hifz?.Sabak ?? 0m,
                HifzSatMark = hifz?.Sat ?? 0m,
                HifzAmukhtaMark = hifz?.Amukhta ?? 0m,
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

        // Teacher: only an assigned class, and only students who really belong to that class this year.
        Dictionary<int, int>? classStudents = null;
        if (IsTeacher(session))
        {
            if (!await TeacherHasClassAsync(con, session, request.ClassID, ct))
                return HomeworkAmalResult.Fail("hw.tca.noAccess");
            classStudents = await LoadClassStudentsAsync(con, session, request.ClassID, ct);
            if (request.Entries.Any(e => e.StudentID > 0 && !classStudents.ContainsKey(e.StudentID)))
                return HomeworkAmalResult.Fail("hw.tca.noAccess");
        }

        var byName = string.IsNullOrWhiteSpace(session.DisplayName) ? session.UserName : session.DisplayName;
        var saved = 0;
        foreach (var entry in request.Entries)
        {
            if (entry.StudentID <= 0)
                continue;
            var studentClassId = classStudents is not null ? classStudents[entry.StudentID] : entry.StudentClassID;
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
            cmd.Parameters.AddWithValue("@StudentClassID", studentClassId);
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

    // ---- Teacher -> class access (dbo.Daily_Amal_Teacher_Class, created only by Daily_Amal_Teacher_Class.sql) ----

    private bool _teacherClassTableReady;

    /// <summary>True when dbo.Daily_Amal_Teacher_Class exists. Never created by the app.</summary>
    private async Task<bool> TeacherClassTableReadyAsync(SqlConnection con, CancellationToken ct)
    {
        if (_teacherClassTableReady)
            return true;
        await using var cmd = new SqlCommand(
            "SELECT CASE WHEN OBJECT_ID(N'dbo.Daily_Amal_Teacher_Class', N'U') IS NOT NULL THEN 1 ELSE 0 END", con);
        _teacherClassTableReady = ToInt(await cmd.ExecuteScalarAsync(ct)) == 1;
        return _teacherClassTableReady;
    }

    public static bool CanManageTeacherAccess(SessionSnapshot session) =>
        string.Equals(session.Role, "Admin", StringComparison.OrdinalIgnoreCase)
        || string.Equals(session.Role, "Sub-Admin", StringComparison.OrdinalIgnoreCase);

    /// <summary>Strict allow-list: the teacher must have a (SchoolID, TeacherID, ClassID) row. No row / no table / no TeacherID = no access.</summary>
    private async Task<bool> TeacherHasClassAsync(SqlConnection con, SessionSnapshot session, int classId, CancellationToken ct)
    {
        if (session.SchoolID <= 0 || session.TeacherID <= 0 || classId <= 0)
            return false;
        if (!await TeacherClassTableReadyAsync(con, ct))
            return false;
        await using var cmd = new SqlCommand("""
SELECT CASE WHEN EXISTS (
    SELECT 1 FROM dbo.Daily_Amal_Teacher_Class
    WHERE SchoolID = @SchoolID AND TeacherID = @TeacherID AND ClassID = @ClassID) THEN 1 ELSE 0 END
""", con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        cmd.Parameters.Add("@TeacherID", SqlDbType.Int).Value = session.TeacherID;
        cmd.Parameters.Add("@ClassID", SqlDbType.Int).Value = classId;
        return ToInt(await cmd.ExecuteScalarAsync(ct)) == 1;
    }

    /// <summary>StudentID -> StudentClassID of the class in the session's education year.</summary>
    private static async Task<Dictionary<int, int>> LoadClassStudentsAsync(
        SqlConnection con, SessionSnapshot session, int classId, CancellationToken ct)
    {
        var map = new Dictionary<int, int>();
        await using var cmd = new SqlCommand("""
SELECT sc.StudentID, MAX(sc.StudentClassID)
FROM dbo.StudentsClass AS sc
WHERE sc.SchoolID = @SchoolID AND sc.EducationYearID = @EducationYearID AND sc.ClassID = @ClassID
GROUP BY sc.StudentID
""", con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        cmd.Parameters.Add("@EducationYearID", SqlDbType.Int).Value = session.EducationYearID;
        cmd.Parameters.Add("@ClassID", SqlDbType.Int).Value = classId;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            map[r.GetInt32(0)] = r.GetInt32(1);
        return map;
    }

    private static async Task<List<DailyAmalClassOptionDto>> LoadSchoolClassesAsync(
        SqlConnection con, SessionSnapshot session, CancellationToken ct)
    {
        var list = new List<DailyAmalClassOptionDto>();
        await using var cmd = new SqlCommand("""
SELECT ClassID, LTRIM(RTRIM(ISNULL(Class, N''))) AS ClassName
FROM dbo.CreateClass
WHERE SchoolID = @SchoolID
ORDER BY ISNULL(SN, 2147483647), Class, ClassID
""", con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new DailyAmalClassOptionDto { ClassID = r.GetInt32(0), ClassName = r.GetString(1) });
        return list;
    }

    /// <summary>Classes the caller may post homework for: Admin / Sub-Admin = all school classes; Teacher = distinct classes in dbo.TecherSubject (no fallback).</summary>
    public async Task<List<DailyAmalClassOptionDto>> GetMyHomeworkClassesAsync(SessionSnapshot session, CancellationToken ct)
    {
        if (session.SchoolID <= 0)
            return [];
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        if (CanManageTeacherAccess(session))
            return await LoadSchoolClassesAsync(con, session, ct);
        if (!IsTeacher(session) || session.TeacherID <= 0)
            return [];

        var list = new List<DailyAmalClassOptionDto>();
        await using var cmd = new SqlCommand("""
SELECT c.ClassID, LTRIM(RTRIM(ISNULL(c.Class, N''))) AS ClassName
FROM dbo.CreateClass AS c
WHERE c.SchoolID = @SchoolID
  AND EXISTS (
      SELECT 1 FROM dbo.TecherSubject AS t
      WHERE t.SchoolID = c.SchoolID AND t.ClassID = c.ClassID AND t.TeacherID = @TeacherID)
ORDER BY ISNULL(c.SN, 2147483647), c.Class, c.ClassID
""", con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        cmd.Parameters.Add("@TeacherID", SqlDbType.Int).Value = session.TeacherID;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new DailyAmalClassOptionDto { ClassID = r.GetInt32(0), ClassName = r.GetString(1) });
        return list;
    }

    private static async Task<bool> TeacherOwnsClassSubjectAsync(
        SqlConnection con, SessionSnapshot session, int classId, int subjectId, CancellationToken ct)
    {
        if (session.TeacherID <= 0 || classId <= 0 || subjectId <= 0)
            return false;
        await using var cmd = new SqlCommand("""
SELECT CASE WHEN EXISTS (
    SELECT 1 FROM dbo.TecherSubject
    WHERE SchoolID = @SchoolID AND TeacherID = @TeacherID AND ClassID = @ClassID AND SubjectID = @SubjectID) THEN 1 ELSE 0 END
""", con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        cmd.Parameters.Add("@TeacherID", SqlDbType.Int).Value = session.TeacherID;
        cmd.Parameters.Add("@ClassID", SqlDbType.Int).Value = classId;
        cmd.Parameters.Add("@SubjectID", SqlDbType.Int).Value = subjectId;
        return ToInt(await cmd.ExecuteScalarAsync(ct)) == 1;
    }

    /// <summary>Classes the caller may use in Daily Evaluation Entry: Admin / Sub-Admin = all, Teacher = only assigned rows, anyone else = none.</summary>
    public async Task<List<DailyAmalClassOptionDto>> GetMyClassesAsync(SessionSnapshot session, CancellationToken ct)
    {
        if (session.SchoolID <= 0)
            return [];
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        if (CanManageTeacherAccess(session))
            return await LoadSchoolClassesAsync(con, session, ct);
        if (!IsTeacher(session) || session.TeacherID <= 0 || !await TeacherClassTableReadyAsync(con, ct))
            return [];

        var list = new List<DailyAmalClassOptionDto>();
        await using var cmd = new SqlCommand("""
SELECT c.ClassID, LTRIM(RTRIM(ISNULL(c.Class, N''))) AS ClassName
FROM dbo.Daily_Amal_Teacher_Class AS a
INNER JOIN dbo.CreateClass AS c ON c.ClassID = a.ClassID AND c.SchoolID = a.SchoolID
WHERE a.SchoolID = @SchoolID AND a.TeacherID = @TeacherID
ORDER BY ISNULL(c.SN, 2147483647), c.Class, c.ClassID
""", con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        cmd.Parameters.Add("@TeacherID", SqlDbType.Int).Value = session.TeacherID;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new DailyAmalClassOptionDto { ClassID = r.GetInt32(0), ClassName = r.GetString(1) });
        return list;
    }

    /// <summary>Admin / Sub-Admin settings view. Teachers and students get an empty, not-ready result.</summary>
    public async Task<DailyAmalTeacherAccessDto> GetTeacherAccessAsync(SessionSnapshot session, CancellationToken ct)
    {
        var dto = new DailyAmalTeacherAccessDto();
        if (!CanManageTeacherAccess(session) || session.SchoolID <= 0)
            return dto;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        dto.TableReady = await TeacherClassTableReadyAsync(con, ct);
        dto.Classes = await LoadSchoolClassesAsync(con, session, ct);
        var known = dto.Classes.Select(c => c.ClassID).ToHashSet();

        var assigned = new Dictionary<int, List<int>>();
        if (dto.TableReady)
        {
            await using var ids = new SqlCommand(
                "SELECT TeacherID, ClassID FROM dbo.Daily_Amal_Teacher_Class WHERE SchoolID = @SchoolID", con);
            ids.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            await using var ir = await ids.ExecuteReaderAsync(ct);
            while (await ir.ReadAsync(ct))
            {
                if (!known.Contains(ir.GetInt32(1)))
                    continue;
                if (!assigned.TryGetValue(ir.GetInt32(0), out var l))
                    assigned[ir.GetInt32(0)] = l = [];
                l.Add(ir.GetInt32(1));
            }
        }

        await using var cmd = new SqlCommand("""
SELECT t.TeacherID,
       LTRIM(RTRIM(ISNULL(t.FirstName, N'') + N' ' + ISNULL(t.LastName, N''))) AS Name,
       LTRIM(RTRIM(ISNULL(t.Phone, N''))) AS Phone,
       LTRIM(RTRIM(ISNULL(t.Designation, N''))) AS Designation
FROM dbo.Teacher AS t
INNER JOIN dbo.Registration AS r ON r.SchoolID = t.SchoolID
    AND (
        r.RegistrationID = t.TeacherRegistrationID
        OR r.RegistrationID = t.RegistrationID
    )
WHERE t.SchoolID = @SchoolID
  AND r.Category = N'Teacher'
  AND r.Validation = N'Valid'
ORDER BY Name, t.TeacherID
""", con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        await using var list = await cmd.ExecuteReaderAsync(ct);
        var seen = new HashSet<int>();
        while (await list.ReadAsync(ct))
        {
            var id = list.GetInt32(0);
            if (!seen.Add(id))
                continue;
            dto.Teachers.Add(new DailyAmalTeacherAccessRowDto
            {
                TeacherID = id,
                Name = Text(list["Name"]),
                Phone = Text(list["Phone"]),
                Designation = Text(list["Designation"]),
                ClassIDs = assigned.TryGetValue(id, out var cls) ? cls.OrderBy(x => x).ToList() : []
            });
        }
        return dto;
    }

    /// <summary>Replaces the assigned classes of every teacher in the request, in one transaction.</summary>
    public async Task<HomeworkAmalResult> SaveTeacherAccessAsync(
        SessionSnapshot session, SaveDailyAmalTeacherAccessRequest? request, CancellationToken ct)
    {
        if (!CanManageTeacherAccess(session) || session.SchoolID <= 0)
            return HomeworkAmalResult.Fail("auth.forbidden");
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        if (!await TeacherClassTableReadyAsync(con, ct))
            return HomeworkAmalResult.Fail("hw.tca.needScript");

        var want = (request?.Teachers ?? [])
            .Where(t => t.TeacherID > 0)
            .GroupBy(t => t.TeacherID)
            .ToDictionary(g => g.Key, g => g.SelectMany(t => t.ClassIDs ?? []).Where(c => c > 0).Distinct().ToList());
        if (want.Count == 0)
            return HomeworkAmalResult.Ok(0);

        var validClasses = (await LoadSchoolClassesAsync(con, session, ct)).Select(c => c.ClassID).ToHashSet();
        var validTeachers = new HashSet<int>();
        await using (var tc = new SqlCommand("SELECT TeacherID FROM dbo.Teacher WHERE SchoolID = @SchoolID", con))
        {
            tc.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            await using var tr = await tc.ExecuteReaderAsync(ct);
            while (await tr.ReadAsync(ct))
                validTeachers.Add(tr.GetInt32(0));
        }
        if (want.Keys.Any(id => !validTeachers.Contains(id)) || want.Values.Any(v => v.Any(c => !validClasses.Contains(c))))
            return HomeworkAmalResult.Fail("auth.forbidden");

        await using var tx = (SqlTransaction)await con.BeginTransactionAsync(ct);
        try
        {
            var rows = 0;
            foreach (var (teacherId, classIds) in want)
            {
                await using (var del = new SqlCommand(
                    "DELETE FROM dbo.Daily_Amal_Teacher_Class WHERE SchoolID = @SchoolID AND TeacherID = @TeacherID", con, tx))
                {
                    del.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                    del.Parameters.Add("@TeacherID", SqlDbType.Int).Value = teacherId;
                    await del.ExecuteNonQueryAsync(ct);
                }
                foreach (var classId in classIds)
                {
                    await using var ins = new SqlCommand("""
INSERT INTO dbo.Daily_Amal_Teacher_Class (SchoolID, TeacherID, ClassID, UpdatedByRegistrationID, UpdatedAt)
VALUES (@SchoolID, @TeacherID, @ClassID, @By, SYSUTCDATETIME())
""", con, tx);
                    ins.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                    ins.Parameters.Add("@TeacherID", SqlDbType.Int).Value = teacherId;
                    ins.Parameters.Add("@ClassID", SqlDbType.Int).Value = classId;
                    ins.Parameters.Add("@By", SqlDbType.Int).Value = session.RegistrationID > 0 ? session.RegistrationID : DBNull.Value;
                    await ins.ExecuteNonQueryAsync(ct);
                    rows++;
                }
            }
            await tx.CommitAsync(ct);
            return HomeworkAmalResult.Ok(rows);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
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
        dto.MaxGuardianScore = classBoard.MaxGuardianScore;
        dto.MaxInstituteScore = classBoard.MaxInstituteScore;
        dto.MaxTotalScore = classBoard.MaxTotalScore;
        dto.Grade = me?.Grade ?? GradeOf(0m, classBoard.MaxTotalScore);
        dto.ClassTopPosition = TopPositionOf(session.StudentID, classBoard.TopOfClass);
        dto.SchoolTopPosition = TopPositionOf(session.StudentID, schoolBoard.TopOfInstitute);
        return dto;
    }

    public async Task<RankingBoardDto> GetRankingAsync(
        SessionSnapshot session, string scope, string period, int classId, CancellationToken ct,
        DateTime? fromDate = null, DateTime? toDate = null)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await EnsureSchemaAsync(con, ct);
        var board = await BuildRankingAsync(con, session, scope, period, classId, ct, fromDate, toDate);
        if (scope.Trim().Equals("class", StringComparison.OrdinalIgnoreCase) && classId > 0 && board.Rows.Count > 0)
        {
            // A class view still shows the institution's top 3: build the whole-school board for the same dates.
            var school = await BuildRankingAsync(con, session, "school", period, 0, ct, fromDate, toDate);
            board.TopOfInstitute = school.TopOfInstitute;
        }
        return board;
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
        var dayCount = Math.Max(1, (to - from).Days + 1);
        board.MaxGuardianScore = dayCount * GuardianMarksPerDay;
        board.MaxInstituteScore = dayCount * InstituteMarksPerDay;
        board.MaxTotalScore = board.MaxGuardianScore + board.MaxInstituteScore;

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
        // Always load the whole institution: a class view is filtered afterwards, and the institution top 3 needs everyone.
        studentSql += " ORDER BY c.Class, TRY_CONVERT(int, sc.RollNo), st.StudentsName";

        await using (var cmd = new SqlCommand(studentSql, con))
        {
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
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

        // Guardian marks are worked out per day (40 marks/day): homework assigned that day, prayers and akhlaq.
        var hwAssigned = new Dictionary<(int ClassID, DateTime Day), int>();
        var hwTotals = new Dictionary<int, int>(); // classId -> assignment count in period
        await using (var cmd = new SqlCommand("""
SELECT ClassID, CAST(AssignDate AS date) AS AssignDay, COUNT(*) AS Cnt
FROM dbo.Hybrid_Homework_Assignment
WHERE SchoolID = @SchoolID AND EducationYearID = @EducationYearID
  AND AssignDate >= @FromDate AND AssignDate <= @ToDate
GROUP BY ClassID, CAST(AssignDate AS date)
""", con))
        {
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
            cmd.Parameters.AddWithValue("@FromDate", from);
            cmd.Parameters.AddWithValue("@ToDate", to);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var cid = ToInt(reader["ClassID"]);
                var cnt = ToInt(reader["Cnt"]);
                hwAssigned[(cid, Convert.ToDateTime(reader["AssignDay"]).Date)] = cnt;
                hwTotals[cid] = hwTotals.GetValueOrDefault(cid) + cnt;
            }
        }

        var hwDoneByDay = new Dictionary<(int StudentID, DateTime Day), int>();
        await using (var cmd = new SqlCommand("""
SELECT d.StudentID, CAST(a.AssignDate AS date) AS AssignDay, COUNT(*) AS Cnt
FROM dbo.Hybrid_Homework_Done AS d
INNER JOIN dbo.Hybrid_Homework_Assignment AS a ON a.AssignmentID = d.AssignmentID
WHERE a.SchoolID = @SchoolID AND a.EducationYearID = @EducationYearID
  AND a.AssignDate >= @FromDate AND a.AssignDate <= @ToDate AND d.IsDone = 1
GROUP BY d.StudentID, CAST(a.AssignDate AS date)
""", con))
        {
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
            cmd.Parameters.AddWithValue("@FromDate", from);
            cmd.Parameters.AddWithValue("@ToDate", to);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                hwDoneByDay[(ToInt(reader["StudentID"]), Convert.ToDateTime(reader["AssignDay"]).Date)] = ToInt(reader["Cnt"]);
        }

        var amalByDay = new Dictionary<(int StudentID, DateTime Day), (int Waqt, int Akhlaq)>();
        await using (var cmd = new SqlCommand("""
SELECT StudentID, CAST(LogDate AS date) AS LogDay,
       CASE WHEN Fajr = 1 THEN 1 ELSE 0 END + CASE WHEN Zuhr = 1 THEN 1 ELSE 0 END
         + CASE WHEN Asr = 1 THEN 1 ELSE 0 END + CASE WHEN Maghrib = 1 THEN 1 ELSE 0 END
         + CASE WHEN Isha = 1 THEN 1 ELSE 0 END AS Waqt,
       CAST(AkhlaqScore AS int) AS Akhlaq
FROM dbo.Hybrid_Daily_Guardian_Amal
WHERE SchoolID = @SchoolID AND EducationYearID = @EducationYearID
  AND LogDate >= @FromDate AND LogDate <= @ToDate
""", con))
        {
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
            cmd.Parameters.AddWithValue("@FromDate", from);
            cmd.Parameters.AddWithValue("@ToDate", to);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                amalByDay[(ToInt(reader["StudentID"]), Convert.ToDateTime(reader["LogDay"]).Date)] =
                    (ToInt(reader["Waqt"]), ToInt(reader["Akhlaq"]));
        }

        // Institute studies + amal per day: stored level 1..4 (clamped) becomes 5 / 10 / 15 / 20 marks.
        // A study level of 0 means the teacher did not rate studies, so the Hifz entry of that day can fill it.
        var instByDay = new Dictionary<(int StudentID, DateTime Day), (int Study, int Akhlaq)>();
        await using (var cmd = new SqlCommand("""
SELECT StudentID, CAST(ReportDate AS date) AS ReportDay,
       CAST(ISNULL(StudyScore, CASE WHEN StudyOk = 1 THEN 4 ELSE 0 END) AS int) AS s,
       CAST(AkhlaqScore AS int) AS a
FROM dbo.Hybrid_Daily_Institute_Report
WHERE SchoolID = @SchoolID AND EducationYearID = @EducationYearID
  AND ReportDate >= @FromDate AND ReportDate <= @ToDate
""", con))
        {
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            cmd.Parameters.AddWithValue("@EducationYearID", session.EducationYearID);
            cmd.Parameters.AddWithValue("@FromDate", from);
            cmd.Parameters.AddWithValue("@ToDate", to);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var key = (ToInt(reader["StudentID"]), Convert.ToDateTime(reader["ReportDay"]).Date);
                var prev = instByDay.GetValueOrDefault(key);
                instByDay[key] = (Math.Max(prev.Study, Math.Clamp(ToInt(reader["s"]), 0, MaxStudyScore)),
                                  Math.Max(prev.Akhlaq, Math.Clamp(ToInt(reader["a"]), 0, MaxInstituteAkhlaq)));
            }
        }

        var hifzStudy = await LoadHifzStudyAsync(con, session.SchoolID, from, to, ct);
        var instMarks = new Dictionary<int, decimal>();
        foreach (var key in instByDay.Keys.Concat(hifzStudy.Keys).Distinct())
        {
            var (studyLevel, akhlaqLevel) = instByDay.GetValueOrDefault(key);
            var studyMarks = studyLevel > 0
                ? studyLevel * MarksPerLevel
                : hifzStudy.TryGetValue(key, out var h) ? h.Total : 0m;
            instMarks[key.StudentID] = instMarks.GetValueOrDefault(key.StudentID) + studyMarks + akhlaqLevel * MarksPerLevel;
        }

        // Attendance: each day's mark is the AVERAGE over that day's records (one per schedule), max 20 per day, so a
        // student with 2 schedules present in both still gets 20, not 40. Per-day averages are summed over the range.
        var attPts = new Dictionary<int, decimal>();
        var attDays = new Dictionary<(int StudentID, DateTime Day), (decimal Sum, int Count)>();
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
            attPts[sid] = attPts.GetValueOrDefault(sid) + Math.Min(MaxAttendanceMark, day.Sum / day.Count);

        // Days on which a student has any guardian data (homework done or an amal row); other days give 0 guardian marks.
        var guardianDays = new Dictionary<int, HashSet<DateTime>>();
        foreach (var (sid, day) in hwDoneByDay.Keys.Concat(amalByDay.Keys))
        {
            if (!guardianDays.TryGetValue(sid, out var set))
                guardianDays[sid] = set = [];
            set.Add(day);
        }

        var rows = new List<RankingRowDto>();
        foreach (var s in students)
        {
            var totalHw = hwTotals.GetValueOrDefault(s.ClassID);
            var doneHw = 0;
            var namazCount = 0;
            var guardianMarks = 0m;
            if (guardianDays.TryGetValue(s.StudentID, out var days))
            {
                foreach (var day in days)
                {
                    var totalHwDay = hwAssigned.GetValueOrDefault((s.ClassID, day));
                    var doneHwDay = Math.Clamp(hwDoneByDay.GetValueOrDefault((s.StudentID, day)), 0, totalHwDay);
                    var (waqt, akhlaqLevel) = amalByDay.GetValueOrDefault((s.StudentID, day));
                    waqt = Math.Clamp(waqt, 0, 5);
                    doneHw += doneHwDay;
                    namazCount += waqt;
                    guardianMarks += GuardianDayMarks(totalHwDay, doneHwDay, waqt, akhlaqLevel);
                }
            }

            var instituteMarks = instMarks.GetValueOrDefault(s.StudentID) + attPts.GetValueOrDefault(s.StudentID);
            var gScore = Math.Round(guardianMarks, 1);
            var iScore = Math.Round(instituteMarks, 1);
            var combined = Math.Round(guardianMarks + instituteMarks, 1);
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
                NamazCount = namazCount,
                IsMe = session.StudentID > 0 && session.StudentID == s.StudentID,
                Grade = GradeOf(combined, board.MaxTotalScore)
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

        var classOf = new Dictionary<int, int>();
        foreach (var s in students)
            classOf[s.StudentID] = s.ClassID;
        board.TopOfInstitute = BuildTopTiers(rows, board.MaxTotalScore);
        if (scope == "class")
        {
            board.TopOfClass = BuildTopTiers(rows.Where(x => classOf.GetValueOrDefault(x.StudentID) == classId), board.MaxTotalScore);
            rows = rows.Where(x => classOf.GetValueOrDefault(x.StudentID) == classId).ToList();
            for (var i = 0; i < rows.Count; i++)
                rows[i].Rank = i + 1;
        }

        board.Rows = rows;
        var me = rows.FirstOrDefault(x => x.IsMe);
        if (me is not null)
        {
            board.MyRank = me.Rank;
            board.MyScore = me.CombinedScore;
        }
        return board;
    }

    /// <summary>A / B / C grade: the maximum marks are split into three equal thirds (A = top third, B = middle third, C = bottom third).</summary>
    private static string GradeOf(decimal score, decimal maxTotalScore)
    {
        if (maxTotalScore <= 0m) return "C";
        if (score * 3m >= maxTotalScore * 2m) return "A";
        if (score * 3m >= maxTotalScore) return "B";
        return "C";
    }

    /// <summary>Top 3 distinct positive totals; every student with the same total shares that tier (joint).</summary>
    private static List<TopRankTierDto> BuildTopTiers(IEnumerable<RankingRowDto> rows, decimal maxTotalScore)
    {
        var positive = rows.Where(x => x.CombinedScore > 0m).ToList();
        var tiers = new List<TopRankTierDto>();
        var scores = positive.Select(x => x.CombinedScore).Distinct().OrderByDescending(x => x).Take(3).ToList();
        for (var i = 0; i < scores.Count; i++)
        {
            var members = positive
                .Where(x => x.CombinedScore == scores[i])
                .OrderBy(x => x.ClassName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.StudentsName, StringComparer.OrdinalIgnoreCase)
                .Select(x => new TopRankStudentDto { StudentId = x.StudentID, Id = x.StudentCode, Name = x.StudentsName, ClassName = x.ClassName })
                .ToList();
            tiers.Add(new TopRankTierDto
            {
                Position = i + 1,
                TotalScore = scores[i],
                MaxTotalScore = maxTotalScore,
                Grade = GradeOf(scores[i], maxTotalScore),
                IsJoint = members.Count > 1,
                Students = members
            });
        }
        return tiers;
    }

    private static int? TopPositionOf(int studentId, List<TopRankTierDto> tiers) =>
        tiers.FirstOrDefault(t => t.Students.Any(s => s.StudentId == studentId))?.Position;

private sealed record HifzStudy(decimal Sabak, decimal Sat, decimal Amukhta)
    {
        public decimal Total => Math.Min(20m, Sabak + Sat + Amukhta);
    }

    /// <summary>
    /// Study marks (0–20) from Hifz daily entries, per (student, day): sabak Uttam 8 / Madhyam 5 / Punorabritti 3,
    /// sat sabak Uttam 6 / Madhyam 4 / Punorabritti 2 (blank or unknown quality counts as Uttam, as HifzService does),
    /// any amukhta revision 6. Only days with at least one of the three are returned. Empty when the Hifz tables
    /// do not exist (school database without the Hifz SQL scripts).
    /// </summary>
    private static async Task<Dictionary<(int StudentID, DateTime Day), HifzStudy>> LoadHifzStudyAsync(
        SqlConnection con, int schoolId, DateTime from, DateTime to, CancellationToken ct)
    {
        var result = new Dictionary<(int StudentID, DateTime Day), HifzStudy>();
        await using (var check = new SqlCommand("""
SELECT CASE WHEN OBJECT_ID(N'dbo.Hifz_Daily_Entry', N'U') IS NOT NULL
             AND OBJECT_ID(N'dbo.Hifz_Sabak', N'U') IS NOT NULL
             AND OBJECT_ID(N'dbo.Hifz_SatSabak', N'U') IS NOT NULL
             AND OBJECT_ID(N'dbo.Hifz_ParaRevision', N'U') IS NOT NULL THEN 1 ELSE 0 END
""", con))
        {
            if (ToInt(await check.ExecuteScalarAsync(ct)) != 1)
                return result;
        }

        await using var cmd = new SqlCommand("""
SELECT e.StudentID, CAST(e.EntryDate AS date) AS EntryDay,
       CAST(CASE WHEN s.SabakID IS NULL THEN 0 ELSE 1 END AS bit) AS HasSabak,
       ISNULL(s.Quality, N'') AS SabakQuality,
       CAST(CASE WHEN sat.SatSabakID IS NULL THEN 0 ELSE 1 END AS bit) AS HasSat,
       ISNULL(sat.Quality, N'') AS SatQuality,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.Hifz_ParaRevision AS rv
                              WHERE rv.HifzEntryID = e.HifzEntryID AND rv.Kind = N'Amukhta') THEN 1 ELSE 0 END AS bit) AS HasAmukhta
FROM dbo.Hifz_Daily_Entry AS e
LEFT JOIN dbo.Hifz_Sabak AS s ON s.HifzEntryID = e.HifzEntryID
LEFT JOIN dbo.Hifz_SatSabak AS sat ON sat.HifzEntryID = e.HifzEntryID
WHERE e.SchoolID = @SchoolID
  AND e.EntryDate >= @FromDate AND e.EntryDate <= @ToDate
""", con);
        cmd.Parameters.AddWithValue("@SchoolID", schoolId);
        cmd.Parameters.AddWithValue("@FromDate", from.Date);
        cmd.Parameters.AddWithValue("@ToDate", to.Date);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var hasSabak = reader["HasSabak"] is true or 1;
            var hasSat = reader["HasSat"] is true or 1;
            var hasAmukhta = reader["HasAmukhta"] is true or 1;
            if (!hasSabak && !hasSat && !hasAmukhta)
                continue;
            var sabak = !hasSabak ? 0m : Text(reader["SabakQuality"]).Trim() switch
            {
                var q when q.Equals("Madhyam", StringComparison.OrdinalIgnoreCase) => 5m,
                var q when q.Equals("Punorabritti", StringComparison.OrdinalIgnoreCase) => 3m,
                _ => 8m
            };
            var sat = !hasSat ? 0m : Text(reader["SatQuality"]).Trim() switch
            {
                var q when q.Equals("Madhyam", StringComparison.OrdinalIgnoreCase) => 4m,
                var q when q.Equals("Punorabritti", StringComparison.OrdinalIgnoreCase) => 2m,
                _ => 6m
            };
            var key = (ToInt(reader["StudentID"]), Convert.ToDateTime(reader["EntryDay"]).Date);
            result[key] = new HifzStudy(sabak, sat, hasAmukhta ? 6m : 0m);
        }
        return result;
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
    /// the schedules' marks, capped at 20 (1 schedule Present = 20; 2 schedules both Present = 20; Present + Absent = 10;
    /// Present + Late = 15), and the student counts as absent only when every record is absent.
    /// </summary>
    private static (string Attendance, decimal Mark, bool IsAbsent) DayAttendance(IReadOnlyList<string> records)
    {
        if (records.Count == 0)
            return ("", 0m, false);
        var average = records.Sum(AttendanceMarkOf) / records.Count;
        var mark = Math.Clamp(Math.Round(average, 2), 0m, MaxAttendanceMark);
        var label = string.Join("/", records.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
        return (label, mark, records.All(IsAbsentStatus));
    }

    /// <summary>Marks out of 20 for one attendance record: Present 20, Late 10, Leave 5, Absent / unknown 0.</summary>
    private static decimal AttendanceMarkOf(string? status)
    {
        var key = (status ?? "").Trim();
        if (key.Length == 0)
            return 0m;
        if (IsAbsentStatus(key) || key.Equals("Bunk", StringComparison.OrdinalIgnoreCase))
            return 0m;
        if (key.Equals("Leave", StringComparison.OrdinalIgnoreCase))
            return 5m;
        if (key.Equals("Late", StringComparison.OrdinalIgnoreCase))
            return 10m;
        if (key.Equals("Pre", StringComparison.OrdinalIgnoreCase)
            || key.Equals("Present", StringComparison.OrdinalIgnoreCase))
            return MaxAttendanceMark;
        return 0m;
    }

    /// <summary>
    /// One day's guardian marks out of 40. With homework that day: homework 20 (done / total) + prayers 10 (2 per waqt)
    /// + amal 10 (2 / 5 / 8 / 10). Without homework: prayers 20 (4 per waqt) + amal 20 (5 / 10 / 15 / 20).
    /// </summary>
    private static decimal GuardianDayMarks(int totalHwDay, int doneHwDay, int waqtCount, int akhlaqLevel)
    {
        waqtCount = Math.Clamp(waqtCount, 0, 5);
        var level = Math.Clamp(akhlaqLevel, 0, MaxGuardianAkhlaq);
        if (totalHwDay > 0)
        {
            var hwMarks = 20m * Math.Clamp(doneHwDay, 0, totalHwDay) / totalHwDay;
            var namazMarks = waqtCount * 2m;
            var akhlaqMarks = level switch { 1 => 2m, 2 => 5m, 3 => 8m, >= 4 => 10m, _ => 0m };
            return hwMarks + namazMarks + akhlaqMarks;
        }
        else
        {
            var namazMarks = waqtCount * 4m;
            var akhlaqMarks = level switch { 1 => 5m, 2 => 10m, 3 => 15m, >= 4 => 20m, _ => 0m };
            return namazMarks + akhlaqMarks;
        }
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
