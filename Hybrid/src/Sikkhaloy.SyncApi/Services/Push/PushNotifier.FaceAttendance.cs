using System.Data;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Push;
using Sikkhaloy.SyncApi.Services.Face;

namespace Sikkhaloy.SyncApi.Services.Push;

/// <summary>Push for the face / kiosk / phone attendance (kept in its own file; the rest of <see cref="PushNotifier"/> is untouched).</summary>
public sealed partial class PushNotifier
{
    /// <summary>
    /// One attendance push (entry, exit, late, late absent, absent) for one student and one schedule, sent NOW so the caller learns whether
    /// a device took it. True = at least one device of the student's guardians accepted it, so the SMS for the same event must not go.
    /// False = no active subscription, push switched off for the school, the push service refused / timed out, or push is not configured:
    /// the caller then sends the SMS. Once per student, day, kind and schedule (log key), so a retry never pushes twice; a retry of an event
    /// that was already delivered answers True again. Never throws and logs no names, numbers or keys.
    /// The body is the school's attendance SMS template (or the same default text SMS would use).
    /// <paramref name="kind"/>: entry | exit | late | lateabs | abs.
    /// </summary>
    public async Task<bool> DeliverFaceAttendanceAsync(int schoolId, string? schoolName, int studentId, string? code, string? name,
        string kind, DateTime date, int scheduleId, CancellationToken ct,
        TimeSpan? entry = null, TimeSpan? exit = null, string? attendanceType = null)
    {
        try
        {
            var settings = await ActiveSettingsAsync(schoolId, ct);
            if (settings is null || !settings.Attendance || studentId <= 0)
                return false;
            var refKey = $"att:{studentId}:{date:yyyyMMdd}:{kind}:s{scheduleId}";
            var prior = await _store.FindLogByRefAsync(schoolId, PushKinds.Attendance, refKey, ct);
            if (prior is not null)
                return prior.Sent > 0;

            var school = await _store.SchoolNameAsync(schoolId, schoolName, ct);
            var payload = new PushPayload
            {
                Title = school,
                Body = await AttendanceSmsBodyAsync(schoolId, studentId, code, name, school, kind, date, scheduleId, entry, exit, attendanceType, ct),
                Url = "/student/attendance",
                Tag = $"att-{studentId}-{date:yyyyMMdd}-{kind}-{scheduleId}",
                TtlSeconds = 24 * 3600,
                Urgent = true,
                VoiceMode = settings.AttendanceMode
            };
            var audience = new PushAudienceSpec { SchoolID = schoolId, StudentIds = [studentId] };
            var result = await DeliverNowAsync(audience, PushKinds.Attendance, payload, refKey, ct);
            return result.Sent > 0;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.LogWarning("Push: face attendance push failed ({Type}).", ex.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// Fills the school's attendance SMS template the same way SMS does (SMS_Template, then the built-in default).
    /// Looks up class, roll, schedule and times for the student and date when the caller did not already have them.
    /// If a template cannot be filled, keeps the previous hardcoded attendance push text.
    /// </summary>
    private async Task<string> AttendanceSmsBodyAsync(
        int schoolId, int studentId, string? code, string? name, string school,
        string kind, DateTime date, int scheduleId, TimeSpan? entry, TimeSpan? exit, string? attendanceType, CancellationToken ct)
    {
        var who = string.IsNullOrWhiteSpace(code) ? Clean(name, 60) : $"{Clean(name, 60)} (\u0986\u0987\u09a1\u09bf: {code!.Trim()})";
        var fallback = Clean($"\u0986\u09b8\u09b8\u09be\u09b2\u09be\u09ae\u09c1 \u0986\u09b2\u09be\u0987\u0995\u09c1\u09ae\u0964 {who} {date:dd/MM/yyyy} \u09a4\u09be\u09b0\u09bf\u0996\u09c7 {AttendanceLabel(kind)}\u0964 {school}", 500);
        try
        {
            var faceType = string.IsNullOrWhiteSpace(attendanceType) ? FaceTypeFromKind(kind) : attendanceType.Trim();
            await using var con = _store.CreateConnection();
            await con.OpenAsync(ct);

            string className = "", roll = "", scheduleName = "";
            var start = TimeSpan.Zero;
            var year = await FaceAttendanceService.CurrentYearAsync(con, null, schoolId, ct);
            await using (var cls = new SqlCommand("""
SELECT TOP (1) cc.Class, sc.RollNo
FROM dbo.StudentsClass AS sc
INNER JOIN dbo.CreateClass AS cc ON cc.ClassID = sc.ClassID
WHERE sc.StudentID = @Id AND sc.SchoolID = @SchoolID AND sc.EducationYearID = @Year
""", con))
            {
                cls.Parameters.Add("@Year", SqlDbType.Int).Value = year;
                cls.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
                cls.Parameters.Add("@Id", SqlDbType.Int).Value = studentId;
                await using var r = await cls.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct))
                {
                    className = r.IsDBNull(0) ? "" : Convert.ToString(r.GetValue(0)) ?? "";
                    roll = r.IsDBNull(1) ? "" : Convert.ToString(r.GetValue(1)) ?? "";
                }
            }

            if (scheduleId <= 0 || !entry.HasValue || !exit.HasValue)
            {
                await using var rec = new SqlCommand("""
SELECT TOP (1) ISNULL(ar.Attendance_ScheduleID, 0), ar.EntryTime, ar.ExitTime
FROM dbo.Attendance_Record AS ar
WHERE ar.SchoolID = @SchoolID AND ar.StudentID = @Id AND CAST(ar.AttendanceDate AS date) = @Date
  AND (@Schedule = 0 OR ISNULL(ar.Attendance_ScheduleID, 0) = @Schedule)
ORDER BY CASE WHEN @Schedule > 0 AND ISNULL(ar.Attendance_ScheduleID, 0) = @Schedule THEN 0 ELSE 1 END,
         ar.AttendanceRecordID DESC
""", con);
                rec.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
                rec.Parameters.Add("@Id", SqlDbType.Int).Value = studentId;
                rec.Parameters.Add("@Date", SqlDbType.Date).Value = date.Date;
                rec.Parameters.Add("@Schedule", SqlDbType.Int).Value = scheduleId;
                await using var r = await rec.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct))
                {
                    if (scheduleId <= 0 && !r.IsDBNull(0))
                        scheduleId = r.GetInt32(0);
                    entry ??= ReadTime(r, 1);
                    exit ??= ReadTime(r, 2);
                }
            }

            if (scheduleId > 0)
            {
                await using var sch = new SqlCommand("""
SELECT TOP (1) ISNULL(NULLIF(LTRIM(RTRIM(ScheduleName)), N''), N'Schedule ' + CAST(@Schedule AS nvarchar(20))), StartTime
FROM dbo.Attendance_Schedule WHERE SchoolID = @SchoolID AND ScheduleID = @Schedule
""", con);
                sch.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
                sch.Parameters.Add("@Schedule", SqlDbType.Int).Value = scheduleId;
                await using var r = await sch.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct))
                {
                    scheduleName = r.IsDBNull(0) ? "" : (Convert.ToString(r.GetValue(0)) ?? "").Trim();
                    start = ReadTime(r, 1) ?? TimeSpan.Zero;
                }
            }

            if (start == TimeSpan.Zero)
            {
                try
                {
                    await using var st = new SqlCommand("""
SELECT TOP (1) StartTime
FROM dbo.VW_Attendance_Stu_Setting
WHERE SchoolID = @SchoolID AND StudentID = @Id
ORDER BY CASE WHEN @Schedule > 0 AND ScheduleID = @Schedule THEN 0 ELSE 1 END, ScheduleID
""", con);
                    st.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
                    st.Parameters.Add("@Id", SqlDbType.Int).Value = studentId;
                    st.Parameters.Add("@Schedule", SqlDbType.Int).Value = scheduleId;
                    start = ReadTimeValue(await st.ExecuteScalarAsync(ct)) ?? TimeSpan.Zero;
                }
                catch (SqlException)
                {
                    // the view is only a fallback for late minutes; the template can still go out
                }
            }

            var normalized = FaceSmsTemplates.Normalize(faceType);
            var template = await FaceSmsTemplates.ResolveAsync(con, null, schoolId, normalized, ct);
            if (string.IsNullOrWhiteSpace(template))
            {
                var english = false;
                try
                {
                    await using var eng = new SqlCommand("""
SELECT TOP (1) Is_English_SMS
FROM dbo.Attendance_Device_Setting WHERE SchoolID = @SchoolID ORDER BY AttendanceSettingID
""", con);
                    eng.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
                    english = IsTrue(await eng.ExecuteScalarAsync(ct));
                }
                catch (SqlException)
                {
                }
                template = FaceSmsTemplates.DefaultStudent(normalized, english);
            }
            if (string.IsNullOrWhiteSpace(template))
                return fallback;
            var person = string.IsNullOrWhiteSpace(name) ? "" : name.Trim();
            var displayId = string.IsNullOrWhiteSpace(code) ? "" : code.Trim();
            var text = FaceSmsTemplates.Apply(template, person, displayId, school, date.Date, entry, exit, start, className, roll, scheduleName, faceType);
            return string.IsNullOrWhiteSpace(text) ? fallback : Clean(text, 500);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Push: could not fill the attendance SMS template (student {StudentId}).", studentId);
            return fallback;
        }
    }

    private static string FaceTypeFromKind(string kind) => kind switch
    {
        "entry" => "Pre",
        "exit" => "Exit",
        "late" => "Late",
        "lateabs" => "Late Abs",
        "bunk" => "Bunk",
        _ => "Abs"
    };

    private static TimeSpan? ReadTime(SqlDataReader r, int i) =>
        r.IsDBNull(i) ? null : ReadTimeValue(r.GetValue(i));

    private static TimeSpan? ReadTimeValue(object? v)
    {
        if (v is null or DBNull)
            return null;
        if (v is TimeSpan ts)
            return ts;
        if (v is DateTime dt)
            return dt.TimeOfDay;
        if (v is string s && TimeSpan.TryParse(s, out var parsed))
            return parsed;
        return null;
    }

    private static bool IsTrue(object? v)
    {
        if (v is null or DBNull)
            return false;
        if (v is bool b)
            return b;
        try
        {
            return Convert.ToInt32(v) != 0;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
