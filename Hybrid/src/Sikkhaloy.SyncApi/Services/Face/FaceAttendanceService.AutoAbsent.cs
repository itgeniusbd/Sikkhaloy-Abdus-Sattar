using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Face;

namespace Sikkhaloy.SyncApi.Services.Face;

/// <summary>
/// A school whose gate / phone attendance is on, with the switches the auto-absent job honours.
/// <paramref name="Mixed"/>: the school also has desktop / hardware device attendance (see <see cref="FaceAttendanceService.HasDesktopActivityAsync"/>),
/// so the desktop software may create the same absent rows and its late punches arrive with a delay: such a school gets the longer mixed grace.
/// </summary>
public sealed record AutoAbsentSchool(int SchoolId, bool Students, bool Staff, bool HolidayAsOffday, bool Mixed = false);

/// <summary>
/// Which schools the auto-absent job serves (Hybrid_Face_Setting.AutoAbsent, bit NULL). A school is a candidate when it takes attendance by face (kiosk, phone punch,
/// gate device) or by an active registered Device push device whose own "takes attendance" switch is on; the desktop "Device attendance" toggle
/// (Is_Device_Attendance_Enable) does NOT matter (it only concerns the desktop software), the student / employee toggles still apply per kind:
///   0    = forced off, always.
///   1    = forced on (a school that also runs desktop devices is then "mixed": longer grace).
///   NULL = AUTO (also when the column does not exist): on for a school with face attendance on and NO desktop / device attendance activity TODAY
///          (school-local date); off from the first desktop / device attendance of today, because that software then marks the absent rows itself.
///          Only today counts: yesterday's desktop punches no longer switch AUTO off, and the next day starts fresh.
/// <paramref name="DefaultForFaceSchools"/> (config FaceAutoAbsent:DefaultForFaceSchools, default TRUE) is the AUTO switch itself: false turns AUTO into
/// "off" (only AutoAbsent = 1 schools run), so the whole automatic mode can be switched off without touching the database.
/// <paramref name="MixedGrace"/> (FaceAutoAbsent:MixedGraceSeconds, default 600) replaces the normal grace for a forced-on school that also uses desktop devices.
/// <paramref name="DesktopLookbackDays"/> (FaceAutoAbsent:DesktopLookbackDays, default 7): how far back "recent desktop activity" looks. It does NOT drive AUTO any more (AUTO looks at today only);
/// it only decides whether a forced-on school is "mixed" (it also uses desktop software: longer grace, a late desktop upload is not marked absent) and the warning on the settings page.
/// </summary>
public sealed record AutoAbsentPolicy(bool DefaultForFaceSchools = true, TimeSpan? MixedGraceOverride = null, int DesktopLookbackDays = 7)
{
    public TimeSpan MixedGrace => MixedGraceOverride ?? TimeSpan.FromMinutes(10);

    /// <summary>The FaceAutoAbsent:* config, the same for the job and the settings page.</summary>
    public static AutoAbsentPolicy FromConfig(IConfiguration config) => new(
        config.GetValue("FaceAutoAbsent:DefaultForFaceSchools", true),
        TimeSpan.FromSeconds(Math.Clamp(config.GetValue("FaceAutoAbsent:MixedGraceSeconds", 600), 0, 1800)),
        Math.Clamp(config.GetValue("FaceAutoAbsent:DesktopLookbackDays", 7), 1, 60));
}

/// <summary>Counts of one auto-absent run (no names, no phone numbers: safe to log). SmsSkipped: absent rows whose SMS was not queued because the SMS send timeout had passed.</summary>
public sealed record AutoAbsentSummary(int Schools, int Absent, int Leave, int Skipped, int Errors, int SmsSkipped = 0)
{
    public static AutoAbsentSummary operator +(AutoAbsentSummary a, AutoAbsentSummary b) =>
        new(a.Schools + b.Schools, a.Absent + b.Absent, a.Leave + b.Leave, a.Skipped + b.Skipped, a.Errors + b.Errors, a.SmsSkipped + b.SmsSkipped);
}

public sealed partial class FaceAttendanceService
{
    /// <summary>
    /// Server-side "absent after the late time", the same outcome as the desktop attendance software (everybody of a schedule
    /// with no row at the late-entry time becomes Abs, Leave when on approved leave) but not tied to a device or a browser being
    /// open. For every school with face attendance on and every schedule of today whose late time (+ <paramref name="grace"/>)
    /// has passed, a person without a row for that schedule gets one: Attendance = 'Abs', IsFromDevice = 1, and the absent message
    /// (push to the guardians, SMS only when no push arrived, via <see cref="FaceAttendanceNotifier"/> after the commit) follows, limited by the
    /// school's SMS send timeout like every attendance SMS (<see cref="FaceSmsWindow"/>: the Abs row is always written, but its SMS
    /// only while now &lt; late-entry time + timeout, so a restart or downtime catch-up never sends a stale SMS; timeout 0 sends none).
    /// A later punch replaces the Abs row (Late / Late Abs and its SMS) in <see cref="ApplyAttendanceAsync"/>.
    /// Safe to run any number of times, from any number of servers: per-school session lock, the same per-person lock as a punch,
    /// the row is only added when the person still has none for the schedule, and the unique index on
    /// (SchoolID, person, AttendanceDate, Attendance_ScheduleID) is the last guard.
    /// </summary>
    public async Task<AutoAbsentSummary> RunAutoAbsentAsync(DateTime now, TimeSpan grace, CancellationToken ct, AutoAbsentPolicy? policy = null)
    {
        policy ??= new AutoAbsentPolicy();
        var total = new AutoAbsentSummary(0, 0, 0, 0, 0);
        if (!await SchemaReadyAsync(ct))
            return total;
        List<AutoAbsentSchool> schools;
        await using (var con = _connections.Create())
        {
            await con.OpenAsync(ct);
            schools = await LoadAutoAbsentSchoolsAsync(con, ct, null, policy, now.Date);
        }
        foreach (var school in schools)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await using var con = _connections.Create();
                await con.OpenAsync(ct);
                total += await RunAutoAbsentSchoolAsync(con, null, school, now, GraceFor(school, grace, policy), ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.LogWarning("Face auto-absent failed for school {School}: {Type}", school.SchoolId, ex.GetType().Name);
                total += new AutoAbsentSummary(0, 0, 0, 0, 1);
            }
        }
        return total;
    }

    /// <summary>
    /// Catch-up for ONE school right now (same rules as the worker: the school's mode, today's desktop punches, mixed grace, leave, holiday,
    /// schedule days, SMS timeout): called when the settings page is saved, so enabling "Always on" (or Auto after the late time) marks today's
    /// absentees at once instead of at the next cycle. Safe to call any number of times (per-school lock, per-person lock, existing rows, unique index).
    /// Does nothing when the school is not served (off, or Auto with a desktop punch today).
    /// </summary>
    internal async Task<AutoAbsentSummary> RunAutoAbsentForSchoolAsync(
        SqlConnection con, SqlTransaction? tx, int schoolId, DateTime now, TimeSpan grace, AutoAbsentPolicy policy, CancellationToken ct, List<FaceEvent>? events = null)
    {
        var schools = await LoadAutoAbsentSchoolsAsync(con, ct, tx, policy, now.Date);
        var school = schools.FirstOrDefault(s => s.SchoolId == schoolId);
        return school is null
            ? new AutoAbsentSummary(0, 0, 0, 0, 0)
            : await RunAutoAbsentSchoolAsync(con, tx, school, now, GraceFor(school, grace, policy), ct, events);
    }

    /// <summary>Fire-and-forget catch-up after the settings were saved (own connection, never throws, never blocks the save).</summary>
    internal void StartAutoAbsentCatchUp(int schoolId)
    {
        if (!_autoAbsentEnabled)
            return;
        _ = Task.Run(async () =>
        {
            try
            {
                if (!await SchemaReadyAsync(CancellationToken.None))
                    return;
                await using var con = _connections.Create();
                await con.OpenAsync(CancellationToken.None);
                await RunAutoAbsentForSchoolAsync(con, null, schoolId, DateTime.Now, _autoAbsentGrace, _autoAbsentPolicy, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _log.LogWarning("Face auto-absent catch-up after save failed for school {School}: {Type}", schoolId, ex.GetType().Name);
            }
        });
    }

    /// <summary>
    /// Schools that use face attendance (kiosk switched on, phone punch switched on, or a live gate device) AND are switched on for auto-absent:
    /// Hybrid_Face_Setting.AutoAbsent: 0 = off, 1 = on (forced), NULL / missing column = AUTO: on for a tablet-only school, off while the school has
    /// desktop / hardware device activity (the desktop software generates its own absent rows), see <see cref="AutoAbsentPolicy"/>.
    /// A forced-on school with desktop activity is flagged <see cref="AutoAbsentSchool.Mixed"/> (longer grace).
    /// </summary>
    public async Task<List<AutoAbsentSchool>> LoadAutoAbsentSchoolsAsync(SqlConnection con, CancellationToken ct, SqlTransaction? tx = null, AutoAbsentPolicy? policy = null, DateTime? today = null)
    {
        policy ??= new AutoAbsentPolicy();
        var day = (today ?? DateTime.Today).Date;
        bool hasSwitch;
        await using (var probe = new SqlCommand("SELECT CASE WHEN COL_LENGTH(N'dbo.Hybrid_Face_Setting', N'AutoAbsent') IS NULL THEN 0 ELSE 1 END", con, tx))
            hasSwitch = Convert.ToInt32(await probe.ExecuteScalarAsync(ct)) == 1;
        // The desktop 'Device attendance' toggle (Is_Device_Attendance_Enable) is about the desktop software only: neither the face flow nor the
        // push path looks at it, so it no longer gates auto absent either. A school is served when it takes attendance by face (kiosk / phone / gate
        // device) or by an active registered push device whose own switch is on; the student / employee toggles still apply per kind.
        var push = await PushSchemaAsync(con, tx, ct);
        var pushSchools = push.Device ? $" UNION SELECT SchoolID FROM dbo.Hybrid_DevicePush_Device WHERE {PushTakingDevicesWhere(push, "SchoolID")}" : "";
        var pushCount = push.Device
            ? "OUTER APPLY (SELECT COUNT(*) AS N FROM dbo.Hybrid_DevicePush_Device AS pd WHERE pd.SchoolID = x.SchoolID AND pd.IsActive = 1" + (push.Take ? " AND pd.TakeAttendance = 1" : "") + ") AS pdev"
            : "OUTER APPLY (SELECT CAST(0 AS int) AS N) AS pdev";
        await using var cmd = new SqlCommand($"""
SELECT x.SchoolID,
       CAST(CASE WHEN ISNULL(ds.Is_Student_Attendance_Enable, 1) = 1
                  AND (ISNULL(fs.KioskEnabled, 0) = 1 OR dev.N > 0 OR pdev.N > 0) THEN 1 ELSE 0 END AS bit) AS Students,
       CAST(CASE WHEN ISNULL(ds.Is_Employee_Attendance_Enable, 1) = 1
                  AND (ISNULL(fs.KioskEnabled, 0) = 1 OR ISNULL(fs.TeacherPhoneEnabled, 0) = 1 OR dev.N > 0 OR pdev.N > 0) THEN 1 ELSE 0 END AS bit) AS Staff,
       CAST(ISNULL(ds.Is_Holiday_As_Offday, 1) AS bit) AS HolidayAsOff,
       {(hasSwitch ? "CAST(fs.AutoAbsent AS int)" : "CAST(NULL AS int)")} AS AutoAbsentFlag
FROM (SELECT SchoolID FROM dbo.Hybrid_Face_Setting UNION SELECT SchoolID FROM dbo.Hybrid_Face_Device WHERE IsActive = 1{pushSchools}) AS x
LEFT JOIN dbo.Hybrid_Face_Setting AS fs ON fs.SchoolID = x.SchoolID
OUTER APPLY (SELECT COUNT(*) AS N FROM dbo.Hybrid_Face_Device AS d WHERE d.SchoolID = x.SchoolID AND d.IsActive = 1) AS dev
{pushCount}
OUTER APPLY (SELECT TOP (1) Is_Student_Attendance_Enable, Is_Employee_Attendance_Enable, Is_Holiday_As_Offday
             FROM dbo.Attendance_Device_Setting WHERE SchoolID = x.SchoolID ORDER BY AttendanceSettingID) AS ds
WHERE (ISNULL(fs.KioskEnabled, 0) = 1 OR ISNULL(fs.TeacherPhoneEnabled, 0) = 1 OR dev.N > 0 OR pdev.N > 0)
""", con, tx);
        var candidates = new List<(AutoAbsentSchool School, int? Flag)>();
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var school = new AutoAbsentSchool(reader.GetInt32(0), reader.GetBoolean(1), reader.GetBoolean(2), reader.GetBoolean(3));
                if (school.Students || school.Staff)
                    candidates.Add((school, reader.IsDBNull(4) ? null : reader.GetInt32(4)));
            }
        }

        var list = new List<AutoAbsentSchool>();
        foreach (var (school, flag) in candidates)
        {
            if (flag == 0 || (flag is null && !policy.DefaultForFaceSchools))
                continue;                                   // forced off / AUTO switched off by config: no need to look for desktop activity
            // AUTO: a desktop / device punch TODAY switches it off. Forced on: recent activity (lookback) only makes the school "mixed" (longer grace).
            var desktop = await HasDesktopActivityAsync(con, tx, school.SchoolId, day, flag == 1 ? policy.DesktopLookbackDays : 0, ct);
            var decision = FaceAutoAbsentRules.Resolve(flag, desktop, faceOn: true, policy);
            if (decision.On)
                list.Add(decision.Mixed ? school with { Mixed = true } : school);
        }
        return list;
    }

    // ------------------------------------------------------------------ the school's own setting (settings page)

    internal static async Task<bool> AutoAbsentColumnExistsAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("SELECT CASE WHEN COL_LENGTH(N'dbo.Hybrid_Face_Setting', N'AutoAbsent') IS NULL THEN 0 ELSE 1 END", con, tx);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
    }

    /// <summary>
    /// Adds Hybrid_Face_Setting.AutoAbsent (bit NULL, no default: NULL = auto) when a school picks "always on" / "always off" before
    /// Face_AutoAbsent_Migration.sql was run. Same column as the migration creates, a metadata-only change, safe to repeat and to race.
    /// False when the database login may not alter tables (the page then tells the user to run the migration).
    /// </summary>
    internal static async Task<bool> EnsureAutoAbsentColumnAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct)
    {
        if (await AutoAbsentColumnExistsAsync(con, tx, ct))
            return true;
        try
        {
            await using var alter = new SqlCommand("IF COL_LENGTH(N'dbo.Hybrid_Face_Setting', N'AutoAbsent') IS NULL ALTER TABLE dbo.Hybrid_Face_Setting ADD AutoAbsent bit NULL", con, tx);
            await alter.ExecuteNonQueryAsync(ct);
        }
        catch (SqlException)
        {
            // no permission, or somebody else added it a moment ago: the check below tells
        }
        return await AutoAbsentColumnExistsAsync(con, tx, ct);
    }

    /// <summary>Fills the auto-absent part of the settings page DTO: the stored choice and the RESOLVED state with its reason.</summary>
    internal async Task FillAutoAbsentAsync(SqlConnection con, SqlTransaction? tx, FaceSettingsDto dto, int schoolId, AutoAbsentPolicy policy, CancellationToken ct)
    {
        int? flag = null;
        dto.AutoAbsentColumn = await AutoAbsentColumnExistsAsync(con, tx, ct);
        if (dto.AutoAbsentColumn)
        {
            await using var read = new SqlCommand("SELECT CAST(AutoAbsent AS int) FROM dbo.Hybrid_Face_Setting WHERE SchoolID = @SchoolID", con, tx);
            read.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            var value = await read.ExecuteScalarAsync(ct);
            flag = value is null or DBNull ? null : Convert.ToInt32(value);
        }
        var faceOn = dto.KioskEnabled || dto.TeacherPhoneEnabled;
        if (!faceOn)
        {
            await using var dev = new SqlCommand("SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.Hybrid_Face_Device WHERE SchoolID = @SchoolID AND IsActive = 1) THEN 1 ELSE 0 END", con, tx);
            dev.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            faceOn = Convert.ToInt32(await dev.ExecuteScalarAsync(ct)) == 1;
        }
        // a registered push device that takes attendance is also "face / push attendance on" (the desktop toggle is not looked at)
        faceOn = faceOn || await HasPushAttendanceDeviceAsync(con, tx, schoolId, ct);
        var desktopToday = await HasDesktopActivityAsync(con, tx, schoolId, DateTime.Today, 0, ct, useCache: false);
        var desktopRecent = desktopToday || await HasDesktopActivityAsync(con, tx, schoolId, DateTime.Today, policy.DesktopLookbackDays, ct, useCache: false);
        var decision = FaceAutoAbsentRules.Resolve(flag, flag == 1 ? desktopRecent : desktopToday, faceOn, policy);
        dto.AutoAbsentMode = flag switch { 1 => "on", 0 => "off", _ => "auto" };
        dto.AutoAbsentActive = decision.On;
        dto.AutoAbsentReason = decision.Reason;
        dto.DesktopActivity = desktopToday;
        dto.DesktopRecent = desktopRecent;
        dto.AutoAbsentLookbackDays = policy.DesktopLookbackDays;
        dto.AutoAbsentMixedMinutes = (int)Math.Round(policy.MixedGrace.TotalMinutes);
    }

    /// <summary>Stores the choice ("on" = 1, "off" = 0, "auto" = NULL). The row exists (the settings upsert ran first) and so does the column (see <see cref="EnsureAutoAbsentColumnAsync"/>), except for "auto" on a database without the column, which has nothing to store.</summary>
    internal static async Task SaveAutoAbsentAsync(SqlConnection con, SqlTransaction? tx, int schoolId, string mode, CancellationToken ct)
    {
        if (!await AutoAbsentColumnExistsAsync(con, tx, ct))
            return;
        await using var cmd = new SqlCommand("UPDATE dbo.Hybrid_Face_Setting SET AutoAbsent = @V WHERE SchoolID = @SchoolID", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@V", SqlDbType.Bit).Value = mode switch { "on" => true, "off" => false, _ => DBNull.Value };
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The wait after the late time: the normal grace, or the longer mixed grace for a school that also runs desktop devices.</summary>
    internal static TimeSpan GraceFor(AutoAbsentSchool school, TimeSpan grace, AutoAbsentPolicy policy) =>
        school.Mixed && policy.MixedGrace > grace ? policy.MixedGrace : grace;

    // key: (school, today-only?); Day = the date the answer is about
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(int School, bool TodayOnly), (DateTime At, bool Active, DateTime Day)> _desktopSeen = new();

    /// <summary>How long the answer for a LOOKBACK window (recent desktop activity: "mixed" grace, settings warning) is reused.</summary>
    internal static readonly TimeSpan DesktopCacheTtl = TimeSpan.FromMinutes(30);
    /// <summary>How long a "no desktop punch today yet" answer is reused. A "yes" for today holds until midnight (activity cannot un-happen today), so AUTO turns off within a minute of the first desktop punch.</summary>
    internal static readonly TimeSpan DesktopTodayCacheTtl = TimeSpan.FromMinutes(1);
    internal Func<DateTime> DesktopClock { get; set; } = () => DateTime.UtcNow;

    /// <summary>
    /// Does the school also run desktop (AttendanceDevice software) or hardware device attendance? Signals, all from existing tables, looked at
    /// from <paramref name="lookbackDays"/> days before <paramref name="today"/> up to today; <paramref name="lookbackDays"/> = 0 means TODAY ONLY (what AUTO uses): (1) a punch row (Pre / Late / Late Abs, IsFromDevice = 1) in Attendance_Record or
    /// Employee_Attendance_Record that no Hybrid_Face_Punch points to (the desktop upload writes the same kind of row, the face flow always leaves its punch with RecordID),
    /// (2) rows in Attendance_Record_Device (raw device log), (3) an active Device_Institution_Mapping device that pushed recently, (4) an active device of the Device push page (Hybrid_DevicePush_Device) whose own attendance switch is OFF and that pushed punches in the window (<see cref="HasDevicePushActivityAsync"/>: the desktop software reads that device). Punches of a push device that TAKES attendance are not desktop activity, and neither are the attendance rows the push path wrote (Hybrid_DevicePush_Log.RecordID), so push punches never switch AUTO off.
    /// The answer is cached per school and window: a lookback answer for <see cref="DesktopCacheTtl"/> (30 minutes), a today-only answer for
    /// <see cref="DesktopTodayCacheTtl"/> (1 minute; a "yes" until midnight). Not cached when a test transaction is passed unless asked.
    /// </summary>
    internal async Task<bool> HasDesktopActivityAsync(SqlConnection con, SqlTransaction? tx, int schoolId, DateTime today, int lookbackDays, CancellationToken ct, bool? useCache = null)
    {
        var cache = useCache ?? tx is null;
        var todayOnly = lookbackDays <= 0;
        var key = (schoolId, todayOnly);
        var from = today.Date.AddDays(-Math.Max(0, lookbackDays));
        if (cache && _desktopSeen.TryGetValue(key, out var seen) && seen.Day == today.Date
            && (todayOnly ? seen.Active || DesktopClock() - seen.At < DesktopTodayCacheTtl : DesktopClock() - seen.At < DesktopCacheTtl))
            return seen.Active;
        if (await HasDevicePushActivityAsync(con, tx, schoolId, from, ct))
        {
            // devices registered on the Device push page send punches straight to the server (third attendance path)
            if (cache)
                _desktopSeen[key] = (DesktopClock(), true, today.Date);
            return true;
        }
        var year = await CurrentYearAsync(con, tx, schoolId, ct);
        // rows the Device push path applied (Hybrid_DevicePush_Log.RecordID) are not desktop punches, like the face flow's own rows
        var push = await PushSchemaAsync(con, tx, ct);
        var notPushS = push.Log ? "AND NOT EXISTS (SELECT 1 FROM dbo.Hybrid_DevicePush_Log AS pl WHERE pl.SchoolID = @SchoolID AND pl.UserType = 'S' AND pl.RecordID = r.AttendanceRecordID)" : "";
        var notPushE = push.Log ? "AND NOT EXISTS (SELECT 1 FROM dbo.Hybrid_DevicePush_Log AS pl WHERE pl.SchoolID = @SchoolID AND pl.UserType = 'E' AND pl.RecordID = r.Employee_Attendance_RecordID)" : "";
        await using var cmd = new SqlCommand($"""
SELECT CASE
  WHEN EXISTS (SELECT 1 FROM dbo.Device_Institution_Mapping WHERE SchoolID = @SchoolID AND ISNULL(IsActive, 1) = 1 AND LastPushTime >= @From) THEN 1
  WHEN EXISTS (SELECT 1 FROM dbo.Attendance_Record_Device WHERE SchoolID = @SchoolID AND Insert_Date >= @From) THEN 1
  WHEN EXISTS (SELECT 1 FROM dbo.Attendance_Record AS r
               WHERE r.SchoolID = @SchoolID AND r.EducationYearID = @Year AND r.AttendanceDate >= @From AND r.AttendanceDate <= @To
                 AND r.IsFromDevice = 1 AND r.Attendance IN (N'Pre', N'Late', N'Late Abs')
                 AND NOT EXISTS (SELECT 1 FROM dbo.Hybrid_Face_Punch AS p WHERE p.SchoolID = @SchoolID AND p.UserType = 'S' AND p.RecordID = r.AttendanceRecordID)
                  {notPushS}) THEN 1
  WHEN EXISTS (SELECT 1 FROM dbo.Employee_Attendance_Record AS r
               WHERE r.SchoolID = @SchoolID AND r.AttendanceDate >= @From AND r.AttendanceDate <= @To
                 AND r.IsFromDevice = 1 AND r.AttendanceStatus IN (N'Pre', N'Late', N'Late Abs')
                 AND NOT EXISTS (SELECT 1 FROM dbo.Hybrid_Face_Punch AS p WHERE p.SchoolID = @SchoolID AND p.UserType = 'E' AND p.RecordID = r.Employee_Attendance_RecordID)
                  {notPushE}) THEN 1
  ELSE 0 END
""", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@Year", SqlDbType.Int).Value = year;
        cmd.Parameters.Add("@From", SqlDbType.DateTime).Value = from;
        cmd.Parameters.Add("@To", SqlDbType.DateTime).Value = today.Date;
        var active = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
        if (cache)
            _desktopSeen[key] = (DesktopClock(), active, today.Date);
        return active;
    }

    /// <summary>
    /// One school, today. <paramref name="outer"/> is only for tests: with it every step runs inside that (rolled back) transaction,
    /// without it each person is its own short transaction.
    /// </summary>
    internal async Task<AutoAbsentSummary> RunAutoAbsentSchoolAsync(
        SqlConnection con, SqlTransaction? outer, AutoAbsentSchool school, DateTime now, TimeSpan grace, CancellationToken ct,
        List<FaceEvent>? events = null)
    {
        var date = now.Date;
        var cut = Whole(now.TimeOfDay) - grace;
        if (cut <= TimeSpan.Zero)
            return new AutoAbsentSummary(0, 0, 0, 0, 0);

        // one runner per school at a time (a second SyncApi instance, or a slow cycle overlapping the next one, just skips)
        await using (var lockCmd = new SqlCommand("""
DECLARE @r int;
EXEC @r = sp_getapplock @Resource = @Res, @LockMode = N'Exclusive', @LockOwner = N'Session', @LockTimeout = 0;
SELECT @r;
""", con, outer))
        {
            lockCmd.Parameters.Add("@Res", SqlDbType.NVarChar, 200).Value = $"face-absent:{school.SchoolId}";
            if (Convert.ToInt32(await lockCmd.ExecuteScalarAsync(ct)) < 0)
                return new AutoAbsentSummary(1, 0, 0, 1, 0);
        }
        try
        {
            if (school.HolidayAsOffday && await IsHolidayAsync(con, outer, school.SchoolId, date, ct))
                return new AutoAbsentSummary(1, 0, 0, 0, 0);

            var summary = new AutoAbsentSummary(1, 0, 0, 0, 0);
            var year = await CurrentYearAsync(con, outer, school.SchoolId, ct);
            // students and staff are separate: a failure while listing / marking one kind never keeps the other kind from being marked
            foreach (var student in new[] { true, false })
            {
                if (student ? !school.Students : !school.Staff)
                    continue;
                try
                {
                    summary += await AbsentForKindAsync(con, outer, student, school.SchoolId, year, date, now, grace, cut, ct, events);
                }
                catch (Exception ex) when (outer is null && ex is not OperationCanceledException)
                {
                    _log.LogWarning("Face auto-absent: school {School} {Kind} run failed: {Type}", school.SchoolId, student ? "student" : "staff", ex.GetType().Name);
                    summary += new AutoAbsentSummary(0, 0, 0, 0, 1);
                }
            }
            if (summary.Absent + summary.Leave > 0)
                _log.LogInformation("Face auto-absent school {School}: {Absent} absent, {Leave} leave rows added, {SmsSkipped} absent SMS skipped (SMS timeout)",
                    school.SchoolId, summary.Absent, summary.Leave, summary.SmsSkipped);
            return summary;
        }
        finally
        {
            await using var release = new SqlCommand("EXEC sp_releaseapplock @Resource = @Res, @LockOwner = N'Session'", con, outer);
            release.Parameters.Add("@Res", SqlDbType.NVarChar, 200).Value = $"face-absent:{school.SchoolId}";
            try { await release.ExecuteNonQueryAsync(CancellationToken.None); } catch (SqlException) { /* the lock dies with the connection */ }
        }
    }

    private static async Task<bool> IsHolidayAsync(SqlConnection con, SqlTransaction? tx, int schoolId, DateTime date, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("SELECT TOP (1) 1 FROM dbo.Employee_Holiday WHERE SchoolID = @SchoolID AND HolidayDate = @Date", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@Date", SqlDbType.Date).Value = date;
        return await cmd.ExecuteScalarAsync(ct) is not null;
    }

    private async Task<AutoAbsentSummary> AbsentForKindAsync(
        SqlConnection con, SqlTransaction? outer, bool student, int schoolId, int year, DateTime date, DateTime now, TimeSpan grace, TimeSpan cut, CancellationToken ct,
        List<FaceEvent>? sink = null)
    {
        // cheap set-based pre-filter: people with a schedule whose late time has passed and no row that covers it
        const string lateOf = "CASE WHEN d.LateEntryTime IS NULL OR d.LateEntryTime < ISNULL(d.StartTime, '00:00') THEN ISNULL(d.StartTime, '00:00') ELSE d.LateEntryTime END";
        await using var cmd = new SqlCommand(student
            ? $"""
SELECT DISTINCT a.StudentID
FROM dbo.Attendance_Schedule_AssignStudent AS a
INNER JOIN dbo.Attendance_Schedule_Day AS d ON d.ScheduleID = a.ScheduleID AND d.SchoolID = a.SchoolID AND d.Day = @Day AND ISNULL(d.Is_OnDay, 0) = 1
INNER JOIN dbo.Student AS s ON s.StudentID = a.StudentID AND s.SchoolID = a.SchoolID AND s.Status = N'Active'
WHERE a.SchoolID = @SchoolID AND {lateOf} < @Cut
  AND NOT EXISTS (SELECT 1 FROM dbo.Attendance_Record AS r
                  WHERE r.SchoolID = a.SchoolID AND r.StudentID = a.StudentID AND r.AttendanceDate = @Date
                    AND (r.Attendance_ScheduleID IS NULL OR r.Attendance_ScheduleID IN (0, a.ScheduleID)))
"""
            : $"""
SELECT DISTINCT a.EmployeeID
FROM dbo.Employee_Attendance_Schedule_Assign AS a
INNER JOIN dbo.Attendance_Schedule_Day AS d ON d.ScheduleID = a.ScheduleID AND d.SchoolID = a.SchoolID AND d.Day = @Day AND ISNULL(d.Is_OnDay, 0) = 1
INNER JOIN dbo.Employee_Info AS e ON e.EmployeeID = a.EmployeeID AND e.SchoolID = a.SchoolID AND e.Job_Status = N'Active'
WHERE a.SchoolID = @SchoolID AND {lateOf} < @Cut
  AND NOT EXISTS (SELECT 1 FROM dbo.Employee_Attendance_Record AS r
                  WHERE r.SchoolID = a.SchoolID AND r.EmployeeID = a.EmployeeID AND r.AttendanceDate = @Date
                    AND (r.Attendance_ScheduleID IS NULL OR r.Attendance_ScheduleID IN (0, a.ScheduleID)))
""", con, outer);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@Date", SqlDbType.Date).Value = date;
        cmd.Parameters.Add("@Day", SqlDbType.NVarChar, 50).Value = date.ToString("dddd", CultureInfo.InvariantCulture);
        cmd.Parameters.Add("@Cut", SqlDbType.Time).Value = cut;
        var ids = new List<int>();
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct))
                ids.Add(reader.GetInt32(0));

        var summary = new AutoAbsentSummary(0, 0, 0, 0, 0);
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            var tx = outer ?? (SqlTransaction)await con.BeginTransactionAsync(ct);
            try
            {
                var pending = new List<FaceEvent>();
                var (absent, leave, skipped, smsSkipped) = await AbsentForPersonAsync(con, tx, student, schoolId, id, year, date, now, grace, ct, pending);
                if (outer is null)
                {
                    await tx.CommitAsync(ct);
                    foreach (var notice in pending)
                        Notifier.Enqueue(notice);   // push first, SMS when no push arrived; after the commit, in the background
                }
                else
                    sink?.AddRange(pending);
                summary += new AutoAbsentSummary(0, absent, leave, skipped, 0, smsSkipped);
            }
            catch (SqlException ex) when (ex.Number is 2601 or 2627)
            {
                // somebody (a punch, the desktop software, another run) added the row first: exactly the outcome we want
                if (outer is null)
                    await tx.RollbackAsync(CancellationToken.None);
                summary += new AutoAbsentSummary(0, 0, 0, 1, 0);
            }
            catch (Exception ex) when (outer is null && ex is not OperationCanceledException)
            {
                // one person that fails (a trigger error, a deadlock, odd data) must not stop everybody after them: roll back that person,
                // count the error and go on; the next cycle retries them. No names in the log, only the id and the error type.
                await tx.RollbackAsync(CancellationToken.None);
                _log.LogWarning("Face auto-absent: school {School} {Kind} {Person} failed: {Type}{Number}", schoolId, student ? "student" : "staff", id, ex.GetType().Name, ex is SqlException sql ? $" #{sql.Number}" : "");
                summary += new AutoAbsentSummary(0, 0, 0, 0, 1);
            }
            catch
            {
                if (outer is null)
                    await tx.RollbackAsync(CancellationToken.None);
                throw;
            }
            finally
            {
                if (outer is null)
                    await tx.DisposeAsync();
            }
        }
        return summary;
    }

    private async Task<(int Absent, int Leave, int Skipped, int SmsSkipped)> AbsentForPersonAsync(
        SqlConnection con, SqlTransaction tx, bool student, int schoolId, int personId, int year, DateTime date, DateTime now, TimeSpan grace, CancellationToken ct,
        List<FaceEvent> pending)
    {
        // same lock as a punch: a punch arriving right now and this job cannot both decide on the same person and day
        await using (var lockCmd = new SqlCommand("""
DECLARE @r int;
EXEC @r = sp_getapplock @Resource = @Res, @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 5000;
SELECT @r;
""", con, tx))
        {
            lockCmd.Parameters.Add("@Res", SqlDbType.NVarChar, 200).Value = $"face:{(student ? "S" : "E")}:{schoolId}:{personId}:{date:yyyyMMdd}";
            if (Convert.ToInt32(await lockCmd.ExecuteScalarAsync(ct)) < 0)
                return (0, 0, 1, 0);
        }

        int classId = 0, studentClassId = 0;
        string name = "", code = "";
        if (student)
        {
            await using var find = new SqlCommand("""
SELECT TOP (1) sc.ClassID, sc.StudentClassID, s.StudentsName, s.ID
FROM dbo.StudentsClass AS sc
INNER JOIN dbo.Student AS s ON s.StudentID = sc.StudentID AND s.SchoolID = sc.SchoolID AND s.Status = N'Active'
WHERE sc.StudentID = @Id AND sc.SchoolID = @SchoolID AND sc.EducationYearID = @Year
ORDER BY sc.StudentClassID DESC
""", con, tx);
            find.Parameters.Add("@Id", SqlDbType.Int).Value = personId;
            find.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            find.Parameters.Add("@Year", SqlDbType.Int).Value = year;
            await using var reader = await find.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
                return (0, 0, 1, 0);
            classId = reader.IsDBNull(0) ? 0 : reader.GetInt32(0);
            studentClassId = reader.GetInt32(1);
            name = reader.IsDBNull(2) ? "" : reader.GetString(2).Trim();
            code = reader.IsDBNull(3) ? "" : reader.GetString(3).Trim();
        }

        var slots = await LoadSchedulesAsync(con, tx, student, schoolId, personId, date, ct);
        var records = await LoadRecordsAsync(con, tx, student, schoolId, personId, classId, studentClassId, date, ct);
        var onLeave = await IsOnLeaveAsync(con, tx, student, schoolId, personId, date, ct);
        var plan = FaceAutoAbsentRules.Plan(slots, records, onLeave, Whole(now.TimeOfDay), grace);

        int absent = 0, leave = 0, smsSkipped = 0;
        foreach (var item in plan)
        {
            var isAbsent = item.Action == AbsentAction.Absent;
            var smsMark = isAbsent ? await FaceSmsWindow.MarkAsync(con, tx, ct) : 0;
            await using var insert = new SqlCommand(student
                ? """
INSERT INTO dbo.Attendance_Record
    (SchoolID, RegistrationID, EducationYearID, StudentID, ClassID, StudentClassID, Attendance_ScheduleID, Attendance,
     AttendanceDate, Reason, EntryTime, Is_OUT, IsFromDevice)
VALUES (@SchoolID, 0, @Year, @Id, @ClassID, @Scid, @Sch, @Status, @Date, NULL, NULL, 0, @FromDevice)
"""
                : """
INSERT INTO dbo.Employee_Attendance_Record
    (SchoolID, RegistrationID, EmployeeID, Attendance_ScheduleID, AttendanceStatus, AttendanceDate, EntryTime, Is_OUT, IsFromDevice)
VALUES (@SchoolID, 0, @Id, @Sch, @Status, @Date, NULL, 0, @FromDevice)
""", con, tx);
            insert.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            insert.Parameters.Add("@Id", SqlDbType.Int).Value = personId;
            insert.Parameters.Add("@Sch", SqlDbType.Int).Value = item.Slot.ScheduleId;
            insert.Parameters.Add("@Status", SqlDbType.NVarChar, 50).Value = isAbsent ? "Abs" : "Leave";
            insert.Parameters.Add("@Date", SqlDbType.Date).Value = date;
            // an absent row is a device row (IsFromDevice = 1); the message is not left to the trigger (FaceAttendanceNotifier sends it after the commit); a Leave row sends nothing
            insert.Parameters.Add("@FromDevice", SqlDbType.Bit).Value = isAbsent;
            if (student)
            {
                insert.Parameters.Add("@Year", SqlDbType.Int).Value = year;
                insert.Parameters.Add("@ClassID", SqlDbType.Int).Value = classId;
                insert.Parameters.Add("@Scid", SqlDbType.Int).Value = studentClassId;
            }
            await insert.ExecuteNonQueryAsync(ct);
            if (isAbsent)
            {
                // the SMS of an Abs row belongs to the schedule's late-entry time: gone once the SMS send timeout is over (restart / downtime catch-up)
                smsSkipped += await FaceSmsWindow.DropTriggerQueuedAsync(con, tx, student, schoolId, personId, date, smsMark, "Abs", item.Slot.Late, item.Slot.Late, now, ct);
                pending.Add(new FaceEvent(student, schoolId, personId, FaceEventTypes.Abs, date, item.Slot.ScheduleId, item.Slot.Late, null, null, name, code));
                absent++;
            }
            else
                leave++;
        }
        return (absent, leave, 0, smsSkipped);
    }

    private static async Task<bool> IsOnLeaveAsync(SqlConnection con, SqlTransaction tx, bool student, int schoolId, int personId, DateTime date, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(student
            ? "SELECT TOP (1) 1 FROM dbo.Attendance_Leave WHERE SchoolID = @SchoolID AND StudentID = @Id AND @Date BETWEEN StartDate AND EndDate"
            : "SELECT TOP (1) 1 FROM dbo.Employee_Leave WHERE SchoolID = @SchoolID AND EmployeeID = @Id AND @Date BETWEEN LeaveStartDate AND LeaveEndDate AND ISNULL(ApproveStatus, N'Approved') = N'Approved'",
            con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@Id", SqlDbType.Int).Value = personId;
        cmd.Parameters.Add("@Date", SqlDbType.Date).Value = date;
        return await cmd.ExecuteScalarAsync(ct) is not null;
    }
}
