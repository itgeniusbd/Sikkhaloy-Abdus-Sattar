using System.Data;
using Microsoft.Data.SqlClient;

namespace Sikkhaloy.SyncApi.Services.Face;

/// <summary>
/// The "SMS SEND TIMEOUT MINUTE" rule for every attendance SMS the face flow causes, the same rule the desktop attendance
/// software (Attendance_API) and the SMS sender app apply: an attendance SMS exists only for TODAY's attendance and only while
///     now &lt; ScheduleTime + SMS_TimeOut      (SMS_TimeOut = Attendance_Device_Setting.SMS_TimeOut_Minute, minutes)
/// where ScheduleTime is the punch (entry) time for Pre / Late / Late Abs and the schedule's late-entry time for Abs. A record that
/// arrives after that (offline punch that waited, server down or restarted, backfill, review approved later) is still saved as
/// attendance but gets no SMS; the SMS row is not created at all (the sender would only move it to Attendance_SMS_Failed).
/// A timeout of 0 means the window is already closed, so such a school gets no attendance SMS until it sets a real value, as on the desktop.
/// The INSTEAD OF INSERT triggers queue the SMS row on every device row (IsFromDevice = 1); <see cref="EnforceAsync"/> runs right after
/// the insert, inside the same transaction, so the sender never sees a row that is out of the window.
/// </summary>
internal static class FaceSmsWindow
{
    /// <summary>Exactly Attendance_API's AttendanceSmsScheduleHelper.IsWithinSendWindow (minutes, today only).</summary>
    internal static bool IsWithin(DateTime attendanceDate, TimeSpan scheduleTime, int timeoutMinutes, DateTime now) =>
        attendanceDate.Date == now.Date && scheduleTime.TotalMinutes + timeoutMinutes > now.TimeOfDay.TotalMinutes;

    /// <summary>Highest queue id so far; the SMS rows a following insert causes have a higher id.</summary>
    internal static async Task<int> MarkAsync(SqlConnection con, SqlTransaction tx, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("SELECT ISNULL(MAX(Attendance_SMSID), 0) FROM dbo.Attendance_SMS", con, tx);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    /// <summary>
    /// For the SMS rows queued for this person after <paramref name="mark"/>: rows outside the window are deleted; rows inside get
    /// <paramref name="scheduleTime"/> as their ScheduleTime so the sender applies the same rule (the trigger takes the late-entry time
    /// of an arbitrary schedule of the person for an Abs, and the late-entry time instead of the punch time for a Late Abs).
    /// Returns how many rows were dropped.
    /// </summary>
    internal static async Task<int> EnforceAsync(
        SqlConnection con, SqlTransaction tx, bool student, int schoolId, int personId, DateTime date, int mark,
        TimeSpan scheduleTime, DateTime now, CancellationToken ct)
    {
        var queued = new List<(int Id, TimeSpan? Schedule, int Timeout)>();
        await using (var cmd = new SqlCommand($"""
SELECT Attendance_SMSID, ScheduleTime, ISNULL(SMS_TimeOut, 0)
FROM dbo.Attendance_SMS
WHERE Attendance_SMSID > @Mark AND SchoolID = @SchoolID AND {(student ? "StudentID" : "EmployeeID")} = @Id AND AttendanceDate = @Date
""", con, tx))
        {
            cmd.Parameters.Add("@Mark", SqlDbType.Int).Value = mark;
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = personId;
            cmd.Parameters.Add("@Date", SqlDbType.Date).Value = date.Date;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                queued.Add((reader.GetInt32(0), reader.IsDBNull(1) ? null : (TimeSpan)reader.GetValue(1), reader.GetInt32(2)));
        }

        var dropped = 0;
        foreach (var row in queued)
        {
            string sql;
            if (!IsWithin(date, scheduleTime, row.Timeout, now))
            {
                sql = "DELETE FROM dbo.Attendance_SMS WHERE Attendance_SMSID = @Id";
                dropped++;
            }
            else if (row.Schedule is null || (int)row.Schedule.Value.TotalMinutes != (int)scheduleTime.TotalMinutes)
                sql = "UPDATE dbo.Attendance_SMS SET ScheduleTime = @At WHERE Attendance_SMSID = @Id";
            else
                continue;
            await using var write = new SqlCommand(sql, con, tx);
            write.Parameters.Add("@Id", SqlDbType.Int).Value = row.Id;
            if (sql[0] == 'U')
                write.Parameters.Add("@At", SqlDbType.Time).Value = scheduleTime;
            await write.ExecuteNonQueryAsync(ct);
        }
        return dropped;
    }

    /// <summary>
    /// An Abs row was replaced by a punch: its not-yet-sent absent SMS must not go out any more (Attendance_API Fix 4). When the person is
    /// still Abs in another schedule that day only the absent SMS of this schedule (ScheduleTime minute = its late-entry time) is removed.
    /// Sent SMS (not in the queue any more) are never touched.
    /// </summary>
    internal static async Task CancelAbsentAsync(
        SqlConnection con, SqlTransaction tx, bool student, int schoolId, int personId, DateTime date, TimeSpan absentScheduleTime, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(student
            ? """
DECLARE @still bit = CASE WHEN EXISTS (SELECT 1 FROM dbo.Attendance_Record WHERE SchoolID = @SchoolID AND StudentID = @Id AND AttendanceDate = @Date AND Attendance = N'Abs') THEN 1 ELSE 0 END;
DELETE FROM dbo.Attendance_SMS
WHERE SchoolID = @SchoolID AND StudentID = @Id AND AttendanceDate = @Date AND AttendanceStatus = N'Abs' AND ISNULL(Is_Send, 0) = 0
  AND (@still = 0 OR DATEPART(HOUR, ScheduleTime) * 60 + DATEPART(MINUTE, ScheduleTime) = @Min)
"""
            : """
DECLARE @still bit = CASE WHEN EXISTS (SELECT 1 FROM dbo.Employee_Attendance_Record WHERE SchoolID = @SchoolID AND EmployeeID = @Id AND AttendanceDate = @Date AND AttendanceStatus = N'Abs') THEN 1 ELSE 0 END;
DELETE FROM dbo.Attendance_SMS
WHERE SchoolID = @SchoolID AND EmployeeID = @Id AND AttendanceDate = @Date AND AttendanceStatus = N'Abs' AND ISNULL(Is_Send, 0) = 0
  AND (@still = 0 OR DATEPART(HOUR, ScheduleTime) * 60 + DATEPART(MINUTE, ScheduleTime) = @Min)
""", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@Id", SqlDbType.Int).Value = personId;
        cmd.Parameters.Add("@Date", SqlDbType.Date).Value = date.Date;
        cmd.Parameters.Add("@Min", SqlDbType.Int).Value = (int)absentScheduleTime.TotalMinutes;
        await cmd.ExecuteNonQueryAsync(ct);
    }
}