using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Push;

namespace Sikkhaloy.SyncApi.Services.Push;

/// <summary>Who a push job goes to (resolved to devices when the job runs).</summary>
public sealed class PushAudienceSpec
{
    public int SchoolID { get; init; }
    public int EducationYearID { get; init; }
    /// <summary>These students' devices (attendance, receipt).</summary>
    public IReadOnlyList<int> StudentIds { get; init; } = [];
    /// <summary>Active students of these classes in <see cref="EducationYearID"/> (notice, homework, result).</summary>
    public IReadOnlyList<int> ClassIds { get; init; } = [];
    public bool AllStudents { get; init; }
    public bool Teachers { get; init; }
    public bool Office { get; init; }
    /// <summary>Only the devices of this user (test send). UserType + id.</summary>
    public PushUser? Self { get; init; }
}

/// <summary>A signed-in user as stored in dbo.Hybrid_Push_Subscription.</summary>
public sealed record PushUser(int SchoolID, string UserType, int RegistrationID, int StudentID, int TeacherID)
{
    public const string Admin = "Admin";
    public const string SubAdmin = "Sub-Admin";
    public const string Teacher = "Teacher";
    public const string Student = "Student";

    /// <summary>Null for roles that cannot receive school pushes (Authority, unknown roles, no school).</summary>
    public static PushUser? From(SessionSnapshot s)
    {
        if (s.SchoolID <= 0)
            return null;
        var role = (s.Role ?? "").Trim();
        if (role.Equals(Student, StringComparison.OrdinalIgnoreCase))
            return s.StudentID > 0 ? new PushUser(s.SchoolID, Student, Math.Max(0, s.RegistrationID), s.StudentID, 0) : null;
        if (role.Equals(Teacher, StringComparison.OrdinalIgnoreCase))
            return s.TeacherID > 0 || s.RegistrationID > 0
                ? new PushUser(s.SchoolID, Teacher, Math.Max(0, s.RegistrationID), 0, Math.Max(0, s.TeacherID))
                : null;
        if (role.Equals(Admin, StringComparison.OrdinalIgnoreCase))
            return s.RegistrationID > 0 ? new PushUser(s.SchoolID, Admin, s.RegistrationID, 0, 0) : null;
        if (role.Equals(SubAdmin, StringComparison.OrdinalIgnoreCase))
            return s.RegistrationID > 0 ? new PushUser(s.SchoolID, SubAdmin, s.RegistrationID, 0, 0) : null;
        return null;
    }
}

public sealed record PushLogRef(long LogId, int Sent, string Status);

/// <summary>dbo.Hybrid_Push_* access (Push_Notification_Migration.sql). Every call is scoped to one SchoolID.
/// A database without the tables is "not ready": reads return empty, writes do nothing.</summary>
public sealed class PushStore
{
    /// <summary>A browser endpoint may hold at most this many users (siblings on one guardian phone).</summary>
    public const int MaxUsersPerDevice = 10;
    /// <summary>Consecutive failures (not 404/410) after which a device is switched off.</summary>
    public const int MaxFailCount = 15;

    private readonly EduConnectionFactory _connections;
    private readonly ILogger<PushStore> _log;
    private readonly ConcurrentDictionary<int, (DateTime At, PushSettingsDto Value)> _settings = new();
    private readonly ConcurrentDictionary<int, string> _schoolNames = new();
    private bool _schemaReady;
    private DateTime _schemaCheckedAt = DateTime.MinValue;

    public PushStore(EduConnectionFactory connections, ILogger<PushStore> log)
    {
        _connections = connections;
        _log = log;
    }

    public static byte[] HashEndpoint(string endpoint) =>
        SHA256.HashData(Encoding.UTF8.GetBytes((endpoint ?? "").Trim()));

    private static bool IsMissingTable(SqlException ex) => ex.Number == 208;

    /// <summary>True when the three tables exist (re-checked every 2 minutes while missing).</summary>
    public async Task<bool> SchemaReadyAsync(CancellationToken ct)
    {
        if (_schemaReady)
            return true;
        if (DateTime.UtcNow - _schemaCheckedAt < TimeSpan.FromMinutes(2))
            return false;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("""
SELECT CASE WHEN OBJECT_ID(N'dbo.Hybrid_Push_Subscription', N'U') IS NOT NULL
             AND OBJECT_ID(N'dbo.Hybrid_Push_Setting', N'U') IS NOT NULL
             AND OBJECT_ID(N'dbo.Hybrid_Push_Log', N'U') IS NOT NULL THEN 1 ELSE 0 END
""", con);
            _schemaReady = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Push: schema check failed.");
            _schemaReady = false;
        }
        _schemaCheckedAt = DateTime.UtcNow;
        return _schemaReady;
    }

    private void MarkSchemaMissing()
    {
        _schemaReady = false;
        _schemaCheckedAt = DateTime.UtcNow;
    }

    // ------------------------------------------------------------------ settings

    public async Task<PushSettingsDto> GetSettingsAsync(int schoolId, CancellationToken ct)
    {
        if (_settings.TryGetValue(schoolId, out var cached) && DateTime.UtcNow - cached.At < TimeSpan.FromSeconds(60))
            return Clone(cached.Value);
        var dto = new PushSettingsDto();
        if (await SchemaReadyAsync(ct))
        {
            try
            {
                await using var con = _connections.Create();
                await con.OpenAsync(ct);
                await using var cmd = new SqlCommand("""
SELECT Enabled, NoticeOn, HomeworkOn, AttendanceOn, PaymentOn, ResultOn, SkipSmsWhenPushed, SkipAttendanceSms
FROM dbo.Hybrid_Push_Setting WHERE SchoolID = @S
""", con);
                cmd.Parameters.AddWithValue("@S", schoolId);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct))
                {
                    dto.Enabled = r.GetBoolean(0);
                    dto.Notice = r.GetBoolean(1);
                    dto.Homework = r.GetBoolean(2);
                    dto.Attendance = r.GetBoolean(3);
                    dto.Payment = r.GetBoolean(4);
                    dto.Result = r.GetBoolean(5);
                    dto.SkipSmsWhenPushed = r.GetBoolean(6);
                    dto.SkipAttendanceSms = r.GetBoolean(7);
                }
            }
            catch (SqlException ex) when (IsMissingTable(ex))
            {
                MarkSchemaMissing();
            }
        }
        _settings[schoolId] = (DateTime.UtcNow, dto);
        return Clone(dto);
    }

    public async Task<bool> SaveSettingsAsync(int schoolId, int registrationId, PushSettingsDto dto, CancellationToken ct)
    {
        if (!await SchemaReadyAsync(ct))
            return false;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
UPDATE dbo.Hybrid_Push_Setting
SET Enabled = @En, NoticeOn = @No, HomeworkOn = @Hw, AttendanceOn = @At, PaymentOn = @Pa, ResultOn = @Re,
    SkipSmsWhenPushed = @Sk, SkipAttendanceSms = @Sa, UpdatedAt = GETDATE(), UpdatedBy = @By
WHERE SchoolID = @S;
IF @@ROWCOUNT = 0
    INSERT INTO dbo.Hybrid_Push_Setting
        (SchoolID, Enabled, NoticeOn, HomeworkOn, AttendanceOn, PaymentOn, ResultOn, SkipSmsWhenPushed, SkipAttendanceSms, UpdatedBy)
    VALUES (@S, @En, @No, @Hw, @At, @Pa, @Re, @Sk, @Sa, @By);
""", con);
        cmd.Parameters.AddWithValue("@S", schoolId);
        cmd.Parameters.AddWithValue("@En", dto.Enabled);
        cmd.Parameters.AddWithValue("@No", dto.Notice);
        cmd.Parameters.AddWithValue("@Hw", dto.Homework);
        cmd.Parameters.AddWithValue("@At", dto.Attendance);
        cmd.Parameters.AddWithValue("@Pa", dto.Payment);
        cmd.Parameters.AddWithValue("@Re", dto.Result);
        cmd.Parameters.AddWithValue("@Sk", dto.SkipSmsWhenPushed);
        cmd.Parameters.AddWithValue("@Sa", dto.SkipAttendanceSms);
        cmd.Parameters.AddWithValue("@By", registrationId > 0 ? registrationId : DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
        _settings.TryRemove(schoolId, out _);
        return true;
    }

    private static PushSettingsDto Clone(PushSettingsDto s) => new()
    {
        Enabled = s.Enabled, Notice = s.Notice, Homework = s.Homework, Attendance = s.Attendance,
        Payment = s.Payment, Result = s.Result, SkipSmsWhenPushed = s.SkipSmsWhenPushed, SkipAttendanceSms = s.SkipAttendanceSms
    };

    public async Task<string> SchoolNameAsync(int schoolId, string? known, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(known))
            return known.Trim();
        if (_schoolNames.TryGetValue(schoolId, out var name))
            return name;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand(
                "SELECT LTRIM(RTRIM(ISNULL(SchoolName, N''))) FROM dbo.SchoolInfo WHERE SchoolID = @S", con);
            cmd.Parameters.AddWithValue("@S", schoolId);
            name = (await cmd.ExecuteScalarAsync(ct)) as string ?? "";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            name = "";
        }
        if (string.IsNullOrWhiteSpace(name))
            return "SIKKHALOY";
        _schoolNames[schoolId] = name;
        return name;
    }

    // ------------------------------------------------------------------ subscriptions

    /// <summary>Adds / refreshes this user's row for the device. Returns false when the tables are missing.</summary>
    public async Task<bool> UpsertSubscriptionAsync(PushUser user, PushSubscribeRequest req, CancellationToken ct)
    {
        if (!await SchemaReadyAsync(ct))
            return false;
        var endpoint = req.Endpoint.Trim();
        var hash = HashEndpoint(endpoint);
        var ua = (req.UserAgent ?? "").Trim();
        if (ua.Length > 400)
            ua = ua[..400];
        const string sql = """
-- the browser may have rotated its keys: every user row of this device gets the new ones
UPDATE dbo.Hybrid_Push_Subscription SET P256dh = @P, Auth = @A
WHERE EndpointHash = @H AND (P256dh <> @P OR Auth <> @A);

UPDATE dbo.Hybrid_Push_Subscription
SET Endpoint = @E, P256dh = @P, Auth = @A, UserAgent = NULLIF(@UA, N''), LastSeen = GETDATE(),
    FailCount = CASE WHEN IsActive = 0 THEN 0 ELSE FailCount END, IsActive = 1
WHERE EndpointHash = @H AND SchoolID = @S AND UserType = @T
  AND RegistrationID = @R AND StudentID = @St AND TeacherID = @Te;
IF @@ROWCOUNT = 0
    INSERT INTO dbo.Hybrid_Push_Subscription
        (SchoolID, UserType, RegistrationID, StudentID, TeacherID, Endpoint, EndpointHash, P256dh, Auth, UserAgent)
    VALUES (@S, @T, @R, @St, @Te, @E, @H, @P, @A, NULLIF(@UA, N''));

-- one device holds at most @Max users: switch off the ones not seen for the longest time
;WITH extra AS (
    SELECT SubscriptionID, ROW_NUMBER() OVER (ORDER BY LastSeen DESC, SubscriptionID DESC) AS rn
    FROM dbo.Hybrid_Push_Subscription WHERE EndpointHash = @H AND IsActive = 1)
UPDATE s SET IsActive = 0, LastError = N'too many users on this device'
FROM dbo.Hybrid_Push_Subscription AS s INNER JOIN extra ON extra.SubscriptionID = s.SubscriptionID
WHERE extra.rn > @Max;
""";
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var con = _connections.Create();
                await con.OpenAsync(ct);
                await using var cmd = new SqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@S", user.SchoolID);
                cmd.Parameters.AddWithValue("@T", user.UserType);
                cmd.Parameters.AddWithValue("@R", user.RegistrationID);
                cmd.Parameters.AddWithValue("@St", user.StudentID);
                cmd.Parameters.AddWithValue("@Te", user.TeacherID);
                cmd.Parameters.Add("@E", System.Data.SqlDbType.NVarChar, 2000).Value = endpoint;
                cmd.Parameters.Add("@H", System.Data.SqlDbType.Binary, 32).Value = hash;
                cmd.Parameters.Add("@P", System.Data.SqlDbType.NVarChar, 200).Value = req.P256dh.Trim();
                cmd.Parameters.Add("@A", System.Data.SqlDbType.NVarChar, 100).Value = req.Auth.Trim();
                cmd.Parameters.Add("@UA", System.Data.SqlDbType.NVarChar, 400).Value = ua;
                cmd.Parameters.AddWithValue("@Max", MaxUsersPerDevice);
                await cmd.ExecuteNonQueryAsync(ct);
                return true;
            }
            catch (SqlException ex) when (ex.Number is 2601 or 2627 && attempt == 0)
            {
                // the same device subscribed twice at once: the other request inserted it, update now
            }
            catch (SqlException ex) when (IsMissingTable(ex))
            {
                MarkSchemaMissing();
                return false;
            }
        }
    }

    /// <summary>Removes this user's row for the device (other users of the same phone keep theirs).</summary>
    public async Task<int> RemoveSubscriptionAsync(PushUser user, string endpoint, CancellationToken ct)
    {
        if (!await SchemaReadyAsync(ct))
            return 0;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
DELETE FROM dbo.Hybrid_Push_Subscription
WHERE EndpointHash = @H AND SchoolID = @S AND UserType = @T
  AND RegistrationID = @R AND StudentID = @St AND TeacherID = @Te
""", con);
        cmd.Parameters.Add("@H", System.Data.SqlDbType.Binary, 32).Value = HashEndpoint(endpoint);
        cmd.Parameters.AddWithValue("@S", user.SchoolID);
        cmd.Parameters.AddWithValue("@T", user.UserType);
        cmd.Parameters.AddWithValue("@R", user.RegistrationID);
        cmd.Parameters.AddWithValue("@St", user.StudentID);
        cmd.Parameters.AddWithValue("@Te", user.TeacherID);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<int> CountUserDevicesAsync(PushUser user, CancellationToken ct)
    {
        if (!await SchemaReadyAsync(ct))
            return 0;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
SELECT COUNT(*) FROM dbo.Hybrid_Push_Subscription
WHERE SchoolID = @S AND UserType = @T AND RegistrationID = @R AND StudentID = @St AND TeacherID = @Te AND IsActive = 1
""", con);
        cmd.Parameters.AddWithValue("@S", user.SchoolID);
        cmd.Parameters.AddWithValue("@T", user.UserType);
        cmd.Parameters.AddWithValue("@R", user.RegistrationID);
        cmd.Parameters.AddWithValue("@St", user.StudentID);
        cmd.Parameters.AddWithValue("@Te", user.TeacherID);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    /// <summary>Active devices of the audience (one entry per subscription row; the dispatcher groups by endpoint).</summary>
    public async Task<List<PushTarget>> LoadTargetsAsync(PushAudienceSpec spec, CancellationToken ct)
    {
        var list = new List<PushTarget>();
        if (spec.SchoolID <= 0 || !await SchemaReadyAsync(ct))
            return list;

        var parts = new List<string>();
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand { Connection = con, CommandTimeout = 60 };
        cmd.Parameters.AddWithValue("@S", spec.SchoolID);
        cmd.Parameters.AddWithValue("@Y", spec.EducationYearID);
        const string cols = "s.SubscriptionID, s.Endpoint, s.P256dh, s.Auth";
        const string active = "s.SchoolID = @S AND s.IsActive = 1";

        if (spec.AllStudents)
        {
            parts.Add($"""
SELECT {cols} FROM dbo.Hybrid_Push_Subscription AS s
INNER JOIN dbo.Student AS st ON st.StudentID = s.StudentID AND st.SchoolID = @S
WHERE {active} AND s.UserType = N'Student' AND st.Status = N'Active'
""");
        }
        else
        {
            var classIds = spec.ClassIds.Where(x => x > 0).Distinct().Take(500).ToList();
            if (classIds.Count > 0)
            {
                var names = classIds.Select((id, i) => { cmd.Parameters.AddWithValue("@C" + i, id); return "@C" + i; });
                parts.Add($"""
SELECT {cols} FROM dbo.Hybrid_Push_Subscription AS s
WHERE {active} AND s.UserType = N'Student' AND s.StudentID IN (
    SELECT sc.StudentID FROM dbo.StudentsClass AS sc
    INNER JOIN dbo.Student AS st ON st.StudentID = sc.StudentID
    WHERE sc.SchoolID = @S AND sc.EducationYearID = @Y AND st.Status = N'Active'
      AND sc.ClassID IN ({string.Join(",", names)}))
""");
            }
            var studentIds = spec.StudentIds.Where(x => x > 0).Distinct().Take(1500).ToList();
            if (studentIds.Count > 0)
            {
                var names = studentIds.Select((id, i) => { cmd.Parameters.AddWithValue("@St" + i, id); return "@St" + i; });
                parts.Add($"""
SELECT {cols} FROM dbo.Hybrid_Push_Subscription AS s
WHERE {active} AND s.UserType = N'Student' AND s.StudentID IN ({string.Join(",", names)})
""");
            }
        }
        if (spec.Teachers)
            parts.Add($"SELECT {cols} FROM dbo.Hybrid_Push_Subscription AS s WHERE {active} AND s.UserType = N'Teacher'");
        if (spec.Office)
            parts.Add($"SELECT {cols} FROM dbo.Hybrid_Push_Subscription AS s WHERE {active} AND s.UserType IN (N'Admin', N'Sub-Admin')");
        if (spec.Self is { } me)
        {
            cmd.Parameters.AddWithValue("@MeT", me.UserType);
            cmd.Parameters.AddWithValue("@MeR", me.RegistrationID);
            cmd.Parameters.AddWithValue("@MeSt", me.StudentID);
            cmd.Parameters.AddWithValue("@MeTe", me.TeacherID);
            parts.Add($"""
SELECT {cols} FROM dbo.Hybrid_Push_Subscription AS s
WHERE {active} AND s.UserType = @MeT AND s.RegistrationID = @MeR AND s.StudentID = @MeSt AND s.TeacherID = @MeTe
""");
        }
        if (parts.Count == 0)
            return list;

        cmd.CommandText = string.Join("\nUNION\n", parts);
        try
        {
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                list.Add(new PushTarget
                {
                    Id = r.GetInt64(0),
                    Endpoint = r.GetString(1),
                    P256dh = r.GetString(2),
                    Auth = r.GetString(3)
                });
            }
        }
        catch (SqlException ex) when (IsMissingTable(ex))
        {
            MarkSchemaMissing();
        }
        return list;
    }

    /// <summary>Writes the outcome of one send round back to the device rows.</summary>
    public async Task SaveOutcomesAsync(
        IReadOnlyCollection<long> sentIds, IReadOnlyCollection<string> goneEndpoints,
        IReadOnlyCollection<(long Id, string Error)> failed, CancellationToken ct)
    {
        if (sentIds.Count == 0 && goneEndpoints.Count == 0 && failed.Count == 0)
            return;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            foreach (var chunk in sentIds.Chunk(500))
            {
                await using var cmd = new SqlCommand { Connection = con };
                var names = chunk.Select((id, i) => { cmd.Parameters.AddWithValue("@I" + i, id); return "@I" + i; });
                cmd.CommandText = $"""
UPDATE dbo.Hybrid_Push_Subscription SET LastSuccessAt = GETDATE(), FailCount = 0, LastError = NULL
WHERE SubscriptionID IN ({string.Join(",", names)})
""";
                await cmd.ExecuteNonQueryAsync(ct);
            }
            foreach (var endpoint in goneEndpoints)
            {
                // the browser subscription itself is gone: off for every user of that device
                await using var cmd = new SqlCommand("""
UPDATE dbo.Hybrid_Push_Subscription SET IsActive = 0, LastError = N'gone (404/410)'
WHERE EndpointHash = @H AND IsActive = 1
""", con);
                cmd.Parameters.Add("@H", System.Data.SqlDbType.Binary, 32).Value = HashEndpoint(endpoint);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            foreach (var (id, error) in failed)
            {
                await using var cmd = new SqlCommand("""
UPDATE dbo.Hybrid_Push_Subscription
SET FailCount = FailCount + 1, LastError = @Err,
    IsActive = CASE WHEN FailCount + 1 >= @Max THEN 0 ELSE IsActive END
WHERE SubscriptionID = @I
""", con);
                cmd.Parameters.AddWithValue("@I", id);
                cmd.Parameters.Add("@Err", System.Data.SqlDbType.NVarChar, 400).Value = error.Length > 400 ? error[..400] : error;
                cmd.Parameters.AddWithValue("@Max", MaxFailCount);
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Push: could not save delivery outcomes.");
        }
    }

    // ------------------------------------------------------------------ log

    public async Task<long> CreateLogAsync(int schoolId, string kind, string? refKey, string title, string body, string? url,
        string? audience, int? createdBy, string? createdByName, CancellationToken ct)
    {
        if (!await SchemaReadyAsync(ct))
            return 0;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("""
INSERT INTO dbo.Hybrid_Push_Log (SchoolID, Kind, RefKey, Title, Body, Url, Audience, CreatedBy, CreatedByName)
VALUES (@S, @K, @Ref, @Ti, @Bo, @U, @Au, @By, @ByN);
SELECT CAST(SCOPE_IDENTITY() AS bigint);
""", con);
            cmd.Parameters.AddWithValue("@S", schoolId);
            cmd.Parameters.AddWithValue("@K", kind);
            cmd.Parameters.Add("@Ref", System.Data.SqlDbType.NVarChar, 100).Value = (object?)Cut(refKey, 100) ?? DBNull.Value;
            cmd.Parameters.Add("@Ti", System.Data.SqlDbType.NVarChar, 200).Value = Cut(title, 200) ?? "";
            cmd.Parameters.Add("@Bo", System.Data.SqlDbType.NVarChar, 1000).Value = Cut(body, 1000) ?? "";
            cmd.Parameters.Add("@U", System.Data.SqlDbType.NVarChar, 300).Value = (object?)Cut(url, 300) ?? DBNull.Value;
            cmd.Parameters.Add("@Au", System.Data.SqlDbType.NVarChar, 200).Value = (object?)Cut(audience, 200) ?? DBNull.Value;
            cmd.Parameters.AddWithValue("@By", createdBy is > 0 ? createdBy.Value : DBNull.Value);
            cmd.Parameters.Add("@ByN", System.Data.SqlDbType.NVarChar, 100).Value = (object?)Cut(createdByName, 100) ?? DBNull.Value;
            return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
        }
        catch (SqlException ex) when (IsMissingTable(ex))
        {
            MarkSchemaMissing();
            return 0;
        }
    }

    public async Task UpdateLogAsync(long logId, int targets, int sent, int failed, int expired, string status, bool finished,
        CancellationToken ct)
    {
        if (logId <= 0)
            return;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("""
UPDATE dbo.Hybrid_Push_Log
SET Targets = @T, Sent = @Se, Failed = @F, Expired = @E, Status = @St,
    FinishedAt = CASE WHEN @Fin = 1 THEN GETDATE() ELSE FinishedAt END
WHERE LogID = @Id
""", con);
            cmd.Parameters.AddWithValue("@Id", logId);
            cmd.Parameters.AddWithValue("@T", targets);
            cmd.Parameters.AddWithValue("@Se", sent);
            cmd.Parameters.AddWithValue("@F", failed);
            cmd.Parameters.AddWithValue("@E", expired);
            cmd.Parameters.AddWithValue("@St", status);
            cmd.Parameters.AddWithValue("@Fin", finished ? 1 : 0);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Push: could not update log {LogId}.", logId);
        }
    }

    /// <summary>Latest log row with this de-duplication key (e.g. today's attendance push of one student).</summary>
    public async Task<PushLogRef?> FindLogByRefAsync(int schoolId, string kind, string refKey, CancellationToken ct)
    {
        if (!await SchemaReadyAsync(ct))
            return null;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("""
SELECT TOP (1) LogID, Sent, Status FROM dbo.Hybrid_Push_Log
WHERE SchoolID = @S AND Kind = @K AND RefKey = @R ORDER BY LogID DESC
""", con);
            cmd.Parameters.AddWithValue("@S", schoolId);
            cmd.Parameters.AddWithValue("@K", kind);
            cmd.Parameters.Add("@R", System.Data.SqlDbType.NVarChar, 100).Value = Cut(refKey, 100) ?? "";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            return await r.ReadAsync(ct) ? new PushLogRef(r.GetInt64(0), r.GetInt32(1), r.GetString(2)) : null;
        }
        catch (SqlException ex) when (IsMissingTable(ex))
        {
            MarkSchemaMissing();
            return null;
        }
    }

    public async Task<List<PushLogDto>> ListLogsAsync(int schoolId, int take, CancellationToken ct, long onlyId = 0)
    {
        var list = new List<PushLogDto>();
        if (!await SchemaReadyAsync(ct))
            return list;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand($"""
SELECT TOP ({Math.Clamp(take, 1, 200)}) LogID, Kind, Title, Body, Audience, Targets, Sent, Failed, Expired, Status,
       CreatedAt, FinishedAt, CreatedByName
FROM dbo.Hybrid_Push_Log
WHERE SchoolID = @S AND (@Id = 0 AND Kind IN (N'manual', N'test', N'notice', N'homework', N'result') OR LogID = @Id)
ORDER BY LogID DESC
""", con);
        cmd.Parameters.AddWithValue("@S", schoolId);
        cmd.Parameters.AddWithValue("@Id", onlyId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new PushLogDto
            {
                Id = r.GetInt64(0),
                Kind = r.GetString(1),
                Title = r.GetString(2),
                Body = r.GetString(3),
                Audience = r.IsDBNull(4) ? null : r.GetString(4),
                Targets = r.GetInt32(5),
                Sent = r.GetInt32(6),
                Failed = r.GetInt32(7),
                Expired = r.GetInt32(8),
                Status = r.GetString(9),
                CreatedAt = r.GetDateTime(10),
                FinishedAt = r.IsDBNull(11) ? null : r.GetDateTime(11),
                CreatedBy = r.IsDBNull(12) ? null : r.GetString(12)
            });
        }
        return list;
    }

    public async Task<PushDeviceCountsDto> DeviceCountsAsync(int schoolId, CancellationToken ct)
    {
        var dto = new PushDeviceCountsDto();
        if (!await SchemaReadyAsync(ct))
            return dto;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
SELECT
  COUNT(DISTINCT CASE WHEN UserType = N'Student' THEN StudentID END),
  COUNT(DISTINCT CASE WHEN UserType = N'Student' THEN EndpointHash END),
  COUNT(DISTINCT CASE WHEN UserType = N'Teacher' THEN CONCAT(TeacherID, N':', RegistrationID) END),
  COUNT(DISTINCT CASE WHEN UserType IN (N'Admin', N'Sub-Admin') THEN RegistrationID END)
FROM dbo.Hybrid_Push_Subscription
WHERE SchoolID = @S AND IsActive = 1
""", con);
        cmd.Parameters.AddWithValue("@S", schoolId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (await r.ReadAsync(ct))
        {
            dto.Students = r.GetInt32(0);
            dto.StudentDevices = r.GetInt32(1);
            dto.Teachers = r.GetInt32(2);
            dto.Office = r.GetInt32(3);
        }
        return dto;
    }

    /// <summary>The school's classes with how many of their students (this session year) have a device.</summary>
    public async Task<List<PushClassOptionDto>> ClassOptionsAsync(int schoolId, int educationYearId, bool schemaReady, CancellationToken ct)
    {
        var list = new List<PushClassOptionDto>();
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        var sql = schemaReady
            ? """
SELECT c.ClassID, LTRIM(RTRIM(ISNULL(c.Class, N''))) AS Name,
       (SELECT COUNT(DISTINCT s.StudentID)
        FROM dbo.Hybrid_Push_Subscription AS s
        INNER JOIN dbo.StudentsClass AS sc ON sc.StudentID = s.StudentID
        INNER JOIN dbo.Student AS st ON st.StudentID = sc.StudentID
        WHERE s.SchoolID = @S AND s.IsActive = 1 AND s.UserType = N'Student'
          AND sc.SchoolID = @S AND sc.EducationYearID = @Y AND sc.ClassID = c.ClassID AND st.Status = N'Active') AS Subscribed
FROM dbo.CreateClass AS c
WHERE c.SchoolID = @S
ORDER BY c.SN, c.ClassID
"""
            : """
SELECT c.ClassID, LTRIM(RTRIM(ISNULL(c.Class, N''))) AS Name, 0 AS Subscribed
FROM dbo.CreateClass AS c WHERE c.SchoolID = @S ORDER BY c.SN, c.ClassID
""";
        await using var cmd = new SqlCommand(sql, con) { CommandTimeout = 60 };
        cmd.Parameters.AddWithValue("@S", schoolId);
        cmd.Parameters.AddWithValue("@Y", educationYearId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new PushClassOptionDto { ClassID = r.GetInt32(0), Name = r.GetString(1), Subscribed = Convert.ToInt32(r[2]) });
        return list;
    }

    /// <summary>The school's own classes among <paramref name="classIds"/> (scoping guard).</summary>
    public async Task<List<int>> OwnClassesAsync(int schoolId, IReadOnlyCollection<int> classIds, CancellationToken ct)
    {
        var ids = classIds.Where(x => x > 0).Distinct().Take(500).ToList();
        var own = new List<int>();
        if (ids.Count == 0)
            return own;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand { Connection = con };
        cmd.Parameters.AddWithValue("@S", schoolId);
        var names = ids.Select((id, i) => { cmd.Parameters.AddWithValue("@C" + i, id); return "@C" + i; });
        cmd.CommandText = $"SELECT ClassID FROM dbo.CreateClass WHERE SchoolID = @S AND ClassID IN ({string.Join(",", names)})";
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            own.Add(r.GetInt32(0));
        return own;
    }

    public async Task<string?> ExamNameAsync(int schoolId, int examId, bool cumulative, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand(cumulative
                ? "SELECT TOP (1) CumulativeResultName FROM dbo.Exam_Cumulative_Name WHERE CumulativeNameID = @E AND SchoolID = @S"
                : "SELECT TOP (1) ExamName FROM dbo.Exam_Name WHERE ExamID = @E AND SchoolID = @S", con);
            cmd.Parameters.AddWithValue("@E", examId);
            cmd.Parameters.AddWithValue("@S", schoolId);
            return ((await cmd.ExecuteScalarAsync(ct)) as string)?.Trim();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    public async Task<(string Code, string Name)?> StudentAsync(int schoolId, int studentId, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand(
                "SELECT ISNULL(ID, N''), ISNULL(StudentsName, N'') FROM dbo.Student WHERE StudentID = @Id AND SchoolID = @S", con);
            cmd.Parameters.AddWithValue("@Id", studentId);
            cmd.Parameters.AddWithValue("@S", schoolId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            return await r.ReadAsync(ct) ? (r.GetString(0).Trim(), r.GetString(1).Trim()) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private static string? Cut(string? text, int max) =>
        text is null ? null : text.Length > max ? text[..max] : text;
}
