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
/// The rows themselves are written by <see cref="FaceAttendanceNotifier"/> (push first); <see cref="DropTriggerQueuedAsync"/> removes what an old
/// INSTEAD OF INSERT trigger queued, inside the attendance transaction, so the sender never sees it.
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
    /// The face code writes its own SMS rows (<see cref="FaceAttendanceNotifier"/>: push first, templates, flags, window, once per
    /// person / day / status / schedule), so it must not depend on the database triggers. A school that still has the old INSTEAD OF INSERT
    /// triggers (Tr_Attendance_Record_SMS / Tr_Employee_Attendance_Record_SMS queue a hard-coded SMS for every IsFromDevice = 1 row) would
    /// otherwise send that text on top, and before anybody knows whether the push arrived. So right after the attendance insert, inside the
    /// same transaction, the unsent rows queued for this person and date after <paramref name="mark"/> are removed (the sender never sees
    /// them). With the fixed triggers (Attendance_MultiSchedule_Trigger_Fix.sql: the row only, no SMS) there is nothing to remove.
    /// Only the row of the attendance row just inserted is removed: the same status (<paramref name="status"/>, what the trigger copies from the
    /// inserted row) and the same ScheduleTime minute the old trigger writes (<paramref name="triggerTime"/>: the entry time for Pre / Late, the
    /// schedule's late-entry time for Abs and Late Abs; minutes, as <see cref="CancelAbsentAsync"/> compares), so an SMS another writer (the
    /// desktop attendance software, an operator) queued for the same person and date in the same moment is not touched.
    /// <paramref name="scheduleTime"/> is the time of the SMS window (<see cref="IsWithin"/>).
    /// Returns how many of the removed rows were already outside the SMS window (kept for the auto-absent "SMS skipped" count).
    /// </summary>
    internal static async Task<int> DropTriggerQueuedAsync(
        SqlConnection con, SqlTransaction tx, bool student, int schoolId, int personId, DateTime date, int mark,
        string status, TimeSpan triggerTime, TimeSpan scheduleTime, DateTime now, CancellationToken ct)
    {
        var queued = new List<(int Id, int Timeout)>();
        await using (var cmd = new SqlCommand($"""
SELECT Attendance_SMSID, ISNULL(SMS_TimeOut, 0)
FROM dbo.Attendance_SMS
WHERE Attendance_SMSID > @Mark AND SchoolID = @SchoolID AND {(student ? "StudentID" : "EmployeeID")} = @Id AND AttendanceDate = @Date
  AND ISNULL(Is_Send, 0) = 0 AND AttendanceStatus = @Status
  AND DATEPART(HOUR, ScheduleTime) * 60 + DATEPART(MINUTE, ScheduleTime) = @Min
""", con, tx))
        {
            cmd.Parameters.Add("@Status", SqlDbType.NVarChar, 128).Value = status;
            cmd.Parameters.Add("@Min", SqlDbType.Int).Value = (int)triggerTime.TotalMinutes;
            cmd.Parameters.Add("@Mark", SqlDbType.Int).Value = mark;
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = personId;
            cmd.Parameters.Add("@Date", SqlDbType.Date).Value = date.Date;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                queued.Add((reader.GetInt32(0), reader.GetInt32(1)));
        }

        var outside = 0;
        foreach (var row in queued)
        {
            if (!IsWithin(date, scheduleTime, row.Timeout, now))
                outside++;
            await using var delete = new SqlCommand("DELETE FROM dbo.Attendance_SMS WHERE Attendance_SMSID = @Id", con, tx);
            delete.Parameters.Add("@Id", SqlDbType.Int).Value = row.Id;
            await delete.ExecuteNonQueryAsync(ct);
        }
        return outside;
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