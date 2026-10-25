using System.Data;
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
    string Code);

public sealed partial class FaceAttendanceService
{
    private const string OutcomeApplied = "Applied";
    private const string OutcomeDuplicate = "Duplicate";
    private const string OutcomeRejected = "Rejected";

    private sealed record ScheduleDay(int ScheduleId, TimeSpan Start, TimeSpan Late, TimeSpan End, bool OnDay);

    /// <summary>Pre until the start time, Late until the late-entry time, Late Abs after it (same rule as the device flow).</summary>
    internal static string StatusFor(TimeSpan at, ScheduleDayView day) =>
        at <= day.Start ? "Pre" : at <= day.Late ? "Late" : "Late Abs";

    internal readonly record struct ScheduleDayView(TimeSpan Start, TimeSpan Late, TimeSpan End);

    /// <summary>
    /// Writes the punch into the existing attendance row of the person for <paramref name="effective"/>'s date.
    /// First punch of the day wins: a second one (tablet then phone, or twice at the gate) is a Duplicate and changes nothing.
    /// Must run inside <paramref name="tx"/>; the caller commits.
    /// </summary>
    internal async Task<AttendanceOutcome> ApplyAttendanceAsync(
        SqlConnection con, SqlTransaction tx, int schoolId, string kind, int personId, DateTime effective, CancellationToken ct)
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
            ? await ApplyStudentAsync(con, tx, schoolId, personId, effective, ct)
            : await ApplyEmployeeAsync(con, tx, schoolId, personId, effective, ct);
    }

    private static TimeSpan Whole(TimeSpan t) => new(t.Days, t.Hours, t.Minutes, t.Seconds);

    private static async Task<ScheduleDay?> LoadScheduleAsync(
        SqlConnection con, SqlTransaction tx, bool student, int schoolId, int personId, DateTime date, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(student
            ? """
SELECT TOP (1) a.ScheduleID, d.StartTime, d.LateEntryTime, d.EndTime, ISNULL(d.Is_OnDay, 0)
FROM dbo.Attendance_Schedule_AssignStudent AS a
INNER JOIN dbo.Attendance_Schedule_Day AS d ON d.ScheduleID = a.ScheduleID AND d.SchoolID = a.SchoolID AND d.Day = DATENAME(dw, @Date)
WHERE a.SchoolID = @SchoolID AND a.StudentID = @Id
ORDER BY ISNULL(d.Is_OnDay, 0) DESC, a.Schedule_AssignStuID DESC
"""
            : """
SELECT TOP (1) a.ScheduleID, d.StartTime, d.LateEntryTime, d.EndTime, ISNULL(d.Is_OnDay, 0)
FROM dbo.Employee_Attendance_Schedule_Assign AS a
INNER JOIN dbo.Attendance_Schedule_Day AS d ON d.ScheduleID = a.ScheduleID AND d.SchoolID = a.SchoolID AND d.Day = DATENAME(dw, @Date)
WHERE a.SchoolID = @SchoolID AND a.EmployeeID = @Id
ORDER BY ISNULL(d.Is_OnDay, 0) DESC, a.Employee_Schedule_AssignID DESC
""", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@Id", SqlDbType.Int).Value = personId;
        cmd.Parameters.Add("@Date", SqlDbType.Date).Value = date.Date;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return null;
        var start = reader.IsDBNull(1) ? TimeSpan.Zero : (TimeSpan)reader.GetValue(1);
        var late = reader.IsDBNull(2) ? start : (TimeSpan)reader.GetValue(2);
        var end = reader.IsDBNull(3) ? new TimeSpan(23, 59, 59) : (TimeSpan)reader.GetValue(3);
        return new ScheduleDay(reader.GetInt32(0), start, late < start ? start : late, end, Convert.ToInt32(reader.GetValue(4)) == 1);
    }

    // ------------------------------------------------------------------ students

    private async Task<AttendanceOutcome> ApplyStudentAsync(
        SqlConnection con, SqlTransaction tx, int schoolId, int studentId, DateTime effective, CancellationToken ct)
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

        var day = await LoadScheduleAsync(con, tx, true, schoolId, studentId, effective, ct);
        if (day is null)
            return new AttendanceOutcome(OutcomeRejected, "NoSchedule", null, null, 0, name, code);
        if (!day.OnDay)
            return new AttendanceOutcome(OutcomeRejected, "OffDay", null, null, 0, name, code);

        var at = Whole(effective.TimeOfDay);
        int recordId = 0;
        string? status = null;
        TimeSpan? entry = null, exit = null;
        string? reason = null;
        await using (var cmd = new SqlCommand("""
SELECT TOP (1) AttendanceRecordID, Attendance, EntryTime, ExitTime, Reason
FROM dbo.Attendance_Record WITH (UPDLOCK, HOLDLOCK)
WHERE SchoolID = @SchoolID AND AttendanceDate = @Date AND (StudentID = @Id OR StudentClassID = @Scid)
ORDER BY CASE WHEN Attendance_ScheduleID = @Sch THEN 0 ELSE 1 END, AttendanceRecordID
""", con, tx))
        {
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            cmd.Parameters.Add("@Date", SqlDbType.Date).Value = effective.Date;
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = studentId;
            cmd.Parameters.Add("@Scid", SqlDbType.Int).Value = studentClassId;
            cmd.Parameters.Add("@Sch", SqlDbType.Int).Value = day.ScheduleId;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                recordId = reader.GetInt32(0);
                status = reader.IsDBNull(1) ? null : reader.GetString(1).Trim();
                entry = reader.IsDBNull(2) ? null : (TimeSpan)reader.GetValue(2);
                exit = reader.IsDBNull(3) ? null : (TimeSpan)reader.GetValue(3);
                reason = reader.IsDBNull(4) ? null : reader.GetString(4);
            }
        }

        var view = new ScheduleDayView(day.Start, day.Late, day.End);
        if (recordId > 0)
        {
            if (string.Equals(status, "Leave", StringComparison.OrdinalIgnoreCase))
                return new AttendanceOutcome(OutcomeRejected, "OnLeave", status, entry, recordId, name, code);
            if (!string.Equals(status, "Abs", StringComparison.OrdinalIgnoreCase))
                return await ExistingEntryAsync(con, tx, true, recordId, status, entry, exit, day, at, name, code, ct);
            // 'Abs' row (marked absent at the late time, or by hand): the face punch replaces it - below.
        }

        if (at >= day.End)
            return new AttendanceOutcome(OutcomeRejected, "SessionOver", status, entry, recordId, name, code);

        var newStatus = StatusFor(at, view);
        if (recordId > 0)
        {
            await using var delete = new SqlCommand(
                "DELETE FROM dbo.Attendance_Record WHERE AttendanceRecordID = @Rec AND Attendance = N'Abs'", con, tx);
            delete.Parameters.Add("@Rec", SqlDbType.Int).Value = recordId;
            await delete.ExecuteNonQueryAsync(ct);
        }

        // INSTEAD OF INSERT trigger Tr_Attendance_Record_SMS: writes the row and queues the entry / late / late-absent SMS
        // for IsFromDevice = 1 according to the school's Attendance_Device_Setting.
        await using (var insert = new SqlCommand("""
INSERT INTO dbo.Attendance_Record
    (SchoolID, RegistrationID, EducationYearID, StudentID, ClassID, StudentClassID, Attendance_ScheduleID, Attendance,
     AttendanceDate, Reason, EntryTime, Is_OUT, IsFromDevice)
VALUES (@SchoolID, 0, @Year, @Id, @ClassID, @Scid, @Sch, @Status, @Date, @Reason, @Entry, 0, 1)
""", con, tx))
        {
            insert.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            insert.Parameters.Add("@Year", SqlDbType.Int).Value = year;
            insert.Parameters.Add("@Id", SqlDbType.Int).Value = studentId;
            insert.Parameters.Add("@ClassID", SqlDbType.Int).Value = classId;
            insert.Parameters.Add("@Scid", SqlDbType.Int).Value = studentClassId;
            insert.Parameters.Add("@Sch", SqlDbType.Int).Value = day.ScheduleId;
            insert.Parameters.Add("@Status", SqlDbType.NVarChar, 128).Value = newStatus;
            insert.Parameters.Add("@Date", SqlDbType.Date).Value = effective.Date;
            insert.Parameters.Add("@Reason", SqlDbType.NVarChar, 500).Value = (object?)reason ?? DBNull.Value;
            insert.Parameters.Add("@Entry", SqlDbType.Time).Value = at;
            await insert.ExecuteNonQueryAsync(ct);
        }
        await using (var find = new SqlCommand("""
SELECT TOP (1) AttendanceRecordID FROM dbo.Attendance_Record
WHERE SchoolID = @SchoolID AND StudentClassID = @Scid AND AttendanceDate = @Date AND Attendance_ScheduleID = @Sch
ORDER BY AttendanceRecordID DESC
""", con, tx))
        {
            find.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            find.Parameters.Add("@Scid", SqlDbType.Int).Value = studentClassId;
            find.Parameters.Add("@Date", SqlDbType.Date).Value = effective.Date;
            find.Parameters.Add("@Sch", SqlDbType.Int).Value = day.ScheduleId;
            var id = await find.ExecuteScalarAsync(ct);
            recordId = id is null or DBNull ? 0 : Convert.ToInt32(id);
        }
        return new AttendanceOutcome(OutcomeApplied, "OK", newStatus, at, recordId, name, code);
    }

    // ------------------------------------------------------------------ teachers / staff

    private async Task<AttendanceOutcome> ApplyEmployeeAsync(
        SqlConnection con, SqlTransaction tx, int schoolId, int employeeId, DateTime effective, CancellationToken ct)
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

        var day = await LoadScheduleAsync(con, tx, false, schoolId, employeeId, effective, ct);
        if (day is null)
            return new AttendanceOutcome(OutcomeRejected, "NoSchedule", null, null, 0, name, code);
        if (!day.OnDay)
            return new AttendanceOutcome(OutcomeRejected, "OffDay", null, null, 0, name, code);

        var at = Whole(effective.TimeOfDay);
        int recordId = 0;
        string? status = null;
        TimeSpan? entry = null, exit = null;
        await using (var cmd = new SqlCommand("""
SELECT TOP (1) Employee_Attendance_RecordID, AttendanceStatus, EntryTime, ExitTime
FROM dbo.Employee_Attendance_Record WITH (UPDLOCK, HOLDLOCK)
WHERE SchoolID = @SchoolID AND EmployeeID = @Id AND AttendanceDate = @Date
ORDER BY CASE WHEN Attendance_ScheduleID = @Sch THEN 0 ELSE 1 END, Employee_Attendance_RecordID
""", con, tx))
        {
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = employeeId;
            cmd.Parameters.Add("@Date", SqlDbType.Date).Value = effective.Date;
            cmd.Parameters.Add("@Sch", SqlDbType.Int).Value = day.ScheduleId;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                recordId = reader.GetInt32(0);
                status = reader.IsDBNull(1) ? null : reader.GetString(1).Trim();
                entry = reader.IsDBNull(2) ? null : (TimeSpan)reader.GetValue(2);
                exit = reader.IsDBNull(3) ? null : (TimeSpan)reader.GetValue(3);
            }
        }

        var view = new ScheduleDayView(day.Start, day.Late, day.End);
        if (recordId > 0)
        {
            if (string.Equals(status, "Leave", StringComparison.OrdinalIgnoreCase))
                return new AttendanceOutcome(OutcomeRejected, "OnLeave", status, entry, recordId, name, code);
            if (!string.Equals(status, "Abs", StringComparison.OrdinalIgnoreCase))
                return await ExistingEntryAsync(con, tx, false, recordId, status, entry, exit, day, at, name, code, ct);
        }

        if (at >= day.End)
            return new AttendanceOutcome(OutcomeRejected, "SessionOver", status, entry, recordId, name, code);

        var newStatus = StatusFor(at, view);
        if (recordId > 0)
        {
            await using var delete = new SqlCommand(
                "DELETE FROM dbo.Employee_Attendance_Record WHERE Employee_Attendance_RecordID = @Rec AND AttendanceStatus = N'Abs'", con, tx);
            delete.Parameters.Add("@Rec", SqlDbType.Int).Value = recordId;
            await delete.ExecuteNonQueryAsync(ct);
        }

        // INSTEAD OF INSERT trigger Tr_Employee_Attendance_Record_SMS handles the staff late / absent SMS.
        await using (var insert = new SqlCommand("""
INSERT INTO dbo.Employee_Attendance_Record
    (SchoolID, RegistrationID, EmployeeID, Attendance_ScheduleID, AttendanceStatus, AttendanceDate, EntryTime, Is_OUT, IsFromDevice)
VALUES (@SchoolID, 0, @Id, @Sch, @Status, @Date, @Entry, 0, 1)
""", con, tx))
        {
            insert.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            insert.Parameters.Add("@Id", SqlDbType.Int).Value = employeeId;
            insert.Parameters.Add("@Sch", SqlDbType.Int).Value = day.ScheduleId;
            insert.Parameters.Add("@Status", SqlDbType.NVarChar, 50).Value = newStatus;
            insert.Parameters.Add("@Date", SqlDbType.Date).Value = effective.Date;
            insert.Parameters.Add("@Entry", SqlDbType.Time).Value = at;
            await insert.ExecuteNonQueryAsync(ct);
        }
        await using (var find = new SqlCommand("""
SELECT TOP (1) Employee_Attendance_RecordID FROM dbo.Employee_Attendance_Record
WHERE SchoolID = @SchoolID AND EmployeeID = @Id AND AttendanceDate = @Date AND Attendance_ScheduleID = @Sch
ORDER BY Employee_Attendance_RecordID DESC
""", con, tx))
        {
            find.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            find.Parameters.Add("@Id", SqlDbType.Int).Value = employeeId;
            find.Parameters.Add("@Date", SqlDbType.Date).Value = effective.Date;
            find.Parameters.Add("@Sch", SqlDbType.Int).Value = day.ScheduleId;
            var id = await find.ExecuteScalarAsync(ct);
            recordId = id is null or DBNull ? 0 : Convert.ToInt32(id);
        }
        return new AttendanceOutcome(OutcomeApplied, "OK", newStatus, at, recordId, name, code);
    }

    /// <summary>
    /// The person already has an entry today (any source): after the end time the first later punch is the exit time,
    /// otherwise it is a Duplicate and nothing changes ("first one counts").
    /// </summary>
    private static async Task<AttendanceOutcome> ExistingEntryAsync(
        SqlConnection con, SqlTransaction tx, bool student, int recordId, string? status, TimeSpan? entry, TimeSpan? exit,
        ScheduleDay day, TimeSpan at, string name, string code, CancellationToken ct)
    {
        if (exit is null && entry is not null && at >= day.End)
        {
            await using var update = new SqlCommand(student
                ? "UPDATE dbo.Attendance_Record SET ExitTime = @At, Is_OUT = 1 WHERE AttendanceRecordID = @Rec AND ExitTime IS NULL"
                : "UPDATE dbo.Employee_Attendance_Record SET ExitTime = @At, Is_OUT = 1 WHERE Employee_Attendance_RecordID = @Rec AND ExitTime IS NULL",
                con, tx);
            update.Parameters.Add("@At", SqlDbType.Time).Value = at;
            update.Parameters.Add("@Rec", SqlDbType.Int).Value = recordId;
            if (await update.ExecuteNonQueryAsync(ct) > 0)
                return new AttendanceOutcome(OutcomeApplied, "Exit", status, at, recordId, name, code);
        }
        return new AttendanceOutcome(OutcomeDuplicate, "OK", status, exit ?? entry, recordId, name, code);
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
