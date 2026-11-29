using AttendanceDevice.Model;
using AttendanceDevice.ViewModel;
using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;

namespace AttendanceDevice.Config_Class
{
    /// <summary>One of today's device punches that could not be turned into an attendance row yet.</summary>
    internal sealed class TodayPendingPunch
    {
        public long Id { get; set; }
        public int DeviceID { get; set; }
        public string Punch_Date { get; set; }   // dd-MMM-yy (attendance date format)
        public string Punch_Time { get; set; }   // HH:mm:ss (device time, seconds kept)
        public string Reason { get; set; }
        public int Tries { get; set; }
        public string First_Seen { get; set; }
        public string Last_Try { get; set; }

        public DateTime PunchDateTime
        {
            get
            {
                if (!AttendanceDateHelper.TryParse(Punch_Date, out var d))
                    return DateTime.MinValue;
                return ScheduleTimeHelper.TryParse(Punch_Time, out var t) ? d.Date.Add(t) : d.Date;
            }
        }
    }

    /// <summary>
    /// Holding queue for TODAY's punches only (rule: today's data never goes to Device Data backup).
    /// A punch lands here when no attendance row can be formed yet (user not on PC, no active schedule,
    /// holiday / attendance-disabled flags, invalid schedule, exit outside window). Every sync cycle
    /// re-processes the queue after schedules / assignments / school status are refreshed; a resolved
    /// punch becomes a normal pending attendance row and is uploaded. Only at day rollover are the
    /// still-unresolved items moved to Device Data backup as old data.
    /// Stored in its own SQLite table (raw SQL, not part of the EF model) so the EF model is unchanged.
    /// One row per DeviceID + date + minute.
    /// </summary>
    internal static class TodayPendingQueue
    {
        private static readonly object Sync = new object();
        private static bool _tableReady;

        internal const string ReasonUserNotOnPc = "User not found on PC";

        private static SQLiteConnection Open()
        {
            var conn = new SQLiteConnection($"Data Source={AppPaths.DatabasePath};Version=3;");
            conn.Open();
            if (!_tableReady)
            {
                EnsureTable(conn, null);
                _tableReady = true;
            }
            return conn;
        }

        /// <summary>Idempotent DDL; also called from <see cref="SqliteMultiScheduleMigration"/>.</summary>
        internal static void EnsureTable(SQLiteConnection conn, SQLiteTransaction tx)
        {
            Exec(conn, tx, @"
CREATE TABLE IF NOT EXISTS Today_Pending_Punch (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    DeviceID INTEGER NOT NULL,
    Punch_Date TEXT NOT NULL,
    Punch_Minute TEXT NOT NULL,
    Punch_Time TEXT NOT NULL,
    Reason TEXT,
    Tries INTEGER NOT NULL DEFAULT 0,
    First_Seen TEXT,
    Last_Try TEXT
)");
            Exec(conn, tx, "CREATE UNIQUE INDEX IF NOT EXISTS UX_Today_Pending_Punch ON Today_Pending_Punch (DeviceID, Punch_Date, Punch_Minute)");
        }

        private static void Exec(SQLiteConnection conn, SQLiteTransaction tx, string sql)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
        }

        private static string DateKey(DateTime dt) => dt.ToString("dd-MMM-yy", CultureInfo.InvariantCulture);
        private static string MinuteKey(DateTime dt) => dt.ToString("HH:mm", CultureInfo.InvariantCulture);
        private static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        /// <summary>Add (or refresh the reason of) a today punch. Same device + date + minute is kept once.</summary>
        public static void AddOrUpdate(int deviceId, DateTime punch, string reason)
        {
            try
            {
                lock (Sync)
                using (var conn = Open())
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
INSERT INTO Today_Pending_Punch (DeviceID, Punch_Date, Punch_Minute, Punch_Time, Reason, Tries, First_Seen, Last_Try)
VALUES (@d, @date, @min, @time, @reason, 1, @now, @now)
ON CONFLICT(DeviceID, Punch_Date, Punch_Minute) DO UPDATE SET
    Reason = excluded.Reason,
    Tries = Tries + 1,
    Last_Try = excluded.Last_Try";
                    cmd.Parameters.AddWithValue("@d", deviceId);
                    cmd.Parameters.AddWithValue("@date", DateKey(punch));
                    cmd.Parameters.AddWithValue("@min", MinuteKey(punch));
                    cmd.Parameters.AddWithValue("@time", punch.ToString("HH:mm:ss", CultureInfo.InvariantCulture));
                    cmd.Parameters.AddWithValue("@reason", reason ?? string.Empty);
                    cmd.Parameters.AddWithValue("@now", Now());
                    cmd.ExecuteNonQuery();
                }
                StartupLogger.LogStage($"today-pending: device {deviceId} at {punch:HH:mm:ss} held ({reason})");
            }
            catch (Exception ex)
            {
                StartupLogger.LogFailure("today-pending: add", ex);
            }
        }

        /// <summary>The punch became (or already is) part of an attendance row: drop it from the queue.</summary>
        public static void Resolve(int deviceId, DateTime punch)
        {
            try
            {
                lock (Sync)
                using (var conn = Open())
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "DELETE FROM Today_Pending_Punch WHERE DeviceID = @d AND Punch_Date = @date AND Punch_Minute = @min";
                    cmd.Parameters.AddWithValue("@d", deviceId);
                    cmd.Parameters.AddWithValue("@date", DateKey(punch));
                    cmd.Parameters.AddWithValue("@min", MinuteKey(punch));
                    cmd.ExecuteNonQuery();
                }
            }
            catch (Exception ex)
            {
                StartupLogger.LogFailure("today-pending: resolve", ex);
            }
        }

        public static List<TodayPendingPunch> GetAll()
        {
            var list = new List<TodayPendingPunch>();
            try
            {
                lock (Sync)
                using (var conn = Open())
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT Id, DeviceID, Punch_Date, Punch_Time, Reason, Tries, First_Seen, Last_Try FROM Today_Pending_Punch ORDER BY Punch_Date, Punch_Time";
                    using (var r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            list.Add(new TodayPendingPunch
                            {
                                Id = Convert.ToInt64(r["Id"]),
                                DeviceID = Convert.ToInt32(r["DeviceID"]),
                                Punch_Date = Convert.ToString(r["Punch_Date"]),
                                Punch_Time = Convert.ToString(r["Punch_Time"]),
                                Reason = r["Reason"] == DBNull.Value ? string.Empty : Convert.ToString(r["Reason"]),
                                Tries = r["Tries"] == DBNull.Value ? 0 : Convert.ToInt32(r["Tries"]),
                                First_Seen = r["First_Seen"] == DBNull.Value ? null : Convert.ToString(r["First_Seen"]),
                                Last_Try = r["Last_Try"] == DBNull.Value ? null : Convert.ToString(r["Last_Try"])
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                StartupLogger.LogFailure("today-pending: read", ex);
            }
            return list;
        }

        public static List<TodayPendingPunch> GetForDate(DateTime day)
        {
            return GetAll().Where(p => AttendanceDateHelper.TryParse(p.Punch_Date, out var d) && d.Date == day.Date).ToList();
        }

        public static int CountForDate(DateTime day) => GetForDate(day).Count;

        public static void DeleteIds(IEnumerable<long> ids)
        {
            var list = ids?.Distinct().ToList() ?? new List<long>();
            if (!list.Any())
                return;
            try
            {
                lock (Sync)
                using (var conn = Open())
                using (var tx = conn.BeginTransaction())
                {
                    foreach (var id in list)
                    {
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = "DELETE FROM Today_Pending_Punch WHERE Id = @id";
                            cmd.Parameters.AddWithValue("@id", id);
                            cmd.ExecuteNonQuery();
                        }
                    }
                    tx.Commit();
                }
            }
            catch (Exception ex)
            {
                StartupLogger.LogFailure("today-pending: delete", ex);
            }
        }

        /// <summary>Clear today's queue (Pending page "Clear Today" - local only).</summary>
        public static int ClearDateRange(DateTime from, DateTime to)
        {
            var ids = GetAll()
                .Where(p => AttendanceDateHelper.TryParse(p.Punch_Date, out var d) && d.Date >= from.Date && d.Date <= to.Date)
                .Select(p => p.Id)
                .ToList();
            DeleteIds(ids);
            return ids.Count;
        }

        /// <summary>
        /// Day rollover / startup: punches of a past date that never resolved become old data and move to
        /// Device Data backup with their last reason (one backup per DeviceID + date + minute).
        /// </summary>
        public static int MovePastDaysToBackup(DateTime today)
        {
            var past = GetAll()
                .Where(p => !AttendanceDateHelper.TryParse(p.Punch_Date, out var d) || d.Date < today.Date)
                .ToList();
            if (!past.Any())
                return 0;

            try
            {
                using (var db = new ModelContext())
                {
                    var existing = db.attendanceLog_Backups.ToList();
                    foreach (var p in past)
                    {
                        if (!ScheduleTimeHelper.TryParse(p.Punch_Time, out var time))
                            continue;
                        if (DeviceDataCleanup.BackupExistsForMinute(existing, p.DeviceID, p.Punch_Date, time))
                            continue;

                        var dt = p.PunchDateTime;
                        var backup = new AttendanceLog_Backup
                        {
                            DeviceID = p.DeviceID,
                            Entry_Date = p.Punch_Date,
                            Entry_Time = time.ToString(),
                            Entry_Day = dt == DateTime.MinValue ? string.Empty : dt.ToString("dddd"),
                            Backup_Reason = string.IsNullOrWhiteSpace(p.Reason) ? "Unresolved today punch" : p.Reason
                        };
                        existing.Add(backup);
                        db.attendanceLog_Backups.Add(backup);
                    }
                    db.SaveChanges();
                }

                DeleteIds(past.Select(p => p.Id));
                StartupLogger.LogStage($"today-pending: moved {past.Count} unresolved punch(es) of past date(s) to Device Data");
                return past.Count;
            }
            catch (Exception ex)
            {
                StartupLogger.LogFailure("today-pending: move to backup", ex);
                return 0;
            }
        }

        public static LogView ToLogView(TodayPendingPunch p)
        {
            var dt = p.PunchDateTime;
            return new LogView
            {
                DeviceId = p.DeviceID,
                EntryDate = dt.ToString("dd-MMM-yy"),
                EntryDay = dt.ToString("dddd"),
                EntryTime = dt.TimeOfDay,
                EntryDateTime = dt
            };
        }
    }
}
