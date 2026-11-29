using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Face;

namespace Sikkhaloy.SyncApi.Services.Face;

/// <summary>
/// QR card attendance (Qr_Attendance_Migration.sql). A card carries "SKQ1.{S|T}.{PersonID}.{CardVersion}.{signature}"; the signature is
/// HMAC-SHA256 with the school's secret (dbo.Hybrid_Qr_Setting, never leaves the server), so a card cannot be made from an ID number.
/// "Rotate" makes a new secret and raises the version: every printed card stops working. A verified card goes through the SAME
/// PunchAsync as a face punch (geofence, queue age, schedule, entry / exit, SMS / push, ClientPunchId); only the face steps are skipped.
/// </summary>
public sealed partial class FaceAttendanceService
{
    private const string QrPrefix = "SKQ1";
    private const int QrCardsCap = 400;

    internal sealed record QrState(bool Enabled, int CooldownMinutes, int CardVersion, byte[] Secret, DateTime? RotatedAt);

    private static async Task<bool> QrSchemaReadyAsync(SqlConnection con, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("SELECT CASE WHEN OBJECT_ID(N'dbo.Hybrid_Qr_Setting', N'U') IS NULL THEN 0 ELSE 1 END", con);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
    }

    /// <summary>The school's QR row; made (switched off, new secret) when missing. Null = the table is not there yet.</summary>
    internal static async Task<QrState?> LoadQrAsync(SqlConnection con, int schoolId, CancellationToken ct)
    {
        if (!await QrSchemaReadyAsync(con, ct))
            return null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await using (var cmd = new SqlCommand(
                "SELECT Enabled, CooldownMinutes, CardVersion, Secret, RotatedAt FROM dbo.Hybrid_Qr_Setting WHERE SchoolID = @SchoolID", con))
            {
                cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                    return new QrState(reader.GetBoolean(0), reader.GetInt32(1), reader.GetInt32(2), (byte[])reader[3],
                        reader.IsDBNull(4) ? null : reader.GetDateTime(4));
            }
            try
            {
                await using var insert = new SqlCommand("""
INSERT INTO dbo.Hybrid_Qr_Setting (SchoolID, Enabled, CooldownMinutes, CardVersion, Secret, UpdatedAt)
VALUES (@SchoolID, 0, 2, 1, @Secret, GETDATE())
""", con);
                insert.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
                insert.Parameters.Add("@Secret", SqlDbType.VarBinary, 32).Value = RandomNumberGenerator.GetBytes(32);
                await insert.ExecuteNonQueryAsync(ct);
            }
            catch (SqlException ex) when (ex.Number is 2601 or 2627)
            {
                // made at the same moment by another request: read it again
            }
        }
        return null;
    }

    // ------------------------------------------------------------------ tokens

    private const string Base32 = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>Version text of a card: the school version, plus "R{n}" once this person's card was cancelled n times ("1" = never: old cards keep their signature).</summary>
    internal static string QrVersionText(int cardVersion, int revision) =>
        revision <= 0 ? cardVersion.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"{cardVersion}R{revision}";

    private static string Sign(QrState qr, int schoolId, string kind, int personId, string version)
    {
        var mac = HMACSHA256.HashData(qr.Secret, Encoding.ASCII.GetBytes($"{QrPrefix}|{schoolId}|{kind}|{personId}|{version}"));
        // first 80 bits as 16 base32 characters (upper case + digits: the QR stays in alphanumeric mode, small and easy to read)
        var sb = new StringBuilder(16);
        int buffer = 0, bits = 0;
        for (var i = 0; i < 10; i++)
        {
            buffer = (buffer << 8) | mac[i];
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(Base32[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        return sb.ToString();
    }

    internal static string MakeQrToken(QrState qr, int schoolId, string kind, int personId, int revision = 0)
    {
        var version = QrVersionText(qr.CardVersion, revision);
        return $"{QrPrefix}.{kind}.{personId}.{version}.{Sign(qr, schoolId, kind, personId, version)}";
    }

    /// <summary>Who a card names (no signature check yet): the person's revision is needed for that.</summary>
    internal static bool TryReadQr(string? token, out string kind, out int personId)
    {
        kind = "";
        personId = 0;
        var parts = (token ?? "").Trim().ToUpperInvariant().Split('.');
        if (parts.Length != 5 || parts[0] != QrPrefix || !FaceKinds.IsValid(parts[1]) || !int.TryParse(parts[2], out var id) || id <= 0)
            return false;
        kind = parts[1];
        personId = id;
        return true;
    }

    /// <summary>True when the card was signed with this school's current secret and version.</summary>
    internal static bool TryVerifyQr(QrState qr, int schoolId, string? token, int revision, out string kind, out int personId)
    {
        kind = "";
        personId = 0;
        var parts = (token ?? "").Trim().ToUpperInvariant().Split('.');
        var version = QrVersionText(qr.CardVersion, revision);
        if (parts.Length != 5 || parts[0] != QrPrefix || !FaceKinds.IsValid(parts[1])
            || !int.TryParse(parts[2], out var id) || id <= 0 || parts[3] != version)
            return false;
        var expected = Encoding.ASCII.GetBytes(Sign(qr, schoolId, parts[1], id, version));
        var given = Encoding.ASCII.GetBytes(parts[4]);
        if (!CryptographicOperations.FixedTimeEquals(expected, given))
            return false;
        kind = parts[1];
        personId = id;
        return true;
    }

    /// <summary>An applied QR punch of the same person within the cool-down: the card was shown twice.</summary>
    private static async Task<bool> QrRecentAsync(SqlConnection con, int schoolId, string kind, int personId, DateTime effective, int minutes, CancellationToken ct)
    {
        if (minutes <= 0)
            return false;
        await using var cmd = new SqlCommand("""
SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.Hybrid_Face_Punch
  WHERE SchoolID = @SchoolID AND UserType = @Kind AND PersonID = @Id AND Outcome = N'Applied'
    AND Source IN (N'QrKiosk', N'QrScan') AND EffectiveTime > DATEADD(MINUTE, -@Min, @At) AND EffectiveTime <= DATEADD(SECOND, 5, @At)) THEN 1 ELSE 0 END
""", con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@Kind", SqlDbType.Char, 1).Value = kind;
        cmd.Parameters.Add("@Id", SqlDbType.Int).Value = personId;
        cmd.Parameters.Add("@Min", SqlDbType.Int).Value = minutes;
        cmd.Parameters.Add("@At", SqlDbType.DateTime).Value = effective;
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
    }

    // ------------------------------------------------------------------ punches

    /// <summary>A card scanned on the signed-in scan page (/attendance/qr-scan; the controller checked page access).</summary>
    public async Task<FacePunchResult> PunchFromQrScanAsync(SessionSnapshot session, FacePunchRequest? request, CancellationToken ct) =>
        await PunchAsync(
            new PunchContext(session.SchoolID, session.SchoolName, FaceSources.QrScan, null, "", session.UserName, null, 0, Qr: true),
            request, ct);

    /// <summary>A card scanned on a registered gate tablet in QR mode.</summary>
    public async Task<FacePunchResult> PunchFromQrDeviceAsync(FaceDeviceInfo device, FacePunchRequest? request, CancellationToken ct) =>
        await PunchAsync(
            new PunchContext(device.SchoolID, "", FaceSources.QrKiosk, device.DeviceID, device.Name, "device:" + device.DeviceID, null, 0, Qr: true),
            request, ct);

    // ------------------------------------------------------------------ settings

    public async Task<QrSettingsDto> GetQrSettingsAsync(SessionSnapshot session, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            var qr = await LoadQrAsync(con, session.SchoolID, ct);
            if (qr is null)
                return new QrSettingsDto { SchemaReady = false };
            var face = await SchemaReadyAsync(con, ct) ? await LoadSettingsAsync(con, null, session.SchoolID, ct) : null;
            return new QrSettingsDto
            {
                Enabled = qr.Enabled, CooldownMinutes = qr.CooldownMinutes, CardVersion = qr.CardVersion, RotatedAt = qr.RotatedAt,
                GeofenceSet = face?.GeofenceSet == true
            };
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "QR settings load failed.");
            return new QrSettingsDto { LoadError = "face.dbError" };
        }
    }

    public async Task<FaceResult> SaveQrSettingsAsync(SessionSnapshot session, QrSettingsSaveRequest? request, CancellationToken ct)
    {
        if (request is null)
            return Fail("face.badRequest");
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            if (await LoadQrAsync(con, session.SchoolID, ct) is null)
                return Fail("face.noSchema");
            await using var cmd = new SqlCommand("""
UPDATE dbo.Hybrid_Qr_Setting
SET Enabled = @Enabled, CooldownMinutes = @Cool, UpdatedAt = GETDATE(), UpdatedBy = @By,
    Secret = CASE WHEN @Rotate = 1 THEN @Secret ELSE Secret END,
    CardVersion = CASE WHEN @Rotate = 1 THEN CardVersion + 1 ELSE CardVersion END,
    RotatedAt = CASE WHEN @Rotate = 1 THEN GETDATE() ELSE RotatedAt END
WHERE SchoolID = @SchoolID
""", con);
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            cmd.Parameters.Add("@Enabled", SqlDbType.Bit).Value = request.Enabled;
            cmd.Parameters.Add("@Cool", SqlDbType.Int).Value = Math.Clamp(request.CooldownMinutes, 0, 120);
            cmd.Parameters.Add("@By", SqlDbType.NVarChar, 128).Value = session.UserName ?? "";
            // "new cards for everyone" only with the typed word (the page asks for it): a stray click can never cancel every printed card
            cmd.Parameters.Add("@Rotate", SqlDbType.Bit).Value = request.Rotate && string.Equals((request.ConfirmText ?? "").Trim(), "CONFIRM", StringComparison.Ordinal);
            cmd.Parameters.Add("@Secret", SqlDbType.VarBinary, 32).Value = RandomNumberGenerator.GetBytes(32);
            await cmd.ExecuteNonQueryAsync(ct);
            return new FaceResult { Succeeded = true };
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "QR settings save failed.");
            return Fail("face.dbError");
        }
    }

    // ------------------------------------------------------------------ people (cards page + scan roster)

    private static async Task<List<QrPersonDto>> LoadQrPeopleAsync(
        SqlConnection con, int schoolId, int year, string? kind, int classId, string? query, bool photos, int cap, CancellationToken ct, bool details = false)
    {
        var like = "%" + (query ?? "").Trim().Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%";
        var list = new List<QrPersonDto>();
        var top = cap > 0 ? $"TOP ({cap + 1}) " : "";
        if (kind is null or FaceKinds.Student)
        {
            await using var cmd = new SqlCommand($"""
SELECT {top}s.StudentID, ISNULL(s.ID, N''), ISNULL(s.StudentsName, N''), ISNULL(c.Class, N''), ISNULL(sc.RollNo, N''),
       {(photos ? "i.Image" : "CAST(NULL AS varbinary(1))")},
       {(details ? "ISNULL(s.FathersName, N''), ISNULL(s.SMSPhoneNo, N''), s.DateofBirth, ISNULL(s.StudentPermanentAddress, N'')" : "N'', N'', CAST(NULL AS datetime), N''")}
FROM dbo.StudentsClass AS sc
INNER JOIN dbo.Student AS s ON s.StudentID = sc.StudentID
LEFT JOIN dbo.CreateClass AS c ON c.ClassID = sc.ClassID
{(photos ? "LEFT JOIN dbo.Student_Image AS i ON i.StudentImageID = s.StudentImageID" : "")}
WHERE sc.SchoolID = @SchoolID AND sc.EducationYearID = @Year AND s.Status = N'Active'
  AND (@ClassID = 0 OR sc.ClassID = @ClassID)
  AND (@Like = N'%%' OR s.StudentsName LIKE @Like OR s.ID LIKE @Like)
ORDER BY ISNULL(c.SN, 0), sc.ClassID, CASE WHEN ISNUMERIC(sc.RollNo) = 1 THEN CAST(sc.RollNo AS INT) ELSE 0 END, s.StudentID
""", con);
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            cmd.Parameters.Add("@Year", SqlDbType.Int).Value = year;
            cmd.Parameters.Add("@ClassID", SqlDbType.Int).Value = classId;
            cmd.Parameters.Add("@Like", SqlDbType.NVarChar, 200).Value = like;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var roll = reader.GetString(4).Trim();
                list.Add(new QrPersonDto
                {
                    UserType = FaceKinds.Student, PersonID = reader.GetInt32(0), Code = reader.GetString(1).Trim(), Name = reader.GetString(2).Trim(),
                    Info = reader.GetString(3).Trim() + (roll.Length > 0 ? " \u00b7 #" + roll : ""),
                    PhotoDataUrl = photos ? DataUrl(reader.IsDBNull(5) ? null : reader[5] as byte[]) : null,
                    Father = Convert.ToString(reader.GetValue(6))?.Trim() ?? "", Mobile = Convert.ToString(reader.GetValue(7))?.Trim() ?? "",
                    BirthDate = reader.IsDBNull(8) ? "" : Convert.ToDateTime(reader.GetValue(8)).ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture),
                    Address = Convert.ToString(reader.GetValue(9))?.Trim() ?? "", Roll = roll
                });
            }
        }
        if (kind is null or FaceKinds.Teacher)
        {
            await using var cmd = new SqlCommand($"""
SELECT {top}v.EmployeeID, ISNULL(v.ID, N''), LTRIM(RTRIM(ISNULL(v.FirstName, N'') + N' ' + ISNULL(v.LastName, N''))), ISNULL(v.Designation, N''),
       {(photos ? "v.Image" : "CAST(NULL AS varbinary(1))")},
       {(details ? "ISNULL(CAST(v.Phone AS nvarchar(50)), N'')" : "N''")}
FROM dbo.VW_Emp_Info AS v
WHERE v.SchoolID = @SchoolID AND v.Job_Status = N'Active'
  AND (@Like = N'%%' OR LTRIM(RTRIM(ISNULL(v.FirstName, N'') + N' ' + ISNULL(v.LastName, N''))) LIKE @Like OR v.ID LIKE @Like)
ORDER BY v.ID
""", con);
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            cmd.Parameters.Add("@Like", SqlDbType.NVarChar, 200).Value = like;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                list.Add(new QrPersonDto
                {
                    UserType = FaceKinds.Teacher, PersonID = reader.GetInt32(0), Code = reader.GetString(1).Trim(), Name = reader.GetString(2).Trim(),
                    Info = reader.GetString(3).Trim(),
                    PhotoDataUrl = photos ? DataUrl(reader.IsDBNull(4) ? null : reader[4] as byte[]) : null,
                    Mobile = Convert.ToString(reader.GetValue(5))?.Trim() ?? ""
                });
            }
        }
        return list;
    }

    private static string? DataUrl(byte[]? bytes)
    {
        if (bytes is null || bytes.Length < 4 || bytes.Length > MaxProfilePhotoBytes)
            return null;
        var mime = bytes[0] == 0x89 && bytes[1] == 0x50 ? "image/png" : bytes[0] == 0x47 && bytes[1] == 0x49 ? "image/gif" : "image/jpeg";
        return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
    }

    /// <summary>The QR ID cards page: people with their signed card text (and photo when asked).</summary>
    public async Task<QrCardsDto> GetQrCardsAsync(SessionSnapshot session, string? kind, int classId, string? query, bool photos, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            var qr = await LoadQrAsync(con, session.SchoolID, ct);
            if (qr is null)
                return new QrCardsDto { Error = "face.noSchema" };
            var year = session.EducationYearID > 0 ? session.EducationYearID : await CurrentYearAsync(con, null, session.SchoolID, ct);
            var dto = new QrCardsDto { Enabled = qr.Enabled, CardVersion = qr.CardVersion };
            await using (var info = new SqlCommand("SELECT ISNULL(SchoolName, N''), SchoolLogo, ISNULL(Address, N''), ISNULL(Phone, N''), ISNULL(Website, N''), Principal_Sign, ISNULL(Institution_Dialog, N'') FROM dbo.SchoolInfo WHERE SchoolID = @SchoolID", con))
            {
                info.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                await using var reader = await info.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    dto.SchoolName = reader.GetString(0).Trim();
                    dto.LogoDataUrl = DataUrl(reader.IsDBNull(1) ? null : reader[1] as byte[]);
                    dto.Address = Convert.ToString(reader.GetValue(2))?.Trim() ?? "";
                    dto.Phone = Convert.ToString(reader.GetValue(3))?.Trim() ?? "";
                    dto.Website = Convert.ToString(reader.GetValue(4))?.Trim() ?? "";
                    dto.PrincipalSignDataUrl = DataUrl(reader.IsDBNull(5) ? null : reader[5] as byte[]); dto.Slogan = Convert.ToString(reader.GetValue(6))?.Trim() ?? "";
                }
            }
            await using (var classes = new SqlCommand("""
SELECT c.ClassID, ISNULL(c.Class, N'') FROM dbo.CreateClass AS c
WHERE c.SchoolID = @SchoolID
  AND EXISTS (SELECT 1 FROM dbo.StudentsClass AS sc WHERE sc.SchoolID = @SchoolID AND sc.EducationYearID = @Year AND sc.ClassID = c.ClassID)
ORDER BY ISNULL(c.SN, 0), c.ClassID
""", con))
            {
                classes.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                classes.Parameters.Add("@Year", SqlDbType.Int).Value = year;
                await using var reader = await classes.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    dto.Classes.Add(new FaceClassOptionDto { ClassID = reader.GetInt32(0), Name = reader.GetString(1).Trim() });
            }
            var wanted = kind == FaceKinds.Teacher ? FaceKinds.Teacher : FaceKinds.Student;
            var people = await LoadQrPeopleAsync(con, session.SchoolID, year, wanted, classId, query, photos, QrCardsCap, ct, details: true);
            dto.Capped = people.Count > QrCardsCap;
            var revisions = await LoadQrRevisionsAsync(con, session.SchoolID, ct);
            foreach (var p in people.Take(QrCardsCap))
            {
                p.Token = MakeQrToken(qr, session.SchoolID, p.UserType, p.PersonID, revisions.GetValueOrDefault(p.UserType + ":" + p.PersonID));
                dto.People.Add(p);
            }
            return dto;
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "QR cards load failed.");
            return new QrCardsDto { Error = "face.dbError" };
        }
    }

    /// <summary>Names of everybody (no tokens, no photos) + the switches and the school area, for a scanner to name a card offline.</summary>
    public async Task<QrRosterDto> GetQrRosterAsync(int schoolId, int educationYearId, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            var qr = await LoadQrAsync(con, schoolId, ct);
            if (qr is null)
                return new QrRosterDto { Error = "face.noSchema" };
            var face = await SchemaReadyAsync(con, ct) ? await LoadSettingsAsync(con, null, schoolId, ct) : new FaceSettingsDto();
            var year = educationYearId > 0 ? educationYearId : await CurrentYearAsync(con, null, schoolId, ct);
            string school = "";
            await using (var info = new SqlCommand("SELECT ISNULL(SchoolName, N'') FROM dbo.SchoolInfo WHERE SchoolID = @SchoolID", con))
            {
                info.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
                school = Convert.ToString(await info.ExecuteScalarAsync(ct))?.Trim() ?? "";
            }
            var voice = await LoadQrVoiceAsync(con, schoolId, ct);
            return new QrRosterDto
            {
                VoiceProvider = voice.Provider, VoiceTag = voice.Tag,
                Enabled = qr.Enabled, CooldownMinutes = qr.CooldownMinutes, SchoolName = school,
                Latitude = face.Latitude, Longitude = face.Longitude, RadiusMeters = face.RadiusMeters,
                People = await LoadQrPeopleAsync(con, schoolId, year, null, 0, null, false, 0, ct)
            };
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "QR roster load failed.");
            return new QrRosterDto { Error = "face.dbError" };
        }
    }

    /// <summary>QR switch for the gate tablet config (a missing table = off).</summary>
    private static async Task FillKioskQrAsync(SqlConnection con, FaceKioskConfigDto config, int schoolId, CancellationToken ct)
    {
        try
        {
            var qr = await LoadQrAsync(con, schoolId, ct);
            config.QrEnabled = qr?.Enabled == true;
            config.QrCooldownMinutes = qr?.CooldownMinutes ?? 2;
        }
        catch (SqlException)
        {
            config.QrEnabled = false;
        }
    }
}