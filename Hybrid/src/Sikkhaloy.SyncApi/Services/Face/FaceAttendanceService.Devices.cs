using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Face;

namespace Sikkhaloy.SyncApi.Services.Face;

/// <summary>A registered gate tablet / phone, resolved from its token.</summary>
public sealed record FaceDeviceInfo(int DeviceID, int SchoolID, string Name, string Kind);

public sealed partial class FaceAttendanceService
{
    private const int MaxDevicesPerSchool = 50;

    private static byte[] HashToken(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    // ------------------------------------------------------------------ admin: devices

    public async Task<FaceDevicesPageDto> ListDevicesAsync(SessionSnapshot session, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            if (!await SchemaReadyAsync(con, ct))
                return new FaceDevicesPageDto { SchemaReady = false };
            var settings = await LoadSettingsAsync(con, null, session.SchoolID, ct);
            var dto = new FaceDevicesPageDto { GeofenceSet = settings.GeofenceSet, KioskEnabled = settings.KioskEnabled };
            await using var cmd = new SqlCommand("""
SELECT DeviceID, Name, Kind, CreatedAt, LastSeen, LastInside, IsActive, RevokedAt
FROM dbo.Hybrid_Face_Device WHERE SchoolID = @SchoolID
ORDER BY IsActive DESC, DeviceID DESC
""", con);
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                dto.Devices.Add(new FaceDeviceDto
                {
                    DeviceID = reader.GetInt32(0),
                    Name = reader.GetString(1),
                    Kind = reader.GetString(2),
                    CreatedAt = reader.GetDateTime(3),
                    LastSeen = reader.IsDBNull(4) ? null : reader.GetDateTime(4),
                    LastInside = reader.IsDBNull(5) ? null : reader.GetBoolean(5),
                    IsActive = reader.GetBoolean(6),
                    RevokedAt = reader.IsDBNull(7) ? null : reader.GetDateTime(7)
                });
            }
            return dto;
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face device list failed.");
            return new FaceDevicesPageDto { LoadError = "face.dbError" };
        }
    }

    /// <summary>Register a device and return its token once (only the SHA-256 is stored).</summary>
    public async Task<FaceDeviceCreateResult> CreateDeviceAsync(
        SessionSnapshot session, FaceDeviceCreateRequest? request, CancellationToken ct)
    {
        var name = Trunc(request?.Name, 100);
        if (name.Length == 0)
            return new FaceDeviceCreateResult { Error = "face.needName" };
        var kind = request?.Kind == FaceSources.Phone ? FaceSources.Phone : FaceSources.Kiosk;
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            if (!await SchemaReadyAsync(con, ct))
                return new FaceDeviceCreateResult { Error = "face.noSchema" };
            await using (var count = new SqlCommand(
                "SELECT COUNT(*) FROM dbo.Hybrid_Face_Device WHERE SchoolID = @SchoolID AND IsActive = 1", con))
            {
                count.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                if (Convert.ToInt32(await count.ExecuteScalarAsync(ct)) >= MaxDevicesPerSchool)
                    return new FaceDeviceCreateResult { Error = "face.tooManyDevices" };
            }
            await using var cmd = new SqlCommand("""
INSERT INTO dbo.Hybrid_Face_Device (SchoolID, Name, Kind, TokenHash, CreatedBy)
VALUES (@SchoolID, @Name, @Kind, @Hash, @User);
SELECT CAST(SCOPE_IDENTITY() AS int);
""", con);
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            cmd.Parameters.Add("@Name", SqlDbType.NVarChar, 100).Value = name;
            cmd.Parameters.Add("@Kind", SqlDbType.NVarChar, 10).Value = kind;
            cmd.Parameters.Add("@Hash", SqlDbType.Binary, 32).Value = HashToken(token);
            cmd.Parameters.Add("@User", SqlDbType.NVarChar, 100).Value = Trunc(session.UserName, 100);
            var id = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
            return new FaceDeviceCreateResult { Succeeded = true, DeviceID = id, Token = token };
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face device create failed.");
            return new FaceDeviceCreateResult { Error = "face.dbError" };
        }
    }

    public async Task<FaceResult> RevokeDeviceAsync(SessionSnapshot session, int deviceId, CancellationToken ct)
    {
        if (deviceId <= 0)
            return Fail("face.badRequest");
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            if (!await SchemaReadyAsync(con, ct))
                return Fail("face.noSchema");
            await using var cmd = new SqlCommand("""
UPDATE dbo.Hybrid_Face_Device SET IsActive = 0, RevokedAt = GETDATE()
WHERE DeviceID = @Id AND SchoolID = @SchoolID AND IsActive = 1
""", con);
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = deviceId;
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            return await cmd.ExecuteNonQueryAsync(ct) > 0 ? new FaceResult { Succeeded = true } : Fail("face.deviceNotFound");
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face device revoke failed.");
            return Fail("face.dbError");
        }
    }

    /// <summary>
    /// Deletes ONE revoked gate device of this school (an active one must be revoked first). Only the device row goes: punches, attendance rows and the review list keep
    /// their DeviceID value (there is no foreign key; the review list reads the device name with a LEFT JOIN and shows no name for a deleted device). School-scoped.
    /// </summary>
    public async Task<FaceResult> DeleteDeviceAsync(SessionSnapshot session, int deviceId, CancellationToken ct)
    {
        if (deviceId <= 0)
            return Fail("face.badRequest");
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            if (!await SchemaReadyAsync(con, ct))
                return Fail("face.noSchema");
            return await DeleteDeviceCoreAsync(con, null, session.SchoolID, deviceId, ct);
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face device delete failed.");
            return Fail("face.dbError");
        }
    }

    /// <summary>Deletes every revoked device of this school (active ones are never touched). <see cref="FaceResult.Id"/> = how many were removed.</summary>
    public async Task<FaceResult> DeleteRevokedDevicesAsync(SessionSnapshot session, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            if (!await SchemaReadyAsync(con, ct))
                return Fail("face.noSchema");
            return await DeleteRevokedCoreAsync(con, null, session.SchoolID, ct);
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face revoked devices delete failed.");
            return Fail("face.dbError");
        }
    }

    public static async Task<FaceResult> DeleteDeviceCoreAsync(SqlConnection con, SqlTransaction? tx, int schoolId, int deviceId, CancellationToken ct)
    {
        await using (var cmd = new SqlCommand("DELETE FROM dbo.Hybrid_Face_Device WHERE DeviceID = @Id AND SchoolID = @SchoolID AND IsActive = 0", con, tx))
        {
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = deviceId;
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            if (await cmd.ExecuteNonQueryAsync(ct) > 0)
                return new FaceResult { Succeeded = true, Id = 1 };
        }
        await using var probe = new SqlCommand("SELECT IsActive FROM dbo.Hybrid_Face_Device WHERE DeviceID = @Id AND SchoolID = @SchoolID", con, tx);
        probe.Parameters.Add("@Id", SqlDbType.Int).Value = deviceId;
        probe.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        return await probe.ExecuteScalarAsync(ct) is null ? Fail("face.deviceNotFound") : Fail("face.deviceActive");     // another school's device looks like "not found"
    }

    public static async Task<FaceResult> DeleteRevokedCoreAsync(SqlConnection con, SqlTransaction? tx, int schoolId, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("DELETE FROM dbo.Hybrid_Face_Device WHERE SchoolID = @SchoolID AND IsActive = 0", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        return new FaceResult { Succeeded = true, Id = await cmd.ExecuteNonQueryAsync(ct) };
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // ------------------------------------------------------------------ device auth (X-Face-Device)

    /// <summary>The active device owning this token, or null (unknown / revoked / schema missing).</summary>
    public async Task<FaceDeviceInfo?> AuthenticateDeviceAsync(string? token, CancellationToken ct)
    {
        token = (token ?? "").Trim();
        if (token.Length is < 20 or > 100)
            return null;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            if (!await SchemaReadyAsync(con, ct))
                return null;
            FaceDeviceInfo? info = null;
            await using (var cmd = new SqlCommand(
                "SELECT DeviceID, SchoolID, Name, Kind FROM dbo.Hybrid_Face_Device WHERE TokenHash = @Hash AND IsActive = 1", con))
            {
                cmd.Parameters.Add("@Hash", SqlDbType.Binary, 32).Value = HashToken(token);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                    info = new FaceDeviceInfo(reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3));
            }
            if (info is not null && (!DeviceSeen.TryGetValue(info.DeviceID, out var seen) || DateTime.UtcNow - seen > TimeSpan.FromSeconds(45)))
            {
                DeviceSeen[info.DeviceID] = DateTime.UtcNow;
                await using var touch = new SqlCommand("UPDATE dbo.Hybrid_Face_Device SET LastSeen = GETDATE() WHERE DeviceID = @Id", con);
                touch.Parameters.Add("@Id", SqlDbType.Int).Value = info.DeviceID;
                await touch.ExecuteNonQueryAsync(ct);
            }
            return info;
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face device auth failed.");
            return null;
        }
    }

    // ------------------------------------------------------------------ gate tablet: config + roster

    public async Task<FaceKioskConfigDto> GetKioskConfigAsync(FaceDeviceInfo device, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            var settings = await LoadSettingsAsync(con, null, device.SchoolID, ct);
            string school = "", logoVersion = "";
            await using (var cmd = new SqlCommand("""
SELECT SchoolName, CASE WHEN SchoolLogo IS NULL OR DATALENGTH(SchoolLogo) = 0 THEN N'' ELSE CONVERT(nvarchar(20), DATALENGTH(SchoolLogo)) + N'.' + CONVERT(nvarchar(20), BINARY_CHECKSUM(SchoolLogo)) END
FROM dbo.SchoolInfo WHERE SchoolID = @SchoolID
""", con))
            {
                cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = device.SchoolID;
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    school = reader.IsDBNull(0) ? "" : reader.GetString(0).Trim();
                    logoVersion = reader.IsDBNull(1) ? "" : reader.GetString(1);
                }
            }
            var config = new FaceKioskConfigDto
            {
                DeviceName = device.Name,
                SchoolName = school,
                Enabled = settings.KioskEnabled && device.Kind == FaceSources.Kiosk,
                Latitude = settings.Latitude,
                Longitude = settings.Longitude,
                RadiusMeters = settings.RadiusMeters,
                StudentLiveness = settings.StudentLiveness,
                TeacherLiveness = settings.TeacherLiveness,
                LivenessMode = settings.LivenessMode,
                MaxDistance = settings.MaxDistance,
                ServerTime = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
                RosterVersion = await RosterVersionAsync(con, device.SchoolID, ct),
                LogoVersion = logoVersion,
                ProofSkipScore = ProofPolicy.ClientSkipScore(settings.MaxDistance, settings.LowScoreMargin),
                ProofSamplePercent = ProofPolicy.SamplePercent
            };
            await FillKioskVoiceAsync(con, config, device.SchoolID, ct);
            await FillKioskQrAsync(con, config, device.SchoolID, ct);
            return config;
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face kiosk config failed.");
            return new FaceKioskConfigDto { Error = "face.dbError" };
        }
    }

    /// <summary>The institution's logo (SchoolInfo.SchoolLogo, the same picture the website and reports use) for the gate tablet header.</summary>
    public async Task<byte[]?> GetKioskLogoAsync(FaceDeviceInfo device, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("SELECT SchoolLogo FROM dbo.SchoolInfo WHERE SchoolID = @SchoolID", con);
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = device.SchoolID;
            return await cmd.ExecuteScalarAsync(ct) is byte[] { Length: > 0 } bytes ? bytes : null;
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face kiosk logo failed.");
            return null;
        }
    }

    private static async Task<string> RosterVersionAsync(SqlConnection con, int schoolId, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(
            "SELECT COUNT(*), ISNULL(MAX(EnrollID), 0) FROM dbo.Hybrid_Face_Enroll WHERE SchoolID = @SchoolID AND IsActive = 1", con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return $"{reader.GetInt32(0)}.{reader.GetInt64(1)}";
    }

    /// <summary>Everybody enrolled in the school (students of the current year + active staff) with descriptors and a thumbnail.</summary>
    public async Task<FaceRosterDto> GetRosterAsync(FaceDeviceInfo device, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            var year = await CurrentYearAsync(con, null, device.SchoolID, ct);
            var version = await RosterVersionAsync(con, device.SchoolID, ct);
            var people = new Dictionary<(string, int), FaceRosterPerson>();
            var seen = new HashSet<long>();
            await using var cmd = new SqlCommand("""
SELECT e.UserType, e.PersonID, e.EnrollID, e.Descriptor, e.Thumb, s.StudentsName, s.ID,
       ISNULL(c.Class, N'') + CASE WHEN ISNULL(sc.RollNo, N'') = N'' THEN N'' ELSE N' · #' + sc.RollNo END
FROM dbo.Hybrid_Face_Enroll AS e
INNER JOIN dbo.Student AS s ON s.StudentID = e.PersonID AND s.SchoolID = e.SchoolID AND s.Status = N'Active'
INNER JOIN dbo.StudentsClass AS sc ON sc.StudentID = s.StudentID AND sc.SchoolID = s.SchoolID AND sc.EducationYearID = @Year
LEFT JOIN dbo.CreateClass AS c ON c.ClassID = sc.ClassID
WHERE e.SchoolID = @SchoolID AND e.IsActive = 1 AND e.UserType = 'S'
UNION ALL
SELECT e.UserType, e.PersonID, e.EnrollID, e.Descriptor, e.Thumb,
       LTRIM(RTRIM(ISNULL(v.FirstName, N'') + N' ' + ISNULL(v.LastName, N''))), ISNULL(v.ID, N''), ISNULL(v.Designation, N'')
FROM dbo.Hybrid_Face_Enroll AS e
INNER JOIN dbo.VW_Emp_Info AS v ON v.EmployeeID = e.PersonID AND v.SchoolID = e.SchoolID AND v.Job_Status = N'Active'
WHERE e.SchoolID = @SchoolID AND e.IsActive = 1 AND e.UserType = 'T'
""", con) { CommandTimeout = 60 };
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = device.SchoolID;
            cmd.Parameters.Add("@Year", SqlDbType.Int).Value = year;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var enrollId = reader.GetInt64(2);
                if (!seen.Add(enrollId))
                    continue;
                var key = (reader.GetString(0), reader.GetInt32(1));
                if (!people.TryGetValue(key, out var person))
                {
                    person = new FaceRosterPerson
                    {
                        T = key.Item1,
                        Id = key.Item2,
                        Name = reader.GetString(5).Trim(),
                        Code = reader.GetString(6).Trim(),
                        Info = reader.IsDBNull(7) ? "" : reader.GetString(7).Trim()
                    };
                    people[key] = person;
                }
                person.D.Add(Convert.ToBase64String((byte[])reader.GetValue(3)));
                if (person.Thumb.Length == 0 && !reader.IsDBNull(4))
                    person.Thumb = Convert.ToBase64String((byte[])reader.GetValue(4));
            }
            // the thumbnail is a small file per person (FaceStorage); people enrolled before that still have it in the database (read above)
            foreach (var person in people.Values)
                if (FaceStorage.TryReadThumb(ThumbRoot, device.SchoolID, person.T, person.Id) is { Length: > 0 } thumb)
                    person.Thumb = Convert.ToBase64String(thumb);
            return new FaceRosterDto { Version = version, People = people.Values.ToList() };
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face roster failed.");
            return new FaceRosterDto { Error = "face.dbError" };
        }
    }
}
