using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Hifz;

namespace Sikkhaloy.SyncApi.Services;

public sealed class HifzService
{
    private readonly EduConnectionFactory _connections;
    private readonly SchoolLinkAccessService _schoolLinks;
    private int _hasNoSabakReason = -1;
    private int _hasNoAmukhtaReason = -1;
    private int _hasNoTilawatReason = -1;
    private int _hasNoSatReason = -1;
    private int _hasSabakPages = -1;

    public HifzService(EduConnectionFactory connections, SchoolLinkAccessService schoolLinks)
    {
        _connections = connections;
        _schoolLinks = schoolLinks;
    }

    public Task<bool> IsAssignedAsync(int schoolId, CancellationToken ct) =>
        _schoolLinks.IsHifzAssignedAsync(schoolId, ct);

    public async Task EnsureAssignedAsync(SessionSnapshot session, CancellationToken ct)
    {
        if (!await IsAssignedAsync(session.SchoolID, ct))
            throw new HifzNotAssignedException();
    }

    private int _hasTeacherTable = -1;

    public async Task<bool> TableReadyAsync(CancellationToken ct)
    {
        // Remember a positive result, but re-check if the table was missing when this process started.
        if (_hasTeacherTable == 1)
            return true;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("SELECT CASE WHEN OBJECT_ID(N'dbo.Hybrid_Hifz_Teacher', N'U') IS NOT NULL THEN 1 ELSE 0 END", con);
        _hasTeacherTable = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct) ?? 0);
        return _hasTeacherTable == 1;
    }

    private async Task<int> ResolveTeacherIdAsync(SessionSnapshot session, CancellationToken ct)
    {
        if (session.SchoolID <= 0 || session.RegistrationID <= 0)
            return 0;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        if (session.TeacherID > 0)
        {
            await using var check = new SqlCommand("""
SELECT TeacherID
FROM dbo.Teacher
WHERE SchoolID = @SchoolID AND TeacherID = @TeacherID AND TeacherRegistrationID = @RegistrationID
""", con);
            check.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            check.Parameters.Add("@TeacherID", SqlDbType.Int).Value = session.TeacherID;
            check.Parameters.Add("@RegistrationID", SqlDbType.Int).Value = session.RegistrationID;
            var matched = await check.ExecuteScalarAsync(ct);
            if (matched is not null && matched is not DBNull)
                return Convert.ToInt32(matched);
        }

        await using var cmd = new SqlCommand("""
SELECT TOP 1 TeacherID
FROM dbo.Teacher
WHERE SchoolID = @SchoolID AND TeacherRegistrationID = @RegistrationID
ORDER BY TeacherID
""", con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        cmd.Parameters.Add("@RegistrationID", SqlDbType.Int).Value = session.RegistrationID;
        var value = await cmd.ExecuteScalarAsync(ct);
        return value is null or DBNull ? 0 : Convert.ToInt32(value);
    }

    public async Task<bool> IsTeacherAllowedAsync(SessionSnapshot session, CancellationToken ct)
    {
        if (session.SchoolID <= 0)
            return false;
        var teacherId = await ResolveTeacherIdAsync(session, ct);
        if (teacherId <= 0)
            return false;
        if (!await TableReadyAsync(ct))
            return false;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
SELECT 1
FROM dbo.Hybrid_Hifz_Teacher
WHERE SchoolID = @SchoolID AND TeacherID = @TeacherID
""", con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        cmd.Parameters.Add("@TeacherID", SqlDbType.Int).Value = teacherId;
        var found = await cmd.ExecuteScalarAsync(ct);
        return found is not null && found is not DBNull;
    }

    public async Task<string?> GetStudentClassNameAsync(SessionSnapshot session, int studentId, CancellationToken ct)
    {
        if (session.SchoolID <= 0 || studentId <= 0)
            return null;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
SELECT TOP 1 LTRIM(RTRIM(ISNULL(c.Class, N''))) AS ClassName
FROM dbo.StudentsClass AS sc
INNER JOIN dbo.CreateClass AS c ON c.ClassID = sc.ClassID
WHERE sc.SchoolID = @SchoolID AND sc.EducationYearID = @Year AND sc.StudentID = @StudentID
ORDER BY sc.StudentClassID DESC
""", con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        cmd.Parameters.Add("@Year", SqlDbType.Int).Value = session.EducationYearID;
        cmd.Parameters.Add("@StudentID", SqlDbType.Int).Value = studentId;
        var value = await cmd.ExecuteScalarAsync(ct);
        return value is null or DBNull ? null : Convert.ToString(value);
    }

    private int _hasClassConfigTable = -1;

    /// <summary>True when dbo.Hifz_Class_Config exists. The app works before the SQL script is applied.</summary>
    public async Task<bool> ClassConfigTableReadyAsync(CancellationToken ct)
    {
        if (_hasClassConfigTable == 1)
            return true;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("SELECT CASE WHEN OBJECT_ID(N'dbo.Hifz_Class_Config', N'U') IS NOT NULL THEN 1 ELSE 0 END", con);
        _hasClassConfigTable = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct) ?? 0);
        return _hasClassConfigTable == 1;
    }

    /// <summary>ClassIDs the school's Admin / Sub-Admin marked as Hifz classes. Empty = not configured (use the default detection).</summary>
    public async Task<HashSet<int>> GetConfiguredClassIdsAsync(int schoolId, CancellationToken ct)
    {
        var ids = new HashSet<int>();
        if (schoolId <= 0 || !await ClassConfigTableReadyAsync(ct))
            return ids;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("SELECT ClassID FROM dbo.Hifz_Class_Config WHERE SchoolID = @SchoolID", con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            ids.Add(r.GetInt32(0));
        return ids;
    }

    public async Task<HifzClassConfigDto> GetClassConfigAsync(SessionSnapshot session, CancellationToken ct)
    {
        var dto = new HifzClassConfigDto { TableReady = await ClassConfigTableReadyAsync(ct) };
        if (session.SchoolID <= 0)
            return dto;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using (var cmd = new SqlCommand("""
SELECT ClassID, LTRIM(RTRIM(ISNULL(Class, N''))) AS ClassName
FROM dbo.CreateClass
WHERE SchoolID = @SchoolID
ORDER BY ISNULL(SN, 2147483647), Class, ClassID
""", con))
        {
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                dto.Classes.Add(new HifzClassOptionDto { ClassID = r.GetInt32(0), ClassName = r.GetString(1) });
        }
        var selected = await GetConfiguredClassIdsAsync(session.SchoolID, ct);
        var known = dto.Classes.Select(c => c.ClassID).ToHashSet();
        dto.SelectedClassIDs = selected.Where(known.Contains).OrderBy(x => x).ToList();
        dto.CustomActive = dto.SelectedClassIDs.Count > 0;
        return dto;
    }

    public async Task<HifzResult> SaveClassConfigAsync(SessionSnapshot session, SaveHifzClassConfigRequest? request, CancellationToken ct)
    {
        if (session.SchoolID <= 0)
            return new HifzResult { Error = "auth.forbidden" };
        if (!await ClassConfigTableReadyAsync(ct))
            return new HifzResult { Error = "hifz.classConfigNeedsScript" };

        var want = (request?.ClassIDs ?? []).Where(id => id > 0).Distinct().ToList();
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var tx = (SqlTransaction)await con.BeginTransactionAsync(ct);
        try
        {
            var valid = new HashSet<int>();
            await using (var check = new SqlCommand("SELECT ClassID FROM dbo.CreateClass WHERE SchoolID = @SchoolID", con, tx))
            {
                check.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                await using var r = await check.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                    valid.Add(r.GetInt32(0));
            }
            if (want.Any(id => !valid.Contains(id)))
            {
                await tx.RollbackAsync(ct);
                return new HifzResult { Error = "auth.forbidden" };
            }

            await using (var del = new SqlCommand("DELETE FROM dbo.Hifz_Class_Config WHERE SchoolID = @SchoolID", con, tx))
            {
                del.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                await del.ExecuteNonQueryAsync(ct);
            }
            foreach (var id in want)
            {
                await using var ins = new SqlCommand("""
INSERT INTO dbo.Hifz_Class_Config (SchoolID, ClassID, UpdatedAtUtc, UpdatedByRegistrationID)
VALUES (@SchoolID, @ClassID, SYSUTCDATETIME(), @By)
""", con, tx);
                ins.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                ins.Parameters.Add("@ClassID", SqlDbType.Int).Value = id;
                ins.Parameters.Add("@By", SqlDbType.Int).Value = session.RegistrationID > 0 ? session.RegistrationID : DBNull.Value;
                await ins.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
            return new HifzResult { Succeeded = true, Message = "hifz.classConfigSaved" };
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    private async Task<int> GetStudentClassIdAsync(SessionSnapshot session, int studentId, CancellationToken ct)
    {
        if (session.SchoolID <= 0 || studentId <= 0)
            return 0;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
SELECT TOP 1 sc.ClassID
FROM dbo.StudentsClass AS sc
WHERE sc.SchoolID = @SchoolID AND sc.EducationYearID = @Year AND sc.StudentID = @StudentID
ORDER BY sc.StudentClassID DESC
""", con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        cmd.Parameters.Add("@Year", SqlDbType.Int).Value = session.EducationYearID;
        cmd.Parameters.Add("@StudentID", SqlDbType.Int).Value = studentId;
        var value = await cmd.ExecuteScalarAsync(ct);
        return value is null or DBNull ? 0 : Convert.ToInt32(value);
    }

    /// <summary>Student portal / progress: configured classes win; with none configured the class-name detection is used.</summary>
    public async Task<bool> IsStudentInHifzClassAsync(SessionSnapshot session, int studentId, CancellationToken ct)
    {
        var configured = await GetConfiguredClassIdsAsync(session.SchoolID, ct);
        if (configured.Count > 0)
            return configured.Contains(await GetStudentClassIdAsync(session, studentId, ct));
        var name = await GetStudentClassNameAsync(session, studentId, ct);
        return HifzFormat.IsHifzClassName(name);
    }

    /// <summary>Office (Admin / Sub-Admin / teacher) entry, opening and progress: only restricted when classes are configured.</summary>
    public async Task<bool> IsStudentAllowedForOfficeAsync(SessionSnapshot session, int studentId, CancellationToken ct)
    {
        var configured = await GetConfiguredClassIdsAsync(session.SchoolID, ct);
        if (configured.Count == 0)
            return true;
        return configured.Contains(await GetStudentClassIdAsync(session, studentId, ct));
    }

    public async Task<HifzAssignedDto> GetAssignedAsync(SessionSnapshot session, int studentId, CancellationToken ct)
    {
        var schoolOn = session.SchoolID > 0 && await IsAssignedAsync(session.SchoolID, ct);
        var dto = new HifzAssignedDto { SchoolAssigned = schoolOn, Assigned = schoolOn };
        if (!schoolOn)
            return dto;

        if (session.IsStudent)
            studentId = session.StudentID;

        if (studentId > 0)
        {
            dto.Assigned = await IsStudentInHifzClassAsync(session, studentId, ct);
            return dto;
        }

        if (session.IsTeacher)
        {
            dto.TeacherAllowed = await IsTeacherAllowedAsync(session, ct);
            dto.Assigned = dto.TeacherAllowed;
        }
        return dto;
    }

    public async Task<HifzTeacherAccessDto> GetTeachersAsync(SessionSnapshot session, CancellationToken ct)
    {
        var dto = new HifzTeacherAccessDto
        {
            SchoolAssigned = session.SchoolID > 0 && await IsAssignedAsync(session.SchoolID, ct),
            ScriptReady = await TableReadyAsync(ct)
        };
        if (session.SchoolID <= 0)
            return dto;

        var allowed = new HashSet<int>();
        if (dto.ScriptReady)
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using (var ids = new SqlCommand("SELECT TeacherID FROM dbo.Hybrid_Hifz_Teacher WHERE SchoolID = @SchoolID", con))
            {
                ids.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                await using var r = await ids.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                    allowed.Add(r.GetInt32(0));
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
                dto.Teachers.Add(new HifzTeacherDto
                {
                    TeacherID = id,
                    Name = list["Name"]?.ToString()?.Trim() ?? "",
                    Phone = list["Phone"]?.ToString()?.Trim() ?? "",
                    Designation = list["Designation"]?.ToString()?.Trim() ?? "",
                    Allowed = allowed.Contains(id)
                });
            }
        }
        return dto;
    }

    public async Task<HifzResult> SaveTeachersAsync(SessionSnapshot session, SaveHifzTeachersRequest request, CancellationToken ct)
    {
        if (!await TableReadyAsync(ct))
            return new HifzResult { Error = "hifz.teachersNeedScript" };
        if (session.SchoolID <= 0)
            return new HifzResult { Error = "auth.forbidden" };

        var want = (request.TeacherIDs ?? [])
            .Where(id => id > 0)
            .Distinct()
            .ToList();

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var tx = (SqlTransaction)await con.BeginTransactionAsync(ct);
        try
        {
            var valid = new HashSet<int>();
            await using (var check = new SqlCommand("""
SELECT t.TeacherID
FROM dbo.Teacher AS t
INNER JOIN dbo.Registration AS r ON r.SchoolID = t.SchoolID
    AND (
        r.RegistrationID = t.TeacherRegistrationID
        OR r.RegistrationID = t.RegistrationID
    )
WHERE t.SchoolID = @SchoolID
  AND r.Category = N'Teacher'
  AND r.Validation = N'Valid'
""", con, tx))
            {
                check.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                await using var r = await check.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                    valid.Add(r.GetInt32(0));
            }

            want = want.Where(valid.Contains).ToList();

            await using (var del = new SqlCommand("DELETE FROM dbo.Hybrid_Hifz_Teacher WHERE SchoolID = @SchoolID", con, tx))
            {
                del.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                await del.ExecuteNonQueryAsync(ct);
            }

            foreach (var id in want)
            {
                await using var ins = new SqlCommand("""
INSERT INTO dbo.Hybrid_Hifz_Teacher (SchoolID, TeacherID, AssignedBy, AssignedAt)
VALUES (@SchoolID, @TeacherID, @By, SYSDATETIME())
""", con, tx);
                ins.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                ins.Parameters.Add("@TeacherID", SqlDbType.Int).Value = id;
                ins.Parameters.Add("@By", SqlDbType.NVarChar, 100).Value = (session.UserName ?? "").Trim();
                await ins.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
            return new HifzResult { Succeeded = true, Message = "hifz.teachersSaved" };
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }


    public async Task<IReadOnlyList<HifzStudentPickDto>> SearchStudentsAsync(
        SessionSnapshot session, int classId, string? search, int take, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(search))
            return Array.Empty<HifzStudentPickDto>();

        var configured = await GetConfiguredClassIdsAsync(session.SchoolID, ct);
        if (configured.Count > 0 && classId > 0 && !configured.Contains(classId))
            return Array.Empty<HifzStudentPickDto>();
        var classFilter = configured.Count > 0
            ? "AND sc.ClassID IN (SELECT ClassID FROM dbo.Hifz_Class_Config WHERE SchoolID = @SchoolID)"
            : "";

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand
        {
            Connection = con,
            CommandText =
                $"""
                SELECT TOP (@Take) sc.StudentID, sc.StudentClassID, sc.ClassID,
                       LTRIM(RTRIM(ISNULL(s.ID, N''))) AS Code,
                       LTRIM(RTRIM(ISNULL(s.StudentsName, N''))) AS Name,
                       LTRIM(RTRIM(ISNULL(sc.RollNo, N''))) AS RollNo,
                       LTRIM(RTRIM(ISNULL(c.Class, N''))) AS ClassName,
                       LTRIM(RTRIM(ISNULL(sec.Section, N''))) AS Section
                FROM dbo.StudentsClass AS sc
                INNER JOIN dbo.Student AS s ON s.StudentID = sc.StudentID
                INNER JOIN dbo.CreateClass AS c ON c.ClassID = sc.ClassID
                LEFT JOIN dbo.CreateSection AS sec ON sec.SectionID = TRY_CONVERT(int, sc.SectionID)
                WHERE sc.SchoolID = @SchoolID AND sc.EducationYearID = @Year
                  AND s.Status = N'Active'
                  AND (@ClassID = 0 OR sc.ClassID = @ClassID)
                  {classFilter}
                  AND s.ID LIKE N'%' + @Q + N'%'
                ORDER BY CASE WHEN LTRIM(RTRIM(ISNULL(s.ID, N''))) = @Q THEN 0 WHEN LTRIM(RTRIM(ISNULL(s.ID, N''))) LIKE @Q + N'%' THEN 1 ELSE 2 END, ISNULL(c.SN, 0), CASE WHEN ISNUMERIC(sc.RollNo) = 1
                    THEN CAST(REPLACE(REPLACE(sc.RollNo, '$', ''), ',', '') AS INT) ELSE 0 END, Name
                """
        };
        cmd.Parameters.Add("@Take", SqlDbType.Int).Value = take <= 0 ? 80 : Math.Min(take, 200);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        cmd.Parameters.Add("@Year", SqlDbType.Int).Value = session.EducationYearID;
        cmd.Parameters.Add("@ClassID", SqlDbType.Int).Value = classId;
        cmd.Parameters.Add("@Q", SqlDbType.NVarChar, 80).Value = (search ?? "").Trim();
        var list = new List<HifzStudentPickDto>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new HifzStudentPickDto
            {
                StudentID = r.GetInt32(0),
                StudentClassID = r.GetInt32(1),
                ClassID = r.GetInt32(2),
                ID = r["Code"]?.ToString() ?? "",
                Name = r["Name"]?.ToString() ?? "",
                RollNo = r["RollNo"]?.ToString() ?? "",
                ClassName = r["ClassName"]?.ToString() ?? "",
                Section = r["Section"] is DBNull or null ? null : r["Section"].ToString()
            });
        }
        return list;
    }

    public async Task<HifzOpeningDto> GetOpeningAsync(SessionSnapshot session, int studentId, CancellationToken ct)
    {
        var dto = new HifzOpeningDto { StudentID = studentId };
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand(
            """
            SELECT OpeningID, CurrentPara, CurrentPage, CurrentLine, Notes, SetBy, SetAt
            FROM dbo.Hifz_OpeningBalance
            WHERE SchoolID = @SchoolID AND EducationYearID = @Year AND StudentID = @StudentID
            """, con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        cmd.Parameters.Add("@Year", SqlDbType.Int).Value = session.EducationYearID;
        cmd.Parameters.Add("@StudentID", SqlDbType.Int).Value = studentId;
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct))
                return dto;
            dto.OpeningID = r.GetInt32(0);
            dto.CurrentPara = r.IsDBNull(1) ? null : Convert.ToInt32(r[1]);
            dto.CurrentPage = r.IsDBNull(2) ? null : Convert.ToInt32(r[2]);
            dto.CurrentLine = r.IsDBNull(3) ? null : Convert.ToInt32(r[3]);
            dto.Notes = r.IsDBNull(4) ? null : r.GetString(4);
            dto.SetBy = r.IsDBNull(5) ? null : r.GetString(5);
            dto.SetAt = r.IsDBNull(6) ? null : ((DateTime)r[6]).ToString("yyyy-MM-dd HH:mm");
        }
        await using var paras = new SqlCommand(
            "SELECT ParaNo FROM dbo.Hifz_OpeningPara WHERE OpeningID = @Id ORDER BY ParaNo", con);
        paras.Parameters.Add("@Id", SqlDbType.Int).Value = dto.OpeningID;
        await using var pr = await paras.ExecuteReaderAsync(ct);
        while (await pr.ReadAsync(ct))
            dto.CompletedParas.Add(Convert.ToInt32(pr[0]));
        return dto;
    }

    public async Task<HifzResult> SaveOpeningAsync(SessionSnapshot session, SaveHifzOpeningRequest? request, CancellationToken ct)
    {
        if (request is null || request.StudentID <= 0)
            return new HifzResult { Error = "শিক্ষার্থী নির্বাচন করুন।" };
        if (!await StudentInSchoolAsync(session, request.StudentID, ct))
            return new HifzResult { Error = "শিক্ষার্থী পাওয়া যায়নি।" };
        var paras = (request.CompletedParas ?? [])
            .Where(p => p is >= 1 and <= 30)
            .Distinct()
            .OrderBy(p => p)
            .ToList();
        var curPara = ClampOpt(request.CurrentPara, 1, 30);
        var curPage = ClampOpt(request.CurrentPage, 1, 20);
        var curLine = ClampOpt(request.CurrentLine, 1, HifzFormat.LinesPerPage);
        if (curPara is int cp && paras.Contains(cp))
            return new HifzResult { Error = "চলমান পারা ইতিমধ্যে সম্পন্ন হিসেবে মার্ক করা যায় না।" };

        var user = (session.UserName ?? "").Trim();
        if (user.Length > 256) user = user[..256];

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var tx = (SqlTransaction)await con.BeginTransactionAsync(ct);
        try
        {
            int openingId;
            await using (var find = new SqlCommand(
                """
                SELECT OpeningID FROM dbo.Hifz_OpeningBalance
                WHERE SchoolID = @SchoolID AND EducationYearID = @Year AND StudentID = @StudentID
                """, con, tx))
            {
                find.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                find.Parameters.Add("@Year", SqlDbType.Int).Value = session.EducationYearID;
                find.Parameters.Add("@StudentID", SqlDbType.Int).Value = request.StudentID;
                var existing = await find.ExecuteScalarAsync(ct);
                if (existing is int or long or short)
                    openingId = Convert.ToInt32(existing);
                else
                    openingId = 0;
            }

            if (openingId == 0)
            {
                await using var ins = new SqlCommand(
                    """
                    INSERT INTO dbo.Hifz_OpeningBalance
                        (SchoolID, EducationYearID, StudentID, CurrentPara, CurrentPage, CurrentLine, Notes, SetBy, SetAt)
                    VALUES (@SchoolID, @Year, @StudentID, @P, @Pg, @L, @Notes, @User, SYSDATETIME());
                    SELECT CAST(SCOPE_IDENTITY() AS INT);
                    """, con, tx);
                AddOpeningParams(ins, session, request.StudentID, curPara, curPage, curLine, request.Notes, user);
                openingId = Convert.ToInt32(await ins.ExecuteScalarAsync(ct));
            }
            else
            {
                await using var upd = new SqlCommand(
                    """
                    UPDATE dbo.Hifz_OpeningBalance
                    SET CurrentPara = @P, CurrentPage = @Pg, CurrentLine = @L, Notes = @Notes,
                        UpdatedBy = @User, UpdatedAt = SYSDATETIME()
                    WHERE OpeningID = @Id
                    """, con, tx);
                upd.Parameters.Add("@Id", SqlDbType.Int).Value = openingId;
                AddOpeningParams(upd, session, request.StudentID, curPara, curPage, curLine, request.Notes, user, includeKeys: false);
                await upd.ExecuteNonQueryAsync(ct);
                await using var del = new SqlCommand("DELETE FROM dbo.Hifz_OpeningPara WHERE OpeningID = @Id", con, tx);
                del.Parameters.Add("@Id", SqlDbType.Int).Value = openingId;
                await del.ExecuteNonQueryAsync(ct);
            }

            foreach (var para in paras)
            {
                await using var add = new SqlCommand(
                    "INSERT INTO dbo.Hifz_OpeningPara (OpeningID, ParaNo) VALUES (@Id, @P)", con, tx);
                add.Parameters.Add("@Id", SqlDbType.Int).Value = openingId;
                add.Parameters.Add("@P", SqlDbType.TinyInt).Value = para;
                await add.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
            return new HifzResult { Succeeded = true, Id = openingId, Message = "সেটআপ সংরক্ষণ হয়েছে।" };
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<HifzEntryDto> GetEntryAsync(SessionSnapshot session, int studentId, DateTime date, CancellationToken ct)
    {
        var day = date.Date;
        var dto = new HifzEntryDto { StudentID = studentId, EntryDate = day };
        await FillStudentAsync(session, dto, ct);
        dto.LastSabak = await LoadLastSabakAsync(session, studentId, day, ct);
        var pos = await ComputePositionAsync(session, studentId, ct);
        var cursor = HifzFormat.CurrentCursor(pos.CoveredLines);
        dto.CurrentPara = cursor.Para;
        dto.CurrentPage = cursor.Page;
        dto.CompletedParas = pos.CompleteParas;
        dto.CompletedParaNos = pos.CoveredByPara.Where(kv => kv.Value >= HifzFormat.LinesPerPara).Select(kv => kv.Key).OrderBy(p => p).ToList();
        dto.OpeningCurrentPara = pos.OpeningCurrentPara is >= 1 and <= 30 ? pos.OpeningCurrentPara : null;
        dto.CoveredLinesByPara = pos.CoveredByPara.Where(kv => kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value);
        var prior = await ComputePositionAsync(session, studentId, ct, day);
        dto.PriorCoveredLinesByPara = prior.CoveredByPara.Where(kv => kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value);
        dto.LastAmukhtaByPara = await LoadLastAmukhtaAsync(session, studentId, day, ct);

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        int entryId;
        await using (var cmd = new SqlCommand(
            """
            SELECT HifzEntryID, Notes{reason}
            FROM dbo.Hifz_Daily_Entry
            WHERE SchoolID = @SchoolID AND StudentID = @StudentID AND EntryDate = @Date
            """.Replace("{reason}", await ReasonColumnsSql(con, null, "", ct)), con))
        {
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            cmd.Parameters.Add("@StudentID", SqlDbType.Int).Value = studentId;
            cmd.Parameters.Add("@Date", SqlDbType.Date).Value = day;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
                return dto;
            entryId = r.GetInt32(0);
            dto.HifzEntryID = entryId;
            dto.Notes = r.IsDBNull(1) ? null : r.GetString(1);
            dto.NoSabakReason = ReadReason(r, "NoSabakReason");
            dto.NoAmukhtaReason = ReadReason(r, "NoAmukhtaReason");
            dto.NoTilawatReason = ReadReason(r, "NoTilawatReason");
            dto.NoSatReason = ReadReason(r, "NoSatReason");
        }
        dto.Sabak = await LoadSabakAsync(con, null, entryId, ct);
        dto.SatSabak = await LoadSatAsync(con, entryId, ct);
        dto.Revisions = await LoadRevisionsAsync(con, entryId, ct);
        return dto;
    }

    public async Task<HifzResult> SaveEntryAsync(SessionSnapshot session, SaveHifzEntryRequest? request, CancellationToken ct)
    {
        if (request is null || request.StudentID <= 0)
            return new HifzResult { Error = "শিক্ষার্থী নির্বাচন করুন।" };
        if (!await StudentInSchoolAsync(session, request.StudentID, ct))
            return new HifzResult { Error = "শিক্ষার্থী পাওয়া যায়নি।" };
        var day = request.EntryDate == default ? DateTime.Today : request.EntryDate.Date;
        var noSabak = HifzFormat.IsNoSabakReason(request.NoSabakReason) ? request.NoSabakReason : null;
        var noAmukhta = HifzFormat.IsNoSabakReason(request.NoAmukhtaReason) ? request.NoAmukhtaReason : null;
        var noTilawat = HifzFormat.IsNoSabakReason(request.NoTilawatReason) ? request.NoTilawatReason : null;
        var noSat = HifzFormat.IsNoSabakReason(request.NoSatReason) ? request.NoSatReason : null;
        HifzSabakDto? sabak = null;
        if (noSabak is not null)
        {
            sabak = null;
        }
        else if (request.Sabak is not null)
        {
            sabak = NormalizeSabak(request.Sabak);
            if (sabak is null)
                return new HifzResult { Error = "সবকের পারা ও পৃষ্ঠা সঠিক নয়।" };
            if (sabak.TotalLines <= 0)
                return new HifzResult { Error = "অন্তত একটি পৃষ্ঠা বেছে নিন।" };
        }
        else
            return new HifzResult { Error = "সবক দিন, অথবা সবক না হলে কারণ বেছে নিন।" };

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        var noSabakCol = await HasNoSabakReasonAsync(con, null, ct);
        var noAmukhtaCol = await HasNoAmukhtaReasonAsync(con, null, ct);
        var noTilawatCol = await HasNoTilawatReasonAsync(con, null, ct);
        var noSatCol = await HasNoSatReasonAsync(con, null, ct);
        if (noSabak is not null && !noSabakCol)
            return new HifzResult { Error = "সবক না হওয়ার কারণ সেভ করতে Hifz_NoSabakReason.sql স্ক্রিপ্টটা প্রথমে চালান।" };
        if (noAmukhta is not null && !noAmukhtaCol)
            return new HifzResult { Error = "আমুখতা না হওয়ার কারণ সেভ করতে Hifz_NoSabakReason.sql স্ক্রিপ্টটা প্রথমে চালান।" };
        if (noTilawat is not null && !noTilawatCol)
            return new HifzResult { Error = "তিলাওয়াত না হওয়ার কারণ সেভ করতে Hifz_NoSabakReason.sql স্ক্রিপ্টটা প্রথমে চালান।" };
        if (noSat is not null && !noSatCol)
            return new HifzResult { Error = "সাত সবক না হওয়ার কারণ সেভ করতে Hifz_SkipReasons_Chhuti.sql স্ক্রিপ্টটা প্রথমে চালান।" };
        if ((HifzFormat.NeedsSkipReasonScript(noSabak) || HifzFormat.NeedsSkipReasonScript(noAmukhta)
                || HifzFormat.NeedsSkipReasonScript(noTilawat) || HifzFormat.NeedsSkipReasonScript(noSat))
            && !noSatCol)
            return new HifzResult { Error = "ছুটিতে বা অনুপস্থিত সেভ করতে Hifz_SkipReasons_Chhuti.sql স্ক্রিপ্টটা প্রথমে চালান।" };
        var hasPages = await HasSabakPagesAsync(con, null, ct);
        if (sabak is { Pages.Count: > 0 } && !hasPages)
            return new HifzResult { Error = "সবকের পৃষ্ঠা সেভ করতে Hifz_SabakPages.sql স্ক্রিপ্টটা প্রথমে চালান।" };
        await using var tx = (SqlTransaction)await con.BeginTransactionAsync(ct);
        try
        {
            int entryId;
            await using (var find = new SqlCommand(
                """
                SELECT HifzEntryID FROM dbo.Hifz_Daily_Entry
                WHERE SchoolID = @SchoolID AND StudentID = @StudentID AND EntryDate = @Date
                """, con, tx))
            {
                find.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                find.Parameters.Add("@StudentID", SqlDbType.Int).Value = request.StudentID;
                find.Parameters.Add("@Date", SqlDbType.Date).Value = day;
                var existing = await find.ExecuteScalarAsync(ct);
                entryId = existing is null or DBNull ? 0 : Convert.ToInt32(existing);
            }

            if (entryId == 0)
            {
                await using var ins = new SqlCommand(
                    """
                    INSERT INTO dbo.Hifz_Daily_Entry
                        (SchoolID, EducationYearID, StudentID, StudentClassID, ClassID, EntryDate, RegistrationID, Notes, InsertDate{cols})
                    VALUES (@SchoolID, @Year, @StudentID, @SC, @ClassID, @Date, @Reg, @Notes, SYSDATETIME(){vals});
                    SELECT CAST(SCOPE_IDENTITY() AS INT);
                    """.Replace("{cols}", ReasonWriteCols(noSabakCol, noAmukhtaCol, noTilawatCol, noSatCol))
                      .Replace("{vals}", ReasonWriteVals(noSabakCol, noAmukhtaCol, noTilawatCol, noSatCol)), con, tx);
                AddEntryParams(ins, session, request, day, noSabak, noAmukhta, noTilawat, noSat, noSabakCol, noAmukhtaCol, noTilawatCol, noSatCol);
                entryId = Convert.ToInt32(await ins.ExecuteScalarAsync(ct));
            }
            else
            {
                await using var upd = new SqlCommand(
                    """
                    UPDATE dbo.Hifz_Daily_Entry
                    SET StudentClassID = @SC, ClassID = @ClassID, Notes = @Notes, UpdatedAt = SYSDATETIME(){reason}
                    WHERE HifzEntryID = @Id
                    """.Replace("{reason}", ReasonWriteSets(noSabakCol, noAmukhtaCol, noTilawatCol, noSatCol)), con, tx);
                upd.Parameters.Add("@Id", SqlDbType.Int).Value = entryId;
                upd.Parameters.Add("@SC", SqlDbType.Int).Value = request.StudentClassID > 0 ? request.StudentClassID : DBNull.Value;
                upd.Parameters.Add("@ClassID", SqlDbType.Int).Value = request.ClassID > 0 ? request.ClassID : DBNull.Value;
                upd.Parameters.Add("@Notes", SqlDbType.NVarChar, 500).Value = (object?)EmptyToNull(request.Notes) ?? DBNull.Value;
                AddReasonParams(upd, noSabak, noAmukhta, noTilawat, noSat, noSabakCol, noAmukhtaCol, noTilawatCol, noSatCol);
                await upd.ExecuteNonQueryAsync(ct);
                await using var wipe = new SqlCommand(
                    (hasPages
                        ? """
                    DELETE FROM dbo.Hifz_Sabak_Page WHERE SabakID IN (SELECT SabakID FROM dbo.Hifz_Sabak WHERE HifzEntryID = @Id);
                    """
                        : "") + """
                    DELETE FROM dbo.Hifz_SatSabak_Page WHERE SatSabakID IN (SELECT SatSabakID FROM dbo.Hifz_SatSabak WHERE HifzEntryID = @Id);
                    DELETE FROM dbo.Hifz_SatSabak WHERE HifzEntryID = @Id;
                    DELETE FROM dbo.Hifz_Sabak WHERE HifzEntryID = @Id;
                    DELETE FROM dbo.Hifz_ParaRevision WHERE HifzEntryID = @Id;
                    """, con, tx);
                wipe.Parameters.Add("@Id", SqlDbType.Int).Value = entryId;
                await wipe.ExecuteNonQueryAsync(ct);
            }

            if (sabak is not null)
            {
                await using var insSabak = new SqlCommand(
                    """
                    INSERT INTO dbo.Hifz_Sabak
                        (HifzEntryID, StartPara, StartPage, StartLine, EndPara, EndPage, EndLine, TotalLines, Quality)
                    VALUES (@Id, @SP, @SPg, @SL, @EP, @EPg, @EL, @Lines, @Q);
                    SELECT CAST(SCOPE_IDENTITY() AS INT);
                    """, con, tx);
                insSabak.Parameters.Add("@Id", SqlDbType.Int).Value = entryId;
                insSabak.Parameters.Add("@SP", SqlDbType.TinyInt).Value = sabak.StartPara;
                insSabak.Parameters.Add("@SPg", SqlDbType.TinyInt).Value = sabak.StartPage;
                insSabak.Parameters.Add("@SL", SqlDbType.TinyInt).Value = sabak.StartLine;
                insSabak.Parameters.Add("@EP", SqlDbType.TinyInt).Value = sabak.EndPara;
                insSabak.Parameters.Add("@EPg", SqlDbType.TinyInt).Value = sabak.EndPage;
                insSabak.Parameters.Add("@EL", SqlDbType.TinyInt).Value = sabak.EndLine;
                insSabak.Parameters.Add("@Lines", SqlDbType.Int).Value = sabak.TotalLines;
                insSabak.Parameters.Add("@Q", SqlDbType.NVarChar, 20).Value = sabak.Quality;
                var sabakId = Convert.ToInt32(await insSabak.ExecuteScalarAsync(ct));
                if (hasPages)
                {
                    foreach (var page in sabak.Pages)
                    {
                        await using var pg = new SqlCommand(
                            "INSERT INTO dbo.Hifz_Sabak_Page (SabakID, PageNo, Portion) VALUES (@Id, @P, @Po)", con, tx);
                        pg.Parameters.Add("@Id", SqlDbType.Int).Value = sabakId;
                        pg.Parameters.Add("@P", SqlDbType.TinyInt).Value = page.PageNo;
                        pg.Parameters.Add("@Po", SqlDbType.NVarChar, 20).Value = page.Portion;
                        await pg.ExecuteNonQueryAsync(ct);
                    }
                }
            }

            if (noSat is null && request.SatSabak is { ParaNo: >= 1 and <= 30 } sat)
            {
                var pages = (sat.Pages ?? []).Where(p => p is >= 1 and <= 20).Distinct().OrderBy(p => p).ToList();
                var quality = HifzFormat.IsQuality(sat.Quality) ? sat.Quality : "Uttam";
                await using var sh = new SqlCommand(
                    """
                    INSERT INTO dbo.Hifz_SatSabak (HifzEntryID, ParaNo, Quality) VALUES (@Id, @P, @Q);
                    SELECT CAST(SCOPE_IDENTITY() AS INT);
                    """, con, tx);
                sh.Parameters.Add("@Id", SqlDbType.Int).Value = entryId;
                sh.Parameters.Add("@P", SqlDbType.TinyInt).Value = sat.ParaNo;
                sh.Parameters.Add("@Q", SqlDbType.NVarChar, 20).Value = quality;
                var satId = Convert.ToInt32(await sh.ExecuteScalarAsync(ct));
                foreach (var page in pages)
                {
                    await using var pg = new SqlCommand(
                        "INSERT INTO dbo.Hifz_SatSabak_Page (SatSabakID, PageNo) VALUES (@Id, @P)", con, tx);
                    pg.Parameters.Add("@Id", SqlDbType.Int).Value = satId;
                    pg.Parameters.Add("@P", SqlDbType.TinyInt).Value = page;
                    await pg.ExecuteNonQueryAsync(ct);
                }
            }

            foreach (var rev in request.Revisions ?? [])
            {
                if (rev.Kind is not ("Amukhta" or "Tilawat" or "Sabina")) continue;
                if (rev.Kind == "Amukhta" && noAmukhta is not null) continue;
                if (rev.Kind == "Tilawat" && noTilawat is not null) continue;
                if (rev.ParaNo is < 1 or > 30) continue;
                var portion = rev.Portion is "FirstHalf" or "SecondHalf" ? rev.Portion : "Full";
                await using var rv = new SqlCommand(
                    """
                    INSERT INTO dbo.Hifz_ParaRevision (HifzEntryID, Kind, ParaNo, Portion)
                    VALUES (@Id, @K, @P, @Po)
                    """, con, tx);
                rv.Parameters.Add("@Id", SqlDbType.Int).Value = entryId;
                rv.Parameters.Add("@K", SqlDbType.NVarChar, 20).Value = rev.Kind;
                rv.Parameters.Add("@P", SqlDbType.TinyInt).Value = rev.ParaNo;
                rv.Parameters.Add("@Po", SqlDbType.NVarChar, 20).Value = portion;
                await rv.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
            return new HifzResult { Succeeded = true, Id = entryId, Message = "রিপোর্ট সংরক্ষণ হয়েছে।" };
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<HifzProgressDto> GetProgressAsync(
        SessionSnapshot session, int studentId, int year, int month, DateTime? from, DateTime? to, bool bangla, CancellationToken ct)
    {
        var today = DateTime.Today;
        var range = ResolveProgressRange(from, to, year, month, today);
        var start = range.From;
        var end = range.To.AddDays(1);
        var dto = new HifzProgressDto
        {
            Assigned = true,
            StudentID = studentId,
            Year = start.Year,
            Month = start.Month,
            FromDate = start,
            ToDate = range.To,
            RangeText = HifzFormat.FormatDayRange(start, range.To, bangla)
        };
        var who = new HifzEntryDto { StudentID = studentId };
        await FillStudentAsync(session, who, ct);
        if (string.IsNullOrEmpty(who.StudentName) && string.IsNullOrEmpty(who.StudentCode))
            return dto;
        dto.Found = true;
        dto.StudentName = who.StudentName;
        dto.StudentCode = who.StudentCode;
        dto.ClassName = who.ClassName;
        dto.RollNo = who.RollNo;

        var pos = await ComputePositionAsync(session, studentId, ct);
        dto.CoveredLines = pos.CoveredLines;
        dto.CompleteParas = pos.CompleteParas;
        dto.CompletionPercent = (int)Math.Round(pos.CoveredLines * 100.0 / HifzFormat.TotalLines);
        dto.CoveredText = HifzFormat.FormatParaPageLine(pos.CoveredLines, bangla);
        dto.CoveredLinesText = HifzFormat.FormatLinesCount(pos.CoveredLines, bangla);
        var cursor = HifzFormat.CurrentCursor(pos.CoveredLines);
        dto.CurrentPara = cursor.Para;
        dto.CurrentPage = cursor.Page;
        dto.CurrentLine = cursor.Line;

        var openingParas = pos.OpeningParas;
        var sabakParas = pos.SabakCompletedParas;
        dto.OpeningSummary = openingParas.Count == 0
            ? (bangla ? "সেটআপ নেই" : "No opening setup")
            : (bangla ? "সেটআপ " : "Setup ") + openingParas.Count + (bangla ? " পারা (" : " para (") + FormatParaList(openingParas, bangla) + ")";
        var added = sabakParas.Except(openingParas).OrderBy(p => p).ToList();
        dto.SabakAddedSummary = added.Count == 0
            ? (bangla ? "পরে সবকে নতুন পারা নেই" : "No extra para from sabak")
            : (bangla ? "পরে সবকে " : "Later sabak ") + added.Count + (bangla ? " পারা (" : " para (") + FormatParaList(added, bangla) + ")";

        var dayCount = (range.To - start).Days + 1;
        var daily = new HifzDayPointDto[dayCount];
        for (var i = 0; i < dayCount; i++)
            daily[i] = new HifzDayPointDto { Date = start.AddDays(i) };
        HifzDayPointDto? Slot(DateTime day)
        {
            var i = (day.Date - start).Days;
            return i >= 0 && i < daily.Length ? daily[i] : null;
        }

        var sabakRange = new Dictionary<int, (HifzDayPointDto Slot, HifzSabakDto Sabak)>();
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using (var cmd = new SqlCommand(
            """
            SELECT e.HifzEntryID, e.EntryDate, ISNULL(s.TotalLines, 0) AS Lines, s.SabakID,
                   s.StartPara, s.StartPage, s.StartLine, s.EndPara, s.EndPage, s.EndLine,
                   sat.ParaNo, sat.Quality, e.Notes{reason}
            FROM dbo.Hifz_Daily_Entry AS e
            LEFT JOIN dbo.Hifz_Sabak AS s ON s.HifzEntryID = e.HifzEntryID
            LEFT JOIN dbo.Hifz_SatSabak AS sat ON sat.HifzEntryID = e.HifzEntryID
            WHERE e.SchoolID = @SchoolID AND e.StudentID = @StudentID
              AND e.EntryDate >= @From AND e.EntryDate < @To
            """.Replace("{reason}", await ReasonColumnsSql(con, null, "e", ct)), con))
        {
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            cmd.Parameters.Add("@StudentID", SqlDbType.Int).Value = studentId;
            cmd.Parameters.Add("@From", SqlDbType.Date).Value = start;
            cmd.Parameters.Add("@To", SqlDbType.Date).Value = end;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var slot = Slot(((DateTime)r["EntryDate"]).Date);
                if (slot is null) continue;
                slot.SabakLines = Convert.ToInt32(r["Lines"]);
                if (!r.IsDBNull(r.GetOrdinal("SabakID")))
                    sabakRange[Convert.ToInt32(r["SabakID"])] = (slot, RangeSabak(r));
                if (!r.IsDBNull(r.GetOrdinal("Quality")))
                    slot.SatQuality = r["Quality"]?.ToString();
                ApplyReasons(r, slot);
                slot.Notes = ReadReason(r, "Notes");
            }
        }

        await RecountSabakLinesAsync(con, sabakRange, ct);

        await using (var pages = new SqlCommand(
            """
            SELECT e.EntryDate, COUNT(*) AS Pages
            FROM dbo.Hifz_Daily_Entry AS e
            INNER JOIN dbo.Hifz_SatSabak AS sat ON sat.HifzEntryID = e.HifzEntryID
            INNER JOIN dbo.Hifz_SatSabak_Page AS p ON p.SatSabakID = sat.SatSabakID
            WHERE e.SchoolID = @SchoolID AND e.StudentID = @StudentID
              AND e.EntryDate >= @From AND e.EntryDate < @To
            GROUP BY e.EntryDate
            """, con))
        {
            pages.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            pages.Parameters.Add("@StudentID", SqlDbType.Int).Value = studentId;
            pages.Parameters.Add("@From", SqlDbType.Date).Value = start;
            pages.Parameters.Add("@To", SqlDbType.Date).Value = end;
            await using var r = await pages.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var slot = Slot(((DateTime)r[0]).Date);
                if (slot is not null)
                    slot.SatPages = Convert.ToInt32(r[1]);
            }
        }

        await using (var am = new SqlCommand(
            """
            SELECT e.EntryDate, rv.Kind, rv.Portion
            FROM dbo.Hifz_Daily_Entry AS e
            INNER JOIN dbo.Hifz_ParaRevision AS rv ON rv.HifzEntryID = e.HifzEntryID
            WHERE e.SchoolID = @SchoolID AND e.StudentID = @StudentID
              AND e.EntryDate >= @From AND e.EntryDate < @To AND rv.Kind IN (N'Amukhta', N'Tilawat')
            """, con))
        {
            am.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            am.Parameters.Add("@StudentID", SqlDbType.Int).Value = studentId;
            am.Parameters.Add("@From", SqlDbType.Date).Value = start;
            am.Parameters.Add("@To", SqlDbType.Date).Value = end;
            await using var r = await am.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var slot = Slot(((DateTime)r[0]).Date);
                if (slot is null) continue;
                var add = r[2]?.ToString() is "FirstHalf" or "SecondHalf" ? 0.5 : 1;
                if (r[1]?.ToString() == "Tilawat")
                    slot.TilawatParas += add;
                else
                    slot.AmukhtaParas += add;
            }
        }

        dto.Daily = daily.ToList();
        var sabinaByDate = await LoadSabinaByDateAsync(session, studentId, start, end, con, ct);
        dto.MonthSabakLines = daily.Sum(d => d.SabakLines);
        dto.MonthEntryDays = daily.Count(d =>
            d.SabakLines > 0 || d.SatPages > 0 || d.AmukhtaParas > 0 || d.TilawatParas > 0
            || !string.IsNullOrWhiteSpace(d.NoSabakReason) || !string.IsNullOrWhiteSpace(d.NoAmukhtaReason)
            || !string.IsNullOrWhiteSpace(d.NoTilawatReason) || !string.IsNullOrWhiteSpace(d.NoSatReason)
            || sabinaByDate.ContainsKey(d.Date));
        dto.MonthSabakText = HifzFormat.FormatParaPageLine(dto.MonthSabakLines, bangla);
        dto.MonthSabakLinesText = HifzFormat.FormatLinesCount(dto.MonthSabakLines, bangla);
        var avg = dto.MonthEntryDays > 0 ? (int)Math.Round(dto.MonthSabakLines / (double)dto.MonthEntryDays) : 0;
        dto.MonthAverageText = HifzFormat.FormatParaPageLine(avg, bangla);
        dto.MonthAmukhtaParas = daily.Sum(d => d.AmukhtaParas);
        dto.UttamDays = daily.Count(d => string.IsNullOrWhiteSpace(d.NoSatReason) && d.SatQuality == "Uttam");
        dto.MadhyamDays = daily.Count(d => string.IsNullOrWhiteSpace(d.NoSatReason) && d.SatQuality == "Madhyam");
        dto.PunorabrittiDays = daily.Count(d => string.IsNullOrWhiteSpace(d.NoSatReason) && d.SatQuality == "Punorabritti");

        var weeks = new List<HifzWeekPointDto>();
        for (var i = 0; i < daily.Length; i += 7)
        {
            var slice = daily.Skip(i).Take(7).ToArray();
            var label = HifzFormat.FormatDayRange(slice[0].Date, slice[^1].Date, bangla);
            weeks.Add(new HifzWeekPointDto { Label = label, AmukhtaParas = slice.Sum(x => x.AmukhtaParas) });
        }
        dto.WeeklyAmukhta = weeks;

        dto.LastDays = daily
            .Select(d => new HifzDayRowDto
            {
                Date = d.Date,
                Weekday = Weekday(d.Date, bangla),
                SabakLines = d.SabakLines,
                NoSabakReason = d.NoSabakReason,
                SabakText = !string.IsNullOrWhiteSpace(d.NoSabakReason)
                    ? HifzFormat.NoSabakLabel(d.NoSabakReason, bangla)
                    : HifzFormat.FormatParaPageLine(d.SabakLines, bangla, bangla ? "—" : "—"),
                SatPages = d.SatPages,
                SatQuality = d.SatQuality,
                NoSatReason = d.NoSatReason,
                AmukhtaParas = d.AmukhtaParas,
                NoAmukhtaReason = d.NoAmukhtaReason,
                AmukhtaText = HifzFormat.FormatRevisionAmount(d.AmukhtaParas, d.NoAmukhtaReason, bangla),
                TilawatParas = d.TilawatParas,
                NoTilawatReason = d.NoTilawatReason,
                TilawatText = HifzFormat.FormatRevisionAmount(d.TilawatParas, d.NoTilawatReason, bangla),
                SabinaText = HifzFormat.FormatParaList(sabinaByDate.GetValueOrDefault(d.Date), bangla),
                Notes = d.Notes
            })
            .ToList();

        dto.Paras = Enumerable.Range(1, 30).Select(p =>
        {
            var covered = pos.CoveredByPara.GetValueOrDefault(p);
            var status = "Remaining";
            var source = "";
            if (covered >= HifzFormat.LinesPerPara)
            {
                status = "Complete";
                var fromOpen = openingParas.Contains(p);
                var fromSabak = sabakParas.Contains(p);
                source = fromOpen && fromSabak ? "Both" : fromOpen ? "Opening" : "Sabak";
            }
            else if (covered > 0 || (pos.OpeningCurrentPara == p))
            {
                status = "InProgress";
                source = openingParas.Contains(p) ? "Opening" : "Sabak";
            }
            return new HifzParaStatusDto
            {
                ParaNo = p,
                Status = status,
                Source = source,
                CoveredLines = covered
            };
        }).ToList();

        return dto;
    }

    private async Task<List<HifzDayPointDto>> LoadDayRowsOutsideAsync(
        SessionSnapshot session, int studentId, DateTime from, DateTime monthStart, DateTime monthEnd,
        SqlConnection con, CancellationToken ct)
    {
        var extraRange = new Dictionary<int, (HifzDayPointDto Slot, HifzSabakDto Sabak)>();
        if (from >= monthStart)
            return [];
        var extra = new List<HifzDayPointDto>();
        await using var cmd = new SqlCommand(
            """
            SELECT e.HifzEntryID, e.EntryDate, ISNULL(s.TotalLines, 0) AS Lines, s.SabakID,
                   s.StartPara, s.StartPage, s.StartLine, s.EndPara, s.EndPage, s.EndLine, sat.Quality, e.Notes,
                   (SELECT COUNT(*) FROM dbo.Hifz_SatSabak_Page AS p
                    INNER JOIN dbo.Hifz_SatSabak AS x ON x.SatSabakID = p.SatSabakID
                    WHERE x.HifzEntryID = e.HifzEntryID) AS Pages,
                   (SELECT SUM(CASE WHEN rv.Portion IN (N'FirstHalf', N'SecondHalf') THEN 0.5 ELSE 1 END)
                    FROM dbo.Hifz_ParaRevision AS rv
                    WHERE rv.HifzEntryID = e.HifzEntryID AND rv.Kind = N'Amukhta') AS Amukhta,
                   (SELECT SUM(CASE WHEN rv.Portion IN (N'FirstHalf', N'SecondHalf') THEN 0.5 ELSE 1 END)
                    FROM dbo.Hifz_ParaRevision AS rv
                    WHERE rv.HifzEntryID = e.HifzEntryID AND rv.Kind = N'Tilawat') AS Tilawat{reason}
            FROM dbo.Hifz_Daily_Entry AS e
            LEFT JOIN dbo.Hifz_Sabak AS s ON s.HifzEntryID = e.HifzEntryID
            LEFT JOIN dbo.Hifz_SatSabak AS sat ON sat.HifzEntryID = e.HifzEntryID
            WHERE e.SchoolID = @SchoolID AND e.StudentID = @StudentID
              AND e.EntryDate >= @From AND e.EntryDate < @MonthStart
            """.Replace("{reason}", await ReasonColumnsSql(con, null, "e", ct)), con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        cmd.Parameters.Add("@StudentID", SqlDbType.Int).Value = studentId;
        cmd.Parameters.Add("@From", SqlDbType.Date).Value = from.Date;
        cmd.Parameters.Add("@MonthStart", SqlDbType.Date).Value = monthStart;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var point = new HifzDayPointDto
            {
                Date = ((DateTime)r["EntryDate"]).Date,
                SabakLines = Convert.ToInt32(r["Lines"]),
                SatQuality = r["Quality"] is DBNull ? null : r["Quality"]?.ToString(),
                SatPages = r["Pages"] is DBNull ? 0 : Convert.ToInt32(r["Pages"]),
                AmukhtaParas = r["Amukhta"] is DBNull ? 0 : Convert.ToDouble(r["Amukhta"]),
                TilawatParas = SafeOrdinal(r, "Tilawat") is var to and >= 0 && !r.IsDBNull(to) ? Convert.ToDouble(r[to]) : 0
            };
            extra.Add(point);
            if (!r.IsDBNull(r.GetOrdinal("SabakID")))
                extraRange[Convert.ToInt32(r["SabakID"])] = (point, RangeSabak(r));
            ApplyReasons(r, extra[^1]);
            extra[^1].Notes = ReadReason(r, "Notes");
        }
        await RecountSabakLinesAsync(con, extraRange, ct);
        return extra;
    }


    private static (DateTime From, DateTime To) ResolveProgressRange(
        DateTime? from, DateTime? to, int year, int month, DateTime today)
    {
        DateTime a, b;
        if (from is not null || to is not null)
        {
            a = (from ?? to ?? today).Date;
            b = (to ?? from ?? today).Date;
        }
        else if (year >= 2000 && month is >= 1 and <= 12)
        {
            a = new DateTime(year, month, 1);
            b = a.AddMonths(1).AddDays(-1);
        }
        else
        {
            b = today.Date;
            a = b.AddDays(-6);
        }
        return HifzFormat.ClampProgressRange(a, b);
    }

    private static async Task<Dictionary<DateTime, List<int>>> LoadSabinaByDateAsync(
        SessionSnapshot session, int studentId, DateTime from, DateTime toExclusive,
        SqlConnection con, CancellationToken ct)
    {
        var map = new Dictionary<DateTime, List<int>>();
        await using var cmd = new SqlCommand(
            """
            SELECT e.EntryDate, rv.ParaNo
            FROM dbo.Hifz_Daily_Entry AS e
            INNER JOIN dbo.Hifz_ParaRevision AS rv ON rv.HifzEntryID = e.HifzEntryID
            WHERE e.SchoolID = @SchoolID AND e.StudentID = @StudentID
              AND e.EntryDate >= @From AND e.EntryDate < @To
              AND rv.Kind = N'Sabina' AND rv.ParaNo BETWEEN 1 AND 30
            ORDER BY e.EntryDate, rv.ParaNo
            """, con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        cmd.Parameters.Add("@StudentID", SqlDbType.Int).Value = studentId;
        cmd.Parameters.Add("@From", SqlDbType.Date).Value = from.Date;
        cmd.Parameters.Add("@To", SqlDbType.Date).Value = toExclusive.Date;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var day = ((DateTime)r["EntryDate"]).Date;
            if (!map.TryGetValue(day, out var list))
                map[day] = list = [];
            var para = Convert.ToInt32(r["ParaNo"]);
            if (!list.Contains(para))
                list.Add(para);
        }
        return map;
    }

    private sealed class Position
    {
        public int CoveredLines;
        public int CompleteParas;
        public int Para;
        public int Page;
        public int Line;
        public int OpeningCurrentPara;
        public Dictionary<int, int> CoveredByPara { get; } = new();
        public List<int> OpeningParas { get; } = [];
        public HashSet<int> SabakCompletedParas { get; } = [];
    }

    /// <summary>Position of a student. With <paramref name="before"/>, only sabak entered before that date counts (the opening setup always counts).</summary>
    private async Task<Position> ComputePositionAsync(SessionSnapshot session, int studentId, CancellationToken ct, DateTime? before = null)
    {
        var pos = new Position();
        var covered = new int[31];
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using (var cmd = new SqlCommand(
            """
            SELECT b.OpeningID, b.CurrentPara, b.CurrentPage, b.CurrentLine
            FROM dbo.Hifz_OpeningBalance AS b
            WHERE b.SchoolID = @SchoolID AND b.EducationYearID = @Year AND b.StudentID = @StudentID
            """, con))
        {
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            cmd.Parameters.Add("@Year", SqlDbType.Int).Value = session.EducationYearID;
            cmd.Parameters.Add("@StudentID", SqlDbType.Int).Value = studentId;
            int openingId = 0;
            int? curP = null, curPg = null, curL = null;
            await using (var r = await cmd.ExecuteReaderAsync(ct))
            {
                if (await r.ReadAsync(ct))
                {
                    openingId = r.GetInt32(0);
                    curP = r.IsDBNull(1) ? null : Convert.ToInt32(r[1]);
                    curPg = r.IsDBNull(2) ? null : Convert.ToInt32(r[2]);
                    curL = r.IsDBNull(3) ? null : Convert.ToInt32(r[3]);
                }
            }
            if (openingId > 0)
            {
                await using var pcmd = new SqlCommand(
                    "SELECT ParaNo FROM dbo.Hifz_OpeningPara WHERE OpeningID = @Id", con);
                pcmd.Parameters.Add("@Id", SqlDbType.Int).Value = openingId;
                await using var pr = await pcmd.ExecuteReaderAsync(ct);
                while (await pr.ReadAsync(ct))
                {
                    var p = Convert.ToInt32(pr[0]);
                    covered[p] = HifzFormat.LinesPerPara;
                    pos.OpeningParas.Add(p);
                }
                if (curP is >= 1 and <= 30)
                {
                    pos.OpeningCurrentPara = curP.Value;
                    var rawLine = curL ?? 1;
                    // Values saved with 20 lines per page: 10 = end of the first half, 20 = full page.
                    var mappedLine = rawLine == 10 ? HifzFormat.LinesPerHalfPage : rawLine >= HifzFormat.LinesPerPage ? HifzFormat.LinesPerPage : rawLine;
                    var lines = (Math.Clamp(curPg ?? 1, 1, 20) - 1) * HifzFormat.LinesPerPage + mappedLine;
                    if (lines > covered[curP.Value])
                        covered[curP.Value] = lines;
                }
            }
        }

        var hasPages = await HasSabakPagesAsync(con, null, ct);
        var sabakRows = new List<(int Id, int Sp, int SPg, int SL, int Ep, int EPg, int EL)>();
        await using (var sab = new SqlCommand(
            """
            SELECT s.SabakID, s.StartPara, s.StartPage, s.StartLine, s.EndPara, s.EndPage, s.EndLine
            FROM dbo.Hifz_Daily_Entry AS e
            INNER JOIN dbo.Hifz_Sabak AS s ON s.HifzEntryID = e.HifzEntryID
            WHERE e.SchoolID = @SchoolID AND e.StudentID = @StudentID{before}
            """.Replace("{before}", before is null ? "" : " AND e.EntryDate < @Before"), con))
        {
            sab.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            sab.Parameters.Add("@StudentID", SqlDbType.Int).Value = studentId;
            if (before is DateTime b0)
                sab.Parameters.Add("@Before", SqlDbType.Date).Value = b0.Date;
            await using var r = await sab.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                sabakRows.Add((
                    Convert.ToInt32(r[0]),
                    Convert.ToInt32(r[1]),
                    Convert.ToInt32(r[2]),
                    Convert.ToInt32(r[3]),
                    Convert.ToInt32(r[4]),
                    Convert.ToInt32(r[5]),
                    Convert.ToInt32(r[6])));
            }
        }

        var pagesBySabak = new Dictionary<int, List<(int Page, string Portion)>>();
        if (hasPages && sabakRows.Count > 0)
        {
            var ids = string.Join(",", sabakRows.Select(x => x.Id));
            await using var pc = new SqlCommand(
                "SELECT SabakID, PageNo, Portion FROM dbo.Hifz_Sabak_Page WHERE SabakID IN (" + ids + ")", con);
            await using var pr = await pc.ExecuteReaderAsync(ct);
            while (await pr.ReadAsync(ct))
            {
                var id = Convert.ToInt32(pr[0]);
                if (!pagesBySabak.TryGetValue(id, out var list))
                {
                    list = [];
                    pagesBySabak[id] = list;
                }
                list.Add((Convert.ToInt32(pr[1]), pr[2]?.ToString() ?? "Full"));
            }
        }

        foreach (var row in sabakRows)
        {
            if (pagesBySabak.TryGetValue(row.Id, out var pgs) && pgs.Count > 0)
            {
                var para = row.Sp is >= 1 and <= 30 ? row.Sp : row.Ep;
                foreach (var (page, portion) in pgs)
                {
                    if (page is < 1 or > 20 || para is < 1 or > 30)
                        continue;
                    var endLines = (page - 1) * HifzFormat.LinesPerPage + (portion == "FirstHalf" ? HifzFormat.LinesPerHalfPage : HifzFormat.LinesPerPage);
                    if (endLines > covered[para])
                        covered[para] = Math.Min(endLines, HifzFormat.LinesPerPara);
                    if (covered[para] >= HifzFormat.LinesPerPara)
                        pos.SabakCompletedParas.Add(para);
                }
                continue;
            }

            var sp = row.Sp;
            var sPg = row.SPg;
            var sL = row.SL;
            var ep = row.Ep;
            var ePg = row.EPg;
            var eL = row.EL;
            for (var p = sp; p <= ep && p <= 30; p++)
            {
                int endLines;
                if (p < ep)
                    endLines = HifzFormat.LinesPerPara;
                else
                    endLines = (ePg - 1) * HifzFormat.LinesPerPage + Math.Clamp(eL, 1, HifzFormat.LinesPerPage);
                if (p == sp && p == ep)
                    endLines = Math.Max(endLines, (ePg - 1) * HifzFormat.LinesPerPage + Math.Clamp(eL, 1, HifzFormat.LinesPerPage));
                if (endLines > covered[p])
                    covered[p] = Math.Min(endLines, HifzFormat.LinesPerPara);
                if (covered[p] >= HifzFormat.LinesPerPara)
                    pos.SabakCompletedParas.Add(p);
            }
        }

        var total = 0;
        var complete = 0;
        for (var p = 1; p <= 30; p++)
        {
            var c = Math.Clamp(covered[p], 0, HifzFormat.LinesPerPara);
            pos.CoveredByPara[p] = c;
            total += c;
            if (c >= HifzFormat.LinesPerPara)
                complete++;
        }
        pos.CoveredLines = total;
        pos.CompleteParas = complete;
        var broken = HifzFormat.FromAbsolute(total);
        pos.Para = broken.Para;
        pos.Page = broken.Page;
        pos.Line = broken.Line;
        return pos;
    }

    private async Task<HashSet<int>> WeakParasAsync(SessionSnapshot session, int studentId, SqlConnection con, CancellationToken ct)
    {
        var weak = new HashSet<int>();
        await using var cmd = new SqlCommand(
            """
            SELECT sat.ParaNo, SUM(CASE WHEN sat.Quality = N'Punorabritti' THEN 1 ELSE 0 END) AS Bad
            FROM dbo.Hifz_Daily_Entry AS e
            INNER JOIN dbo.Hifz_SatSabak AS sat ON sat.HifzEntryID = e.HifzEntryID
            WHERE e.SchoolID = @SchoolID AND e.StudentID = @StudentID
              AND e.EntryDate >= DATEADD(DAY, -60, CAST(SYSDATETIME() AS DATE))
            GROUP BY sat.ParaNo
            HAVING SUM(CASE WHEN sat.Quality = N'Punorabritti' THEN 1 ELSE 0 END) >= 2
            """, con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        cmd.Parameters.Add("@StudentID", SqlDbType.Int).Value = studentId;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            weak.Add(Convert.ToInt32(r[0]));
        return weak;
    }

    private async Task FillStudentAsync(SessionSnapshot session, HifzEntryDto dto, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand(
            """
            SELECT TOP (1) LTRIM(RTRIM(ISNULL(s.StudentsName, N''))), LTRIM(RTRIM(ISNULL(s.ID, N''))),
                   LTRIM(RTRIM(ISNULL(c.Class, N''))), LTRIM(RTRIM(ISNULL(sc.RollNo, N''))),
                   sc.StudentClassID, sc.ClassID
            FROM dbo.StudentsClass AS sc
            INNER JOIN dbo.Student AS s ON s.StudentID = sc.StudentID
            INNER JOIN dbo.CreateClass AS c ON c.ClassID = sc.ClassID
            WHERE sc.SchoolID = @SchoolID AND sc.EducationYearID = @Year AND sc.StudentID = @StudentID
            """, con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        cmd.Parameters.Add("@Year", SqlDbType.Int).Value = session.EducationYearID;
        cmd.Parameters.Add("@StudentID", SqlDbType.Int).Value = dto.StudentID;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
            return;
        dto.StudentName = r.GetString(0);
        dto.StudentCode = r.GetString(1);
        dto.ClassName = r.GetString(2);
        dto.RollNo = r.GetString(3);
    }

    private sealed class DailyEntryRec
    {
        public int EntryId;
        public int StudentId;
        public int Reg;
        public string? NoSabak, NoAmukhta, NoTilawat, NoSat;
        public HifzSabakDto? Sabak;
        public int SatPara;
        public string SatQuality = "";
        public bool HasSat;
        public List<int> SatPages = [];
        public List<HifzRevisionDto> Revisions = [];
    }

    /// <summary>
    /// Read-only: every active student of a class (optionally one section/shift/group) with what was entered on one day
    /// and who saved the entry. The teacher is Hifz_Daily_Entry.RegistrationID, the person who first saved that
    /// student's entry for the day (later edits keep it); the table stores no per-field teacher or updater.
    /// </summary>
    public async Task<HifzDailyReportDto> GetDailyReportAsync(
        SessionSnapshot session, int classId, int sectionId, int shiftId, int groupId, DateTime date, bool bangla, CancellationToken ct)
    {
        var day = date.Date;
        var dto = new HifzDailyReportDto
        {
            Date = day,
            Weekday = Weekday(day, bangla),
            ClassID = classId,
            SectionID = sectionId,
            ShiftID = shiftId,
            GroupID = groupId
        };
        if (session.SchoolID <= 0 || classId < 0)
            return dto;
        var hifzClasses = await GetConfiguredClassIdsAsync(session.SchoolID, ct);
        // classId 0 = every class chosen in «হিফজ ক্লাস নির্ধারণ» together.
        List<int> classFilter;
        if (classId == 0)
        {
            if (hifzClasses.Count == 0)
                return dto;
            classFilter = hifzClasses.OrderBy(x => x).ToList();
        }
        else
        {
            if (hifzClasses.Count > 0 && !hifzClasses.Contains(classId))
                return dto;
            classFilter = [classId];
        }

        await using var con = _connections.Create();
        await con.OpenAsync(ct);

        var rows = new List<HifzDailyStudentRowDto>();
        var seenStudents = new HashSet<int>();
        await using (var cmd = new SqlCommand(
            """
            SELECT TOP (1500) sc.StudentID,
                   LTRIM(RTRIM(ISNULL(s.ID, N''))) AS Code,
                   LTRIM(RTRIM(ISNULL(s.StudentsName, N''))) AS Name,
                   LTRIM(RTRIM(ISNULL(sc.RollNo, N''))) AS RollNo,
                   LTRIM(RTRIM(ISNULL(c.Class, N''))) AS ClassName,
                   LTRIM(RTRIM(ISNULL(sec.Section, N''))) AS Section
            FROM dbo.StudentsClass AS sc
            INNER JOIN dbo.Student AS s ON s.StudentID = sc.StudentID
            INNER JOIN dbo.CreateClass AS c ON c.ClassID = sc.ClassID
            LEFT JOIN dbo.CreateSection AS sec ON sec.SectionID = TRY_CONVERT(int, sc.SectionID)
            WHERE sc.SchoolID = @SchoolID AND sc.EducationYearID = @Year
              AND s.Status = N'Active'
              AND sc.ClassID IN ({classIds})
              AND (@SectionID = 0 OR ISNULL(TRY_CONVERT(int, sc.SectionID), 0) = @SectionID)
              AND (@ShiftID = 0 OR ISNULL(sc.ShiftID, 0) = @ShiftID)
              AND (@GroupID = 0 OR ISNULL(sc.SubjectGroupID, 0) = @GroupID)
            ORDER BY ISNULL(c.SN, 2147483647), c.Class, c.ClassID, ISNULL(sec.Section, N''), ISNULL(TRY_CONVERT(int, sc.RollNo), 2147483647), sc.RollNo, s.StudentsName, sc.StudentID
            """.Replace("{classIds}", string.Join(",", classFilter)), con))
        {
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            cmd.Parameters.Add("@Year", SqlDbType.Int).Value = session.EducationYearID;
            cmd.Parameters.Add("@SectionID", SqlDbType.Int).Value = Math.Max(sectionId, 0);
            cmd.Parameters.Add("@ShiftID", SqlDbType.Int).Value = Math.Max(shiftId, 0);
            cmd.Parameters.Add("@GroupID", SqlDbType.Int).Value = Math.Max(groupId, 0);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var id = r.GetInt32(0);
                if (!seenStudents.Add(id))
                    continue;
                var rowClass = r["ClassName"]?.ToString() ?? "";
                if (classId > 0)
                    dto.ClassName = rowClass;
                rows.Add(new HifzDailyStudentRowDto
                {
                    StudentID = id,
                    ClassName = rowClass,
                    Code = r["Code"]?.ToString() ?? "",
                    Name = r["Name"]?.ToString() ?? "",
                    RollNo = r["RollNo"]?.ToString() ?? "",
                    Section = r["Section"]?.ToString() ?? ""
                });
            }
        }

        if (classId > 0 && string.IsNullOrEmpty(dto.ClassName))
        {
            await using var cn = new SqlCommand("SELECT LTRIM(RTRIM(ISNULL(Class, N''))) FROM dbo.CreateClass WHERE ClassID = @ClassID AND SchoolID = @SchoolID", con);
            cn.Parameters.Add("@ClassID", SqlDbType.Int).Value = classId;
            cn.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            dto.ClassName = (await cn.ExecuteScalarAsync(ct))?.ToString() ?? "";
        }

        var byStudent = new Dictionary<int, DailyEntryRec>();
        if (rows.Count > 0)
        {
            var studentIds = string.Join(",", rows.Select(x => x.StudentID));
            await using (var cmd = new SqlCommand(
                """
                SELECT e.HifzEntryID, e.StudentID, e.RegistrationID{reason}
                FROM dbo.Hifz_Daily_Entry AS e
                WHERE e.SchoolID = @SchoolID AND e.EntryDate = @Date AND e.StudentID IN ({ids})
                ORDER BY e.HifzEntryID
                """.Replace("{reason}", await ReasonColumnsSql(con, null, "e", ct)).Replace("{ids}", studentIds), con))
            {
                cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                cmd.Parameters.Add("@Date", SqlDbType.Date).Value = day;
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var sid = Convert.ToInt32(r["StudentID"]);
                    if (byStudent.ContainsKey(sid))
                        continue;
                    byStudent[sid] = new DailyEntryRec
                    {
                        EntryId = Convert.ToInt32(r["HifzEntryID"]),
                        StudentId = sid,
                        Reg = r["RegistrationID"] is DBNull or null ? 0 : Convert.ToInt32(r["RegistrationID"]),
                        NoSabak = ReadReason(r, "NoSabakReason"),
                        NoAmukhta = ReadReason(r, "NoAmukhtaReason"),
                        NoTilawat = ReadReason(r, "NoTilawatReason"),
                        NoSat = ReadReason(r, "NoSatReason")
                    };
                }
            }
        }

        if (byStudent.Count > 0)
        {
            var byEntry = byStudent.Values.ToDictionary(x => x.EntryId);
            var entryIds = string.Join(",", byEntry.Keys);

            var sabakEntry = new Dictionary<int, int>();
            await using (var cmd = new SqlCommand(
                "SELECT HifzEntryID, SabakID, StartPara, StartPage, StartLine, EndPara, EndPage, EndLine, TotalLines, Quality FROM dbo.Hifz_Sabak WHERE HifzEntryID IN (" + entryIds + ")", con))
            {
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var entryId = Convert.ToInt32(r[0]);
                    if (!byEntry.TryGetValue(entryId, out var rec) || rec.Sabak is not null)
                        continue;
                    rec.Sabak = ReadSabak(r, 2);
                    rec.Sabak.ParaNo = rec.Sabak.StartPara is >= 1 and <= 30 ? rec.Sabak.StartPara : rec.Sabak.EndPara;
                    sabakEntry[Convert.ToInt32(r[1])] = entryId;
                }
            }
            if (sabakEntry.Count > 0 && await HasSabakPagesAsync(con, null, ct))
            {
                await using var cmd = new SqlCommand(
                    "SELECT SabakID, PageNo, Portion FROM dbo.Hifz_Sabak_Page WHERE SabakID IN (" + string.Join(",", sabakEntry.Keys) + ")", con);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    if (!sabakEntry.TryGetValue(Convert.ToInt32(r[0]), out var entryId) || byEntry[entryId].Sabak is not { } sabak)
                        continue;
                    sabak.Pages.Add(new HifzSabakPageDto { PageNo = Convert.ToInt32(r[1]), Portion = r[2]?.ToString() ?? "Full" });
                }
            }
            foreach (var rec in byEntry.Values)
            {
                if (rec.Sabak is not { } s)
                    continue;
                s.Pages = HifzFormat.NormalizePages(s.Pages);
                if (s.Pages.Count == 0)
                    s.Pages = HifzFormat.PagesFromRange(s.StartPara, s.StartPage, s.StartLine, s.EndPara, s.EndPage, s.EndLine);
                if (s.Pages.Count > 0)
                    s.TotalLines = HifzFormat.TotalPortionLines(s.Pages);
            }

            var satEntry = new Dictionary<int, int>();
            await using (var cmd = new SqlCommand(
                "SELECT HifzEntryID, SatSabakID, ParaNo, Quality FROM dbo.Hifz_SatSabak WHERE HifzEntryID IN (" + entryIds + ")", con))
            {
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var entryId = Convert.ToInt32(r[0]);
                    if (!byEntry.TryGetValue(entryId, out var rec) || rec.HasSat)
                        continue;
                    rec.HasSat = true;
                    rec.SatPara = Convert.ToInt32(r[2]);
                    rec.SatQuality = r[3]?.ToString() ?? "";
                    satEntry[Convert.ToInt32(r[1])] = entryId;
                }
            }
            if (satEntry.Count > 0)
            {
                await using var cmd = new SqlCommand(
                    "SELECT SatSabakID, PageNo FROM dbo.Hifz_SatSabak_Page WHERE SatSabakID IN (" + string.Join(",", satEntry.Keys) + ") ORDER BY PageNo", con);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    if (satEntry.TryGetValue(Convert.ToInt32(r[0]), out var entryId))
                        byEntry[entryId].SatPages.Add(Convert.ToInt32(r[1]));
                }
            }

            await using (var cmd = new SqlCommand(
                "SELECT HifzEntryID, Kind, ParaNo, Portion FROM dbo.Hifz_ParaRevision WHERE HifzEntryID IN (" + entryIds + ") ORDER BY ParaNo", con))
            {
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    if (!byEntry.TryGetValue(Convert.ToInt32(r[0]), out var rec))
                        continue;
                    rec.Revisions.Add(new HifzRevisionDto
                    {
                        Kind = r[1]?.ToString() ?? "",
                        ParaNo = Convert.ToInt32(r[2]),
                        Portion = r[3]?.ToString() ?? "Full"
                    });
                }
            }
        }

        var teachers = await ResolveEntryTeachersAsync(con, session.SchoolID, byStudent.Values.Select(x => x.Reg), ct);
        foreach (var row in rows)
        {
            if (!byStudent.TryGetValue(row.StudentID, out var rec))
                continue;
            row.HasEntry = true;
            row.EntryRegistrationID = rec.Reg;
            if (teachers.TryGetValue(rec.Reg, out var who))
            {
                row.TeacherName = who.Name;
                row.TeacherRole = who.Role;
            }
            row.Sabak = DailySabakCell(rec, bangla);
            row.SatSabak = DailySatCell(rec, bangla);
            row.Amukhta = DailyRevisionCell(rec.Revisions.Where(x => x.Kind == "Amukhta").ToList(), rec.NoAmukhta, bangla);
            row.Tilawat = DailyRevisionCell(rec.Revisions.Where(x => x.Kind == "Tilawat").ToList(), rec.NoTilawat, bangla);
            row.Sabina = DailyRevisionCell(rec.Revisions.Where(x => x.Kind == "Sabina").ToList(), null, bangla);
        }

        dto.Rows = rows;
        dto.TotalStudents = rows.Count;
        dto.EnteredStudents = rows.Count(x => x.HasEntry);
        dto.MissingStudents = dto.TotalStudents - dto.EnteredStudents;
        dto.Teachers = rows
            .Where(x => x.HasEntry)
            .GroupBy(x => x.EntryRegistrationID)
            .Select(g => new HifzDailyTeacherCountDto
            {
                RegistrationID = g.Key,
                Name = g.First().TeacherName,
                Role = g.First().TeacherRole,
                Count = g.Count()
            })
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.Name)
            .ToList();
        return dto;
    }

    /// <summary>Registration -> display name. Teacher: dbo.Teacher name (login link TeacherRegistrationID); Admin / Sub-Admin: the user name.</summary>
    private static async Task<Dictionary<int, (string Name, string Role)>> ResolveEntryTeachersAsync(
        SqlConnection con, int schoolId, IEnumerable<int> registrationIds, CancellationToken ct)
    {
        var map = new Dictionary<int, (string Name, string Role)>();
        var ids = registrationIds.Where(x => x > 0).Distinct().ToList();
        if (ids.Count == 0)
            return map;
        await using var cmd = new SqlCommand(
            """
            SELECT r.RegistrationID,
                   LTRIM(RTRIM(ISNULL(r.UserName, N''))) AS UserName,
                   LTRIM(RTRIM(ISNULL(r.Category, N''))) AS Category,
                   ISNULL(
                       (SELECT TOP (1) LTRIM(RTRIM(ISNULL(t.FirstName, N'') + N' ' + ISNULL(t.LastName, N'')))
                        FROM dbo.Teacher AS t
                        WHERE t.SchoolID = r.SchoolID AND t.TeacherRegistrationID = r.RegistrationID
                        ORDER BY t.TeacherID),
                       CASE WHEN r.Category = N'Teacher' THEN
                           (SELECT TOP (1) LTRIM(RTRIM(ISNULL(t.FirstName, N'') + N' ' + ISNULL(t.LastName, N'')))
                            FROM dbo.Teacher AS t
                            WHERE t.SchoolID = r.SchoolID AND t.RegistrationID = r.RegistrationID
                            ORDER BY t.TeacherID)
                       END) AS TeacherName
            FROM dbo.Registration AS r
            WHERE r.SchoolID = @SchoolID AND r.RegistrationID IN (
            """ + string.Join(",", ids) + ")", con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct))
        {
            var teacher = rd["TeacherName"] is DBNull or null ? "" : rd["TeacherName"].ToString()!.Trim();
            var user = rd["UserName"]?.ToString() ?? "";
            map[Convert.ToInt32(rd["RegistrationID"])] = (
                teacher.Length > 0 ? teacher : user,
                rd["Category"]?.ToString() ?? "");
        }
        return map;
    }

    private static HifzDailyCellDto DailySabakCell(DailyEntryRec rec, bool bangla)
    {
        if (!string.IsNullOrWhiteSpace(rec.NoSabak))
            return new HifzDailyCellDto { Kind = "skip", Text = HifzFormat.NoSabakLabel(rec.NoSabak, bangla) };
        if (rec.Sabak is not { } s)
            return new HifzDailyCellDto();
        return new HifzDailyCellDto
        {
            Kind = "ok",
            Text = s.Pages.Count > 0
                ? HifzFormat.FormatSabakPages(s.ParaNo, s.Pages, bangla)
                : HifzFormat.FormatParaPageLine(s.TotalLines, bangla),
            Note = HifzFormat.IsQuality(s.Quality) ? HifzFormat.QualityLabel(s.Quality, bangla) : null
        };
    }

    private static HifzDailyCellDto DailySatCell(DailyEntryRec rec, bool bangla)
    {
        if (!string.IsNullOrWhiteSpace(rec.NoSat))
            return new HifzDailyCellDto { Kind = "skip", Text = HifzFormat.NoSabakLabel(rec.NoSat, bangla) };
        if (!rec.HasSat)
            return new HifzDailyCellDto();
        var head = bangla ? "পারা " + HifzFormat.ToBn(rec.SatPara) : "Para " + rec.SatPara;
        var text = rec.SatPages.Count == 0
            ? head
            : head + ", " + (bangla ? "পৃষ্ঠা " : rec.SatPages.Count > 1 ? "pages " : "page ") + PageRanges(rec.SatPages, bangla);
        return new HifzDailyCellDto
        {
            Kind = "ok",
            Text = text,
            Note = HifzFormat.IsQuality(rec.SatQuality) ? HifzFormat.QualityLabel(rec.SatQuality, bangla) : null
        };
    }

    private static HifzDailyCellDto DailyRevisionCell(IReadOnlyList<HifzRevisionDto> items, string? reason, bool bangla)
    {
        if (!string.IsNullOrWhiteSpace(reason))
            return new HifzDailyCellDto { Kind = "skip", Text = HifzFormat.NoSabakLabel(reason, bangla) };
        if (items.Count == 0)
            return new HifzDailyCellDto();
        var parts = new List<string>(2);
        var full = items.Where(x => x.Portion is not ("FirstHalf" or "SecondHalf")).Select(x => x.ParaNo).ToList();
        if (full.Count > 0)
            parts.Add(HifzFormat.FormatParaList(full, bangla));
        foreach (var half in items.Where(x => x.Portion is "FirstHalf" or "SecondHalf").OrderBy(x => x.ParaNo))
        {
            var no = bangla ? HifzFormat.ToBn(half.ParaNo) : half.ParaNo.ToString();
            parts.Add((bangla ? "পারা " : "Para ") + no + " (" + HifzFormat.PagePortionLabel(half.Portion, bangla) + ")");
        }
        return new HifzDailyCellDto { Kind = "ok", Text = string.Join(", ", parts) };
    }

    private static string PageRanges(IEnumerable<int> pages, bool bangla)
    {
        var list = pages.Distinct().OrderBy(x => x).ToList();
        string F(int n) => bangla ? HifzFormat.ToBn(n) : n.ToString();
        var parts = new List<string>();
        for (var i = 0; i < list.Count; )
        {
            var j = i;
            while (j + 1 < list.Count && list[j + 1] == list[j] + 1)
                j++;
            parts.Add(i == j ? F(list[i]) : F(list[i]) + "–" + F(list[j]));
            i = j + 1;
        }
        return string.Join(", ", parts);
    }


    private static HifzSabakDto RangeSabak(SqlDataReader r) => new()
    {
        StartPara = r["StartPara"] is DBNull ? 0 : Convert.ToInt32(r["StartPara"]),
        StartPage = r["StartPage"] is DBNull ? 0 : Convert.ToInt32(r["StartPage"]),
        StartLine = r["StartLine"] is DBNull ? 0 : Convert.ToInt32(r["StartLine"]),
        EndPara = r["EndPara"] is DBNull ? 0 : Convert.ToInt32(r["EndPara"]),
        EndPage = r["EndPage"] is DBNull ? 0 : Convert.ToInt32(r["EndPage"]),
        EndLine = r["EndLine"] is DBNull ? 0 : Convert.ToInt32(r["EndLine"])
    };

    /// <summary>
    /// Recounts each day's sabak lines from its saved pages (or start/end range) with the current
    /// 15-lines-per-page math, so rows saved earlier with 20 lines per page are counted correctly too.
    /// </summary>
    private async Task RecountSabakLinesAsync(
        SqlConnection con, Dictionary<int, (HifzDayPointDto Slot, HifzSabakDto Sabak)> map, CancellationToken ct)
    {
        if (map.Count == 0)
            return;
        if (await HasSabakPagesAsync(con, null, ct))
        {
            await using var cmd = new SqlCommand(
                "SELECT SabakID, PageNo, Portion FROM dbo.Hifz_Sabak_Page WHERE SabakID IN (" + string.Join(",", map.Keys) + ")", con);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                if (map.TryGetValue(Convert.ToInt32(r[0]), out var item))
                    item.Sabak.Pages.Add(new HifzSabakPageDto { PageNo = Convert.ToInt32(r[1]), Portion = r[2]?.ToString() ?? "Full" });
            }
        }
        foreach (var (slot, sabak) in map.Values)
        {
            var pages = HifzFormat.NormalizePages(sabak.Pages);
            if (pages.Count == 0 && sabak.StartPara is >= 1 and <= 30)
                pages = HifzFormat.PagesFromRange(sabak.StartPara, sabak.StartPage, sabak.StartLine, sabak.EndPara, sabak.EndPage, sabak.EndLine);
            if (pages.Count > 0)
                slot.SabakLines = HifzFormat.TotalPortionLines(pages);
        }
    }

    private async Task<Dictionary<int, DateTime>> LoadLastAmukhtaAsync(SessionSnapshot session, int studentId, DateTime before, CancellationToken ct)
    {
        var map = new Dictionary<int, DateTime>();
        if (session.SchoolID <= 0 || studentId <= 0)
            return map;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand(
            """
            SELECT rv.ParaNo, MAX(e.EntryDate) AS LastDate
            FROM dbo.Hifz_Daily_Entry AS e
            INNER JOIN dbo.Hifz_ParaRevision AS rv ON rv.HifzEntryID = e.HifzEntryID
            WHERE e.SchoolID = @SchoolID AND e.StudentID = @StudentID
              AND e.EntryDate < @Date AND rv.Kind = N'Amukhta'
            GROUP BY rv.ParaNo
            """, con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        cmd.Parameters.Add("@StudentID", SqlDbType.Int).Value = studentId;
        cmd.Parameters.Add("@Date", SqlDbType.Date).Value = before.Date;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var para = Convert.ToInt32(r[0]);
            if (para is >= 1 and <= 30 && r[1] is not DBNull)
                map[para] = Convert.ToDateTime(r[1]).Date;
        }
        return map;
    }

    private async Task<bool> StudentInSchoolAsync(SessionSnapshot session, int studentId, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand(
            """
            SELECT TOP (1) 1
            FROM dbo.StudentsClass AS sc
            INNER JOIN dbo.Student AS s ON s.StudentID = sc.StudentID
            WHERE sc.SchoolID = @SchoolID AND sc.StudentID = @StudentID AND s.Status = N'Active'
            """, con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        cmd.Parameters.Add("@StudentID", SqlDbType.Int).Value = studentId;
        return await cmd.ExecuteScalarAsync(ct) is not null;
    }

    private async Task<HifzSabakDto?> LoadLastSabakAsync(SessionSnapshot session, int studentId, DateTime before, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand(
            """
            SELECT TOP (1) e.HifzEntryID, s.StartPara, s.StartPage, s.StartLine, s.EndPara, s.EndPage, s.EndLine, s.TotalLines, s.Quality
            FROM dbo.Hifz_Daily_Entry AS e
            INNER JOIN dbo.Hifz_Sabak AS s ON s.HifzEntryID = e.HifzEntryID
            WHERE e.SchoolID = @SchoolID AND e.StudentID = @StudentID AND e.EntryDate < @Date
            ORDER BY e.EntryDate DESC
            """, con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        cmd.Parameters.Add("@StudentID", SqlDbType.Int).Value = studentId;
        cmd.Parameters.Add("@Date", SqlDbType.Date).Value = before.Date;
        int lastEntryId;
        HifzSabakDto? last;
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct))
                return null;
            lastEntryId = Convert.ToInt32(r[0]);
            last = ReadSabak(r, 1);
        }
        await FillSabakPagesAsync(con, null, last, lastEntryId, ct);
        return last;
    }

    private async Task<HifzSabakDto?> LoadSabakAsync(SqlConnection con, SqlTransaction? tx, int entryId, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(
            """
            SELECT StartPara, StartPage, StartLine, EndPara, EndPage, EndLine, TotalLines, Quality
            FROM dbo.Hifz_Sabak WHERE HifzEntryID = @Id
            """, con, tx);
        cmd.Parameters.Add("@Id", SqlDbType.Int).Value = entryId;
        HifzSabakDto? dto;
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            dto = await r.ReadAsync(ct) ? ReadSabak(r) : null;
        if (dto is not null)
            await FillSabakPagesAsync(con, tx, dto, entryId, ct);
        return dto;
    }

    private async Task FillSabakPagesAsync(SqlConnection con, SqlTransaction? tx, HifzSabakDto dto, int entryId, CancellationToken ct)
    {
        dto.ParaNo = dto.StartPara is >= 1 and <= 30 ? dto.StartPara : dto.EndPara;
        dto.Pages = [];
        if (await HasSabakPagesAsync(con, tx, ct))
        {
            await using var cmd = new SqlCommand(
                """
                SELECT p.PageNo, p.Portion
                FROM dbo.Hifz_Sabak_Page AS p
                INNER JOIN dbo.Hifz_Sabak AS s ON s.SabakID = p.SabakID
                WHERE s.HifzEntryID = @Id
                ORDER BY p.PageNo
                """, con, tx);
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = entryId;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                dto.Pages.Add(new HifzSabakPageDto
                {
                    PageNo = Convert.ToInt32(r[0]),
                    Portion = r[1]?.ToString() ?? "Full"
                });
            }
            dto.Pages = HifzFormat.NormalizePages(dto.Pages);
        }
        if (dto.Pages.Count == 0)
            dto.Pages = HifzFormat.PagesFromRange(dto.StartPara, dto.StartPage, dto.StartLine, dto.EndPara, dto.EndPage, dto.EndLine);
        if (dto.Pages.Count > 0)
            dto.TotalLines = HifzFormat.TotalPortionLines(dto.Pages);
    }

    private static HifzSabakDto ReadSabak(SqlDataReader r, int i = 0) => new()
    {
        StartPara = Convert.ToInt32(r[i]),
        StartPage = Convert.ToInt32(r[i + 1]),
        StartLine = Convert.ToInt32(r[i + 2]),
        EndPara = Convert.ToInt32(r[i + 3]),
        EndPage = Convert.ToInt32(r[i + 4]),
        EndLine = Convert.ToInt32(r[i + 5]),
        TotalLines = Convert.ToInt32(r[i + 6]),
        Quality = r[i + 7]?.ToString() ?? "Uttam"
    };

    private static async Task<HifzSatSabakDto?> LoadSatAsync(SqlConnection con, int entryId, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(
            "SELECT SatSabakID, ParaNo, Quality FROM dbo.Hifz_SatSabak WHERE HifzEntryID = @Id", con);
        cmd.Parameters.Add("@Id", SqlDbType.Int).Value = entryId;
        int satId;
        HifzSatSabakDto dto;
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct))
                return null;
            satId = r.GetInt32(0);
            dto = new HifzSatSabakDto
            {
                ParaNo = Convert.ToInt32(r[1]),
                Quality = r[2]?.ToString() ?? "Uttam"
            };
        }
        await using var pages = new SqlCommand(
            "SELECT PageNo FROM dbo.Hifz_SatSabak_Page WHERE SatSabakID = @Id ORDER BY PageNo", con);
        pages.Parameters.Add("@Id", SqlDbType.Int).Value = satId;
        await using var pr = await pages.ExecuteReaderAsync(ct);
        while (await pr.ReadAsync(ct))
            dto.Pages.Add(Convert.ToInt32(pr[0]));
        return dto;
    }

    private static async Task<List<HifzRevisionDto>> LoadRevisionsAsync(SqlConnection con, int entryId, CancellationToken ct)
    {
        var list = new List<HifzRevisionDto>();
        await using var cmd = new SqlCommand(
            "SELECT Kind, ParaNo, Portion FROM dbo.Hifz_ParaRevision WHERE HifzEntryID = @Id", con);
        cmd.Parameters.Add("@Id", SqlDbType.Int).Value = entryId;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new HifzRevisionDto
            {
                Kind = r.GetString(0),
                ParaNo = Convert.ToInt32(r[1]),
                Portion = r.GetString(2)
            });
        }
        return list;
    }

    private static HifzSabakDto? NormalizeSabak(HifzSabakDto raw)
    {
        var quality = HifzFormat.IsQuality(raw.Quality) ? raw.Quality : "Uttam";
        var pages = HifzFormat.NormalizePages(raw.Pages);
        if (pages.Count > 0)
        {
            var para = InRange(raw.ParaNo, 1, 30) ? raw.ParaNo
                : InRange(raw.StartPara, 1, 30) ? raw.StartPara
                : 0;
            if (!InRange(para, 1, 30))
                return null;
            var range = HifzFormat.RangeFromPages(pages);
            return new HifzSabakDto
            {
                ParaNo = para,
                Pages = pages,
                StartPara = para,
                StartPage = range.StartPage,
                StartLine = range.StartLine,
                EndPara = para,
                EndPage = range.EndPage,
                EndLine = range.EndLine,
                TotalLines = range.TotalLines,
                Quality = quality
            };
        }
        if (!InRange(raw.StartPara, 1, 30) || !InRange(raw.EndPara, 1, 30)
            || !InRange(raw.StartPage, 1, 20) || !InRange(raw.EndPage, 1, 20)
            || !InRange(raw.StartLine, 1, HifzFormat.LinesPerPage) || !InRange(raw.EndLine, 1, HifzFormat.LinesPerPage))
            return null;
        var lines = HifzFormat.SabakLines(raw.StartPara, raw.StartPage, raw.StartLine, raw.EndPara, raw.EndPage, raw.EndLine);
        return new HifzSabakDto
        {
            ParaNo = raw.StartPara,
            Pages = HifzFormat.PagesFromRange(raw.StartPara, raw.StartPage, raw.StartLine, raw.EndPara, raw.EndPage, raw.EndLine),
            StartPara = raw.StartPara,
            StartPage = raw.StartPage,
            StartLine = raw.StartLine,
            EndPara = raw.EndPara,
            EndPage = raw.EndPage,
            EndLine = raw.EndLine,
            TotalLines = lines,
            Quality = quality
        };
    }

    private static void AddOpeningParams(SqlCommand cmd, SessionSnapshot session, int studentId,
        int? para, int? page, int? line, string? notes, string user, bool includeKeys = true)
    {
        if (includeKeys)
        {
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            cmd.Parameters.Add("@Year", SqlDbType.Int).Value = session.EducationYearID;
            cmd.Parameters.Add("@StudentID", SqlDbType.Int).Value = studentId;
        }
        cmd.Parameters.Add("@P", SqlDbType.TinyInt).Value = (object?)para ?? DBNull.Value;
        cmd.Parameters.Add("@Pg", SqlDbType.TinyInt).Value = (object?)page ?? DBNull.Value;
        cmd.Parameters.Add("@L", SqlDbType.TinyInt).Value = (object?)line ?? DBNull.Value;
        cmd.Parameters.Add("@Notes", SqlDbType.NVarChar, 500).Value = (object?)EmptyToNull(notes) ?? DBNull.Value;
        cmd.Parameters.Add("@User", SqlDbType.NVarChar, 256).Value = user;
    }

    private static void AddEntryParams(
        SqlCommand cmd, SessionSnapshot session, SaveHifzEntryRequest request, DateTime day,
        string? noSabak, string? noAmukhta, string? noTilawat, string? noSat,
        bool noSabakCol, bool noAmukhtaCol, bool noTilawatCol, bool noSatCol)
    {
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        cmd.Parameters.Add("@Year", SqlDbType.Int).Value = session.EducationYearID;
        cmd.Parameters.Add("@StudentID", SqlDbType.Int).Value = request.StudentID;
        cmd.Parameters.Add("@SC", SqlDbType.Int).Value = request.StudentClassID > 0 ? request.StudentClassID : DBNull.Value;
        cmd.Parameters.Add("@ClassID", SqlDbType.Int).Value = request.ClassID > 0 ? request.ClassID : DBNull.Value;
        cmd.Parameters.Add("@Date", SqlDbType.Date).Value = day;
        cmd.Parameters.Add("@Reg", SqlDbType.Int).Value = session.RegistrationID;
        cmd.Parameters.Add("@Notes", SqlDbType.NVarChar, 500).Value = (object?)EmptyToNull(request.Notes) ?? DBNull.Value;
        AddReasonParams(cmd, noSabak, noAmukhta, noTilawat, noSat, noSabakCol, noAmukhtaCol, noTilawatCol, noSatCol);
    }

    private static string ReasonWriteCols(bool sabak, bool amukhta, bool tilawat, bool sat) =>
        (sabak ? ", NoSabakReason" : "") + (amukhta ? ", NoAmukhtaReason" : "") + (tilawat ? ", NoTilawatReason" : "") + (sat ? ", NoSatReason" : "");

    private static string ReasonWriteVals(bool sabak, bool amukhta, bool tilawat, bool sat) =>
        (sabak ? ", @NoSabak" : "") + (amukhta ? ", @NoAmukhta" : "") + (tilawat ? ", @NoTilawat" : "") + (sat ? ", @NoSat" : "");

    private static string ReasonWriteSets(bool sabak, bool amukhta, bool tilawat, bool sat) =>
        (sabak ? ", NoSabakReason = @NoSabak" : "") + (amukhta ? ", NoAmukhtaReason = @NoAmukhta" : "") + (tilawat ? ", NoTilawatReason = @NoTilawat" : "") + (sat ? ", NoSatReason = @NoSat" : "");

    private static void AddReasonParams(SqlCommand cmd, string? noSabak, string? noAmukhta, string? noTilawat, string? noSat, bool sabak, bool amukhta, bool tilawat, bool sat)
    {
        if (sabak)
            cmd.Parameters.Add("@NoSabak", SqlDbType.NVarChar, 40).Value = (object?)noSabak ?? DBNull.Value;
        if (amukhta)
            cmd.Parameters.Add("@NoAmukhta", SqlDbType.NVarChar, 40).Value = (object?)noAmukhta ?? DBNull.Value;
        if (tilawat)
            cmd.Parameters.Add("@NoTilawat", SqlDbType.NVarChar, 40).Value = (object?)noTilawat ?? DBNull.Value;
        if (sat)
            cmd.Parameters.Add("@NoSat", SqlDbType.NVarChar, 40).Value = (object?)noSat ?? DBNull.Value;
    }

    private async Task<string> ReasonColumnsSql(SqlConnection con, SqlTransaction? tx, string alias, CancellationToken ct)
    {
        var prefix = string.IsNullOrEmpty(alias) ? "" : alias + ".";
        var parts = new List<string>();
        if (await HasNoSabakReasonAsync(con, tx, ct))
            parts.Add(prefix + "NoSabakReason");
        if (await HasNoAmukhtaReasonAsync(con, tx, ct))
            parts.Add(prefix + "NoAmukhtaReason");
        if (await HasNoTilawatReasonAsync(con, tx, ct))
            parts.Add(prefix + "NoTilawatReason");
        if (await HasNoSatReasonAsync(con, tx, ct))
            parts.Add(prefix + "NoSatReason");
        return parts.Count == 0 ? "" : ", " + string.Join(", ", parts);
    }

    private static string? ReadReason(SqlDataReader r, string name)
    {
        var o = SafeOrdinal(r, name);
        return o >= 0 && !r.IsDBNull(o) ? r.GetString(o) : null;
    }

    private static void ApplyReasons(SqlDataReader r, HifzDayPointDto slot)
    {
        slot.NoSabakReason = ReadReason(r, "NoSabakReason");
        slot.NoAmukhtaReason = ReadReason(r, "NoAmukhtaReason");
        slot.NoTilawatReason = ReadReason(r, "NoTilawatReason");
        slot.NoSatReason = ReadReason(r, "NoSatReason");
    }

    private async Task<bool> HasNoSabakReasonAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct) =>
        await HasReasonColumnAsync(con, tx, "NoSabakReason", ct);

    private async Task<bool> HasNoAmukhtaReasonAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct) =>
        await HasReasonColumnAsync(con, tx, "NoAmukhtaReason", ct);

    private async Task<bool> HasNoTilawatReasonAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct) =>
        await HasReasonColumnAsync(con, tx, "NoTilawatReason", ct);

    private async Task<bool> HasNoSatReasonAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct) =>
        await HasReasonColumnAsync(con, tx, "NoSatReason", ct);

    private async Task<bool> HasReasonColumnAsync(SqlConnection con, SqlTransaction? tx, string column, CancellationToken ct)
    {
        var cache = column switch
        {
            "NoSabakReason" => _hasNoSabakReason,
            "NoAmukhtaReason" => _hasNoAmukhtaReason,
            "NoTilawatReason" => _hasNoTilawatReason,
            "NoSatReason" => _hasNoSatReason,
            _ => -2
        };
        if (cache == -2)
            return false;
        if (cache >= 0)
            return cache == 1;
        await using var cmd = new SqlCommand(
            "SELECT CASE WHEN COL_LENGTH(N'dbo.Hifz_Daily_Entry', N'" + column + "') IS NULL THEN 0 ELSE 1 END",
            con, tx);
        var found = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
        switch (column)
        {
            case "NoSabakReason": _hasNoSabakReason = found; break;
            case "NoAmukhtaReason": _hasNoAmukhtaReason = found; break;
            case "NoTilawatReason": _hasNoTilawatReason = found; break;
            case "NoSatReason": _hasNoSatReason = found; break;
        }
        return found == 1;
    }

    private async Task<bool> HasSabakPagesAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct)
    {
        if (_hasSabakPages >= 0)
            return _hasSabakPages == 1;
        await using var cmd = new SqlCommand(
            "SELECT CASE WHEN OBJECT_ID(N'dbo.Hifz_Sabak_Page', N'U') IS NULL THEN 0 ELSE 1 END",
            con, tx);
        _hasSabakPages = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
        return _hasSabakPages == 1;
    }

    private static int SafeOrdinal(SqlDataReader r, string name)
    {
        for (var i = 0; i < r.FieldCount; i++)
        {
            if (string.Equals(r.GetName(i), name, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    private static string FormatParaList(IReadOnlyList<int> paras, bool bangla)
    {
        if (paras.Count == 0) return "";
        var ranges = new List<string>();
        var i = 0;
        while (i < paras.Count)
        {
            var start = paras[i];
            var end = start;
            while (i + 1 < paras.Count && paras[i + 1] == end + 1)
            {
                i++;
                end = paras[i];
            }
            ranges.Add(start == end
                ? (bangla ? HifzFormat.ToBn(start) : start.ToString())
                : (bangla ? $"{HifzFormat.ToBn(start)}–{HifzFormat.ToBn(end)}" : $"{start}–{end}"));
            i++;
        }
        return string.Join(bangla ? ", " : ", ", ranges);
    }

    private static string Weekday(DateTime date, bool bangla) => date.DayOfWeek switch
    {
        DayOfWeek.Saturday => bangla ? "শনি" : "Sat",
        DayOfWeek.Sunday => bangla ? "রবি" : "Sun",
        DayOfWeek.Monday => bangla ? "সোম" : "Mon",
        DayOfWeek.Tuesday => bangla ? "মঙ্গল" : "Tue",
        DayOfWeek.Wednesday => bangla ? "বুধ" : "Wed",
        DayOfWeek.Thursday => bangla ? "বৃহস্পতি" : "Thu",
        DayOfWeek.Friday => bangla ? "শুক্র" : "Fri",
        _ => ""
    };

    private static int? ClampOpt(int? value, int min, int max) =>
        value is int v && v >= min && v <= max ? v : null;

    private static bool InRange(int v, int min, int max) => v >= min && v <= max;

    private static string? EmptyToNull(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

public sealed class HifzNotAssignedException : Exception
{
    public HifzNotAssignedException() : base(Sikkhaloy.Shared.Authority.SchoolLinkFilter.ClosedMessage) { }
}
