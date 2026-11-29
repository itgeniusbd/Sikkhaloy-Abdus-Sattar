using System;

namespace Attendance_API.Helpers
{
    internal static class AttendanceSmsScheduleHelper
    {
        /// <summary>
        /// The single SMS cutoff rule, identical to the SMS sender (SmsSenderApp/MainWindow.xaml.cs): an
        /// attendance SMS is sent only for TODAY's attendance and only while
        ///     now &lt; ScheduleTime + SMS_TimeOut   (SMS_TimeOut = Attendance_Device_Setting.SMS_TimeOut_Minute)
        /// ScheduleTime is the punch time for Pre / Late / Late Abs, LateEntryTime for Abs and the exit time
        /// for Exit. Rows arriving after that (PC opened late, retry after hours, backfill, correction) are
        /// still saved as attendance but get no SMS.
        /// (Replaces EnsureSendableScheduleTime, which moved a stale ScheduleTime to "now" and so let late
        /// uploads send SMS long after the window.)
        /// </summary>
        public static bool IsWithinSendWindow(DateTime attendanceDate, TimeSpan scheduleTime, int smsTimeoutMinutes, DateTime? now = null)
        {
            var current = now ?? DateTime.Now;
            if (attendanceDate.Date != current.Date)
                return false;

            return scheduleTime.TotalMinutes + smsTimeoutMinutes > current.TimeOfDay.TotalMinutes;
        }
    }
}
