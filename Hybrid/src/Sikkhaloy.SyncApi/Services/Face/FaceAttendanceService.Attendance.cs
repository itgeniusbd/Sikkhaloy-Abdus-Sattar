using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace Sikkhaloy.SyncApi.Services.Face;

/// <summary>What happened to the attendance row for one accepted punch.</summary>
internal sealed record AttendanceOutcome(
    string Outcome,        // Applied | Duplicate | Rejected
    string? Reason,        // Rejected: NoSchedule | OffDay | SessionOver | OnLeave | PersonNotFound ; Applied: OK | Exit
    string? Status,        // Pre | Late | Late Abs (or the existing status on a duplicate / exit)
    TimeSpan? Time,        // time shown to the person (entry time of the row, or exit time)
    int RecordId,
    string Name,
    string Code,
    FaceEvent? Notice = null,   // what to tell the family once the transaction is committed (Applied only)
    int ScheduleId = 0);        // the schedule of the row / decision (0 = none), so the screen can name it

public sealed partial class FaceAttendanceService
{
    private const string OutcomeApplied = "Applied";
    private const string OutcomeDuplicate = "Duplicate";
    private const string OutcomeRejected = "Rejected";

    /// <summary>
    /// Writes the punch into the existing attendance row of the person for <paramref name="effective"/>'s date.
    /// First punch of the day wins: a second one (tablet then phone, or twice at the gate) is a Duplicate and changes nothing.
    /// Must run inside <paramref name="tx"/>; the caller commits.
    /// </summary>
    internal async Task<AttendanceOutcome> ApplyAttendanceAsync(
        SqlConnection con, SqlTransaction tx, int schoolId, string kind, int personId, DateTime effective, CancellationToken ct,
        DateTime? now = null)
    {
        await using (var lockCmd = new SqlCommand("""
DECLARE @r int;
EXEC @r = sp_getapplock @Resource = @Res, @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 10000;
SELECT @r;
""", con, tx))
        {
            lockCmd.Parameters.Add("@Res", SqlDbType.NVarChar, 200).Value = $"face:{kind}:{schoolId}:{personId}:{effective:yyyyMMdd}";
            if (Convert.ToInt32(await lockCmd.ExecuteScalarAsync(ct)) < 0)
                return new AttendanceOutcome(OutcomeRejected, "Busy", null, null, 0, "", "");
        }
        return kind == "S"
            ? await ApplyStudentAsync(con, tx, schoolId, personId, effective, now, ct)
            : await ApplyEmployeeAsync(con, tx, schoolId, personId, effective, now, ct);
    }

    private static TimeSpan Whole(TimeSpan t) => new(t.Days, t.Hours, t.Minutes, t.Seconds);
    /// <summary>
    /// Every schedule assigned to the person that has a Day row for the weekday of <paramref name="date"/> (one slot per ScheduleID;
    /// several schedules per day are normal: a school with a morning and an evening shift, or per-assignment schedules).
    /// </summary>
    private static async Task<List<ScheduleSlot>> LoadSchedulesAsync(
        SqlConnection con, SqlTransaction tx, bool student, int schoolId, int personId, DateTime date, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(student
            ? """
SELECT a.ScheduleID, d.StartTime, d.LateEntryTime, d.EndTime, ISNULL(d.Is_OnDay, 0)
FROM dbo.Attendance_Schedule_AssignStudent AS a
INNER JOIN dbo.Attendance_Schedule_Day AS d ON d.ScheduleID = a.ScheduleID AND d.SchoolID = a.SchoolID AND d.Day = @Day
WHERE a.SchoolID = @SchoolID AND a.StudentID = @Id
"""
            : """
SELECT a.ScheduleID, d.StartTime, d.LateEntryTime, d.EndTime, ISNULL(d.Is_OnDay, 0)
FROM dbo.Employee_Attendance_Schedule_Assign AS a
INNER JOIN dbo.Attendance_Schedule_Day AS d ON d.ScheduleID = a.ScheduleID AND d.SchoolID = a.SchoolID AND d.Day = @Day
WHERE a.SchoolID = @SchoolID AND a.EmployeeID = @Id
""", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@Id", SqlDbType.Int).Value = personId;
        cmd.Parameters.Add("@Day", SqlDbType.NVarChar, 50).Value = date.ToString("dddd", CultureInfo.InvariantCulture);
        var slots = new Dictionary<int, ScheduleSlot>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var start = reader.IsDBNull(1) ? TimeSpan.Zero : (TimeSpan)reader.GetValue(1);
            var late = reader.IsDBNull(2) ? start : (TimeSpan)reader.GetValue(2);
            var end = reader.IsDBNull(3) ? new TimeSpan(23, 59, 59) : (TimeSpan)reader.GetValue(3);
            if (end <= start)
                end = new TimeSpan(23, 59, 59);
            var slot = new ScheduleSlot(reader.GetInt32(0), start, late < start ? start : late, end, Convert.ToInt32(reader.GetValue(4)) == 1);
            if (!slots.TryGetValue(slot.ScheduleId, out var known) || (!known.OnDay && slot.OnDay))
                slots[slot.ScheduleId] = slot;
        }
        return [.. slots.Values];
    }

    /// <summary>
    /// The rows the person already has on the date, whatever schedule or source they came from (locked until commit).
    /// A student's rows are found by two key seeks, never by an OR over the school's day: (1) rows with a schedule by
    /// (SchoolID, StudentID, AttendanceDate) on the filtered unique index UQ_Attendance_Record_Student_Date_Schedule (the
    /// "Attendance_ScheduleID IS NOT NULL" in the query is what lets the optimizer use it), (2) the older rows without a schedule by
    /// (SchoolID, ClassID, StudentClassID). With the previous "StudentID = @Id OR StudentClassID = @Scid" shape the optimizer scanned
    /// the school's rows of the day under UPDLOCK + HOLDLOCK, which locked thousands of rows and escalated to a table lock
    /// on a big school (every other writer of Attendance_Record waited). Now only this person's rows and key ranges are locked.
    /// With no class (<paramref name="classId"/> 0) the old single query is kept.
    /// </summary>
    private static async Task<List<ScheduleRecord>> LoadRecordsAsync(
        SqlConnection con, SqlTransaction tx, bool student, int schoolId, int personId, int classId, int studentClassId, DateTime date, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(student
            ? classId > 0
                ? """
SELECT r.AttendanceRecordID, r.Attendance_ScheduleID, r.Attendance, r.EntryTime, r.ExitTime, r.Reason
FROM (
    SELECT AttendanceRecordID, Attendance_ScheduleID, Attendance, EntryTime, ExitTime, Reason
    FROM dbo.Attendance_Record WITH (UPDLOCK, HOLDLOCK)
    WHERE SchoolID = @SchoolID AND StudentID = @Id AND AttendanceDate = @Date AND Attendance_ScheduleID IS NOT NULL
    UNION ALL
    SELECT AttendanceRecordID, Attendance_ScheduleID, Attendance, EntryTime, ExitTime, Reason
    FROM dbo.Attendance_Record WITH (UPDLOCK, HOLDLOCK)
    WHERE SchoolID = @SchoolID AND ClassID = @ClassID AND StudentClassID = @Scid AND AttendanceDate = @Date AND Attendance_ScheduleID IS NULL
) AS r
ORDER BY r.AttendanceRecordID
"""
                : """
SELECT AttendanceRecordID, Attendance_ScheduleID, Attendance, EntryTime, ExitTime, Reason
FROM dbo.Attendance_Record WITH (UPDLOCK, HOLDLOCK)
WHERE SchoolID = @SchoolID AND AttendanceDate = @Date AND (StudentID = @Id OR StudentClassID = @Scid)
ORDER BY AttendanceRecordID
"""
            : """
SELECT Employee_Attendance_RecordID, Attendance_ScheduleID, AttendanceStatus, EntryTime, ExitTime, CAST(NULL AS nvarchar(500))
FROM dbo.Employee_Attendance_Record WITH (UPDLOCK, HOLDLOCK)
WHERE SchoolID = @SchoolID AND AttendanceDate = @Date AND EmployeeID = @Id
ORDER BY Employee_Attendance_RecordID
""", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@Date", SqlDbType.Date).Value = date.Date;
        cmd.Parameters.Add("@Id", SqlDbType.Int).Value = personId;
        if (student)
        {
            cmd.Parameters.Add("@Scid", SqlDbType.Int).Value = studentClassId;
            if (classId > 0)
                cmd.Parameters.Add("@ClassID", SqlDbType.Int).Value = classId;
        }
        var rows = new List<ScheduleRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            rows.Add(new ScheduleRecord(
                reader.GetInt32(0),
                reader.IsDBNull(1) ? null : reader.GetInt32(1),
                reader.IsDBNull(2) ? null : reader.GetString(2).Trim(),
                reader.IsDBNull(3) ? null : (TimeSpan)reader.GetValue(3),
                reader.IsDBNull(4) ? null : (TimeSpan)reader.GetValue(4),
                reader.IsDBNull(5) ? null : reader.GetString(5)));
        return rows;
    }

    // ------------------------------------------------------------------ students
    private async Task<AttendanceOutcome> ApplyStudentAsync(
        SqlConnection con, SqlTransaction tx, int schoolId, int studentId, DateTime effective, DateTime? now, CancellationToken ct)
    {
        var year = await CurrentYearAsync(con, tx, schoolId, ct);
        string name, code;
        int classId, studentClassId;
        await using (var cmd = new SqlCommand("""
SELECT TOP (1) s.StudentsName, s.ID, sc.ClassID, sc.StudentClassID
FROM dbo.Student AS s
INNER JOIN dbo.StudentsClass AS sc ON sc.StudentID = s.StudentID AND sc.SchoolID = s.SchoolID AND sc.EducationYearID = @Year
WHERE s.StudentID = @Id AND s.SchoolID = @SchoolID AND s.Status = N'Active'
ORDER BY sc.StudentClassID DESC
""", con, tx))
        {
            cmd.Parameters.Add("@Year", SqlDbType.Int).Value = year;
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = studentId;
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
                return new AttendanceOutcome(OutcomeRejected, "PersonNotFound", null, null, 0, "", "");
            name = reader.GetString(0).Trim();
            code = reader.GetString(1).Trim();
            classId = reader.IsDBNull(2) ? 0 : reader.GetInt32(2);
            studentClassId = reader.GetInt32(3);
        }
        return await ApplyScheduledAsync(con, tx, true, schoolId, studentId, year, classId, studentClassId, name, code, effective, now, ct);
    }

    // ------------------------------------------------------------------ teachers / staff

    private async Task<AttendanceOutcome> ApplyEmployeeAsync(
        SqlConnection con, SqlTransaction tx, int schoolId, int employeeId, DateTime effective, DateTime? now, CancellationToken ct)
    {
        string name, code;
        await using (var cmd = new SqlCommand("""
SELECT TOP (1) LTRIM(RTRIM(ISNULL(FirstName, N'') + N' ' + ISNULL(LastName, N''))), ISNULL(ID, N'')
FROM dbo.VW_Emp_Info WHERE EmployeeID = @Id AND SchoolID = @SchoolID AND Job_Status = N'Active'
""", con, tx))
        {
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = employeeId;
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
                return new AttendanceOutcome(OutcomeRejected, "PersonNotFound", null, null, 0, "", "");
            name = reader.GetString(0).Trim();
            code = reader.GetString(1).Trim();
        }
        return await ApplyScheduledAsync(con, tx, false, schoolId, employeeId, 0, 0, 0, name, code, effective, now, ct);
    }

    /// <summary>
    /// One decision for staff and students alike: the schedule is chosen by the punch time among all of the person's schedules
    /// of the day (<see cref="FaceScheduleRules"/>), the row is per person, date and schedule like the device flow writes it,
    /// and the message for the row (entry / late / late absent / exit, push first and SMS when no push arrived, limited by the school's SMS
    /// send timeout) is described in the outcome's <see cref="AttendanceOutcome.Notice"/> for <see cref="FaceAttendanceNotifier"/> to send after the commit.
    /// </summary>
    private static async Task<AttendanceOutcome> ApplyScheduledAsync(
        SqlConnection con, SqlTransaction tx, bool student, int schoolId, int personId, int year, int classId, int studentClassId,
        string name, string code, DateTime effective, DateTime? now, CancellationToken ct)
    {
        var slots = await LoadSchedulesAsync(con, tx, student, schoolId, personId, effective, ct);
        var records = await LoadRecordsAsync(con, tx, student, schoolId, personId, classId, studentClassId, effective, ct);
        var at = Whole(effective.TimeOfDay);
        var decision = FaceScheduleRules.Decide(slots, records, at);
        var row = decision.Record;

        switch (decision.Action)
        {
            case ScheduleAction.Reject:
                return new AttendanceOutcome(OutcomeRejected, decision.Reason, row?.Status, row?.Entry, row?.Id ?? 0, name, code, ScheduleId: row?.ScheduleId ?? 0);

            case ScheduleAction.Duplicate:
                return new AttendanceOutcome(OutcomeDuplicate, "OK", row!.Status, row.Exit ?? row.Entry, row.Id, name, code, ScheduleId: row.ScheduleId ?? 0);

            case ScheduleAction.Exit:
            {
                await using var update = new SqlCommand(student
                    ? "UPDATE dbo.Attendance_Record SET ExitTime = @At, Is_OUT = 1 WHERE AttendanceRecordID = @Rec AND ExitTime IS NULL"
                    : "UPDATE dbo.Employee_Attendance_Record SET ExitTime = @At, Is_OUT = 1 WHERE Employee_Attendance_RecordID = @Rec AND ExitTime IS NULL",
                    con, tx);
                update.Parameters.Add("@At", SqlDbType.Time).Value = at;
                update.Parameters.Add("@Rec", SqlDbType.Int).Value = row!.Id;
                if (await update.ExecuteNonQueryAsync(ct) > 0)
                    return new AttendanceOutcome(OutcomeApplied, "Exit", row.Status, at, row.Id, name, code,
                        new FaceEvent(student, schoolId, personId, FaceEventTypes.Exit, effective.Date, row.ScheduleId ?? 0, at, row.Entry, at, name, code), row.ScheduleId ?? 0);
                return new AttendanceOutcome(OutcomeDuplicate, "OK", row.Status, row.Exit ?? row.Entry, row.Id, name, code, ScheduleId: row.ScheduleId ?? 0);
            }
        }

        // Entry on decision.Slot: an 'Abs' row of that schedule (marked absent at the late time, or by hand) is replaced.
        var slot = decision.Slot!;
        var newStatus = FaceScheduleRules.StatusFor(at, slot);
        if (row is { IsAbsent: true })
        {
            await using var delete = new SqlCommand(student
                ? "DELETE FROM dbo.Attendance_Record WHERE AttendanceRecordID = @Rec AND Attendance = N'Abs'"
                : "DELETE FROM dbo.Employee_Attendance_Record WHERE Employee_Attendance_RecordID = @Rec AND AttendanceStatus = N'Abs'", con, tx);
            delete.Parameters.Add("@Rec", SqlDbType.Int).Value = row.Id;
            if (await delete.ExecuteNonQueryAsync(ct) > 0)
                await FaceSmsWindow.CancelAbsentAsync(con, tx, student, schoolId, personId, effective, slot.Late, ct);
        }

        // The INSTEAD OF INSERT triggers Tr_Attendance_Record_SMS / Tr_Employee_Attendance_Record_SMS write the row, and the old version also queues a
        // hard-coded SMS for IsFromDevice = 1. The face flow does not depend on that: the queued rows are removed right after the insert and the message
        // (push first, SMS when no push arrived) is sent by FaceAttendanceNotifier after the commit, for either trigger version.
        var smsMark = await FaceSmsWindow.MarkAsync(con, tx, ct);
        await using (var insert = new SqlCommand(student
            ? """
INSERT INTO dbo.Attendance_Record
    (SchoolID, RegistrationID, EducationYearID, StudentID, ClassID, StudentClassID, Attendance_ScheduleID, Attendance,
     AttendanceDate, Reason, EntryTime, Is_OUT, IsFromDevice)
VALUES (@SchoolID, 0, @Year, @Id, @ClassID, @Scid, @Sch, @Status, @Date, @Reason, @Entry, 0, 1)
"""
            : """
INSERT INTO dbo.Employee_Attendance_Record
    (SchoolID, RegistrationID, EmployeeID, Attendance_ScheduleID, AttendanceStatus, AttendanceDate, EntryTime, Is_OUT, IsFromDevice)
VALUES (@SchoolID, 0, @Id, @Sch, @Status, @Date, @Entry, 0, 1)
""", con, tx))
        {
            insert.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            insert.Parameters.Add("@Id", SqlDbType.Int).Value = personId;
            insert.Parameters.Add("@Sch", SqlDbType.Int).Value = slot.ScheduleId;
            insert.Parameters.Add("@Status", SqlDbType.NVarChar, student ? 128 : 50).Value = newStatus;
            insert.Parameters.Add("@Date", SqlDbType.Date).Value = effective.Date;
            insert.Parameters.Add("@Entry", SqlDbType.Time).Value = at;
            if (student)
            {
                insert.Parameters.Add("@Year", SqlDbType.Int).Value = year;
                insert.Parameters.Add("@ClassID", SqlDbType.Int).Value = classId;
                insert.Parameters.Add("@Scid", SqlDbType.Int).Value = studentClassId;
                insert.Parameters.Add("@Reason", SqlDbType.NVarChar, 500).Value = (object?)row?.Reason ?? DBNull.Value;
            }
            await insert.ExecuteNonQueryAsync(ct);
        }
        await FaceSmsWindow.DropTriggerQueuedAsync(con, tx, student, schoolId, personId, effective, smsMark, newStatus, newStatus is "Late Abs" or "Abs" ? slot.Late : at, at, now ?? DateTime.Now, ct);
        int recordId;
        await using (var find = new SqlCommand(student
            ? """
SELECT TOP (1) AttendanceRecordID FROM dbo.Attendance_Record
WHERE SchoolID = @SchoolID AND StudentClassID = @Scid AND AttendanceDate = @Date AND Attendance_ScheduleID = @Sch
ORDER BY AttendanceRecordID DESC
"""
            : """
SELECT TOP (1) Employee_Attendance_RecordID FROM dbo.Employee_Attendance_Record
WHERE SchoolID = @SchoolID AND EmployeeID = @Id AND AttendanceDate = @Date AND Attendance_ScheduleID = @Sch
ORDER BY Employee_Attendance_RecordID DESC
""", con, tx))
        {
            find.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            find.Parameters.Add("@Date", SqlDbType.Date).Value = effective.Date;
            find.Parameters.Add("@Sch", SqlDbType.Int).Value = slot.ScheduleId;
            if (student)
                find.Parameters.Add("@Scid", SqlDbType.Int).Value = studentClassId;
            else
                find.Parameters.Add("@Id", SqlDbType.Int).Value = personId;
            var id = await find.ExecuteScalarAsync(ct);
            recordId = id is null or DBNull ? 0 : Convert.ToInt32(id);
        }
        return new AttendanceOutcome(OutcomeApplied, "OK", newStatus, at, recordId, name, code,
            new FaceEvent(student, schoolId, personId, newStatus, effective.Date, slot.ScheduleId, at, at, null, name, code), slot.ScheduleId);
    }


    /// <summary>Undo an applied punch after the office rejected it: the row goes back to absent (or loses its exit time).</summary>
    internal static async Task RevertAttendanceAsync(
        SqlConnection con, SqlTransaction tx, string kind, int recordId, bool exitPunch, CancellationToken ct)
    {
        if (recordId <= 0)
            return;
        string sql;
        if (kind == "S")
            sql = exitPunch
                ? "UPDATE dbo.Attendance_Record SET ExitTime = NULL, Is_OUT = 0 WHERE AttendanceRecordID = @Rec AND IsFromDevice = 1"
                : "UPDATE dbo.Attendance_Record SET Attendance = N'Abs', EntryTime = NULL, Is_OUT = 0, ExitTime = NULL WHERE AttendanceRecordID = @Rec AND IsFromDevice = 1 AND Attendance IN (N'Pre', N'Late', N'Late Abs')";
        else
            sql = exitPunch
                ? "UPDATE dbo.Employee_Attendance_Record SET ExitTime = NULL, Is_OUT = 0 WHERE Employee_Attendance_RecordID = @Rec AND IsFromDevice = 1"
                : "UPDATE dbo.Employee_Attendance_Record SET AttendanceStatus = N'Abs', EntryTime = NULL, Is_OUT = 0, ExitTime = NULL WHERE Employee_Attendance_RecordID = @Rec AND IsFromDevice = 1 AND AttendanceStatus IN (N'Pre', N'Late', N'Late Abs')";
        await using var cmd = new SqlCommand(sql, con, tx);
        cmd.Parameters.Add("@Rec", SqlDbType.Int).Value = recordId;
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
