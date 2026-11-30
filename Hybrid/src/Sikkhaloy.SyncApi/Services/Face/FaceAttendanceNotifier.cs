using System.Data;
using Microsoft.Data.SqlClient;
using Sikkhaloy.SyncApi.Services.Push;

namespace Sikkhaloy.SyncApi.Services.Face;

/// <summary>Attendance status of one face event, spelled like Attendance_SMS.AttendanceStatus on the desktop.</summary>
internal static class FaceEventTypes
{
    internal const string Pre = "Pre";
    internal const string Late = "Late";
    internal const string LateAbs = "Late Abs";
    internal const string Abs = "Abs";
    internal const string Exit = "Exit";

    /// <summary>Key of the push text (entry | exit | late | lateabs | abs).</summary>
    internal static string PushKind(string type) => type switch
    {
        Pre => "entry",
        Exit => "exit",
        Late => "late",
        LateAbs => "lateabs",
        _ => "abs"
    };
}

/// <summary>
/// One attendance row the face flow wrote (or finished) that the family should hear about.
/// <see cref="ScheduleTime"/> is the time the SMS send window counts from, like the desktop: the punch time for Pre / Late / Late Abs, the
/// schedule's late-entry time for Abs, the exit time for Exit.
/// </summary>
internal sealed record FaceEvent(
    bool Student, int SchoolId, int PersonId, string Type, DateTime Date, int ScheduleId, TimeSpan ScheduleTime,
    TimeSpan? Entry, TimeSpan? Exit, string Name, string Code);

/// <summary>What the notifier did. <see cref="Sms"/>: Queued | Duplicate | SuppressedByPush | TooLate | the gate that said no.</summary>
internal sealed record FaceNoticeResult(bool PushTried, bool PushDelivered, string Sms)
{
    internal bool SmsQueued => Sms == "Queued";
}

/// <summary>The push side the notifier needs: true = a device accepted the push for this event.</summary>
internal interface IFacePushSender
{
    Task<bool> DeliverAsync(FaceEvent e, string schoolName, CancellationToken ct);
}

/// <summary>The real push service (<see cref="PushNotifier"/>); a missing one (tests) delivers nothing.</summary>
internal sealed class FacePushSender(PushNotifier? push) : IFacePushSender
{
    public Task<bool> DeliverAsync(FaceEvent e, string schoolName, CancellationToken ct) =>
        push is null || !e.Student
            ? Task.FromResult(false)
            : push.DeliverFaceAttendanceAsync(e.SchoolId, schoolName, e.PersonId, e.Code, e.Name, FaceEventTypes.PushKind(e.Type), e.Date, e.ScheduleId, ct, e.Entry, e.Exit, e.Type);
}

/// <summary>
/// The one place that tells families (and, like the desktop, the office about absent / late staff) what the face flow recorded:
/// entry (Pre), Late, Late Abs, Abs and Exit, for a punch, a review approval, an absent -> late correction and the auto-absent worker.
///
/// Per event: (1) push to the student's guardians (existing Web Push, PushNotifier); (2) if a device accepted it, NO SMS for that event;
/// (3) otherwise the SMS row is written to Attendance_SMS exactly like Attendance_API does it: same gates (Is_All_SMS_On,
/// Is_Student_All_SMS_Active, entry / late / absent / exit switches, the student's Entry / Exit / Abs / Late flags), the same
/// SMS_Template text (or the same default text), the same mobile number, the same "SMS SEND TIMEOUT MINUTE" window
/// (<see cref="FaceSmsWindow.IsWithin"/>) and the same once-per-person-day-status-schedule rule. It does not depend on the DB triggers:
/// the face code removes the rows an old INSTEAD OF INSERT trigger queues (<see cref="FaceSmsWindow.DropTriggerQueuedAsync"/>) and queues
/// its own here, so both trigger versions (with and without SMS queuing) give the same result. Staff get SMS only (as on the desktop:
/// late / late absent / absent, to the staff SMS number or their own); there is no staff push anywhere in Hybrid.
/// Runs after the attendance transaction committed and never blocks or fails a punch.
/// </summary>
internal sealed class FaceAttendanceNotifier
{
    private const int MaxParallel = 8;

    private readonly SemaphoreSlim _gate = new(MaxParallel);
    private readonly EduConnectionFactory _connections;
    private readonly IFacePushSender? _push;
    private readonly ILogger _log;

    internal FaceAttendanceNotifier(EduConnectionFactory connections, IFacePushSender? push, ILogger log)
    {
        _connections = connections;
        _push = push;
        _log = log;
    }

    /// <summary>Fire and forget: never throws, never waits for the push service.</summary>
    internal void Enqueue(FaceEvent? e)
    {
        if (e is null)
            return;
        _ = Task.Run(async () =>
        {
            await _gate.WaitAsync();
            try
            {
                await NotifyAsync(e, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _log.LogWarning("Face attendance notification failed ({Type}).", ex.GetType().Name);
            }
            finally
            {
                _gate.Release();
            }
        });
    }

    /// <summary>
    /// Push first, SMS when the push did not arrive. <paramref name="shared"/> / <paramref name="tx"/> / <paramref name="now"/> are for tests
    /// (everything inside one rolled-back transaction); production passes none and uses its own connection and the clock.
    /// </summary>
    internal async Task<FaceNoticeResult> NotifyAsync(
        FaceEvent e, CancellationToken ct, SqlConnection? shared = null, SqlTransaction? tx = null, DateTime? now = null)
    {
        var own = shared is null;
        var con = shared ?? _connections.Create();
        try
        {
            if (own)
                await con.OpenAsync(ct);
            var dev = await LoadDeviceAsync(con, tx, e.SchoolId, ct);
            var school = await SchoolNameAsync(con, tx, e.SchoolId, ct);
            SmsPlan? plan = null;
            var skip = "NoSetting";
            if (dev is not null)
                (plan, skip) = e.Student
                    ? await PlanStudentAsync(con, tx, e, dev, school, ct)
                    : await PlanStaffAsync(con, tx, e, dev, school, ct);

            var pushTried = false;
            var delivered = false;
            if (e.Student && _push is not null && e.Date.Date == (now ?? DateTime.Now).Date)
            {
                pushTried = true;
                try
                {
                    delivered = await _push.DeliverAsync(e, school, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogWarning("Face attendance push failed ({Type}).", ex.GetType().Name);
                }
            }
            if (delivered)
                return new FaceNoticeResult(true, true, "SuppressedByPush");
            if (plan is null)
                return new FaceNoticeResult(pushTried, false, skip);

            // the push may have taken seconds: the window is judged again when the SMS is about to be written
            var at = now ?? DateTime.Now;
            if (!FaceSmsWindow.IsWithin(e.Date, plan.ScheduleTime, plan.Timeout, at))
                return new FaceNoticeResult(pushTried, false, "TooLate");
            return new FaceNoticeResult(pushTried, false, await QueueSmsAsync(con, tx, e, plan, at, ct));
        }
        finally
        {
            if (own)
                await con.DisposeAsync();
        }
    }

    // ------------------------------------------------------------------ settings

    private sealed record Device(
        bool AllOn, bool StudentOn, bool EmployeeOn, bool Entry, bool Exit, bool Abs, bool Late, bool EmpAbs, bool EmpLate,
        bool English, int Timeout, bool OwnNumber, string? EmployeeNumber);

    private sealed record SmsPlan(int StudentId, int EmployeeId, string Status, TimeSpan ScheduleTime, int Timeout, string Text, string Mobile);

    private static async Task<Device?> LoadDeviceAsync(SqlConnection con, SqlTransaction? tx, int schoolId, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("""
SELECT TOP (1) Is_All_SMS_On, Is_Student_All_SMS_Active, Is_Employee_SMS_Active, Is_Student_Entry_SMS_ON, Is_Student_Exit_SMS_ON,
       Is_Student_Abs_SMS_ON, Is_Student_Late_SMS_ON, Is_Employee_Abs_SMS_ON, Is_Employee_Late_SMS_ON, Is_English_SMS,
       ISNULL(SMS_TimeOut_Minute, 0), Is_Employee_SMS_OwnNumber, Employee_SMS_Number
FROM dbo.Attendance_Device_Setting WHERE SchoolID = @SchoolID ORDER BY AttendanceSettingID
""", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
            return null;
        bool B(int i) => !r.IsDBNull(i) && r.GetBoolean(i);
        return new Device(B(0), B(1), B(2), B(3), B(4), B(5), B(6), B(7), B(8), B(9), r.GetInt32(10), B(11),
            r.IsDBNull(12) ? null : r.GetString(12).Trim());
    }

    private static async Task<string> SchoolNameAsync(SqlConnection con, SqlTransaction? tx, int schoolId, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("SELECT TOP (1) SchoolName FROM dbo.SchoolInfo WHERE SchoolID = @SchoolID", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        return (await cmd.ExecuteScalarAsync(ct) as string)?.Trim() ?? "";
    }

    // ------------------------------------------------------------------ students

    private sealed record StudentRow(
        int ScheduleId, string Name, string? Phone, bool Entry, bool Exit, bool Abs, bool Late, TimeSpan Start);

    private static bool StudentAllowed(Device dev, StudentRow row, string type) => type switch
    {
        FaceEventTypes.Exit => dev.Exit && row.Exit,
        FaceEventTypes.Abs or FaceEventTypes.LateAbs => dev.Abs && row.Abs,
        FaceEventTypes.Pre => dev.Entry && row.Entry,
        FaceEventTypes.Late => dev.Late && row.Late,
        _ => false
    };

    private async Task<(SmsPlan?, string)> PlanStudentAsync(
        SqlConnection con, SqlTransaction? tx, FaceEvent e, Device dev, string school, CancellationToken ct)
    {
        if (!dev.AllOn || !dev.StudentOn)
            return (null, "SmsOff");
        var rows = new List<StudentRow>();
        await using (var cmd = new SqlCommand("""
SELECT ScheduleID, StudentsName, SMSPhoneNo, ISNULL(Entry_Confirmation, 0), ISNULL(Exit_Confirmation, 0),
       ISNULL(Is_Abs_SMS, 0), ISNULL(Is_Late_SMS, 0), StartTime
FROM dbo.VW_Attendance_Stu_Setting WHERE SchoolID = @SchoolID AND StudentID = @Id
""", con, tx))
        {
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = e.SchoolId;
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = e.PersonId;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                rows.Add(new StudentRow(
                    r.GetInt32(0), r.IsDBNull(1) ? "" : r.GetString(1).Trim(), r.IsDBNull(2) ? null : r.GetString(2).Trim(),
                    r.GetBoolean(3), r.GetBoolean(4), r.GetBoolean(5), r.GetBoolean(6),
                    r.IsDBNull(7) ? TimeSpan.Zero : (TimeSpan)r.GetValue(7)));
        }
        if (rows.Count == 0)
            return (null, "NoSetting");
        // the person's setting of this schedule, else the first one that allows this kind (the desktop's rule)
        var row = (e.ScheduleId > 0 ? rows.FirstOrDefault(x => x.ScheduleId == e.ScheduleId) : null)
                  ?? rows.FirstOrDefault(x => StudentAllowed(dev, x, e.Type)) ?? rows[0];
        if (!StudentAllowed(dev, row, e.Type))
            return (null, "KindOff");

        var mobile = row.Phone;
        if (string.IsNullOrWhiteSpace(mobile))
        {
            await using var phone = new SqlCommand("SELECT SMSPhoneNo FROM dbo.Student WHERE SchoolID = @SchoolID AND StudentID = @Id", con, tx);
            phone.Parameters.Add("@SchoolID", SqlDbType.Int).Value = e.SchoolId;
            phone.Parameters.Add("@Id", SqlDbType.Int).Value = e.PersonId;
            mobile = (await phone.ExecuteScalarAsync(ct) as string)?.Trim();
        }
        if (string.IsNullOrWhiteSpace(mobile))
            return (null, "NoNumber");

        string className = "", roll = "";
        await using (var cls = new SqlCommand("""
SELECT TOP (1) cc.Class, sc.RollNo
FROM dbo.StudentsClass AS sc
INNER JOIN dbo.CreateClass AS cc ON cc.ClassID = sc.ClassID
WHERE sc.StudentID = @Id AND sc.SchoolID = @SchoolID AND sc.EducationYearID = @Year
""", con, tx))
        {
            cls.Parameters.Add("@Year", SqlDbType.Int).Value = await FaceAttendanceService.CurrentYearAsync(con, tx, e.SchoolId, ct);
            cls.Parameters.Add("@SchoolID", SqlDbType.Int).Value = e.SchoolId;
            cls.Parameters.Add("@Id", SqlDbType.Int).Value = e.PersonId;
            await using var r = await cls.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                className = r.IsDBNull(0) ? "" : Convert.ToString(r.GetValue(0)) ?? "";
                roll = r.IsDBNull(1) ? "" : Convert.ToString(r.GetValue(1)) ?? "";
            }
        }
        var scheduleName = await ScheduleNameAsync(con, tx, e.SchoolId, e.ScheduleId > 0 ? e.ScheduleId : row.ScheduleId, ct);
        var normalized = FaceSmsTemplates.Normalize(e.Type);
        var template = await FaceSmsTemplates.ResolveAsync(con, tx, e.SchoolId, normalized, ct);
        if (string.IsNullOrWhiteSpace(template))
            template = FaceSmsTemplates.DefaultStudent(normalized, dev.English);
        var text = FaceSmsTemplates.Apply(template, string.IsNullOrWhiteSpace(row.Name) ? e.Name : row.Name, e.Code, school, e.Date,
            e.Entry, e.Exit, row.Start, className, roll, scheduleName, e.Type);
        if (string.IsNullOrWhiteSpace(text))
            return (null, "NoText");
        return (new SmsPlan(e.PersonId, 0, e.Type, e.ScheduleTime, dev.Timeout, text, mobile), "");
    }

    // ------------------------------------------------------------------ staff

    private async Task<(SmsPlan?, string)> PlanStaffAsync(
        SqlConnection con, SqlTransaction? tx, FaceEvent e, Device dev, string school, CancellationToken ct)
    {
        // as on the desktop: staff hear about absent / late / late absent only (no entry, no exit)
        if (e.Type is not (FaceEventTypes.Abs or FaceEventTypes.Late or FaceEventTypes.LateAbs))
            return (null, "NotForStaff");
        if (!dev.AllOn || !dev.EmployeeOn)
            return (null, "SmsOff");
        var rows = new List<(int ScheduleId, string Name, string? Phone, bool Abs, bool Late, TimeSpan Start)>();
        await using (var cmd = new SqlCommand("""
SELECT ScheduleID, Name, Phone, ISNULL(Is_Abs_SMS, 0), ISNULL(Is_Late_SMS, 0), StartTime
FROM dbo.VW_Attendance_Emp_Setting WHERE SchoolID = @SchoolID AND EmployeeID = @Id
""", con, tx))
        {
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = e.SchoolId;
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = e.PersonId;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                rows.Add((r.GetInt32(0), r.IsDBNull(1) ? "" : r.GetString(1).Trim(), r.IsDBNull(2) ? null : r.GetString(2).Trim(),
                    r.GetBoolean(3), r.GetBoolean(4), r.IsDBNull(5) ? TimeSpan.Zero : (TimeSpan)r.GetValue(5)));
        }
        if (rows.Count == 0)
            return (null, "NoSetting");
        bool Allowed((int ScheduleId, string Name, string? Phone, bool Abs, bool Late, TimeSpan Start) x) =>
            e.Type == FaceEventTypes.Late ? dev.EmpLate && x.Late : dev.EmpAbs && x.Abs;
        var row = (e.ScheduleId > 0 ? rows.FirstOrDefault(x => x.ScheduleId == e.ScheduleId) : default);
        if (row == default)
            row = rows.FirstOrDefault(Allowed);
        if (row == default)
            row = rows[0];
        if (!Allowed(row))
            return (null, "KindOff");
        var mobile = dev.OwnNumber ? row.Phone : dev.EmployeeNumber;
        if (string.IsNullOrWhiteSpace(mobile))
            return (null, "NoNumber");
        var scheduleName = await ScheduleNameAsync(con, tx, e.SchoolId, e.ScheduleId > 0 ? e.ScheduleId : row.ScheduleId, ct);
        var normalized = FaceSmsTemplates.Normalize(e.Type);
        var template = FaceSmsTemplates.DefaultEmployee(normalized, dev.English, dev.OwnNumber);
        var text = FaceSmsTemplates.Apply(template, string.IsNullOrWhiteSpace(row.Name) ? e.Name : row.Name, "", school, e.Date,
            e.Entry, null, row.Start, "", "", scheduleName, e.Type);
        if (string.IsNullOrWhiteSpace(text))
            return (null, "NoText");
        return (new SmsPlan(0, e.PersonId, e.Type, e.ScheduleTime, dev.Timeout, text, mobile.Trim()), "");
    }

    private static async Task<string> ScheduleNameAsync(SqlConnection con, SqlTransaction? tx, int schoolId, int scheduleId, CancellationToken ct)
    {
        if (scheduleId <= 0)
            return "";
        await using var cmd = new SqlCommand("""
SELECT TOP (1) ISNULL(NULLIF(LTRIM(RTRIM(ScheduleName)), N''), N'Schedule ' + CAST(@Schedule AS nvarchar(20)))
FROM dbo.Attendance_Schedule WHERE SchoolID = @SchoolID AND ScheduleID = @Schedule
""", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@Schedule", SqlDbType.Int).Value = scheduleId;
        return (await cmd.ExecuteScalarAsync(ct) as string)?.Trim() ?? "";
    }

    // ------------------------------------------------------------------ the SMS row

    private async Task<string> QueueSmsAsync(
        SqlConnection con, SqlTransaction? tx, FaceEvent e, SmsPlan plan, DateTime now, CancellationToken ct)
    {
        var minute = (int)plan.ScheduleTime.TotalMinutes;
        if (await HasQueuedAsync(con, tx, e, plan, minute, ct) || await HasSentAsync(con, tx, e, plan, ct))
            return "Duplicate";
        await using (var insert = new SqlCommand("""
INSERT INTO dbo.Attendance_SMS
    (SchoolID, StudentID, EmployeeID, CreateTime, ScheduleTime, AttendanceDate, SMS_Text, MobileNo, AttendanceStatus, SMS_TimeOut, Is_Send, InsertDate)
SELECT @SchoolID, @Stu, @Emp, @Create, @Sched, @Date, @Text, @Mobile, @Status, @Timeout, 0, @Now
WHERE NOT EXISTS (SELECT 1 FROM dbo.Attendance_SMS WITH (UPDLOCK, HOLDLOCK)
                  WHERE SchoolID = @SchoolID AND ISNULL(StudentID, 0) = @Stu AND ISNULL(EmployeeID, 0) = @Emp AND AttendanceDate = @Date
                    AND AttendanceStatus = @Status AND DATEPART(HOUR, ScheduleTime) * 60 + DATEPART(MINUTE, ScheduleTime) = @Minute)
""", con, tx))
        {
            insert.Parameters.Add("@SchoolID", SqlDbType.Int).Value = e.SchoolId;
            insert.Parameters.Add("@Stu", SqlDbType.Int).Value = plan.StudentId;
            insert.Parameters.Add("@Emp", SqlDbType.Int).Value = plan.EmployeeId;
            insert.Parameters.Add("@Create", SqlDbType.Time).Value = now.TimeOfDay;
            insert.Parameters.Add("@Sched", SqlDbType.Time).Value = plan.ScheduleTime;
            insert.Parameters.Add("@Date", SqlDbType.Date).Value = e.Date.Date;
            insert.Parameters.Add("@Text", SqlDbType.NVarChar, 4000).Value = plan.Text;
            insert.Parameters.Add("@Mobile", SqlDbType.NVarChar, 100).Value = plan.Mobile;
            insert.Parameters.Add("@Status", SqlDbType.NVarChar, 100).Value = plan.Status;
            insert.Parameters.Add("@Timeout", SqlDbType.Int).Value = plan.Timeout;
            insert.Parameters.Add("@Now", SqlDbType.DateTime).Value = now;
            insert.Parameters.Add("@Minute", SqlDbType.Int).Value = minute;
            await insert.ExecuteNonQueryAsync(ct);
        }
        return await HasQueuedAsync(con, tx, e, plan, minute, ct) ? "Queued" : "Duplicate";
    }

    private static async Task<bool> HasQueuedAsync(SqlConnection con, SqlTransaction? tx, FaceEvent e, SmsPlan plan, int minute, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("""
SELECT TOP (1) 1 FROM dbo.Attendance_SMS
WHERE SchoolID = @SchoolID AND ISNULL(StudentID, 0) = @Stu AND ISNULL(EmployeeID, 0) = @Emp AND AttendanceDate = @Date
  AND AttendanceStatus = @Status AND DATEPART(HOUR, ScheduleTime) * 60 + DATEPART(MINUTE, ScheduleTime) = @Minute
""", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = e.SchoolId;
        cmd.Parameters.Add("@Stu", SqlDbType.Int).Value = plan.StudentId;
        cmd.Parameters.Add("@Emp", SqlDbType.Int).Value = plan.EmployeeId;
        cmd.Parameters.Add("@Date", SqlDbType.Date).Value = e.Date.Date;
        cmd.Parameters.Add("@Status", SqlDbType.NVarChar, 100).Value = plan.Status;
        cmd.Parameters.Add("@Minute", SqlDbType.Int).Value = minute;
        return await cmd.ExecuteScalarAsync(ct) is not null;
    }

    /// <summary>The same text already went out today for this person (the desktop's HasSentAttendanceSmsToday).</summary>
    private static async Task<bool> HasSentAsync(SqlConnection con, SqlTransaction? tx, FaceEvent e, SmsPlan plan, CancellationToken ct)
    {
        try
        {
            await using var cmd = new SqlCommand("""
IF OBJECT_ID(N'dbo.SMS_Send_Record', N'U') IS NULL OR OBJECT_ID(N'dbo.SMS_OtherInfo', N'U') IS NULL
    SELECT 0
ELSE
    SELECT CASE WHEN EXISTS (
        SELECT 1 FROM dbo.SMS_Send_Record AS sr
        WHERE sr.PurposeOfSMS = N'Device Attendance' AND sr.TextSMS = @Text AND CAST(sr.Date AS date) = @Date
          AND EXISTS (SELECT 1 FROM dbo.SMS_OtherInfo AS o
                      WHERE o.SMS_Send_ID = sr.SMS_Send_ID AND o.SchoolID = @SchoolID
                        AND ((@Stu > 0 AND o.StudentID = @Stu) OR (@Emp > 0 AND o.TeacherID = @Emp)))) THEN 1 ELSE 0 END
""", con, tx);
            cmd.Parameters.Add("@Text", SqlDbType.NVarChar, 4000).Value = plan.Text;
            cmd.Parameters.Add("@Date", SqlDbType.Date).Value = e.Date.Date;
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = e.SchoolId;
            cmd.Parameters.Add("@Stu", SqlDbType.Int).Value = plan.StudentId;
            cmd.Parameters.Add("@Emp", SqlDbType.Int).Value = plan.EmployeeId;
            return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
        }
        catch (SqlException)
        {
            return false;
        }
    }
}