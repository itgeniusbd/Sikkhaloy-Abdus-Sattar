using AttendanceDevice.Model;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AttendanceDevice.Config_Class
{
    /// <summary>
    /// Pure rules behind "absent at the late-entry time" (no database, no UI, so they are testable with a fake clock).
    /// A schedule is due for absent generation once today's late-entry time has passed, it is ON today (an off-day row never counts,
    /// unlike punch routing which falls back to off-day rows) and it has at least one assigned user on this PC.
    /// </summary>
    internal static class AbsentRules
    {
        /// <summary>PC clock; tests replace it.</summary>
        public static Func<DateTime> Clock = () => DateTime.Now;

        /// <summary>Wait after the late-entry time before the absent run, so a punch still in transit is not marked absent.</summary>
        public static readonly TimeSpan Grace = TimeSpan.FromSeconds(15);

        /// <summary>The rows of <paramref name="rows"/> that are on-day on <paramref name="day"/> (Is_OnDay only).</summary>
        public static List<Attendance_Schedule_Day> OnDayRows(IEnumerable<Attendance_Schedule_Day> rows, DateTime day)
        {
            if (rows == null)
                return new List<Attendance_Schedule_Day>();

            return rows
                .Where(s => s != null && s.Is_OnDay && ScheduleDayHelper.IsSameDay(s.Day, day))
                .GroupBy(s => s.ScheduleID)
                .Select(g => g.First())
                .ToList();
        }

        /// <summary>Keeps only the schedule ids that are on-day on <paramref name="date"/> (a date that cannot be read keeps today's).</summary>
        public static List<int> OnDayOnly(IEnumerable<int> scheduleIds, IEnumerable<Attendance_Schedule_Day> rows, string date)
        {
            var day = AttendanceDateHelper.TryParse(date, out var parsed) ? parsed : Clock().Date;
            var onDay = new HashSet<int>(OnDayRows(rows, day).Select(s => s.ScheduleID));
            return (scheduleIds ?? Enumerable.Empty<int>()).Where(onDay.Contains).Distinct().ToList();
        }

        private static IEnumerable<Attendance_Schedule_Day> Candidates(
            IEnumerable<Attendance_Schedule_Day> rows, IEnumerable<User_Schedule> userSchedules, IEnumerable<int> localDeviceIds, DateTime now)
        {
            var local = new HashSet<int>(localDeviceIds ?? Enumerable.Empty<int>());
            var assigned = new HashSet<int>(
                (userSchedules ?? Enumerable.Empty<User_Schedule>()).Where(u => local.Contains(u.DeviceID)).Select(u => u.ScheduleID));
            return OnDayRows(rows, now).Where(s => !s.Is_Abs_Count && assigned.Contains(s.ScheduleID));
        }

        /// <summary>Schedules whose late-entry time has passed and that are not yet complete, earliest start first.</summary>
        public static List<int> DueScheduleIds(
            IEnumerable<Attendance_Schedule_Day> rows, IEnumerable<User_Schedule> userSchedules, IEnumerable<int> localDeviceIds, DateTime now)
        {
            return Candidates(rows, userSchedules, localDeviceIds, now)
                .Where(s => ScheduleTimeHelper.TryParse(s.LateEntryTime, out var late) && late < now.TimeOfDay)
                .OrderBy(s => ScheduleTimeHelper.TryParse(s.StartTime, out var start) ? start : TimeSpan.MaxValue)
                .Select(s => s.ScheduleID)
                .Distinct()
                .ToList();
        }

        /// <summary>The next moment (late-entry time + grace) after <paramref name="now"/> at which a schedule becomes due; null when none is left today.</summary>
        public static DateTime? NextDueAt(
            IEnumerable<Attendance_Schedule_Day> rows, IEnumerable<User_Schedule> userSchedules, IEnumerable<int> localDeviceIds, DateTime now)
        {
            DateTime? next = null;
            foreach (var s in Candidates(rows, userSchedules, localDeviceIds, now))
            {
                if (!ScheduleTimeHelper.TryParse(s.LateEntryTime, out var late))
                    continue;
                var at = now.Date.Add(late).Add(Grace);
                if (at <= now)
                    continue;
                if (next == null || at < next.Value)
                    next = at;
            }

            return next;
        }

        /// <summary>
        /// How long the one-shot timer sleeps: until <paramref name="nextDueAt"/>, never less than a second and never more than
        /// <paramref name="maxWait"/> (so a sleeping PC or a changed clock is noticed and the next moment is recomputed).
        /// </summary>
        public static TimeSpan WaitUntil(DateTime? nextDueAt, DateTime now, TimeSpan maxWait)
        {
            var wait = nextDueAt.HasValue ? nextDueAt.Value - now : maxWait;
            if (wait < TimeSpan.FromSeconds(1))
                wait = TimeSpan.FromSeconds(1);
            return wait > maxWait ? maxWait : wait;
        }

        /// <summary>Device ids that have approved leave on <paramref name="date"/> (leave list or a Leave row written by LeaveDataHandling, ScheduleID 0).</summary>
        public static HashSet<int> LeaveDeviceIds(IEnumerable<User_Leave_Record> leaves, IEnumerable<Attendance_Record> records, string date)
        {
            var ids = new HashSet<int>();
            foreach (var l in leaves ?? Enumerable.Empty<User_Leave_Record>())
                if (AttendanceDateHelper.DatesMatch(l.LeaveDate, date))
                    ids.Add(l.DeviceID);

            foreach (var r in records ?? Enumerable.Empty<Attendance_Record>())
                if (string.Equals(r.AttendanceStatus, "Leave", StringComparison.OrdinalIgnoreCase)
                    && AttendanceDateHelper.DatesMatch(r.AttendanceDate, date))
                    ids.Add(r.DeviceID);

            return ids;
        }
    }
}