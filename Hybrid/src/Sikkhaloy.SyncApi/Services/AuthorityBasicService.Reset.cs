using System.Data;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Authority;

namespace Sikkhaloy.SyncApi.Services;

public sealed partial class AuthorityBasicService
{
    public async Task<IReadOnlyList<ResetSchoolOptionDto>> GetResetSchoolsAsync(
        SessionSnapshot session, CancellationToken ct)
    {
        Guard(session);
        var items = new List<ResetSchoolOptionDto>();
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
SELECT SchoolID, CAST(SchoolID AS NVARCHAR(20)) + N' - ' + SchoolName AS DisplayText
FROM dbo.SchoolInfo
ORDER BY SchoolID DESC
""", con);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            items.Add(new ResetSchoolOptionDto
            {
                SchoolID = I(reader["SchoolID"]),
                Name = S(reader["DisplayText"])
            });
        }
        return items;
    }

    public async Task<IReadOnlyList<ResetYearOptionDto>> GetResetYearsAsync(
        SessionSnapshot session, int schoolId, CancellationToken ct)
    {
        Guard(session);
        var items = new List<ResetYearOptionDto>();
        if (schoolId <= 0)
            return items;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
SELECT EducationYearID,
       CAST(EducationYear AS NVARCHAR(20)) + N' (ID: ' + CAST(EducationYearID AS NVARCHAR(20)) + N')' AS DisplayText
FROM dbo.Education_Year
WHERE SchoolID = @SchoolID
ORDER BY EducationYearID DESC
""", con);
        cmd.Parameters.AddWithValue("@SchoolID", schoolId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            items.Add(new ResetYearOptionDto
            {
                EducationYearID = I(reader["EducationYearID"]),
                Name = S(reader["DisplayText"])
            });
        }
        return items;
    }

    public async Task<ResetPreviewDto> PreviewResetAsync(
        SessionSnapshot session, int schoolId, string mode, int educationYearId, CancellationToken ct)
    {
        Guard(session);
        mode = (mode ?? "").Trim().ToUpperInvariant();
        if (schoolId <= 0)
            return new ResetPreviewDto { Ok = false, Message = "Invalid SchoolID." };
        if (mode is not ("FULL" or "SESSION" or "PURGE"))
            return new ResetPreviewDto { Ok = false, Message = "Mode must be FULL, SESSION or PURGE." };

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        try
        {
            return await PreviewResetFromProcAsync(con, schoolId, mode, educationYearId, ct);
        }
        catch (SqlException ex) when (IsExecuteDenied(ex))
        {
            return await PreviewResetInlineAsync(con, schoolId, mode, educationYearId, ct);
        }
    }

    private static async Task<ResetPreviewDto> PreviewResetFromProcAsync(
        SqlConnection con, int schoolId, string mode, int educationYearId, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("dbo.sp_InstitutionData_Preview", con)
        {
            CommandType = CommandType.StoredProcedure,
            CommandTimeout = 120
        };
        cmd.Parameters.AddWithValue("@SchoolID", schoolId);
        cmd.Parameters.AddWithValue("@Mode", mode);
        cmd.Parameters.AddWithValue("@EducationYearID", educationYearId > 0 ? educationYearId : DBNull.Value);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return new ResetPreviewDto { Ok = false, Message = "Preview returned no data." };

        var dto = new ResetPreviewDto
        {
            Ok = true,
            Status = S(reader["Status"]),
            SchoolId = I(reader["SchoolID"]),
            SchoolName = S(reader["SchoolName"]),
            Mode = S(reader["Mode"]),
            EducationYearId = reader["EducationYearID"] is DBNull ? null : I(reader["EducationYearID"]),
            ActiveUsers = I(reader["ActiveUsers"]),
            TotalRows = L(reader["TotalRows"])
        };

        if (await reader.NextResultAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                dto.Tables.Add(new ResetTableCountDto
                {
                    TableName = S(reader["TableName"]),
                    RowCnt = L(reader["RowCnt"])
                });
            }
        }
        return dto;
    }

    private static async Task<ResetPreviewDto> PreviewResetInlineAsync(
        SqlConnection con, int schoolId, string mode, int educationYearId, CancellationToken ct)
    {
        var dto = new ResetPreviewDto { Ok = true, SchoolId = schoolId, Mode = mode, Status = "Preview" };
        await using (var name = new SqlCommand("SELECT SchoolName FROM dbo.SchoolInfo WHERE SchoolID = @SchoolID", con))
        {
            name.Parameters.AddWithValue("@SchoolID", schoolId);
            var value = await name.ExecuteScalarAsync(ct);
            dto.SchoolName = value is string s ? s : "";
            if (string.IsNullOrWhiteSpace(dto.SchoolName))
                return new ResetPreviewDto { Ok = false, Message = "Institution not found." };
        }

        string[] tables =
        [
            "StudentsClass", "Student", "StudentRecord",
            "Attendance_Record", "Attendance_Student", "Attendance_Leave",
            "Income_PayOrder", "Income_PaymentRecord", "Income_MoneyReceipt",
            "Exam_Obtain_Marks", "Exam_Result_of_Student", "Exam_Result_of_Subject",
            "Exam_Name", "Teacher", "Subject", "CreateClass",
            "Account_Log", "AccountIN_Record", "AccountOUT_Record",
            "Expenditure", "Extra_Income",
            "SMS_Send_Record", "SMS_OtherInfo",
            "Employee_Info", "Employee_Payorder",
            "Education_Year", "Registration", "AST", "SMS"
        ];
        dto.Tables.AddRange(await LoadResetTableCountsAsync(con, schoolId, mode, educationYearId, tables, nolock: false, ct));

        dto.Tables.Sort((a, b) => b.RowCnt.CompareTo(a.RowCnt));
        dto.TotalRows = dto.Tables.Sum(x => x.RowCnt);
        return dto;
    }


    private static async Task<List<ResetTableCountDto>> LoadResetTableCountsAsync(
        SqlConnection con, int schoolId, string mode, int educationYearId, string[] tables, bool nolock, CancellationToken ct)
    {
        string[] sessionSkip = ["SchoolInfo", "Registration", "AST", "SMS", "Teacher", "Subject", "CreateClass", "Student"];
        var hint = nolock ? " WITH (NOLOCK)" : "";
        var items = new List<ResetTableCountDto>();
        foreach (var table in tables)
        {
            if (mode == "FULL" && table == "SchoolInfo")
                continue;
            if (nolock && mode == "FULL" && table is
                "Education_Year" or "Registration" or "AST" or "SMS"
                or "Teacher" or "Subject" or "CreateClass" or "Employee_Info")
                continue;
            if (!await TableHasColumnAsync(con, table, "SchoolID", ct))
                continue;
            var useYear = mode == "SESSION"
                          && await TableHasColumnAsync(con, table, "EducationYearID", ct)
                          && !sessionSkip.Contains(table, StringComparer.OrdinalIgnoreCase);
            var sql = useYear
                ? $"SELECT COUNT_BIG(*) FROM dbo.[{table}]{hint} WHERE SchoolID = @SchoolID AND EducationYearID = @EducationYearID"
                : mode is "FULL" or "PURGE" or "SESSION"
                    ? $"SELECT COUNT_BIG(*) FROM dbo.[{table}]{hint} WHERE SchoolID = @SchoolID"
                    : null;
            if (sql is null)
                continue;
            if (mode == "SESSION" && !useYear)
                continue;
            try
            {
                await using var cmd = new SqlCommand(sql, con);
                cmd.CommandTimeout = 4;
                cmd.Parameters.AddWithValue("@SchoolID", schoolId);
                if (useYear)
                    cmd.Parameters.AddWithValue("@EducationYearID", educationYearId);
                var value = await cmd.ExecuteScalarAsync(ct);
                var count = value is long l ? l : Convert.ToInt64(value ?? 0);
                if (count > 0)
                    items.Add(new ResetTableCountDto { TableName = table, RowCnt = count });
            }
            catch (SqlException)
            {
            }
        }
        items.Sort((a, b) => b.RowCnt.CompareTo(a.RowCnt));
        return items;
    }

    private static async Task<bool> TableHasColumnAsync(SqlConnection con, string table, string column, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(
            "SELECT CASE WHEN COL_LENGTH(N'dbo.' + @Table, @Column) IS NULL THEN 0 ELSE 1 END", con);
        cmd.Parameters.AddWithValue("@Table", table);
        cmd.Parameters.AddWithValue("@Column", column);
        var value = await cmd.ExecuteScalarAsync(ct);
        return Convert.ToInt32(value) == 1;
    }

    private static bool IsExecuteDenied(SqlException ex) =>
        ex.Number == 229 || ex.Message.Contains("EXECUTE permission was denied", StringComparison.OrdinalIgnoreCase);

    public async Task<ResetProgressDto> GetResetProgressAsync(
        SessionSnapshot session, int schoolId, CancellationToken ct)
    {
        Guard(session);
        // The in-process job is authoritative (step, counts, errors).
        var live = _resets.Snapshot(schoolId);
        if (live is not null)
            return live;

        // No job in this process: report the last stored state (e.g. after a server restart).
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
IF OBJECT_ID(N'dbo.Institution_Reset_Progress', N'U') IS NOT NULL
    SELECT Mode, EducationYearID, TotalRows, DeletedRows, Status, Message,
           DATEDIFF(SECOND, UpdatedAt, SYSUTCDATETIME()) AS AgeSeconds
    FROM dbo.Institution_Reset_Progress WITH (NOLOCK)
    WHERE SchoolID = @SchoolID;
""", con);
        cmd.CommandTimeout = 15;
        cmd.Parameters.AddWithValue("@SchoolID", schoolId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (reader.FieldCount == 0 || !await reader.ReadAsync(ct))
            return new ResetProgressDto { Ok = true, HasProgress = false, SchoolId = schoolId };

        var dto = new ResetProgressDto
        {
            Ok = true,
            HasProgress = true,
            SchoolId = schoolId,
            Mode = S(reader["Mode"]),
            EducationYearId = reader["EducationYearID"] is DBNull ? null : I(reader["EducationYearID"]),
            TotalRows = L(reader["TotalRows"]),
            DeletedRows = L(reader["DeletedRows"]),
            Status = S(reader["Status"]),
            Message = reader["Message"] is DBNull ? null : S(reader["Message"])
        };
        var age = reader["AgeSeconds"] is DBNull ? 0 : I(reader["AgeSeconds"]);
        if (string.Equals(dto.Status, "Success", StringComparison.OrdinalIgnoreCase))
            dto.Status = "Done";
        if (string.Equals(dto.Status, "Running", StringComparison.OrdinalIgnoreCase) && age > 90)
        {
            // A running job writes a heartbeat every few seconds; a stale Running row means the
            // process that ran it is gone. Deletes are idempotent: running the same mode again continues.
            dto.Status = "Error";
            dto.Interrupted = true;
            dto.ErrorStep = dto.Message ?? "";
            dto.Message = "Interrupted: the server stopped while this job was running. Run it again to continue.";
        }
        if (dto.Status == "Done")
            dto.Percent = 100;
        else if (dto.TotalRows > 0)
            dto.Percent = (int)Math.Min(99, 100.0 * dto.DeletedRows / dto.TotalRows);
        return dto;
    }

    public Task<AuthorityResult> StartResetAsync(
        SessionSnapshot session, ResetExecuteRequest? request, CancellationToken ct)
    {
        Guard(session);
        request ??= new ResetExecuteRequest();
        var mode = (request.Mode ?? "").Trim().ToUpperInvariant();
        var schoolId = request.SchoolId;
        if (schoolId <= 0)
            return Task.FromResult(Fail("Invalid SchoolID."));
        if (mode is not ("FULL" or "SESSION" or "PURGE"))
            return Task.FromResult(Fail("Mode must be FULL, SESSION or PURGE."));
        if (request.ConfirmSchoolId != schoolId)
            return Task.FromResult(Fail("Confirmation failed. Type the exact School ID (" + schoolId + ")."));
        if (mode == "PURGE" && !string.Equals((request.ConfirmWord ?? "").Trim(), "DELETE", StringComparison.Ordinal))
            return Task.FromResult(Fail("Type DELETE (capital letters) to confirm permanent delete."));
        if (mode == "SESSION" && request.EducationYearId <= 0)
            return Task.FromResult(Fail("Please select a session."));

        // Runs in the background, independent of this HTTP request; the page polls /reset/progress.
        var started = _resets.Start(schoolId, mode, mode == "SESSION" ? request.EducationYearId : 0);
        return Task.FromResult(started.Ok ? Ok("started") : Fail(started.Error ?? "ab.failed"));
    }

    public async Task<ResetPreviewDto> PreviewResetImagesAsync(
        SessionSnapshot session, int schoolId, IReadOnlyList<int> yearIds, CancellationToken ct)
    {
        Guard(session);
        var years = CleanYearIds(yearIds);
        if (schoolId <= 0)
            return new ResetPreviewDto { Ok = false, Message = "Invalid SchoolID." };
        if (years.Count == 0)
            return new ResetPreviewDto { Ok = false, Message = "ab.selectSession" };

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        return await LoadImagePreviewAsync(con, schoolId, years, ct);
    }

    public async Task<ResetPreviewDto> DeleteResetImagesAsync(
        SessionSnapshot session, ResetImageRequest? request, CancellationToken ct)
    {
        Guard(session);
        request ??= new ResetImageRequest();
        var years = CleanYearIds(request.EducationYearIds);
        var schoolId = request.SchoolId;
        if (schoolId <= 0)
            return new ResetPreviewDto { Ok = false, Message = "Invalid SchoolID." };
        if (request.ConfirmSchoolId != schoolId)
            return new ResetPreviewDto { Ok = false, Message = "Confirmation failed. Type the exact School ID (" + schoolId + ")." };
        if (years.Count == 0)
            return new ResetPreviewDto { Ok = false, Message = "ab.selectSession" };

        await using (var con = _connections.Create())
        {
            await con.OpenAsync(ct);
            await using var name = new SqlCommand("SELECT SchoolName FROM dbo.SchoolInfo WHERE SchoolID = @SchoolID", con);
            name.Parameters.AddWithValue("@SchoolID", schoolId);
            if (await name.ExecuteScalarAsync(ct) is not string schoolName || string.IsNullOrWhiteSpace(schoolName))
                return new ResetPreviewDto { Ok = false, Message = "Institution not found." };
        }

        // Background job: photos are cleared in chunks of 100 rows instead of one huge UPDATE
        // (which hit the 2-minute HTTP timeout, was cancelled and rolled back every time).
        var started = _resets.Start(schoolId, "IMAGES", 0, years,
            (con, token) => LoadImageTargetIdsAsync(con, schoolId, years, token));
        return started.Ok
            ? new ResetPreviewDto { Ok = true, Status = "Started", SchoolId = schoolId, Mode = "IMAGES", Message = "ab.jobStarted" }
            : new ResetPreviewDto { Ok = false, Message = started.Error ?? "ab.failed" };
    }

    private static async Task<List<int>> LoadImageTargetIdsAsync(
        SqlConnection con, int schoolId, List<int> years, CancellationToken ct)
    {
        var ids = new List<int>();
        await using var cmd = new SqlCommand { Connection = con, CommandTimeout = 300 };
        BindImageSql(cmd, schoolId, years, """
SELECT si.StudentImageID
FROM dbo.Student_Image si
INNER JOIN ImageTargets t ON t.StudentImageID = si.StudentImageID
WHERE si.Image IS NOT NULL OR si.Guardian_Photo IS NOT NULL
ORDER BY si.StudentImageID
""");
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            ids.Add(Convert.ToInt32(reader[0]));
        return ids;
    }

    private static async Task<ResetPreviewDto> LoadImagePreviewAsync(
        SqlConnection con, int schoolId, List<int> years, CancellationToken ct)
    {
        var dto = new ResetPreviewDto { Ok = true, SchoolId = schoolId, Mode = "IMAGES" };
        await using (var name = new SqlCommand("SELECT SchoolName FROM dbo.SchoolInfo WHERE SchoolID = @SchoolID", con))
        {
            name.Parameters.AddWithValue("@SchoolID", schoolId);
            var value = await name.ExecuteScalarAsync(ct);
            dto.SchoolName = value is string s ? s : "";
            if (string.IsNullOrWhiteSpace(dto.SchoolName))
                return new ResetPreviewDto { Ok = false, Message = "Institution not found." };
        }

        await using (var cmd = new SqlCommand())
        {
            cmd.Connection = con;
            BindImageSql(cmd, schoolId, years, """
SELECT
  COUNT(*) AS ImageRows,
  SUM(CASE WHEN ISNULL(DATALENGTH(si.Image), 0) > 0 THEN 1 ELSE 0 END) AS Photos,
  SUM(CASE WHEN ISNULL(DATALENGTH(si.Guardian_Photo), 0) > 0 THEN 1 ELSE 0 END) AS Guardians,
  ISNULL(SUM(CONVERT(bigint, ISNULL(DATALENGTH(si.Image), 0)) + CONVERT(bigint, ISNULL(DATALENGTH(si.Guardian_Photo), 0))), 0) AS Bytes
FROM dbo.Student_Image si
INNER JOIN ImageTargets t ON t.StudentImageID = si.StudentImageID
""");
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                var photos = L(reader["Photos"]);
                var guardians = L(reader["Guardians"]);
                dto.Bytes = L(reader["Bytes"]);
                dto.TotalRows = photos + guardians;
                dto.Tables.Add(new ResetTableCountDto { TableName = "Student photos", RowCnt = photos });
                dto.Tables.Add(new ResetTableCountDto { TableName = "Guardian photos", RowCnt = guardians });
                dto.Tables.Add(new ResetTableCountDto { TableName = "Bytes", RowCnt = dto.Bytes });
            }
        }

        await using (var skip = new SqlCommand())
        {
            skip.Connection = con;
            BindYearParams(skip, schoolId, years);
            skip.CommandText = $"""
SELECT COUNT(DISTINCT s.StudentID)
FROM dbo.Student s
INNER JOIN dbo.StudentsClass sc ON sc.StudentID = s.StudentID AND sc.SchoolID = s.SchoolID
WHERE s.SchoolID = @SchoolID
  AND ISNULL(s.StudentImageID, 0) > 0
  AND sc.EducationYearID IN ({YearParams(years)})
  AND EXISTS (
      SELECT 1 FROM dbo.StudentsClass o
      WHERE o.StudentID = s.StudentID AND o.SchoolID = @SchoolID
        AND o.EducationYearID NOT IN ({YearParams(years)})
  )
""";
            var value = await skip.ExecuteScalarAsync(ct);
            dto.SkippedStudents = value is int i ? i : Convert.ToInt32(value ?? 0);
        }

        return dto;
    }

    private static void BindImageSql(SqlCommand cmd, int schoolId, List<int> years, string body)
    {
        BindYearParams(cmd, schoolId, years);
        cmd.CommandText = $"""
;WITH ImageTargets AS (
    SELECT DISTINCT s.StudentImageID
    FROM dbo.Student s
    INNER JOIN dbo.StudentsClass sc ON sc.StudentID = s.StudentID AND sc.SchoolID = s.SchoolID
    WHERE s.SchoolID = @SchoolID
      AND ISNULL(s.StudentImageID, 0) > 0
      AND sc.EducationYearID IN ({YearParams(years)})
      AND NOT EXISTS (
          SELECT 1 FROM dbo.StudentsClass o
          WHERE o.StudentID = s.StudentID AND o.SchoolID = @SchoolID
            AND o.EducationYearID NOT IN ({YearParams(years)})
      )
)
{body}
""";
    }

    private static void BindYearParams(SqlCommand cmd, int schoolId, List<int> years)
    {
        cmd.Parameters.AddWithValue("@SchoolID", schoolId);
        for (var i = 0; i < years.Count; i++)
            cmd.Parameters.AddWithValue("@Y" + i, years[i]);
    }

    private static string YearParams(List<int> years) =>
        string.Join(",", years.Select((_, i) => "@Y" + i));

    private static List<int> CleanYearIds(IReadOnlyList<int>? yearIds) =>
        (yearIds ?? []).Where(x => x > 0).Distinct().Take(40).ToList();
}
