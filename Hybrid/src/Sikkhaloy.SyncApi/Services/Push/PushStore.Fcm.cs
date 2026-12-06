using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Push;

namespace Sikkhaloy.SyncApi.Services.Push;

public sealed partial class PushStore
{
    public sealed record FcmDevice(long Id, string Token, string UserType, int RegistrationID, int StudentID, int TeacherID, int EmployeeID);

    public async Task<bool> SaveFcmAsync(PushUser user, string token, CancellationToken ct)
    {
        token = (token ?? "").Trim();
        if (token.Length < 20 || token.Length > 512 || !await FcmReadyAsync(ct))
            return false;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        const string sql = """
UPDATE dbo.Hybrid_Push_Fcm
SET Token = @Token, LastSeen = GETDATE(), IsActive = 1, FailCount = 0, LastError = NULL
WHERE TokenHash = @Hash AND SchoolID = @S AND UserType = @T
  AND RegistrationID = @R AND StudentID = @St AND TeacherID = @Te;
IF @@ROWCOUNT = 0
    INSERT INTO dbo.Hybrid_Push_Fcm
        (SchoolID, UserType, RegistrationID, StudentID, TeacherID, Token, TokenHash)
    VALUES (@S, @T, @R, @St, @Te, @Token, @Hash);
-- one phone shows one school: a sign-in of another school switches this token off for the old school
UPDATE dbo.Hybrid_Push_Fcm SET IsActive = 0, LastError = N'other school signed in'
WHERE TokenHash = @Hash AND SchoolID <> @S AND IsActive = 1;
""";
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
            cmd.Parameters.AddWithValue("@Token", token);
            cmd.Parameters.Add("@Hash", System.Data.SqlDbType.Binary, 32).Value = hash;
            await cmd.ExecuteNonQueryAsync(ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Push: could not save an app token.");
            return false;
        }
    }

    public async Task<List<FcmDevice>> LoadFcmAsync(PushAudienceSpec spec, CancellationToken ct)
    {
        var list = new List<FcmDevice>();
        if (spec.SchoolID <= 0 || !await FcmReadyAsync(ct))
            return list;
        var parts = new List<string>();
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand { Connection = con, CommandTimeout = 60 };
        cmd.Parameters.AddWithValue("@S", spec.SchoolID);
        cmd.Parameters.AddWithValue("@Y", spec.EducationYearID);
        const string cols = "f.FcmID, f.Token, f.UserType, f.RegistrationID, f.StudentID, f.TeacherID";
        const string active = "f.SchoolID = @S AND f.IsActive = 1";
        if (spec.AllStudents)
        {
            parts.Add($"""
SELECT {cols} FROM dbo.Hybrid_Push_Fcm AS f
INNER JOIN dbo.Student AS st ON st.StudentID = f.StudentID AND st.SchoolID = @S
WHERE {active} AND f.UserType = N'Student' AND st.Status = N'Active'
""");
        }
        else
        {
            var classIds = spec.ClassIds.Where(x => x > 0).Distinct().Take(500).ToList();
            if (classIds.Count > 0)
            {
                var names = classIds.Select((id, i) => { cmd.Parameters.AddWithValue("@Fc" + i, id); return "@Fc" + i; });
                parts.Add($"""
SELECT {cols} FROM dbo.Hybrid_Push_Fcm AS f
WHERE {active} AND f.UserType = N'Student' AND f.StudentID IN (
    SELECT sc.StudentID FROM dbo.StudentsClass AS sc
    INNER JOIN dbo.Student AS st ON st.StudentID = sc.StudentID
    WHERE sc.SchoolID = @S AND sc.EducationYearID = @Y AND st.Status = N'Active'
      AND sc.ClassID IN ({string.Join(",", names)}))
""");
            }
            var studentIds = spec.StudentIds.Where(x => x > 0).Distinct().Take(1500).ToList();
            if (studentIds.Count > 0)
            {
                var names = studentIds.Select((id, i) => { cmd.Parameters.AddWithValue("@Fs" + i, id); return "@Fs" + i; });
                parts.Add($"""
SELECT {cols} FROM dbo.Hybrid_Push_Fcm AS f
WHERE {active} AND f.UserType = N'Student' AND f.StudentID IN ({string.Join(",", names)})
""");
            }
        }
        if (spec.Teachers)
            parts.Add($"SELECT {cols} FROM dbo.Hybrid_Push_Fcm AS f WHERE {active} AND f.UserType = N'Teacher'");
        if (spec.Office)
            parts.Add($"SELECT {cols} FROM dbo.Hybrid_Push_Fcm AS f WHERE {active} AND f.UserType IN (N'Admin', N'Sub-Admin')");
        if (spec.Donors)
            parts.Add($"SELECT {cols} FROM dbo.Hybrid_Push_Fcm AS f WHERE {active} AND f.UserType = N'Donor'");
        var registrationIds = spec.RegistrationIds.Where(x => x > 0).Distinct().Take(1500).ToList();
        if (registrationIds.Count > 0)
        {
            var names = registrationIds.Select((id, i) => { cmd.Parameters.AddWithValue("@Fr" + i, id); return "@Fr" + i; });
            parts.Add($"""
SELECT {cols} FROM dbo.Hybrid_Push_Fcm AS f
WHERE {active} AND f.UserType = N'Donor' AND f.RegistrationID IN ({string.Join(",", names)})
""");
        }
        if (spec.Self is { } me)
        {
            cmd.Parameters.AddWithValue("@FmT", me.UserType);
            cmd.Parameters.AddWithValue("@FmR", me.RegistrationID);
            cmd.Parameters.AddWithValue("@FmSt", me.StudentID);
            cmd.Parameters.AddWithValue("@FmTe", me.TeacherID);
            parts.Add($"""
SELECT {cols} FROM dbo.Hybrid_Push_Fcm AS f
WHERE {active} AND f.UserType = @FmT AND f.RegistrationID = @FmR AND f.StudentID = @FmSt AND f.TeacherID = @FmTe
""");
        }
        if (parts.Count == 0)
            return list;
        cmd.CommandText = string.Join("\nUNION\n", parts);
        try
        {
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                list.Add(new FcmDevice(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? "" : reader.GetString(2),
                    reader.IsDBNull(3) ? 0 : reader.GetInt32(3),
                    reader.IsDBNull(4) ? 0 : reader.GetInt32(4),
                    reader.IsDBNull(5) ? 0 : reader.GetInt32(5),
                    0));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Push: could not load app tokens.");
        }
        return list;
    }


    public async Task RemoveFcmAsync(PushUser user, string token, CancellationToken ct)
    {
        token = (token ?? "").Trim();
        if (token.Length < 20 || token.Length > 512 || !await FcmReadyAsync(ct))
            return;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        const string sql = """
UPDATE dbo.Hybrid_Push_Fcm
SET IsActive = 0, LastError = N'unregistered'
WHERE TokenHash = @Hash AND SchoolID = @S AND UserType = @T
  AND RegistrationID = @R AND StudentID = @St AND TeacherID = @Te;
""";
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
            cmd.Parameters.Add("@Hash", System.Data.SqlDbType.Binary, 32).Value = hash;
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Push: could not remove an app token.");
        }
    }

    public async Task DeactivateFcmAsync(IReadOnlyCollection<long> ids, CancellationToken ct)
    {
        if (ids.Count == 0 || !await FcmReadyAsync(ct))
            return;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand { Connection = con };
            var names = ids.Distinct().Take(500).Select((id, i) => { cmd.Parameters.AddWithValue("@I" + i, id); return "@I" + i; });
            cmd.CommandText = $"UPDATE dbo.Hybrid_Push_Fcm SET IsActive = 0, LastError = N'unregistered' WHERE FcmID IN ({string.Join(",", names)})";
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Push: could not switch off an app token.");
        }
    }

    private async Task<bool> FcmReadyAsync(CancellationToken ct)
    {
        if (!await SchemaReadyAsync(ct))
            return false;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("""
IF OBJECT_ID(N'dbo.Hybrid_Push_Fcm', N'U') IS NULL
CREATE TABLE dbo.Hybrid_Push_Fcm (
    FcmID           bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Hybrid_Push_Fcm PRIMARY KEY,
    SchoolID        int            NOT NULL,
    UserType        nvarchar(20)   NOT NULL,
    RegistrationID  int            NOT NULL CONSTRAINT DF_Hybrid_Push_Fcm_Reg DEFAULT (0),
    StudentID       int            NOT NULL CONSTRAINT DF_Hybrid_Push_Fcm_St DEFAULT (0),
    TeacherID       int            NOT NULL CONSTRAINT DF_Hybrid_Push_Fcm_Te DEFAULT (0),
    Token           nvarchar(512)  NOT NULL,
    TokenHash       binary(32)     NOT NULL,
    IsActive        bit            NOT NULL CONSTRAINT DF_Hybrid_Push_Fcm_On DEFAULT (1),
    FailCount       int            NOT NULL CONSTRAINT DF_Hybrid_Push_Fcm_Fail DEFAULT (0),
    LastError       nvarchar(300)  NULL,
    LastSeen        datetime       NOT NULL CONSTRAINT DF_Hybrid_Push_Fcm_Seen DEFAULT (GETDATE())
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Hybrid_Push_Fcm_User' AND object_id = OBJECT_ID(N'dbo.Hybrid_Push_Fcm'))
    CREATE UNIQUE INDEX UX_Hybrid_Push_Fcm_User
        ON dbo.Hybrid_Push_Fcm (TokenHash, SchoolID, UserType, RegistrationID, StudentID, TeacherID);
""", con);
            await cmd.ExecuteNonQueryAsync(ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Push: app-token table is not ready.");
            return false;
        }
    }
}
