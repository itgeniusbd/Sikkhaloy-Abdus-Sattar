using System.Collections.Concurrent;
using System.Data;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Face;

namespace Sikkhaloy.SyncApi.Services.Face;

/// <summary>
/// Face + GPS attendance for the gate tablet and the teacher's phone. The punch is written into the EXISTING attendance
/// tables (Attendance_Record / Employee_Attendance_Record, IsFromDevice = 1) so fines and reports keep working. The family is told by
/// <see cref="FaceAttendanceNotifier"/> (entry, late, late absent, absent, exit: push first, SMS only when no push arrived), not by the DB triggers. The Hybrid_Face_* tables only hold settings, enrolled
/// faces, registered devices and the proof / score / GPS side record (Face_Attendance_Migration.sql).
/// Files: this one = settings + schema check; .People = enrolment; .Devices = device tokens + gate roster;
/// .Punch = verification (geofence, face, liveness, repeat image); .Attendance = mapping into the attendance rows;
/// .Review = suspicious punch list, approve / reject; .Sheet = monthly staff sheet.
/// </summary>
public sealed partial class FaceAttendanceService
{
    /// <summary>GPS accuracy given as benefit of the doubt, in meters (a fix 40 m off with 25 m accuracy may still be inside).</summary>
    public const double AccuracyBenefitMeters = 30;
    /// <summary>A fix worse than this is refused ("move to open sky / switch on high accuracy").</summary>
    public const double MaxAccuracyMeters = 150;
    /// <summary>Offline punches older than this are refused.</summary>
    public static readonly TimeSpan MaxQueueAge = TimeSpan.FromHours(36);
    /// <summary>Waiting longer than this in the offline queue marks the punch LateArrived.</summary>
    public static readonly TimeSpan LateArrivedAfter = TimeSpan.FromMinutes(5);
    public const int MaxPhotosPerPerson = 6;

    private static volatile bool _schemaOk;

    private readonly EduConnectionFactory _connections;
    private readonly IWebHostEnvironment _env;
    private readonly Push.PushNotifier _push;
    private readonly ILogger<FaceAttendanceService> _log;
    // the worker's config (FaceAutoAbsent:*), also used by the catch-up that runs when the settings page is saved
    private readonly AutoAbsentPolicy _autoAbsentPolicy;
    private readonly IConfiguration? _config;
    private readonly Voice.IFaceVoiceCredits? _credits;
    private readonly TimeSpan _autoAbsentGrace;
    private readonly bool _autoAbsentEnabled;

    /// <summary>Tells families about an entry / late / absent / exit (push first, SMS when no push arrived); used by every path that writes attendance.</summary>
    internal FaceAttendanceNotifier Notifier { get; }

    public FaceAttendanceService(
        EduConnectionFactory connections,
        IWebHostEnvironment env,
        Push.PushNotifier push,
        ILogger<FaceAttendanceService> log,
        IConfiguration? config = null,
        Voice.IFaceVoiceCredits? credits = null)
    {
        _credits = credits;
        _config = config;
        ProofPolicy = FaceProofPolicy.FromConfig(config);
        _autoAbsentPolicy = config is null ? new AutoAbsentPolicy() : AutoAbsentPolicy.FromConfig(config);
        _autoAbsentGrace = TimeSpan.FromSeconds(Math.Clamp(config?.GetValue("FaceAutoAbsent:GraceSeconds", 60) ?? 60, 0, 900));
        _autoAbsentEnabled = config?.GetValue("FaceAutoAbsent:Enabled", true) ?? true;
        _connections = connections;
        _env = env;
        _push = push;
        _log = log;
        Notifier = new FaceAttendanceNotifier(connections, new FacePushSender(push), log);
    }

    /// <summary>Which punches keep a proof picture, the audit sample and the retention (config section FaceProof).</summary>
    public FaceProofPolicy ProofPolicy { get; }

    /// <summary>Folder of the proof images: SyncApi\App_Data\face-proof (never under wwwroot, only served through the admin API).</summary>
    public string ProofRoot => Path.Combine(_env.ContentRootPath, "App_Data", "face-proof");

    // ------------------------------------------------------------------ schema

    /// <summary>True when the four Hybrid_Face_* tables exist (Face_Attendance_Migration.sql). A positive answer is cached.</summary>
    public async Task<bool> SchemaReadyAsync(CancellationToken ct)
    {
        if (_schemaOk)
            return true;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            return await SchemaReadyAsync(con, ct);
        }
        catch (SqlException)
        {
            return false;
        }
    }

    private static async Task<bool> SchemaReadyAsync(SqlConnection con, CancellationToken ct)
    {
        if (_schemaOk)
            return true;
        await using var cmd = new SqlCommand("""
SELECT CASE WHEN OBJECT_ID(N'dbo.Hybrid_Face_Setting', N'U') IS NOT NULL
             AND OBJECT_ID(N'dbo.Hybrid_Face_Enroll', N'U') IS NOT NULL
             AND OBJECT_ID(N'dbo.Hybrid_Face_Device', N'U') IS NOT NULL
             AND OBJECT_ID(N'dbo.Hybrid_Face_Punch', N'U') IS NOT NULL THEN 1 ELSE 0 END
""", con);
        var ok = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
        if (ok)
            _schemaOk = true;
        return ok;
    }

    // ------------------------------------------------------------------ settings

    public async Task<FaceSettingsDto> GetSettingsAsync(SessionSnapshot session, CancellationToken ct, AutoAbsentPolicy? autoAbsent = null)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            if (!await SchemaReadyAsync(con, ct))
                return new FaceSettingsDto { SchemaReady = false };
            var dto = await LoadSettingsAsync(con, null, session.SchoolID, ct);
            await FillAutoAbsentAsync(con, null, dto, session.SchoolID, autoAbsent ?? new AutoAbsentPolicy(), ct);
            await FillVoiceAsync(con, dto, session.SchoolID, ct);
            dto.ProofRetentionDays = ProofPolicy.RetentionDays;
            dto.ProofSamplePercent = ProofPolicy.SamplePercent;
            dto.ProofConfidentScore = Math.Round(ProofPolicy.ConfidentScore(dto.MaxDistance, dto.LowScoreMargin), 3);
            return dto;
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face settings load failed.");
            return new FaceSettingsDto { LoadError = "face.dbError" };
        }
    }

    internal static async Task<FaceSettingsDto> LoadSettingsAsync(
        SqlConnection con, SqlTransaction? tx, int schoolId, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("""
SELECT Latitude, Longitude, RadiusMeters, KioskEnabled, TeacherPhoneEnabled, StudentLiveness, TeacherLiveness,
       LivenessMode, MaxDistance, LowScoreMargin, RejectMock
FROM dbo.Hybrid_Face_Setting WHERE SchoolID = @SchoolID
""", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var dto = new FaceSettingsDto();
        if (await reader.ReadAsync(ct))
        {
            dto.Latitude = reader.IsDBNull(0) ? null : Convert.ToDouble(reader.GetValue(0));
            dto.Longitude = reader.IsDBNull(1) ? null : Convert.ToDouble(reader.GetValue(1));
            dto.RadiusMeters = Convert.ToInt32(reader.GetValue(2));
            dto.KioskEnabled = reader.GetBoolean(3);
            dto.TeacherPhoneEnabled = reader.GetBoolean(4);
            dto.StudentLiveness = reader.GetBoolean(5);
            dto.TeacherLiveness = reader.GetBoolean(6);
            dto.LivenessMode = reader.GetString(7);
            dto.MaxDistance = Convert.ToDouble(reader.GetValue(8));
            dto.LowScoreMargin = Convert.ToDouble(reader.GetValue(9));
            dto.RejectMock = reader.GetBoolean(10);
        }
        return dto;
    }

    public async Task<FaceResult> SaveSettingsAsync(SessionSnapshot session, FaceSettingsDto? request, CancellationToken ct)
    {
        if (request is null)
            return Fail("face.badRequest");
        if (request.Latitude is not null || request.Longitude is not null)
        {
            if (!FaceMath.IsValidLatLon(request.Latitude, request.Longitude))
                return Fail("face.badLocation");
        }
        if (request.RadiusMeters is < 10 or > 2000)
            return Fail("face.badRadius");
        if (request.MaxDistance is < 0.30 or > 0.70 || double.IsNaN(request.MaxDistance))
            return Fail("face.badThreshold");
        if (request.LowScoreMargin is < 0 or > 0.30 || double.IsNaN(request.LowScoreMargin))
            return Fail("face.badThreshold");
        var mode = request.LivenessMode == "Turn" ? "Turn" : "Blink";
        var autoAbsent = request.AutoAbsentMode?.Trim().ToLowerInvariant();
        if (autoAbsent is not null and not ("auto" or "on" or "off"))
            return Fail("face.badRequest");
        var voiceError = ValidateVoice(VoiceOptions, request);
        if (voiceError is not null)
            return Fail(voiceError);
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            if (!await SchemaReadyAsync(con, ct))
                return Fail("face.noSchema");
            if (autoAbsent is "on" or "off" && !await EnsureAutoAbsentColumnAsync(con, null, ct))
                return Fail("face.autoAbsentNoColumn");
            await using var cmd = new SqlCommand("""
UPDATE dbo.Hybrid_Face_Setting
SET Latitude = @Lat, Longitude = @Lon, RadiusMeters = @Radius, KioskEnabled = @Kiosk, TeacherPhoneEnabled = @Phone,
    StudentLiveness = @StuLive, TeacherLiveness = @TchLive, LivenessMode = @Mode, MaxDistance = @Max,
    LowScoreMargin = @Margin, RejectMock = @Mock, UpdatedAt = GETDATE(), UpdatedBy = @User
WHERE SchoolID = @SchoolID;
IF @@ROWCOUNT = 0
    INSERT INTO dbo.Hybrid_Face_Setting
        (SchoolID, Latitude, Longitude, RadiusMeters, KioskEnabled, TeacherPhoneEnabled, StudentLiveness, TeacherLiveness,
         LivenessMode, MaxDistance, LowScoreMargin, RejectMock, UpdatedBy)
    VALUES (@SchoolID, @Lat, @Lon, @Radius, @Kiosk, @Phone, @StuLive, @TchLive, @Mode, @Max, @Margin, @Mock, @User);
""", con);
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            cmd.Parameters.Add("@Lat", SqlDbType.Decimal).Value = request.Latitude is null ? DBNull.Value : (object)Math.Round((decimal)request.Latitude.Value, 6);
            cmd.Parameters.Add("@Lon", SqlDbType.Decimal).Value = request.Longitude is null ? DBNull.Value : (object)Math.Round((decimal)request.Longitude.Value, 6);
            foreach (var name in new[] { "@Lat", "@Lon" })
            {
                cmd.Parameters[name].Precision = 9;
                cmd.Parameters[name].Scale = 6;
            }
            cmd.Parameters.Add("@Radius", SqlDbType.Int).Value = request.RadiusMeters;
            cmd.Parameters.Add("@Kiosk", SqlDbType.Bit).Value = request.KioskEnabled;
            cmd.Parameters.Add("@Phone", SqlDbType.Bit).Value = request.TeacherPhoneEnabled;
            cmd.Parameters.Add("@StuLive", SqlDbType.Bit).Value = request.StudentLiveness;
            cmd.Parameters.Add("@TchLive", SqlDbType.Bit).Value = request.TeacherLiveness;
            cmd.Parameters.Add("@Mode", SqlDbType.NVarChar, 10).Value = mode;
            cmd.Parameters.Add("@Max", SqlDbType.Float).Value = request.MaxDistance;
            cmd.Parameters.Add("@Margin", SqlDbType.Float).Value = request.LowScoreMargin;
            cmd.Parameters.Add("@Mock", SqlDbType.Bit).Value = request.RejectMock;
            cmd.Parameters.Add("@User", SqlDbType.NVarChar, 100).Value = Trunc(session.UserName, 100);
            await cmd.ExecuteNonQueryAsync(ct);
            if (autoAbsent is not null)
                await SaveAutoAbsentAsync(con, null, session.SchoolID, autoAbsent, ct);
            var voiceFail = await SaveVoiceAsync(con, session, request, ct);
            if (voiceFail is not null)
                return voiceFail;
            // enabled late (after the late time): mark today's absentees now, not at the next cycle (idempotent, a no-op when the school is not served)
            StartAutoAbsentCatchUp(session.SchoolID);
            return new FaceResult { Succeeded = true };
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face settings save failed.");
            return Fail("face.dbError");
        }
    }

    // ------------------------------------------------------------------ shared helpers

    internal static FaceResult Fail(string error, string? message = null) =>
        new() { Succeeded = false, Error = error, Message = message };

    internal static string Trunc(string? value, int max)
    {
        var text = (value ?? "").Trim();
        return text.Length <= max ? text : text[..max];
    }

    /// <summary>
    /// The school's education year for today's attendance, 0 when none. Order: the year whose date range holds today (newest start first), then the active
    /// one (IsActive = 1), then the legacy Status = 'True' one, then the newest year that has already started.
    /// The legacy Status flag is NOT first: nothing in Hybrid keeps it up to date, so a school that moved on to the next session still had last year's
    /// flag, and every punch landed in last year (the records page of the new session stayed empty and students admitted this year were "not found").
    /// </summary>
    internal static async Task<int> CurrentYearAsync(SqlConnection con, SqlTransaction? tx, int schoolId, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("""
SELECT TOP (1) EducationYearID FROM dbo.Education_Year
WHERE SchoolID = @SchoolID AND (Status = N'True' OR IsActive = 1 OR StartDate <= CONVERT(date, GETDATE()))
ORDER BY CASE WHEN StartDate <= CONVERT(date, GETDATE()) AND ISNULL(EndDate, CONVERT(date, '9999-12-31')) >= CONVERT(date, GETDATE()) THEN 0
              WHEN IsActive = 1 THEN 1
              WHEN Status = N'True' THEN 2
              ELSE 3 END,
         StartDate DESC, EducationYearID DESC
""", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        var value = await cmd.ExecuteScalarAsync(ct);
        return value is null or DBNull ? 0 : Convert.ToInt32(value);
    }

    private static readonly ConcurrentDictionary<int, DateTime> DeviceSeen = new();
}
