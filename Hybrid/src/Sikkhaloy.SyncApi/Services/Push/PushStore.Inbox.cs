using System.Collections.Concurrent;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Push;

namespace Sikkhaloy.SyncApi.Services.Push;

/// <summary>
/// Per-person copy of a push (guardian / teacher inbox). One row per recipient, not per phone.
/// The table is created here when it is missing (Database/Push_Inbox_Migration.sql is the same script).
/// </summary>
public sealed partial class PushStore
{
    private const int InboxKeepDays = 7;
    private const int InboxPageSize = 200;

    private int _inboxState;
    private DateTime _inboxCheckedAt = DateTime.MinValue;
    private readonly ConcurrentDictionary<string, DateTime> _inboxBackfill = new();

    public async Task<bool> InboxReadyAsync(CancellationToken ct)
    {
        if (_inboxState == 1)
            return true;
        if (_inboxState == 2 && DateTime.UtcNow - _inboxCheckedAt < TimeSpan.FromMinutes(2))
            return false;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand(InboxSchemaSql, con) { CommandTimeout = 60 };
            await cmd.ExecuteNonQueryAsync(ct);
            _inboxState = 1;
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (await InboxTableExistsAsync(ct))
            {
                _inboxState = 1;
                return true;
            }
            _log.LogWarning(ex, "Push: inbox table is not ready.");
            _inboxState = 2;
            _inboxCheckedAt = DateTime.UtcNow;
            return false;
        }
    }

    private async Task<bool> InboxTableExistsAsync(CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand(
                "SELECT CASE WHEN OBJECT_ID(N'dbo.Hybrid_Push_Inbox', N'U') IS NULL THEN 0 ELSE 1 END", con);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Push: inbox table check failed.");
            return false;
        }
    }

    /// <summary>One inbox row for every person in the audience (even when they have no phone subscribed).</summary>
    public async Task WriteInboxAsync(long logId, string kind, PushAudienceSpec audience, string title, string body, string? url,
        CancellationToken ct)
    {
        if (logId <= 0 || audience.SchoolID <= 0 || !await InboxReadyAsync(ct))
            return;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            if (audience.AllStudents)
                await InsertStudentsAsync(con, logId, audience, kind, title, body, url, null, null, ct);
            else
            {
                var classIds = audience.ClassIds.Where(x => x > 0).Distinct().Take(500).ToList();
                if (classIds.Count > 0)
                    await InsertStudentsAsync(con, logId, audience, kind, title, body, url, classIds, null, ct);
                var studentIds = audience.StudentIds.Where(x => x > 0).Distinct().Take(1500).ToList();
                if (studentIds.Count > 0)
                    await InsertStudentsAsync(con, logId, audience, kind, title, body, url, null, studentIds, ct);
            }
            if (audience.Teachers)
                await InsertRoleAsync(con, logId, audience.SchoolID, kind, title, body, url, teachers: true, ct);
            if (audience.Office)
                await InsertRoleAsync(con, logId, audience.SchoolID, kind, title, body, url, teachers: false, ct);
            if (audience.Donors || audience.RegistrationIds.Count > 0)
                await InsertDonorsAsync(con, logId, audience, kind, title, body, url, ct);
            if (audience.Self is { } me)
                await InsertSelfAsync(con, logId, me, kind, title, body, url, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Push: inbox write failed for log {LogId}.", logId);
        }
    }

    public async Task<PushInboxPageDto> ListInboxAsync(PushUser user, CancellationToken ct)
    {
        if (user.UserType == PushUser.Student && user.StudentID <= 0)
            return new PushInboxPageDto();
        if (user.UserType == PushUser.Teacher && user.TeacherID <= 0 && user.RegistrationID <= 0)
            return new PushInboxPageDto();
        if (user.UserType is not (PushUser.Student or PushUser.Teacher or PushUser.Donor))
            return new PushInboxPageDto();
        if (user.UserType == PushUser.Donor && user.RegistrationID <= 0)
            return new PushInboxPageDto();
        if (!await InboxReadyAsync(ct))
            return new PushInboxPageDto { Error = "push.noSchema" };
        if (user.UserType is PushUser.Student or PushUser.Teacher)
            await BackfillInboxAsync(user, ct);

        var dto = new PushInboxPageDto();
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        var where = UserFilter(user);
        await using (var count = new SqlCommand($"SELECT COUNT(*) FROM dbo.Hybrid_Push_Inbox AS i WHERE {where} AND i.ReadAt IS NULL", con))
        {
            AddUser(count, user);
            dto.Unread = Convert.ToInt32(await count.ExecuteScalarAsync(ct));
        }
        await using var cmd = new SqlCommand($"""
SELECT TOP ({InboxPageSize}) i.InboxID, i.LogID, i.Kind, i.Title, i.Body, i.Url, i.CreatedAt,
       CASE WHEN i.ReadAt IS NULL THEN 1 ELSE 0 END, i.AudioUrl, i.RingtoneUrl
FROM dbo.Hybrid_Push_Inbox AS i
WHERE {where}
ORDER BY i.CreatedAt DESC, i.InboxID DESC
""", con);
        AddUser(cmd, user);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            dto.Items.Add(new PushInboxItemDto
            {
                Id = reader.GetInt64(0),
                LogId = reader.GetInt64(1),
                Kind = reader.GetString(2),
                Title = reader.GetString(3),
                Body = reader.GetString(4),
                Url = reader.IsDBNull(5) ? null : reader.GetString(5),
                CreatedAt = reader.GetDateTime(6),
                Unread = reader.GetInt32(7) == 1,
                AudioUrl = reader.IsDBNull(8) ? null : reader.GetString(8),
                RingtoneUrl = reader.IsDBNull(9) ? null : reader.GetString(9)
            });
        }
        return dto;
    }

    public async Task SetInboxMediaAsync(long logId, string? audioUrl, string? ringtoneUrl, CancellationToken ct)
    {
        if (logId <= 0 || (string.IsNullOrWhiteSpace(audioUrl) && string.IsNullOrWhiteSpace(ringtoneUrl)))
            return;
        if (!await InboxReadyAsync(ct))
            return;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("""
UPDATE dbo.Hybrid_Push_Inbox
SET AudioUrl = COALESCE(@A, AudioUrl), RingtoneUrl = COALESCE(@R, RingtoneUrl)
WHERE LogID = @Log
""", con);
            cmd.Parameters.AddWithValue("@Log", logId);
            cmd.Parameters.Add("@A", System.Data.SqlDbType.NVarChar, 300).Value = (object?)Cut(audioUrl, 300) ?? DBNull.Value;
            cmd.Parameters.Add("@R", System.Data.SqlDbType.NVarChar, 300).Value = (object?)Cut(ringtoneUrl, 300) ?? DBNull.Value;
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Push: could not store voice files for log {LogId}.", logId);
        }
    }

    public async Task<bool> MarkInboxReadAsync(PushUser user, long inboxId, CancellationToken ct)
    {
        if (inboxId <= 0 || !await InboxReadyAsync(ct))
            return false;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand($"""
UPDATE i
SET ReadAt = COALESCE(i.ReadAt, GETDATE())
FROM dbo.Hybrid_Push_Inbox AS i
WHERE i.InboxID = @Id AND {UserFilter(user)}
""", con);
        cmd.Parameters.AddWithValue("@Id", inboxId);
        AddUser(cmd, user);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    /// <summary>Same write as <see cref="MarkInboxReadAsync"/>, keyed by send-log for the lock-screen heard URL.</summary>
    public async Task<bool> MarkInboxReadByLogAsync(PushUser user, long logId, CancellationToken ct)
    {
        if (logId <= 0 || !await InboxReadyAsync(ct))
            return false;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand($"""
UPDATE i
SET ReadAt = COALESCE(i.ReadAt, GETDATE())
FROM dbo.Hybrid_Push_Inbox AS i
WHERE i.LogID = @Log AND {UserFilter(user)}
""", con);
        cmd.Parameters.AddWithValue("@Log", logId);
        AddUser(cmd, user);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    public async Task<int> MarkInboxAllReadAsync(PushUser user, CancellationToken ct)
    {
        if (!await InboxReadyAsync(ct))
            return 0;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand($"""
UPDATE i
SET ReadAt = GETDATE()
FROM dbo.Hybrid_Push_Inbox AS i
WHERE {UserFilter(user)} AND i.ReadAt IS NULL
""", con);
        AddUser(cmd, user);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task BackfillInboxAsync(PushUser user, CancellationToken ct)
    {
        var key = $"{user.SchoolID}:{user.UserType}:{user.StudentID}:{user.TeacherID}:{user.RegistrationID}";
        if (_inboxBackfill.TryGetValue(key, out var at) && DateTime.UtcNow - at < TimeSpan.FromHours(6))
            return;
        if (!await SchemaReadyAsync(ct))
            return;
        _inboxBackfill[key] = DateTime.UtcNow;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            var sql = user.UserType == PushUser.Student ? StudentBackfillSql : TeacherBackfillSql;
            await using var cmd = new SqlCommand(sql, con) { CommandTimeout = 60 };
            AddUser(cmd, user);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _inboxBackfill.TryRemove(key, out _);
            _log.LogWarning(ex, "Push: inbox backfill failed for {UserType} {Id}.", user.UserType,
                user.UserType == PushUser.Student ? user.StudentID : user.TeacherID);
        }
    }

    private async Task InsertStudentsAsync(SqlConnection con, long logId, PushAudienceSpec audience, string kind, string title,
        string body, string? url, IReadOnlyList<int>? classIds, IReadOnlyList<int>? studentIds, CancellationToken ct)
    {
        await using var cmd = new SqlCommand { Connection = con, CommandTimeout = 120 };
        AddMessage(cmd, logId, audience.SchoolID, kind, title, body, url);
        var extra = "";
        if (classIds is { Count: > 0 })
        {
            cmd.Parameters.AddWithValue("@Y", audience.EducationYearID);
            var names = classIds.Select((id, i) => { cmd.Parameters.AddWithValue("@C" + i, id); return "@C" + i; });
            extra = $"""
 AND st.StudentID IN (
    SELECT sc.StudentID FROM dbo.StudentsClass AS sc
    WHERE sc.SchoolID = @S AND sc.EducationYearID = @Y AND sc.ClassID IN ({string.Join(",", names)}))
""";
        }
        else if (studentIds is { Count: > 0 })
        {
            var names = studentIds.Select((id, i) => { cmd.Parameters.AddWithValue("@St" + i, id); return "@St" + i; });
            extra = $" AND st.StudentID IN ({string.Join(",", names)})";
        }
        cmd.CommandText = $"""
INSERT INTO dbo.Hybrid_Push_Inbox
    (LogID, SchoolID, UserType, RegistrationID, StudentID, TeacherID, Kind, Title, Body, Url)
SELECT @Log, @S, N'Student', 0, st.StudentID, 0, @K, @Ti, @Bo, @U
FROM dbo.Student AS st
WHERE st.SchoolID = @S AND st.Status = N'Active'{extra}
  AND NOT EXISTS (
      SELECT 1 FROM dbo.Hybrid_Push_Inbox AS i
      WHERE i.LogID = @Log AND i.SchoolID = @S AND i.UserType = N'Student' AND i.StudentID = st.StudentID)
""";
        await ExecuteIgnoreDuplicateAsync(cmd, ct);
    }

    private async Task InsertRoleAsync(SqlConnection con, long logId, int schoolId, string kind, string title, string body,
        string? url, bool teachers, CancellationToken ct)
    {
        await using var cmd = new SqlCommand { Connection = con, CommandTimeout = 60 };
        AddMessage(cmd, logId, schoolId, kind, title, body, url);
        cmd.CommandText = teachers
            ? """
INSERT INTO dbo.Hybrid_Push_Inbox
    (LogID, SchoolID, UserType, RegistrationID, StudentID, TeacherID, Kind, Title, Body, Url)
SELECT @Log, @S, N'Teacher', t.TeacherRegistrationID, 0, t.TeacherID, @K, @Ti, @Bo, @U
FROM dbo.Teacher AS t
INNER JOIN dbo.Registration AS r ON t.TeacherRegistrationID = r.RegistrationID
WHERE r.SchoolID = @S AND r.Category = N'Teacher' AND r.Validation = N'Valid' AND t.TeacherID > 0
  AND NOT EXISTS (
      SELECT 1 FROM dbo.Hybrid_Push_Inbox AS i
      WHERE i.LogID = @Log AND i.SchoolID = @S AND i.UserType = N'Teacher' AND i.TeacherID = t.TeacherID)
"""
            : """
INSERT INTO dbo.Hybrid_Push_Inbox
    (LogID, SchoolID, UserType, RegistrationID, StudentID, TeacherID, Kind, Title, Body, Url)
SELECT @Log, @S, r.Category, r.RegistrationID, 0, 0, @K, @Ti, @Bo, @U
FROM dbo.Registration AS r
WHERE r.SchoolID = @S AND r.Validation = N'Valid' AND r.Category IN (N'Admin', N'Sub-Admin')
  AND NOT EXISTS (
      SELECT 1 FROM dbo.Hybrid_Push_Inbox AS i
      WHERE i.LogID = @Log AND i.SchoolID = @S AND i.UserType = r.Category AND i.RegistrationID = r.RegistrationID
        AND i.StudentID = 0 AND i.TeacherID = 0)
""";
        await ExecuteIgnoreDuplicateAsync(cmd, ct);
    }

    private async Task InsertDonorsAsync(SqlConnection con, long logId, PushAudienceSpec audience, string kind, string title,
        string body, string? url, CancellationToken ct)
    {
        await using var cmd = new SqlCommand { Connection = con, CommandTimeout = 60 };
        AddMessage(cmd, logId, audience.SchoolID, kind, title, body, url);
        var limit = "";
        if (!audience.Donors)
        {
            var ids = audience.RegistrationIds.Where(x => x > 0).Distinct().Take(1500).ToList();
            if (ids.Count == 0)
                return;
            var names = ids.Select((id, i) => { cmd.Parameters.AddWithValue("@D" + i, id); return "@D" + i; });
            limit = $" AND r.RegistrationID IN ({string.Join(",", names)})";
        }
        cmd.CommandText = $"""
INSERT INTO dbo.Hybrid_Push_Inbox
    (LogID, SchoolID, UserType, RegistrationID, StudentID, TeacherID, Kind, Title, Body, Url)
SELECT @Log, @S, N'Donor', r.RegistrationID, 0, 0, @K, @Ti, @Bo, @U
FROM dbo.Registration AS r
WHERE r.SchoolID = @S AND r.Category = N'Donor' AND r.Validation = N'Valid'{limit}
  AND NOT EXISTS (
      SELECT 1 FROM dbo.Hybrid_Push_Inbox AS i
      WHERE i.LogID = @Log AND i.SchoolID = @S AND i.UserType = N'Donor' AND i.RegistrationID = r.RegistrationID)
""";
        await ExecuteIgnoreDuplicateAsync(cmd, ct);
    }

    private async Task InsertSelfAsync(SqlConnection con, long logId, PushUser user, string kind, string title, string body,
        string? url, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("""
INSERT INTO dbo.Hybrid_Push_Inbox
    (LogID, SchoolID, UserType, RegistrationID, StudentID, TeacherID, Kind, Title, Body, Url)
SELECT @Log, @S, @T, @R, @St, @Te, @K, @Ti, @Bo, @U
WHERE NOT EXISTS (
    SELECT 1 FROM dbo.Hybrid_Push_Inbox AS i
    WHERE i.LogID = @Log AND i.SchoolID = @S AND i.UserType = @T
      AND i.RegistrationID = @R AND i.StudentID = @St AND i.TeacherID = @Te)
""", con);
        AddMessage(cmd, logId, user.SchoolID, kind, title, body, url);
        AddUser(cmd, user);
        await ExecuteIgnoreDuplicateAsync(cmd, ct);
    }

    private static async Task ExecuteIgnoreDuplicateAsync(SqlCommand cmd, CancellationToken ct)
    {
        try
        {
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
        }
    }

    private static void AddMessage(SqlCommand cmd, long logId, int schoolId, string kind, string title, string body, string? url)
    {
        cmd.Parameters.AddWithValue("@Log", logId);
        cmd.Parameters.AddWithValue("@S", schoolId);
        cmd.Parameters.Add("@K", System.Data.SqlDbType.NVarChar, 20).Value = Cut(kind, 20) ?? "";
        cmd.Parameters.Add("@Ti", System.Data.SqlDbType.NVarChar, 200).Value = Cut(title, 200) ?? "";
        cmd.Parameters.Add("@Bo", System.Data.SqlDbType.NVarChar, 1000).Value = Cut(body, 1000) ?? "";
        cmd.Parameters.Add("@U", System.Data.SqlDbType.NVarChar, 300).Value = (object?)Cut(url, 300) ?? DBNull.Value;
    }

    private static void AddUser(SqlCommand cmd, PushUser user)
    {
        if (!cmd.Parameters.Contains("@S"))
            cmd.Parameters.AddWithValue("@S", user.SchoolID);
        cmd.Parameters.AddWithValue("@T", user.UserType);
        cmd.Parameters.AddWithValue("@R", user.RegistrationID);
        cmd.Parameters.AddWithValue("@St", user.StudentID);
        cmd.Parameters.AddWithValue("@Te", user.TeacherID);
    }

    private static string UserFilter(PushUser user) => user.UserType switch
    {
        PushUser.Student => "i.SchoolID = @S AND i.UserType = N'Student' AND i.StudentID = @St",
        PushUser.Teacher when user.TeacherID > 0 => "i.SchoolID = @S AND i.UserType = N'Teacher' AND i.TeacherID = @Te",
        PushUser.Teacher => "i.SchoolID = @S AND i.UserType = N'Teacher' AND i.RegistrationID = @R",
        _ => "i.SchoolID = @S AND i.UserType = @T AND i.RegistrationID = @R AND i.StudentID = 0 AND i.TeacherID = 0"
    };

    private static string StudentBackfillSql => $"""
INSERT INTO dbo.Hybrid_Push_Inbox
    (LogID, SchoolID, UserType, RegistrationID, StudentID, TeacherID, Kind, Title, Body, Url, CreatedAt)
SELECT TOP ({InboxPageSize}) l.LogID, l.SchoolID, N'Student', 0, @St, 0, l.Kind, l.Title, l.Body, l.Url, l.CreatedAt
FROM dbo.Hybrid_Push_Log AS l
WHERE l.SchoolID = @S
  AND l.CreatedAt >= DATEADD(day, -{InboxKeepDays}, GETDATE())
  AND l.Status NOT IN (N'dropped', N'skipped')
  AND NOT EXISTS (
      SELECT 1 FROM dbo.Hybrid_Push_Inbox AS i
      WHERE i.LogID = l.LogID AND i.SchoolID = @S AND i.UserType = N'Student' AND i.StudentID = @St)
  AND (
      l.Audience = N'student:' + CAST(@St AS nvarchar(20))
      OR (l.Audience LIKE N'students:%'
          AND CHARINDEX(N',' + CAST(@St AS nvarchar(20)) + N',',
                         N',' + SUBSTRING(l.Audience, 10, 200) + N',') > 0)
      OR l.Audience IN (N'guardians', N'all')
      OR (@R > 0 AND l.Audience = N'self' AND l.CreatedBy = @R)
      OR EXISTS (
          SELECT 1 FROM dbo.StudentsClass AS sc
          WHERE sc.SchoolID = @S AND sc.StudentID = @St
            AND (
                l.Audience = N'class:' + CAST(sc.ClassID AS nvarchar(20))
                OR (l.Audience LIKE N'classes:%'
                    AND CHARINDEX(N',' + CAST(sc.ClassID AS nvarchar(20)) + N',',
                                   N',' + SUBSTRING(l.Audience, 9, 200) + N',') > 0)
            ))
  )
ORDER BY l.CreatedAt DESC
""";

    private static string TeacherBackfillSql => $"""
INSERT INTO dbo.Hybrid_Push_Inbox
    (LogID, SchoolID, UserType, RegistrationID, StudentID, TeacherID, Kind, Title, Body, Url, CreatedAt)
SELECT TOP ({InboxPageSize}) l.LogID, l.SchoolID, N'Teacher', @R, 0, @Te, l.Kind, l.Title, l.Body, l.Url, l.CreatedAt
FROM dbo.Hybrid_Push_Log AS l
WHERE l.SchoolID = @S
  AND l.CreatedAt >= DATEADD(day, -{InboxKeepDays}, GETDATE())
  AND l.Status NOT IN (N'dropped', N'skipped')
  AND NOT EXISTS (
      SELECT 1 FROM dbo.Hybrid_Push_Inbox AS i
      WHERE i.LogID = l.LogID AND i.SchoolID = @S AND i.UserType = N'Teacher'
        AND ((@Te > 0 AND i.TeacherID = @Te) OR (@Te = 0 AND i.RegistrationID = @R)))
  AND (
      l.Audience IN (N'teachers', N'all')
      OR (@R > 0 AND l.Audience = N'self' AND l.CreatedBy = @R)
  )
ORDER BY l.CreatedAt DESC
""";

    private const string InboxSchemaSql = """
IF OBJECT_ID(N'dbo.Hybrid_Push_Inbox', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hybrid_Push_Inbox
    (
        InboxID         bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Hybrid_Push_Inbox PRIMARY KEY CLUSTERED,
        LogID           bigint         NOT NULL,
        SchoolID        int            NOT NULL,
        UserType        nvarchar(20)   NOT NULL,
        RegistrationID  int            NOT NULL CONSTRAINT DF_Hybrid_Push_Inbox_Reg DEFAULT (0),
        StudentID       int            NOT NULL CONSTRAINT DF_Hybrid_Push_Inbox_Student DEFAULT (0),
        TeacherID       int            NOT NULL CONSTRAINT DF_Hybrid_Push_Inbox_Teacher DEFAULT (0),
        Kind            nvarchar(20)   NOT NULL,
        Title           nvarchar(200)  NOT NULL CONSTRAINT DF_Hybrid_Push_Inbox_Title DEFAULT (N''),
        Body            nvarchar(1000) NOT NULL CONSTRAINT DF_Hybrid_Push_Inbox_Body DEFAULT (N''),
        Url             nvarchar(300)  NULL,
        AudioUrl        nvarchar(300)  NULL,
        RingtoneUrl     nvarchar(300)  NULL,
        CreatedAt       datetime       NOT NULL CONSTRAINT DF_Hybrid_Push_Inbox_Created DEFAULT (GETDATE()),
        ReadAt          datetime       NULL
    );
END
IF COL_LENGTH(N'dbo.Hybrid_Push_Inbox', N'AudioUrl') IS NULL
    ALTER TABLE dbo.Hybrid_Push_Inbox ADD AudioUrl nvarchar(300) NULL;
IF COL_LENGTH(N'dbo.Hybrid_Push_Inbox', N'RingtoneUrl') IS NULL
    ALTER TABLE dbo.Hybrid_Push_Inbox ADD RingtoneUrl nvarchar(300) NULL;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Push_Inbox') AND name = N'UX_Hybrid_Push_Inbox_User')
    CREATE UNIQUE NONCLUSTERED INDEX UX_Hybrid_Push_Inbox_User
        ON dbo.Hybrid_Push_Inbox (LogID, SchoolID, UserType, RegistrationID, StudentID, TeacherID);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Push_Inbox') AND name = N'IX_Hybrid_Push_Inbox_Lookup')
    CREATE NONCLUSTERED INDEX IX_Hybrid_Push_Inbox_Lookup
        ON dbo.Hybrid_Push_Inbox (SchoolID, UserType, StudentID, TeacherID, RegistrationID, CreatedAt DESC)
        INCLUDE (ReadAt, Kind, LogID);
""";
}
