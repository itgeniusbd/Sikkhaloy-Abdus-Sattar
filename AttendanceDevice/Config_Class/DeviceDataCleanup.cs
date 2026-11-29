using AttendanceDevice.Model;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AttendanceDevice.Config_Class
{
    /// <summary>Counts of removed items by reason (shown in the Device Data / Sync dialogs).</summary>
    internal sealed class CleanupReport
    {
        public SortedDictionary<string, int> Counts { get; } = new SortedDictionary<string, int>();

        public int Total => Counts.Values.Sum();

        public void Add(string reason, int count = 1)
        {
            if (count <= 0)
                return;
            Counts.TryGetValue(reason, out var n);
            Counts[reason] = n + count;
        }

        public void Merge(CleanupReport other)
        {
            if (other == null)
                return;
            foreach (var kv in other.Counts)
                Add(kv.Key, kv.Value);
        }

        public string ToText(string indent = "  ")
        {
            if (Total == 0)
                return indent + "nothing to clean";
            return string.Join("\n", Counts.Select(kv => $"{indent}{kv.Key}: {kv.Value}"));
        }
    }

    /// <summary>
    /// Device Data (Attendance_Log_Backup) and Pending housekeeping.
    /// Never removes replayable / unsent CURRENT data: only duplicates, website-confirmed punches, and
    /// old (&gt; N days) items that can never be applied.
    /// </summary>
    internal static class DeviceDataCleanup
    {
        /// <summary>Default age for the manual "পরিষ্কার করুন" action (days).</summary>
        internal const int DefaultCleanupDays = 30;

        internal const string KeyDuplicate = "Duplicate backup of the same punch (same minute)";
        internal const string KeyOnWebsite = "Already saved on website";
        internal const string KeyUnknownUser = "User not on this PC";
        internal const string KeyDisabled = "Attendance was disabled";
        internal const string KeyHoliday = "Holiday (past date)";
        internal const string KeyExitWindow = "Exit punch outside schedule window";
        internal const string KeyInvalidSchedule = "Invalid schedule time";
        internal const string KeyScheduleOff = "No schedule / schedule off that day";
        internal const string KeyAbsPlaceholder = "Abs placeholder backup (no punch time)";
        internal const string KeyArchived = "Record already archived (synced)";
        internal const string KeyRetention = "Older than retention";
        internal const string KeyTodayToQueue = "Today's backup moved to Pending (today)";
        internal const string KeyPendingUnknownUser = "Pending row: DeviceID not on this PC";
        internal const string KeyPendingServerUnknown = "Pending Abs: server said DeviceID not found";

        // ---------- matching helpers ----------

        internal static bool TryMinute(string entryTime, out TimeSpan minute)
        {
            minute = TimeSpan.Zero;
            if (string.IsNullOrWhiteSpace(entryTime) || !ScheduleTimeHelper.TryParse(entryTime, out var t))
                return false;
            if (ScheduleRoutingHelper.IsPlaceholderEntryTime(entryTime))
                return false;
            minute = new TimeSpan(t.Hours, t.Minutes, 0);
            return true;
        }

        internal static bool BackupExistsForMinute(IEnumerable<AttendanceLog_Backup> list, int deviceId, string date, TimeSpan time)
        {
            var minute = new TimeSpan(time.Hours, time.Minutes, 0);
            return list.Any(b =>
                b.DeviceID == deviceId &&
                AttendanceDateHelper.DatesMatch(b.Entry_Date, date) &&
                TryMinute(b.Entry_Time, out var m) && m == minute);
        }

        private static string DateKey(string value)
        {
            return AttendanceDateHelper.TryParse(value, out var d) ? d.ToString("yyyy-MM-dd") : (value ?? string.Empty).Trim();
        }

        private static bool Has(string reason, string text)
        {
            return (reason ?? string.Empty).IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Reasons Sync Record / auto replay may try to apply as attendance of the punch's own date.</summary>
        internal static bool IsReplayableReason(string reason)
        {
            return string.IsNullOrWhiteSpace(reason) ||
                   Has(reason, "No active schedule") ||
                   Has(reason, "Not Current Data") ||
                   Has(reason, "Device log backup") ||
                   Has(reason, "Expired pending sync") ||   // old app (<= 4.0.92): unsynced row was deleted, punch only here
                   Has(reason, "Pending sync backup") ||
                   Has(reason, "User not found on PC") ||
                   Has(reason, "Unresolved today punch");
        }

        /// <summary>Lower = better copy to keep when the same punch was backed up more than once.</summary>
        private static int KeepRank(AttendanceLog_Backup b)
        {
            var reason = b.Backup_Reason ?? string.Empty;
            if (Has(reason, "Expired pending sync") || Has(reason, "Pending sync backup"))
                return 1;
            if (IsReplayableReason(reason))
                return 0;
            return 2;
        }

        /// <summary>Keep one backup per DeviceID + date + minute regardless of reason.</summary>
        internal static int Deduplicate(ModelContext db, List<AttendanceLog_Backup> backups)
        {
            var remove = new List<AttendanceLog_Backup>();
            var groups = backups.GroupBy(b =>
            {
                var key = b.DeviceID + "|" + DateKey(b.Entry_Date) + "|";
                return TryMinute(b.Entry_Time, out var m)
                    ? key + m.ToString(@"hh\:mm")
                    : key + "no-time|" + (b.Backup_Reason ?? string.Empty).Trim().ToLowerInvariant();
            });

            foreach (var g in groups)
            {
                if (g.Count() < 2)
                    continue;
                var keep = g.OrderBy(KeepRank).ThenBy(b => b.LogId).First();
                remove.AddRange(g.Where(b => !ReferenceEquals(b, keep)));
            }

            if (remove.Any())
            {
                db.attendanceLog_Backups.RemoveRange(remove);
                foreach (var r in remove)
                    backups.Remove(r);
            }
            return remove.Count;
        }

        /// <summary>Legacy: today's punches must not stay in Device Data - move them to the today queue.</summary>
        private static int MoveTodayBackupsToQueue(ModelContext db, List<AttendanceLog_Backup> backups, DateTime today)
        {
            var todays = backups
                .Where(b => AttendanceDateHelper.TryParse(b.Entry_Date, out var d) && d.Date == today.Date)
                .ToList();
            var moved = 0;
            foreach (var b in todays)
            {
                if (ScheduleTimeHelper.TryParse(b.Entry_Time, out var t) && !ScheduleRoutingHelper.IsPlaceholderEntryTime(b.Entry_Time))
                {
                    TodayPendingQueue.AddOrUpdate(b.DeviceID, today.Date.Add(t),
                        string.IsNullOrWhiteSpace(b.Backup_Reason) ? "Waiting" : b.Backup_Reason);
                    moved++;
                }
                db.attendanceLog_Backups.Remove(b);
                backups.Remove(b);
            }
            return moved;
        }

        /// <summary>
        /// Automatic, safe housekeeping (startup + after every push): de-duplicate, move today's legacy
        /// backups into the today queue, drop website-confirmed punches, and drop anything older than
        /// <see cref="LocalData.UnappliedBackupRetentionDays"/>.
        /// </summary>
        public static CleanupReport AutoPurge()
        {
            var report = new CleanupReport();
            try
            {
                var today = LocalData.Instance.GetAttendanceDate().Date;
                TodayPendingQueue.MovePastDaysToBackup(today);

                using (var db = new ModelContext())
                {
                    var backups = db.attendanceLog_Backups.ToList();
                    var records = db.attendance_Records.ToList();

                    report.Add(KeyTodayToQueue, MoveTodayBackupsToQueue(db, backups, today));
                    report.Add(KeyDuplicate, Deduplicate(db, backups));

                    var retentionCutoff = today.AddDays(-LocalData.UnappliedBackupRetentionDays);
                    foreach (var b in backups.ToList())
                    {
                        if (LocalData.IsBackupReflectedInRecord(b, records, requireSynced: true))
                        {
                            db.attendanceLog_Backups.Remove(b);
                            report.Add(KeyOnWebsite);
                        }
                        else if (AttendanceDateHelper.TryParse(b.Entry_Date, out var d) && d.Date < retentionCutoff)
                        {
                            db.attendanceLog_Backups.Remove(b);
                            report.Add(KeyRetention);
                        }
                    }

                    db.SaveChanges();
                }

                if (report.Total > 0)
                    StartupLogger.LogStage("device-data auto purge:\n" + report.ToText());
            }
            catch (Exception ex)
            {
                StartupLogger.LogFailure("device-data auto purge", ex);
            }
            return report;
        }

        /// <summary>
        /// Manual "পরিষ্কার করুন". Removes:
        ///  - duplicate backups of the same punch (any age),
        ///  - backups already inside a website-confirmed row (any age),
        ///  - backups older than <paramref name="olderThanDays"/> that can never be applied (unknown user,
        ///    attendance disabled, holiday, exit outside window, invalid schedule, no schedule / schedule off
        ///    that day, Abs placeholders, record already archived),
        ///  - pending rows whose DeviceID is not on this PC (never uploadable),
        ///  - pending Abs rows the server reported as "DeviceID not found".
        /// Replayable backups that CAN still be applied and every unsent current row are kept.
        /// </summary>
        public static CleanupReport CleanupNow(int olderThanDays = DefaultCleanupDays)
        {
            var report = AutoPurge();
            if (olderThanDays < 1)
                olderThanDays = 1;

            var today = LocalData.Instance.GetAttendanceDate().Date;
            var cutoff = today.AddDays(-olderThanDays);

            LocalData.Instance.EnsureScheduleDataForPunch();

            using (var db = new ModelContext())
            {
                var localUsers = new HashSet<int>(db.Users.Select(u => u.DeviceID).ToList());
                var records = db.attendance_Records.ToList();
                var backups = db.attendanceLog_Backups.ToList();

                foreach (var b in backups)
                {
                    if (!AttendanceDateHelper.TryParse(b.Entry_Date, out var date))
                        continue;
                    if (date.Date >= cutoff)
                        continue; // recent: keep (still replayable by Sync Record)

                    var key = ClassifyOldBackup(b, date, localUsers, records);
                    if (key == null)
                        continue;

                    db.attendanceLog_Backups.Remove(b);
                    report.Add(key);
                }

                // Pending rows that can never upload: DeviceID not on this PC (upload joins User_Info).
                foreach (var r in records.Where(r => (!r.Is_Sent || !r.Is_Updated) && !localUsers.Contains(r.DeviceID)).ToList())
                {
                    db.attendance_Records.Remove(r);
                    report.Add(KeyPendingUnknownUser);
                }

                // Pending Abs rows that the server explicitly rejected (DeviceID not found on server).
                foreach (var r in records.Where(r =>
                             (!r.Is_Sent || !r.Is_Updated) &&
                             localUsers.Contains(r.DeviceID) &&
                             string.Equals(r.AttendanceStatus, "Abs", StringComparison.OrdinalIgnoreCase) &&
                             ScheduleRoutingHelper.IsPlaceholderEntryTime(r.EntryTime) &&
                             SyncNotes.IsServerUnknownDevice(r.Sync_Note)).ToList())
                {
                    db.attendance_Records.Remove(r);
                    report.Add(KeyPendingServerUnknown);
                }

                db.SaveChanges();
            }

            StartupLogger.LogStage($"device-data cleanup (> {olderThanDays} days):\n" + report.ToText());
            return report;
        }

        /// <summary>Returns the cleanup bucket for an OLD backup, or null when it must be kept.</summary>
        private static string ClassifyOldBackup(
            AttendanceLog_Backup b,
            DateTime date,
            HashSet<int> localUsers,
            List<Attendance_Record> records)
        {
            var reason = b.Backup_Reason ?? string.Empty;

            if (!localUsers.Contains(b.DeviceID))
                return KeyUnknownUser;
            if (Has(reason, "Attendance Disable"))
                return KeyDisabled;
            if (Has(reason, "Holiday"))
                return KeyHoliday;
            if (Has(reason, "Exit punch outside"))
                return KeyExitWindow;
            if (Has(reason, "Invalid schedule"))
                return KeyInvalidSchedule;
            if (Has(reason, "schedule off"))
                return KeyScheduleOff;

            var hasTime = TryMinute(b.Entry_Time, out var minute);
            if (!hasTime)
            {
                // "Pending: Abs" / "Expired: Abs" - no punch, only an absence marker.
                return Has(reason, "Pending:") || Has(reason, "Expired:") || string.IsNullOrWhiteSpace(b.Entry_Time)
                    ? KeyAbsPlaceholder
                    : null;
            }

            // Mirror of a pending row: if that row is gone, it was archived after the website confirmed it.
            if (Has(reason, "Pending sync backup"))
            {
                var rowExists = records.Any(r => r.DeviceID == b.DeviceID && AttendanceDateHelper.DatesMatch(r.AttendanceDate, b.Entry_Date));
                if (!rowExists)
                    return KeyArchived;
            }

            if (!IsReplayableReason(reason))
                return null; // unknown reason: keep, do not guess

            // Replayable punch: remove only if it can never be applied (no schedule / schedule off that day).
            var dt = date.Date.Add(minute);
            var schedule = LocalData.Instance.ResolveScheduleForPunch(b.DeviceID, dt);
            var applicable = schedule != null &&
                             schedule.Is_OnDay &&
                             ScheduleDayHelper.IsSameDay(schedule.Day, dt) &&
                             LocalData.TryGetScheduleTimes(schedule, out _, out _, out _);
            return applicable ? null : KeyScheduleOff;
        }
    }

    /// <summary>Visible reasons stored in Attendance_Record.Sync_Note.</summary>
    internal static class SyncNotes
    {
        internal const string ServerUnknownDevice = "Server: DeviceID not found";
        internal const string ServerRowNotFound = "Server: row not found for update - re-sending as new";
        internal const string ServerSaveFailed = "Server: save failed - will retry";
        internal const string ServerDisabled = "Server: attendance disabled";
        internal const string ServerNotConfirmed = "Server did not confirm this row - will retry";

        internal static bool IsServerUnknownDevice(string note)
        {
            return !string.IsNullOrWhiteSpace(note) &&
                   note.IndexOf(ServerUnknownDevice, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static string FromServer(string code, string reason)
        {
            switch ((code ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "unknown_device": return ServerUnknownDevice;
                case "row_not_found": return ServerRowNotFound;
                case "disabled": return ServerDisabled;
                case "save_failed": return ServerSaveFailed;
                default:
                    return string.IsNullOrWhiteSpace(reason) ? ServerNotConfirmed : "Server: " + reason.Trim();
            }
        }
    }
}
