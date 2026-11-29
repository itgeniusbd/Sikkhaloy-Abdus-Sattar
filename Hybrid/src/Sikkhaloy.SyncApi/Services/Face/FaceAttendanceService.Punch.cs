using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Face;

namespace Sikkhaloy.SyncApi.Services.Face;

public sealed partial class FaceAttendanceService
{
    /// <summary>Hamming distance (of 256 bits) at or under which two face crops count as the same picture.</summary>
    private const int RepeatImageBits = 6;
    /// <summary>A face distance this far above the limit is still worth a look by the office (near miss).</summary>
    private const double NearMissMargin = 0.12;

    private sealed record PunchContext(
        int SchoolID, string SchoolName, string Source, int? DeviceID, string DeviceName, string Actor,
        string? ForcedKind, int ForcedPersonID, bool Qr = false);

    /// <summary>One punch from a registered gate tablet (device token already checked by the controller).</summary>
    public async Task<FacePunchResult> PunchFromDeviceAsync(FaceDeviceInfo device, FacePunchRequest? request, CancellationToken ct) =>
        await PunchAsync(
            new PunchContext(device.SchoolID, "", FaceSources.Kiosk, device.DeviceID, device.Name, "device:" + device.DeviceID, null, 0),
            request, ct);

    /// <summary>The signed-in teacher's own phone punch: the person is always the teacher of the login.</summary>
    public async Task<FacePunchResult> PunchFromTeacherAsync(SessionSnapshot session, FacePunchRequest? request, CancellationToken ct)
    {
        if (!session.IsTeacher || session.EmployeeID <= 0)
            return Failed("NotTeacher");
        return await PunchAsync(
            new PunchContext(session.SchoolID, session.SchoolName, FaceSources.Phone, null, "", session.UserName,
                FaceKinds.Teacher, session.EmployeeID),
            request, ct);
    }

    private async Task<FacePunchResult> PunchAsync(PunchContext ctx, FacePunchRequest? req, CancellationToken ct)
    {
        if (req is null)
            return Failed("BadRequest");
        var now = DateTime.Now;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            if (!await SchemaReadyAsync(con, ct))
                return Failed("NoSchema");

            if (req.ClientPunchId != Guid.Empty)
            {
                var prior = await FindPriorAsync(con, ctx.SchoolID, req.ClientPunchId, ct);
                if (prior is not null)
                    return prior;
            }

            QrState? qr = null;
            if (ctx.Qr)
            {
                // QR card: the person comes ONLY from the verified card (a PersonID sent next to it is ignored)
                qr = await LoadQrAsync(con, ctx.SchoolID, ct);
                if (qr is null)
                    return Failed("QrNoSchema");
                if (!qr.Enabled)
                    return Failed("QrDisabled");
                if (!TryReadQr(req.QrToken, out var readKind, out var readPerson)
                    || !TryVerifyQr(qr, ctx.SchoolID, req.QrToken, await QrRevisionAsync(con, ctx.SchoolID, readKind, readPerson, ct), out var qrKind, out var qrPerson))
                    return Failed("QrInvalid");
                req.UserType = qrKind;
                req.PersonID = qrPerson;
            }
            var kind = ctx.ForcedKind ?? req.UserType;
            var personId = ctx.ForcedKind is not null ? ctx.ForcedPersonID : req.PersonID;
            if (!FaceKinds.IsValid(kind) || personId <= 0)
                return Failed("BadRequest");

            var settings = await LoadSettingsAsync(con, null, ctx.SchoolID, ct);
            var enabled = ctx.Qr || (ctx.Source == FaceSources.Kiosk ? settings.KioskEnabled : settings.TeacherPhoneEnabled);
            if (!enabled)
                return Failed("Disabled");
            if (!settings.GeofenceSet)
                return Failed("NoGeofence");

            // how long the punch waited in the device's offline queue (both device clocks, so clock skew cancels out)
            var age = TimeSpan.Zero;
            if (req.CapturedAt is not null && req.SentAt is not null)
            {
                age = req.SentAt.Value - req.CapturedAt.Value;
                if (age < TimeSpan.Zero)
                    age = TimeSpan.Zero;
            }
            if (age > MaxQueueAge)
                return Failed("TooOld");
            var effective = now - age;
            var queueAgeSec = (int)age.TotalSeconds;

            var p = new PunchLog
            {
                SchoolID = ctx.SchoolID, UserType = kind, PersonID = personId, DeviceID = ctx.DeviceID, Source = ctx.Source,
                ClientPunchId = req.ClientPunchId == Guid.Empty ? null : req.ClientPunchId,
                DeviceTime = req.CapturedAt?.ToLocalTime(), QueueAgeSec = queueAgeSec, ServerTime = now, EffectiveTime = effective,
                Latitude = req.Latitude, Longitude = req.Longitude, AccuracyM = req.AccuracyM,
                Threshold = settings.MaxDistance, LivenessPassed = req.LivenessPassed
            };
            if (age > LateArrivedAfter)
                p.Flags.Add("LateArrived");

            // 1) geofence: server haversine, GPS accuracy gets a limited benefit of the doubt
            if (!FaceMath.IsValidLatLon(req.Latitude, req.Longitude))
                return Failed("NoGps");
            var accuracy = req.AccuracyM is >= 0 and < 100000 ? req.AccuracyM.Value : 0;
            if (accuracy > MaxAccuracyMeters)
                return Failed("PoorGps");
            var distance = FaceMath.Haversine(req.Latitude!.Value, req.Longitude!.Value, settings.Latitude!.Value, settings.Longitude!.Value);
            p.DistanceM = Math.Round(distance, 1);
            var inside = distance - Math.Min(accuracy, AccuracyBenefitMeters) <= settings.RadiusMeters;
            if (ctx.DeviceID is not null)
                await TouchDeviceLocationAsync(con, ctx.DeviceID.Value, req.Latitude.Value, req.Longitude.Value, inside, ct);
            if (!inside)
            {
                var tablet = ctx.Source is FaceSources.Kiosk or FaceSources.QrKiosk;
                var reason = tablet ? "DeviceOutside" : "Outside";
                // a kiosk outside the area is just switched off; a teacher outside is logged for the office to see
                return await RejectAsync(con, ctx, req, p, reason, review: !tablet, ct);
            }

            // 2) mock location
            if (req.MockLocation == true)
            {
                p.IsMock = true;
                p.Flags.Add("Mock");
                if (settings.RejectMock)
                    return await RejectAsync(con, ctx, req, p, "Mock", review: true, ct);
            }
            if (req.ConstantFix == true)
                p.Flags.Add("ConstantFix");

            byte[]? image = null;
            byte[]? imageSha = null;
            var liveRequired = false;
            if (ctx.Qr)
            {
                // QR card: no face check; the small camera picture is kept as proof (Face Attendance Review)
                p.Flags.Add("Qr");
                if (TryDecode(req.Image, MaxProofBytes, out var qrImage))
                {
                    image = qrImage;
                    imageSha = SHA256.HashData(qrImage);
                    p.ImageSha256 = imageSha;
                }
                if (await QrRecentAsync(con, ctx.SchoolID, kind, personId, effective, qr!.CooldownMinutes, ct))
                    return new FacePunchResult { Succeeded = true, Outcome = OutcomeDuplicate, Reason = "Cooldown", Message = MessageFor("Cooldown"), DistanceM = p.DistanceM };
            }
            else
            {
            // 3) face: the server recomputes the distance between the live descriptor and the enrolled ones
            var live = FaceMath.ParseDescriptor(req.Descriptor);
            if (live is null)
                return Failed("BadRequest");
            var enrolled = await LoadDescriptorsAsync(con, ctx.SchoolID, kind, personId, ct);
            if (enrolled.Count == 0)
                return Failed("NotEnrolled");
            var score = FaceMath.BestDistance(live, enrolled)!.Value;
            p.Score = Math.Round(score, 4);
            if (score > settings.MaxDistance)
                return await RejectAsync(con, ctx, req, p, "NoMatch", review: score <= settings.MaxDistance + NearMissMargin, ct);
            if (score > settings.MaxDistance - settings.LowScoreMargin)
                p.Flags.Add("LowScore");

            // 4) liveness (blink / head turn is checked on the device; the server only insists that it was done)
            liveRequired = kind == FaceKinds.Student ? settings.StudentLiveness : settings.TeacherLiveness;
            if (liveRequired && req.LivenessPassed != true)
                return await RejectAsync(con, ctx, req, p, "Liveness", review: true, ct);

            // 5) the same picture again on another day (a photo held in front of the camera, a replayed frame)
            if (TryDecode(req.Image, MaxProofBytes, out var decoded))
                image = decoded;
            var faceHash = FaceMath.ParseHash(req.FaceHash);
            imageSha = image is null ? null : SHA256.HashData(image);
            if (await IsRepeatImageAsync(con, ctx.SchoolID, kind, personId, effective.Date, faceHash, imageSha, ct))
                p.Flags.Add("RepeatImage");
            p.FaceHash = faceHash is null ? null : FaceMath.Hex(faceHash);
            p.ImageSha256 = imageSha;

            }

            // 6) the attendance row (first punch of the day counts)
            AttendanceOutcome outcome;
            await using (var tx = (SqlTransaction)await con.BeginTransactionAsync(ct))
            {
                try
                {
                    outcome = await ApplyAttendanceAsync(con, tx, ctx.SchoolID, kind, personId, effective, ct);
                    if (outcome.Outcome == OutcomeDuplicate)
                    {
                        await tx.RollbackAsync(ct);
                        return await WithScheduleAsync(con, ctx.SchoolID, DuplicateResult(outcome, p), outcome.ScheduleId, ct);
                    }
                    if (outcome.Outcome == OutcomeApplied)
                    {
                        p.Outcome = OutcomeApplied;
                        p.Reason = outcome.Reason;
                        p.Attendance = outcome.Status;
                        p.RecordID = outcome.RecordId;
                        p.ReviewState = NeedsReview(p.Flags) ? FaceReviewStates.Pending : FaceReviewStates.None;
                        p.ImagePath = ctx.Qr ? (image is null ? null : TrySaveProof(ctx.SchoolID, image, effective)) : StoreProof(ctx.SchoolID, effective, image, new FaceProofFacts(
                            Rejected: false, ReviewPending: p.ReviewState == FaceReviewStates.Pending, p.Flags, p.Score, settings.MaxDistance, settings.LowScoreMargin,
                            Phone: ctx.Source == FaceSources.Phone, p.DistanceM, settings.RadiusMeters, p.AccuracyM, liveRequired, req.LivenessPassed,
                            req.ClientPunchId, imageSha)).Path;
                        await InsertPunchAsync(con, tx, p, ct);
                        await tx.CommitAsync(ct);
                    }
                    else
                    {
                        await tx.RollbackAsync(ct);
                    }
                }
                catch (SqlException ex) when (ex.Number is 2601 or 2627)
                {
                    // two punches of the same person raced past the lock (or a retried ClientPunchId): first one wins
                    await tx.RollbackAsync(ct);
                    if (req.ClientPunchId != Guid.Empty)
                    {
                        var prior = await FindPriorAsync(con, ctx.SchoolID, req.ClientPunchId, ct);
                        if (prior is not null)
                            return prior;
                    }
                    return new FacePunchResult
                    {
                        Succeeded = true, Outcome = OutcomeDuplicate, Reason = "OK",
                        Message = "আজ আগেই হাজিরা হয়েছে।", Score = p.Score, DistanceM = p.DistanceM
                    };
                }
            }

            if (outcome.Outcome != OutcomeApplied)
                return await WithScheduleAsync(con, ctx.SchoolID,
                    await RejectAsync(con, ctx, req, p, outcome.Reason ?? "BadRequest", review: false, ct, outcome), outcome.ScheduleId, ct);

            // after the commit, in the background: push to the guardians, SMS only when no push arrived (never delays or fails the punch)
            Notifier.Enqueue(outcome.Notice);
            return await WithScheduleAsync(con, ctx.SchoolID, AppliedResult(outcome, p), outcome.ScheduleId, ct);
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Face punch failed for school {School}.", ctx.SchoolID);
            return Failed("DbError");
        }
    }

    // ------------------------------------------------------------------ rejects and the punch log

    /// <summary>Row of Hybrid_Face_Punch while a punch is being checked.</summary>
    private sealed class PunchLog
    {
        public int SchoolID;
        public string UserType = "";
        public int PersonID;
        public int? DeviceID;
        public string Source = "";
        public string Outcome = OutcomeRejected;
        public string? Reason;
        public readonly List<string> Flags = [];
        public string ReviewState = FaceReviewStates.None;
        public double? Score, Threshold, Latitude, Longitude, AccuracyM, DistanceM;
        public bool? LivenessPassed;
        public bool IsMock;
        public byte[]? ImageSha256;
        public string? FaceHash;
        public string? ImagePath;
        public DateTime? DeviceTime;
        public int? QueueAgeSec;
        public DateTime ServerTime, EffectiveTime;
        public Guid? ClientPunchId;
        public string? Attendance;
        public int? RecordID;
    }

    private static bool NeedsReview(List<string> flags) =>
        flags.Contains("LowScore") || flags.Contains("RepeatImage") || flags.Contains("Mock") || flags.Contains("ConstantFix");

    private async Task<FacePunchResult> RejectAsync(
        SqlConnection con, PunchContext ctx, FacePunchRequest req, PunchLog p, string reason, bool review, CancellationToken ct,
        AttendanceOutcome? outcome = null)
    {
        // Logged rejects: the ones the office should see (review) and the schedule rejects of a recognised person.
        var log = review || outcome is not null;
        if (log)
        {
            p.Outcome = OutcomeRejected;
            p.Reason = reason;
            p.ReviewState = review ? FaceReviewStates.Pending : FaceReviewStates.None;
            if (review && TryDecode(req.Image, MaxProofBytes, out var image))
            {
                p.ImageSha256 = SHA256.HashData(image);
                p.ImagePath = TrySaveProof(ctx.SchoolID, image, p.EffectiveTime);
                p.FaceHash ??= FaceMath.ParseHash(req.FaceHash) is { } hash ? FaceMath.Hex(hash) : null;
            }
            try
            {
                await InsertPunchAsync(con, null, p, ct);
            }
            catch (SqlException ex) when (ex.Number is 2601 or 2627)
            {
                // retried ClientPunchId: the first row stands
            }
        }
        return new FacePunchResult
        {
            Succeeded = false, Outcome = OutcomeRejected, Reason = reason, Message = MessageFor(reason),
            Name = outcome is { Name.Length: > 0 } ? outcome.Name : null, Code = outcome?.Code,
            Score = p.Score, DistanceM = p.DistanceM, LateArrived = p.Flags.Contains("LateArrived")
        };
    }

    private static async Task InsertPunchAsync(SqlConnection con, SqlTransaction? tx, PunchLog p, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("""
INSERT INTO dbo.Hybrid_Face_Punch
    (SchoolID, UserType, PersonID, DeviceID, Source, Outcome, Reason, Flags, ReviewState, Score, Threshold, LivenessPassed,
     Latitude, Longitude, AccuracyM, DistanceM, IsMock, ImageSha256, FaceHash, ImagePath, DeviceTime, QueueAgeSec, ServerTime,
     EffectiveTime, ClientPunchId, Attendance, RecordID)
VALUES
    (@SchoolID, @UserType, @PersonID, @DeviceID, @Source, @Outcome, @Reason, @Flags, @ReviewState, @Score, @Threshold, @Live,
     @Lat, @Lon, @Acc, @Dist, @Mock, @Sha, @Hash, @Path, @DeviceTime, @Age, @ServerTime,
     @Effective, @ClientId, @Attendance, @RecordID)
""", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = p.SchoolID;
        cmd.Parameters.Add("@UserType", SqlDbType.Char, 1).Value = p.UserType;
        cmd.Parameters.Add("@PersonID", SqlDbType.Int).Value = p.PersonID;
        cmd.Parameters.Add("@DeviceID", SqlDbType.Int).Value = (object?)p.DeviceID ?? DBNull.Value;
        cmd.Parameters.Add("@Source", SqlDbType.NVarChar, 10).Value = p.Source;
        cmd.Parameters.Add("@Outcome", SqlDbType.NVarChar, 12).Value = p.Outcome;
        cmd.Parameters.Add("@Reason", SqlDbType.NVarChar, 60).Value = (object?)p.Reason ?? DBNull.Value;
        cmd.Parameters.Add("@Flags", SqlDbType.NVarChar, 120).Value = p.Flags.Count == 0 ? DBNull.Value : (object)string.Join(',', p.Flags);
        cmd.Parameters.Add("@ReviewState", SqlDbType.NVarChar, 10).Value = p.ReviewState;
        cmd.Parameters.Add("@Score", SqlDbType.Float).Value = (object?)p.Score ?? DBNull.Value;
        cmd.Parameters.Add("@Threshold", SqlDbType.Float).Value = (object?)p.Threshold ?? DBNull.Value;
        cmd.Parameters.Add("@Live", SqlDbType.Bit).Value = (object?)p.LivenessPassed ?? DBNull.Value;
        cmd.Parameters.Add("@Lat", SqlDbType.Float).Value = (object?)p.Latitude ?? DBNull.Value;
        cmd.Parameters.Add("@Lon", SqlDbType.Float).Value = (object?)p.Longitude ?? DBNull.Value;
        cmd.Parameters.Add("@Acc", SqlDbType.Float).Value = (object?)p.AccuracyM ?? DBNull.Value;
        cmd.Parameters.Add("@Dist", SqlDbType.Float).Value = (object?)p.DistanceM ?? DBNull.Value;
        cmd.Parameters.Add("@Mock", SqlDbType.Bit).Value = p.IsMock;
        cmd.Parameters.Add("@Sha", SqlDbType.Binary, 32).Value = (object?)p.ImageSha256 ?? DBNull.Value;
        cmd.Parameters.Add("@Hash", SqlDbType.Char, 64).Value = (object?)p.FaceHash ?? DBNull.Value;
        cmd.Parameters.Add("@Path", SqlDbType.NVarChar, 260).Value = (object?)p.ImagePath ?? DBNull.Value;
        cmd.Parameters.Add("@DeviceTime", SqlDbType.DateTime).Value = p.DeviceTime is { } dt && dt.Year is > 2000 and < 2100 ? (object)dt : DBNull.Value;
        cmd.Parameters.Add("@Age", SqlDbType.Int).Value = (object?)p.QueueAgeSec ?? DBNull.Value;
        cmd.Parameters.Add("@ServerTime", SqlDbType.DateTime).Value = p.ServerTime;
        cmd.Parameters.Add("@Effective", SqlDbType.DateTime).Value = p.EffectiveTime;
        cmd.Parameters.Add("@ClientId", SqlDbType.UniqueIdentifier).Value = (object?)p.ClientPunchId ?? DBNull.Value;
        cmd.Parameters.Add("@Attendance", SqlDbType.NVarChar, 20).Value = (object?)p.Attendance ?? DBNull.Value;
        cmd.Parameters.Add("@RecordID", SqlDbType.Int).Value = (object?)p.RecordID ?? DBNull.Value;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The proof picture is optional evidence: a folder that cannot be written (IIS app-pool rights) must not cost the attendance row.</summary>
    private string? TrySaveProof(int schoolId, byte[] image, DateTime when)
    {
        try
        {
            return SaveProof(schoolId, image, when);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogError(ex, "Face proof image could not be saved for school {School} (check write rights on {Root}).", schoolId, ProofRoot);
            return null;
        }
    }

    /// <summary>Proof image to SyncApi\App_Data\face-proof\{school}\{yyyyMM}\{guid}.jpg; returns the path relative to that folder.</summary>
    private string SaveProof(int schoolId, byte[] image, DateTime when)
    {
        var relative = Path.Combine(schoolId.ToString(CultureInfo.InvariantCulture), when.ToString("yyyyMM", CultureInfo.InvariantCulture),
            Guid.NewGuid().ToString("N") + ".jpg");
        var full = Path.Combine(ProofRoot, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, image);
        return relative;
    }

    // ------------------------------------------------------------------ small queries

    private static async Task<List<float[]>> LoadDescriptorsAsync(
        SqlConnection con, int schoolId, string kind, int personId, CancellationToken ct)
    {
        var list = new List<float[]>();
        await using var cmd = new SqlCommand(
            "SELECT Descriptor FROM dbo.Hybrid_Face_Enroll WHERE SchoolID = @SchoolID AND UserType = @Type AND PersonID = @Id AND IsActive = 1", con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@Type", SqlDbType.Char, 1).Value = kind;
        cmd.Parameters.Add("@Id", SqlDbType.Int).Value = personId;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (FaceMath.FromBytes((byte[])reader.GetValue(0)) is { } descriptor)
                list.Add(descriptor);
        }
        return list;
    }

    private static async Task<bool> IsRepeatImageAsync(
        SqlConnection con, int schoolId, string kind, int personId, DateTime today, byte[]? faceHash, byte[]? sha, CancellationToken ct)
    {
        if (faceHash is null && sha is null)
            return false;
        await using var cmd = new SqlCommand("""
SELECT TOP (80) FaceHash, ImageSha256
FROM dbo.Hybrid_Face_Punch
WHERE SchoolID = @SchoolID AND UserType = @Type AND PersonID = @Id AND ServerTime > DATEADD(DAY, -60, GETDATE())
  AND CAST(EffectiveTime AS date) <> @Today AND (FaceHash IS NOT NULL OR ImageSha256 IS NOT NULL)
ORDER BY PunchID DESC
""", con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@Type", SqlDbType.Char, 1).Value = kind;
        cmd.Parameters.Add("@Id", SqlDbType.Int).Value = personId;
        cmd.Parameters.Add("@Today", SqlDbType.Date).Value = today;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (sha is not null && !reader.IsDBNull(1) && ((byte[])reader.GetValue(1)).AsSpan().SequenceEqual(sha))
                return true;
            if (faceHash is not null && !reader.IsDBNull(0)
                && FaceMath.HashDistance(faceHash, FaceMath.ParseHash(reader.GetString(0).Trim())) <= RepeatImageBits)
                return true;
        }
        return false;
    }

    private static async Task TouchDeviceLocationAsync(
        SqlConnection con, int deviceId, double lat, double lon, bool inside, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(
            "UPDATE dbo.Hybrid_Face_Device SET LastLat = @Lat, LastLon = @Lon, LastInside = @In WHERE DeviceID = @Id", con);
        cmd.Parameters.Add("@Lat", SqlDbType.Float).Value = lat;
        cmd.Parameters.Add("@Lon", SqlDbType.Float).Value = lon;
        cmd.Parameters.Add("@In", SqlDbType.Bit).Value = inside;
        cmd.Parameters.Add("@Id", SqlDbType.Int).Value = deviceId;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The stored result of an earlier punch with the same ClientPunchId (offline queue retry).</summary>
    private static async Task<FacePunchResult?> FindPriorAsync(SqlConnection con, int schoolId, Guid clientId, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("""
SELECT Outcome, Reason, Attendance, EffectiveTime, Score, DistanceM, Flags FROM dbo.Hybrid_Face_Punch
WHERE SchoolID = @SchoolID AND ClientPunchId = @Id
""", con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@Id", SqlDbType.UniqueIdentifier).Value = clientId;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return null;
        var outcome = reader.GetString(0);
        var reason = reader.IsDBNull(1) ? null : reader.GetString(1);
        var applied = outcome == OutcomeApplied;
        return new FacePunchResult
        {
            Succeeded = applied,
            Outcome = outcome,
            Reason = reason,
            Message = applied ? "হাজিরা আগেই নেওয়া হয়েছে।" : MessageFor(reason),
            Attendance = reader.IsDBNull(2) ? null : reader.GetString(2),
            Time = reader.IsDBNull(3) ? null : reader.GetDateTime(3).ToString("HH:mm", CultureInfo.InvariantCulture),
            Score = reader.IsDBNull(4) ? null : reader.GetDouble(4),
            DistanceM = reader.IsDBNull(5) ? null : reader.GetDouble(5),
            Flagged = !reader.IsDBNull(6) && reader.GetString(6).Length > 0
        };
    }

    // ------------------------------------------------------------------ results

    /// <summary>Adds the schedule (id and name) the punch belongs to; the name is shown next to the time on the phone. Never fails a punch.</summary>
    private static async Task<FacePunchResult> WithScheduleAsync(SqlConnection con, int schoolId, FacePunchResult result, int scheduleId, CancellationToken ct)
    {
        if (scheduleId <= 0)
            return result;
        result.ScheduleId = scheduleId;
        try
        {
            await using var cmd = new SqlCommand("SELECT TOP (1) LTRIM(RTRIM(ISNULL(ScheduleName, N''))) FROM dbo.Attendance_Schedule WHERE SchoolID = @SchoolID AND ScheduleID = @Id", con);
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = scheduleId;
            var name = (await cmd.ExecuteScalarAsync(ct)) as string;
            result.ScheduleName = string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch (SqlException)
        {
            // the punch itself is done; the screen just shows no schedule name
        }
        return result;
    }

    private static FacePunchResult Failed(string reason) =>
        new() { Succeeded = false, Outcome = OutcomeRejected, Reason = reason, Message = MessageFor(reason) };

    private static FacePunchResult AppliedResult(AttendanceOutcome o, PunchLog p)
    {
        var time = o.Time is { } t ? t.ToString(@"hh\:mm", CultureInfo.InvariantCulture) : "";
        var message = o.Reason == "Exit"
            ? $"{o.Name} — বের হওয়ার সময় নেওয়া হয়েছে ({time})"
            : o.Status switch
            {
                "Pre" => $"{o.Name} — হাজির ✔ ({time})",
                "Late" => $"{o.Name} — দেরিতে এসেছেন ({time})",
                _ => $"{o.Name} — অনেক দেরিতে হাজির ({time})"
            };
        return new FacePunchResult
        {
            Succeeded = true, Outcome = OutcomeApplied, Reason = o.Reason, Message = message, Name = o.Name, Code = o.Code,
            Attendance = o.Status, Time = time, Score = p.Score, DistanceM = p.DistanceM,
            Flagged = NeedsReview(p.Flags), LateArrived = p.Flags.Contains("LateArrived")
        };
    }

    private static FacePunchResult DuplicateResult(AttendanceOutcome o, PunchLog p)
    {
        var time = o.Time is { } t ? t.ToString(@"hh\:mm", CultureInfo.InvariantCulture) : "";
        return new FacePunchResult
        {
            Succeeded = true, Outcome = OutcomeDuplicate, Reason = "OK",
            Message = $"{o.Name} — আজ আগেই হাজিরা হয়েছে" + (time.Length > 0 ? $" ({time})" : ""),
            Name = o.Name, Code = o.Code, Attendance = o.Status, Time = time, Score = p.Score, DistanceM = p.DistanceM
        };
    }

    internal static string MessageFor(string? reason) => reason switch
    {
        "QrInvalid" => "\u098f\u0987 QR \u0995\u09be\u09b0\u09cd\u09a1 \u09b8\u09a0\u09bf\u0995 \u09a8\u09af\u09bc (\u09aa\u09c1\u09b0\u09a8\u09cb \u09ac\u09be \u09a8\u0995\u09b2 \u0995\u09be\u09b0\u09cd\u09a1)",
        "QrDisabled" => "QR \u09b9\u09be\u099c\u09bf\u09b0\u09be \u09ac\u09a8\u09cd\u09a7 \u0986\u099b\u09c7",
        "QrNoSchema" => "\u09a1\u09be\u099f\u09be\u09ac\u09c7\u09b8 \u09aa\u09cd\u09b0\u09b8\u09cd\u09a4\u09c1\u09a4 \u09a8\u09af\u09bc, Qr_Attendance_Migration.sql \u099a\u09be\u09b2\u09be\u09a4\u09c7 \u09b9\u09ac\u09c7",
        "Cooldown" => "\u098f\u0987\u09ae\u09be\u09a4\u09cd\u09b0 \u09b8\u09cd\u0995\u09cd\u09af\u09be\u09a8 \u09b9\u09af\u09bc\u09c7\u099b\u09c7",
        "NoMatch" => "মুখ মেলেনি, আবার চেষ্টা করুন",
        "NotEnrolled" => "এই ব্যক্তির ফেস নথিভুক্ত নেই",
        "Outside" => "আপনি প্রতিষ্ঠানের এলাকার বাইরে আছেন",
        "DeviceOutside" => "ট্যাব স্কুলের এলাকার বাইরে, হাজিরা বন্ধ",
        "NoGps" => "লোকেশন পাওয়া যায়নি",
        "PoorGps" => "জিপিএস সংকেত দুর্বল, খোলা জায়গায় গিয়ে আবার চেষ্টা করুন",
        "Mock" => "নকল লোকেশন ধরা পড়েছে, হাজিরা হয়নি",
        "Liveness" => "জীবন্ত মুখ যাচাই হয়নি, আবার চেষ্টা করুন",
        "NoGeofence" => "প্রতিষ্ঠানের লোকেশন এখনো সেট করা হয়নি",
        "Disabled" => "ফেস হাজিরা চালু নেই",
        "NoSchedule" => "হাজিরার শিডিউল দেওয়া নেই",
        "OffDay" => "আজ এই শিডিউলে হাজিরা বন্ধ",
        "SessionOver" => "আজকের হাজিরার সময় শেষ",
        "OnLeave" => "আজ ছুটি দেওয়া আছে",
        "TooOld" => "পাঞ্চটি অনেক পুরনো, বাতিল",
        "PersonNotFound" => "ব্যক্তিকে পাওয়া যায়নি",
        "NotTeacher" => "শুধু শিক্ষকের লগইনে এই হাজিরা চলে",
        "NoSchema" => "ডাটাবেস প্রস্তুত নয়, Face_Attendance_Migration.sql চালাতে হবে",
        "Busy" => "সার্ভার ব্যস্ত, আবার চেষ্টা করুন",
        "DbError" => "সার্ভারে সমস্যা হয়েছে, আবার চেষ্টা করুন",
        _ => "অনুরোধ ঠিক নেই"
    };
}
