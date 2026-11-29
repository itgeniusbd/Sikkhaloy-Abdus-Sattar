using AttendanceDevice.APIClass;
using AttendanceDevice.Model;
using AttendanceDevice.ViewModel;
using RestSharp;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

namespace AttendanceDevice.Config_Class
{
    class LocalData
    {
        private LocalData()
        {
            using (var db = new ModelContext())
            {
                Users = db.Users.ToList()
                    .GroupBy(u => u.DeviceID)
                    .Select(g => g.First())
                    .ToList();
                institution = db.Institutions.FirstOrDefault();

                try
                {
                    User_Schedules = db.User_Schedules.ToList();
                }
                catch
                {
                    User_Schedules = new List<User_Schedule>();
                }

                RebuildUserViewCache();
            }
        }

        private static readonly Lazy<LocalData> lazy = new Lazy<LocalData>(() => new LocalData());
        public static LocalData Instance { get { return lazy.Value; } }
        public static Setting_Error Current_Error { get; set; } = new Setting_Error();
        public Institution institution { get; set; }
        public List<User> Users { get; set; } = new List<User>();
        public List<User_Schedule> User_Schedules { get; set; } = new List<User_Schedule>();

        /// <summary>
        /// True only after today's punches were read from every connected device.
        /// Abs auto-mark must wait so morning punches keep their device time.
        /// </summary>
        public bool TodayDeviceLogsImportedFromDevice { get; set; }

        private List<Attendance_Schedule_Day> _schedulesCache;
        private readonly Dictionary<int, UserView> _userViewByDeviceId = new Dictionary<int, UserView>();
        private DateTime _lastNetworkBootstrapUtc = DateTime.MinValue;
        private readonly SemaphoreSlim _bootstrapLock = new SemaphoreSlim(1, 1);

        public void InvalidateScheduleCache()
        {
            _schedulesCache = null;
        }

        public void RebuildUserViewCache()
        {
            _userViewByDeviceId.Clear();

            if (!Users.Any())
                return;

            foreach (var u in Users)
            {
                if (u.DeviceID <= 0)
                    continue;

                _userViewByDeviceId[u.DeviceID] = new UserView
                {
                    DeviceID = u.DeviceID,
                    ID = u.ID,
                    RFID = u.RFID,
                    Name = u.Name,
                    Designation = u.Designation,
                    ImgLink = UserPhotoHelper.ResolvePhotoUri(institution?.Image_Link, u.ID),
                    Is_Student = u.Is_Student,
                    ScheduleID = u.ScheduleID
                };
            }
        }

        public List<UserView> UserViews
        {
            get
            {
                if (!_userViewByDeviceId.Any() && Users.Any())
                    RebuildUserViewCache();

                return _userViewByDeviceId.Values.ToList();
            }
        }

        public UserView GetUserView(int deviceID)
        {
            if (!_userViewByDeviceId.Any() && Users.Any())
                RebuildUserViewCache();

            _userViewByDeviceId.TryGetValue(deviceID, out var view);
            return view;
        }

        // public List<Attendance_Schedule_Day> Schedules { get; set; } = new List<Attendance_Schedule_Day>();
        // Server clock minus PC clock, captured at each school-status sync (null until first sync).
        private TimeSpan? _serverClockOffset;
        private readonly object _dayRolloverSync = new object();
        private DateTime _rolloverDay = DateTime.MinValue;

        /// <summary>
        /// Attendance "today", computed on every call so a long-running app rolls over at midnight
        /// even when offline. The PC clock is validated against the server at login (+/- 1 min), so the
        /// PC date is used unless the last known server clock differs by an hour or more.
        /// </summary>
        public DateTime GetAttendanceDate()
        {
            var offset = _serverClockOffset;
            if (offset.HasValue)
            {
                return Math.Abs(offset.Value.TotalHours) >= 1
                    ? DateTime.Now.Add(offset.Value).Date
                    : DateTime.Today;
            }

            // No server sync yet in this session: never return a stale stored date (e.g. yesterday's).
            if (!string.IsNullOrWhiteSpace(institution?.ServerTodayDate) &&
                DateTime.TryParse(institution.ServerTodayDate, out var stored) &&
                stored.Date > DateTime.Today)
                return stored.Date;

            return DateTime.Today;
        }

        public string GetAttendanceDateString()
        {
            return GetAttendanceDate().ToString("dd-MMM-yy");
        }

        /// <summary>
        /// Call periodically (display sync cycle). Returns true once when the attendance date changes.
        /// Resets per-day state so a long-running app starts the new day like a fresh start:
        /// yesterday's holiday flag is dropped (next school-status sync sets today's) and Is_Abs_Count is
        /// cleared for every schedule that does not yet have a row for all assigned users today.
        /// </summary>
        public bool CheckDayRollover()
        {
            var today = GetAttendanceDate();
            DateTime previous;
            lock (_dayRolloverSync)
            {
                if (_rolloverDay == today)
                    return false;
                previous = _rolloverDay;
                _rolloverDay = today;
            }

            var isNewDay = previous != DateTime.MinValue;
            try
            {
                if (isNewDay && institution != null)
                    institution.Is_Today_Holiday = false;

                // Fix 3: fresh start on a new date - the stored holiday flag belongs to the day of the last
                // school-status sync. If that was not today, drop it until the server confirms today's status
                // (held punches are re-processed as soon as the flag is known).
                if (!isNewDay && institution != null && institution.Is_Today_Holiday)
                {
                    var statusDayKnown = AttendanceDateHelper.TryParse(institution.ServerTodayDate, out var statusDay);
                    if (!statusDayKnown || statusDay.Date != today.Date)
                    {
                        institution.Is_Today_Holiday = false;
                        using (var db = new ModelContext())
                        {
                            var row = db.Institutions.FirstOrDefault();
                            if (row != null)
                            {
                                row.Is_Today_Holiday = false;
                                db.SaveChanges();
                            }
                        }
                        StartupLogger.LogStage($"startup: stale holiday flag (from {institution.ServerTodayDate ?? "unknown day"}) cleared for {today:dd-MMM-yy}");
                    }
                }

                // Unresolved held punches of the previous day become old data (Device Data backup).
                TodayPendingQueue.MovePastDaysToBackup(today);

                using (var db = new ModelContext())
                {
                    var scheduleIds = db.attendance_Schedule_Days.Select(s => s.ScheduleID).Distinct().ToList();
                    ResetAbsCountForIncompleteSchedules(db, scheduleIds);
                    db.SaveChanges();
                }
            }
            catch (Exception ex)
            {
                StartupLogger.LogFailure("day-rollover", ex);
            }

            if (isNewDay)
                StartupLogger.LogStage($"day-rollover: {previous:dd-MMM-yy} -> {today:dd-MMM-yy} (holiday flag + Abs flags reset)");

            return isNewDay;
        }

        public int GetEffectiveSchoolId()
        {
            if (institution == null)
                return 0;

            if (institution.SchoolID > 0)
                return institution.SchoolID;

            if (int.TryParse(institution.UserName?.Trim(), out var parsed) && parsed > 0)
                return parsed;

            return 0;
        }

        private static bool IsSameAttendanceDate(string left, string right)
        {
            return DatesMatch(left, right);
        }

        /// <summary>
        /// Days (today included) whose local rows still auto-sync and whose device punches are applied to
        /// their own date. Covers a power cut / no internet / app restart or update over a weekend.
        /// </summary>
        internal const int AutoPushWindowDays = 7;

        /// <summary>
        /// Device-data backups that were never applied are removed automatically after this many days
        /// (DeviceDataCleanup.AutoPurge, startup + after every push). Manual "Clean up" uses a shorter,
        /// user-chosen age (default <see cref="DeviceDataCleanup.DefaultCleanupDays"/>) for unreplayable items.
        /// </summary>
        internal const int UnappliedBackupRetentionDays = 180;

        /// <summary>How far back Sync Record re-reads the device when the user asks for every log.</summary>
        internal const int FullDeviceHistoryDays = 3650;

        /// <summary>Upload batch size for website sync (keeps memory and request size safe).</summary>
        internal const int WebsiteSyncBatchSize = 200;

        /// <summary>Same duplicate-punch rule the punch handlers use (minutes).</summary>
        internal const int DuplicatePunchMinutes = 10;

        /// <summary>
        /// Today and the previous <see cref="AutoPushWindowDays"/>-1 days: rows saved before midnight, while
        /// offline, or recovered from the device after a restart still auto-sync instead of being archived.
        /// </summary>
        private bool IsInAutoPushWindow(string attendanceDate)
        {
            if (!TryParseAttendanceDate(attendanceDate, out var date))
                return false;

            return IsInRecoveryWindow(date);
        }

        public bool IsInRecoveryWindow(DateTime date)
        {
            var today = GetAttendanceDate().Date;
            return date.Date <= today && date.Date > today.AddDays(-AutoPushWindowDays);
        }

        /// <summary>Delete today's local attendance rows (does not touch server). Close sync loop first.</summary>
        public int ClearTodayLocalAttendance()
        {
            return ClearLocalAttendanceForDateRange(DateTime.Today, DateTime.Today);
        }

        /// <summary>Delete local attendance (+ backup logs) for a date range. Does not touch server.</summary>
        public int ClearLocalAttendanceForDateRange(DateTime fromDate, DateTime toDate)
        {
            fromDate = fromDate.Date;
            toDate = toDate.Date;
            if (toDate < fromDate)
                return 0;

            using (var db = new ModelContext())
            {
                var rows = db.attendance_Records
                    .AsEnumerable()
                    .Where(a => TryParseAttendanceDate(a.AttendanceDate, out var d) && d >= fromDate && d <= toDate)
                    .ToList();

                var backups = db.attendanceLog_Backups
                    .AsEnumerable()
                    .Where(b => TryParseAttendanceDate(b.Entry_Date, out var d) && d >= fromDate && d <= toDate)
                    .ToList();

                if (!rows.Any() && !backups.Any())
                    return 0;

                if (rows.Any())
                    db.attendance_Records.RemoveRange(rows);
                if (backups.Any())
                    db.attendanceLog_Backups.RemoveRange(backups);

                if (fromDate <= DateTime.Today && DateTime.Today <= toDate)
                {
                    foreach (var row in db.attendance_Schedule_Days.ToList())
                        row.Is_Abs_Count = false;
                }

                db.SaveChanges();
                TodayPendingQueue.ClearDateRange(fromDate, toDate);
                return rows.Count;
            }
        }

        private static bool TryParseAttendanceDate(string value, out DateTime date)
        {
            return AttendanceDateHelper.TryParse(value, out date);
        }

        /// <summary>Stop re-sending today's rows to server after you wiped server data.</summary>
        public int MarkTodayAttendanceSynced()
        {
            var today = GetAttendanceDateString();
            using (var db = new ModelContext())
            {
                var rows = db.attendance_Records
                    .AsEnumerable()
                    .Where(a => IsSameAttendanceDate(a.AttendanceDate, today))
                    .ToList();

                foreach (var row in rows)
                {
                    row.Is_Sent = true;
                    row.Is_Updated = true;
                }

                db.SaveChanges();
                return rows.Count;
            }
        }

        public void UpdateServerDateTime(DateTime serverDateTime)
        {
            // A missing current_Datetime deserializes as 0001-01-01; never let it become "today".
            if (serverDateTime == default(DateTime) || serverDateTime.Year < 2000)
                return;

            _serverClockOffset = serverDateTime - DateTime.Now;

            if (institution == null)
                return;

            institution.Current_Datetime = serverDateTime;
            institution.ServerTodayDate = serverDateTime.ToString("dd-MMM-yy");
        }

        public void MergeSchoolApiIntoInstitution(Institution ins, SchoolApiDto api)
        {
            if (ins == null || api == null)
                return;

            ins.SchoolID = api.SchoolID;
            ins.InstitutionName = api.InstitutionName;
            if (string.IsNullOrWhiteSpace(ins.Image_Link) && !string.IsNullOrWhiteSpace(api.Image_Link))
                ins.Image_Link = api.Image_Link;
            ins.Logo = api.Logo;
            ins.UserName = api.UserName?.Trim();
            ins.IsValid = api.IsValid;
            ins.SettingKey = api.SettingKey?.Trim();
            ins.Is_Device_Attendance_Enable = api.Is_Device_Attendance_Enable;
            ins.Is_Student_Attendance_Enable = api.Is_Student_Attendance_Enable;
            ins.Is_Employee_Attendance_Enable = api.Is_Employee_Attendance_Enable;
            ins.Is_Today_Holiday = api.Is_Today_Holiday;
            ins.Holiday_NotActive = api.Holiday_Active;
            ins.LastUpdateDate = api.LastUpdateDate;
            UpdateServerDateTime(api.Current_Datetime);
        }

        public async Task ApplySchoolStatusFromApiAsync(SchoolApiDto api)
        {
            if (institution == null || api == null)
                return;

            institution.Is_Today_Holiday = api.Is_Today_Holiday;
            institution.Holiday_NotActive = api.Holiday_Active;
            institution.Is_Device_Attendance_Enable = api.Is_Device_Attendance_Enable;
            institution.Is_Student_Attendance_Enable = api.Is_Student_Attendance_Enable;
            institution.Is_Employee_Attendance_Enable = api.Is_Employee_Attendance_Enable;
            institution.IsValid = api.IsValid;

            if (!string.IsNullOrWhiteSpace(api.SettingKey))
                institution.SettingKey = api.SettingKey.Trim();

            if (!string.IsNullOrWhiteSpace(api.LastUpdateDate))
                institution.LastUpdateDate = api.LastUpdateDate;

            UpdateServerDateTime(api.Current_Datetime);

            using (var db = new ModelContext())
            {
                var row = await db.Institutions.FirstOrDefaultAsync();
                if (row == null)
                    return;

                row.Is_Today_Holiday = institution.Is_Today_Holiday;
                row.Holiday_NotActive = institution.Holiday_NotActive;
                row.Is_Device_Attendance_Enable = institution.Is_Device_Attendance_Enable;
                row.Is_Student_Attendance_Enable = institution.Is_Student_Attendance_Enable;
                row.Is_Employee_Attendance_Enable = institution.Is_Employee_Attendance_Enable;
                row.IsValid = institution.IsValid;
                row.SettingKey = institution.SettingKey;
                row.LastUpdateDate = institution.LastUpdateDate;
                row.ServerTodayDate = institution.ServerTodayDate;
                await db.SaveChangesAsync();
            }
        }

        public List<Attendance_Schedule_Day> Schedules_Get()
        {
            if (_schedulesCache != null)
                return _schedulesCache;

            using (var db = new ModelContext())
                _schedulesCache = db.attendance_Schedule_Days.ToList();

            return _schedulesCache;
            //return Schedules.Select(a => new Attendance_Schedule_Day
            //{
            //    id = a.id,
            //    Day = a.Day,
            //    Is_OnDay = a.Is_OnDay,
            //    ScheduleID = a.ScheduleID,
            //    SchoolID = a.SchoolID,
            //    StartTime = Convert.ToDateTime(a.StartTime).ToString("hh:mm tt"),
            //    EndTime = Convert.ToDateTime(a.EndTime).ToString("hh:mm tt"),
            //    LateEntryTime = Convert.ToDateTime(a.LateEntryTime).ToString("hh:mm tt")
            //}).ToList();
        }

        /// <summary>
        /// One row per schedule for today's weekday (UI display only).
        /// </summary>
        public List<Attendance_Schedule_Day> GetTodayDisplaySchedules()
        {
            var now = DateTime.Now;
            var all = Schedules_Get();

            return all
                .GroupBy(s => s.ScheduleID)
                .Select(g => PickTodayRowForSchedule(g, now))
                .Where(s => s != null)
                .Select(s =>
                {
                    if (string.IsNullOrWhiteSpace(s.ScheduleName))
                        s.ScheduleName = $"Schedule {s.ScheduleID}";
                    return s;
                })
                .OrderBy(s => s.StartTime ?? string.Empty)
                .ToList();
        }

        private static Attendance_Schedule_Day PickTodayRowForSchedule(
            IEnumerable<Attendance_Schedule_Day> scheduleRows,
            DateTime date)
        {
            var rows = scheduleRows?.ToList() ?? new List<Attendance_Schedule_Day>();
            if (!rows.Any())
                return null;

            var todayRows = rows
                .Where(s => ScheduleDayHelper.IsSameDay(s.Day, date))
                .ToList();

            if (todayRows.Any())
            {
                // Show today's row even when only that day has custom times or Is_OnDay differs.
                return todayRows.FirstOrDefault(s => s.Is_OnDay) ?? todayRows.First();
            }

            return rows.FirstOrDefault();
        }

        public Attendance_Schedule_Day GetUserSchedule(int scheduleID)
        {
            return Schedules_Get().FirstOrDefault(u => u.ScheduleID == scheduleID);
        }

        public Attendance_Schedule_Day GetActiveSchedule(int deviceID, DateTime punchDateTime)
        {
            const int earlyPreMinutes = ScheduleRoutingHelper.EarlyPreMinutesDefault;

            EnsureUserScheduleAssignmentsFromUsers();
            var time = punchDateTime.TimeOfDay;

            var user = Users?.FirstOrDefault(u => u.DeviceID == deviceID);
            if (user == null)
            {
                using (var db = new ModelContext())
                    user = db.Users.FirstOrDefault(u => u.DeviceID == deviceID);
            }

            if (user == null)
                return null;

            var userSchedules = User_Schedules ?? new List<User_Schedule>();
            var scheduleIds = userSchedules
                .Where(us => us.DeviceID == deviceID)
                .Select(us => us.ScheduleID)
                .Distinct()
                .ToList();

            if (!scheduleIds.Any() && user.ScheduleID > 0)
                scheduleIds.Add(user.ScheduleID);

            var allSchedules = Schedules_Get();
            var knownScheduleIds = allSchedules.Select(s => s.ScheduleID).Distinct().ToHashSet();
            scheduleIds = scheduleIds.Where(id => knownScheduleIds.Contains(id)).Distinct().ToList();

            if (!scheduleIds.Any() && user.ScheduleID > 0 && knownScheduleIds.Contains(user.ScheduleID))
                scheduleIds.Add(user.ScheduleID);

            if (!scheduleIds.Any())
                return null;

            var todayRows = FilterScheduleDaysForPunch(allSchedules, punchDateTime)
                .Where(s => scheduleIds.Contains(s.ScheduleID))
                .ToList();

            if (!todayRows.Any())
            {
                todayRows = allSchedules
                    .Where(s => scheduleIds.Contains(s.ScheduleID) && s.Is_OnDay)
                    .GroupBy(s => s.ScheduleID)
                    .Select(g => g.First())
                    .ToList();
            }

            if (!todayRows.Any())
            {
                todayRows = allSchedules
                    .Where(s => scheduleIds.Contains(s.ScheduleID))
                    .GroupBy(s => s.ScheduleID)
                    .Select(g => g.First())
                    .ToList();
            }

            if (!todayRows.Any())
                return null;

            var parsedCandidates = todayRows
                .Select(s => new
                {
                    Schedule = s,
                    Start = ScheduleTimeHelper.TryParse(s.StartTime, out var start) ? start : (TimeSpan?)null,
                    End = ScheduleTimeHelper.TryParse(s.EndTime, out var end) ? end : (TimeSpan?)null
                })
                .Where(x => x.Start.HasValue && x.End.HasValue)
                .ToList();

            if (!parsedCandidates.Any())
                return null;

            parsedCandidates = parsedCandidates
                .Where(x => ScheduleRoutingHelper.IsCandidateAllowedForPunch(
                    time, x.Start.Value, x.End.Value, x.Schedule.StartTime))
                .ToList();

            if (!parsedCandidates.Any())
                return null;

            // Morning punches must not route to PM schedules (e.g. Coaching 2 PM at 7:52 AM).
            if (time.Hours < 12)
            {
                var morningSchedules = parsedCandidates
                    .Where(x => x.Start.Value.Hours < 13)
                    .ToList();

                if (morningSchedules.Any())
                    parsedCandidates = morningSchedules;
            }

            var windowMatch = parsedCandidates
                .Where(x => time >= x.Start.Value && time <= x.End.Value)
                .OrderBy(x => x.Start.Value)
                .Select(x => x.Schedule)
                .FirstOrDefault();

            if (windowMatch != null)
                return windowMatch;

            // Still inside a schedule that has not ended (e.g. 11 AM in class 8:00–12:30).
            var openSchedule = parsedCandidates
                .Where(x => time <= x.End.Value && time >= x.Start.Value)
                .OrderBy(x => x.Start.Value)
                .Select(x => x.Schedule)
                .FirstOrDefault();

            if (openSchedule != null)
                return openSchedule;

            var minStart = parsedCandidates.Min(x => x.Start.Value);
            var maxEnd = parsedCandidates.Max(x => x.End.Value);

            // First schedule of the day: no early-pre limit (9:00 AM still counts for a 10:00 start).
            if (time < minStart)
            {
                return parsedCandidates
                    .OrderBy(x => x.Start.Value)
                    .Select(x => x.Schedule)
                    .First();
            }

            // After the last schedule ended → Late Abs on last schedule.
            if (time > maxEnd)
            {
                return parsedCandidates
                    .OrderByDescending(x => x.End.Value)
                    .Select(x => x.Schedule)
                    .First();
            }

            // Gap between AM and PM blocks (e.g. 12:00–4:30 PM) — do not assign a schedule.
            if (ScheduleRoutingHelper.IsMidDayGap(
                    time,
                    parsedCandidates.Select(x => (x.Start.Value, x.End.Value)),
                    earlyPreMinutes))
                return null;

            // Gap between schedules: next shift only if within early-pre window.
            var nextUpcoming = parsedCandidates
                .Where(x => x.Start.Value > time)
                .OrderBy(x => x.Start.Value)
                .FirstOrDefault();

            if (nextUpcoming != null)
            {
                var minutesUntilStart = (nextUpcoming.Start.Value - time).TotalMinutes;
                if (minutesUntilStart <= earlyPreMinutes)
                    return nextUpcoming.Schedule;
            }

            // Prefer a schedule that is actually in progress (start <= punch <= end).
            var stillRunning = parsedCandidates
                .Where(x => ScheduleRoutingHelper.IsWithinActiveWindow(time, x.Start.Value, x.End.Value))
                .OrderByDescending(x => x.Start.Value)
                .Select(x => x.Schedule)
                .FirstOrDefault();

            if (stillRunning != null)
                return stillRunning;

            return parsedCandidates
                .OrderByDescending(x => x.End.Value)
                .Select(x => x.Schedule)
                .FirstOrDefault();
        }

        /// <summary>
        /// If user still has an open IN on any schedule, the next punch must close that shift (OUT)
        /// before a new schedule can receive an entry.
        /// </summary>
        public Attendance_Schedule_Day ResolveScheduleForPunch(int deviceID, DateTime punchDateTime)
        {
            var openSchedule = TryGetOpenScheduleForExit(deviceID, punchDateTime);
            if (openSchedule != null)
            {
                if (TryGetScheduleTimes(openSchedule, out var start, out _, out var end)
                    && ScheduleRoutingHelper.IsValidExitPunch(
                        punchDateTime.TimeOfDay,
                        start,
                        end,
                        openSchedule.StartTime,
                        GetOpenEntryTimeForSchedule(deviceID, openSchedule.ScheduleID, punchDateTime)))
                {
                    return openSchedule;
                }
            }

            return GetActiveSchedule(deviceID, punchDateTime);
        }

        private string GetOpenEntryTimeForSchedule(int deviceID, int scheduleId, DateTime punchDateTime)
        {
            // The punch's own date: a recovered previous-day punch must close that day's shift, not today's.
            var date = punchDateTime.ToString("dd-MMM-yy");
            using (var db = new ModelContext())
            {
                var record = db.attendance_Records
                    .AsEnumerable()
                    .FirstOrDefault(a => a.DeviceID == deviceID
                                         && a.ScheduleID == scheduleId
                                         && DatesMatch(a.AttendanceDate, date)
                                         && !a.Is_OUT
                                         && !string.IsNullOrWhiteSpace(a.EntryTime));
                return record?.EntryTime;
            }
        }

        private Attendance_Schedule_Day GetScheduleRowForPunch(int scheduleID, DateTime punchDateTime)
        {
            var rows = Schedules_Get().Where(s => s.ScheduleID == scheduleID);
            return PickTodayRowForSchedule(rows, punchDateTime);
        }

        private Attendance_Schedule_Day TryGetOpenScheduleForExit(int deviceID, DateTime punchDateTime)
        {
            var date = punchDateTime.ToString("dd-MMM-yy");
            var time = punchDateTime.TimeOfDay;

            using (var db = new ModelContext())
            {
                var openRecords = db.attendance_Records
                    .AsEnumerable()
                    .Where(a => a.DeviceID == deviceID
                                && DatesMatch(a.AttendanceDate, date)
                                && !a.Is_OUT
                                && !ScheduleRoutingHelper.IsPlaceholderEntryTime(a.EntryTime)
                                && !string.Equals(a.AttendanceStatus, "Abs", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (!openRecords.Any())
                    return null;

                var candidates = new List<(Attendance_Schedule_Day Schedule, TimeSpan Start, TimeSpan End, bool Ended)>();

                foreach (var record in openRecords)
                {
                    var scheduleRow = GetScheduleRowForPunch(record.ScheduleID, punchDateTime);
                    if (scheduleRow == null || !TryGetScheduleTimes(scheduleRow, out var start, out _, out var end))
                        continue;

                    if (!ScheduleRoutingHelper.IsValidExitPunch(time, start, end, scheduleRow.StartTime, record.EntryTime))
                        continue;

                    candidates.Add((scheduleRow, start, end, time >= end));
                }

                if (!candidates.Any())
                    return null;

                var endedShift = candidates
                    .Where(c => c.Ended)
                    .OrderByDescending(c => c.End)
                    .Select(c => c.Schedule)
                    .FirstOrDefault();

                if (endedShift != null)
                    return endedShift;

                return candidates
                    .OrderBy(c => c.Start)
                    .Select(c => c.Schedule)
                    .FirstOrDefault();
            }
        }

        internal static bool TryGetScheduleTimes(Attendance_Schedule_Day schedule, out TimeSpan start, out TimeSpan late, out TimeSpan end)
        {
            start = late = end = TimeSpan.Zero;
            if (schedule == null)
                return false;

            return ScheduleTimeHelper.TryParse(schedule.StartTime, out start)
                   && ScheduleTimeHelper.TryParse(schedule.LateEntryTime, out late)
                   && ScheduleTimeHelper.TryParse(schedule.EndTime, out end);
        }

        private static IEnumerable<Attendance_Schedule_Day> FilterScheduleDaysForPunch(
            IEnumerable<Attendance_Schedule_Day> rows,
            DateTime punchDateTime)
        {
            return rows
                .Where(s => ScheduleDayHelper.IsSameDay(s.Day, punchDateTime))
                .GroupBy(s => s.ScheduleID)
                .SelectMany(group =>
                {
                    var scheduleToday = group.ToList();
                    if (!scheduleToday.Any())
                        return Enumerable.Empty<Attendance_Schedule_Day>();

                    if (scheduleToday.Any(s => s.Is_OnDay))
                        return scheduleToday.Where(s => s.Is_OnDay);

                    return scheduleToday;
                });
        }

        public void EnsureScheduleDataForPunch()
        {
            RefreshUserSchedulesFromDb();
            EnsureUserScheduleAssignmentsFromUsers();
        }

        public async Task EnsureScheduleBootstrapFromNetworkIfStaleAsync()
        {
            if (DateTime.UtcNow - _lastNetworkBootstrapUtc < PerformanceSettings.ScheduleBootstrapInterval)
                return;

            await EnsureScheduleBootstrapAsync(forceNetwork: true).ConfigureAwait(false);
        }

        public async Task EnsureScheduleBootstrapAsync(bool forceNetwork = false)
        {
            RefreshUserSchedulesFromDb();

            var ins = institution;
            if (ins == null || string.IsNullOrWhiteSpace(ins.Token))
                return;

            if (!forceNetwork &&
                DateTime.UtcNow - _lastNetworkBootstrapUtc < PerformanceSettings.ScheduleBootstrapInterval)
            {
                EnsureUserScheduleAssignmentsFromUsers();
                return;
            }

            await _bootstrapLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!forceNetwork &&
                    DateTime.UtcNow - _lastNetworkBootstrapUtc < PerformanceSettings.ScheduleBootstrapInterval)
                {
                    EnsureUserScheduleAssignmentsFromUsers();
                    return;
                }

                var client = new RestClient(ApiUrl.EndPoint);
                var schoolId = GetEffectiveSchoolId();

                if (!Schedules_Get().Any())
                    await ScheduleAssignmentSync.SyncScheduleDaysFromServerAsync(client, schoolId, ins.Token);

                await ScheduleAssignmentSync.SyncAssignmentsFromServerAsync(client, schoolId, ins.Token);
                EnsureUserScheduleAssignmentsFromUsers();
                _lastNetworkBootstrapUtc = DateTime.UtcNow;
            }
            finally
            {
                _bootstrapLock.Release();
            }
        }

        public void ReconcileUserScheduleAssignments()
        {
            var knownScheduleIds = Schedules_Get()
                .Select(s => s.ScheduleID)
                .Distinct()
                .ToHashSet();

            if (!knownScheduleIds.Any())
                return;

            using (var db = new ModelContext())
            {
                var assignmentsByDevice = db.User_Schedules
                    .AsEnumerable()
                    .GroupBy(us => us.DeviceID)
                    .ToDictionary(g => g.Key, g => g.ToList());

                var changed = false;

                foreach (var user in db.Users.Where(u => u.DeviceID > 0))
                {
                    if (!assignmentsByDevice.TryGetValue(user.DeviceID, out var assignments))
                        assignments = new List<User_Schedule>();

                    var validAssignments = assignments
                        .Where(a => knownScheduleIds.Contains(a.ScheduleID))
                        .ToList();

                    if (validAssignments.Any())
                        continue;

                    if (user.ScheduleID <= 0 || !knownScheduleIds.Contains(user.ScheduleID))
                        continue;

                    if (assignments.Any())
                        db.User_Schedules.RemoveRange(assignments);

                    db.User_Schedules.Add(new User_Schedule
                    {
                        DeviceID = user.DeviceID,
                        ScheduleID = user.ScheduleID,
                        Is_Student = user.Is_Student
                    });
                    changed = true;
                }

                if (changed)
                    db.SaveChanges();
            }

            RefreshUserSchedulesFromDb();
        }

        public void EnsureUserScheduleAssignmentsFromUsers()
        {
            EnsureUserScheduleSeeded();
            ReconcileUserScheduleAssignments();
            using (var db = new ModelContext())
            {
                SeedMissingUserScheduleFallback(db);
                db.SaveChanges();
            }

            RefreshUserSchedulesFromDb();
        }

        public void EnsureUserScheduleSeeded()
        {
            using (var db = new ModelContext())
            {
                if (db.User_Schedules.Any())
                {
                    User_Schedules = db.User_Schedules.ToList();
                    return;
                }

                var users = db.Users.Where(u => u.ScheduleID > 0).ToList();
                foreach (var user in users)
                {
                    db.User_Schedules.Add(new User_Schedule
                    {
                        DeviceID = user.DeviceID,
                        ScheduleID = user.ScheduleID,
                        Is_Student = user.Is_Student
                    });
                }

                if (users.Any())
                    db.SaveChanges();

                User_Schedules = db.User_Schedules.ToList();
            }
        }

        public void RefreshUserSchedulesFromDb()
        {
            using (var db = new ModelContext())
                User_Schedules = db.User_Schedules.ToList();
        }

        /// <summary>Keep User_Schedule rows only for users present on this PC.</summary>
        public void PruneUserSchedulesToLocalUsers()
        {
            using (var db = new ModelContext())
            {
                var deviceIds = db.Users.Where(u => u.DeviceID > 0).Select(u => u.DeviceID).ToHashSet();
                if (!deviceIds.Any())
                    return;

                var orphans = db.User_Schedules.Where(us => !deviceIds.Contains(us.DeviceID)).ToList();
                if (!orphans.Any())
                    return;

                db.User_Schedules.RemoveRange(orphans);
                db.SaveChanges();
            }

            RefreshUserSchedulesFromDb();
        }

        public void RepairStudentUserFlags()
        {
            using (var db = new ModelContext())
            {
                var studentDeviceIds = db.User_Schedules
                    .Where(s => s.Is_Student)
                    .Select(s => s.DeviceID)
                    .ToHashSet();

                var changed = false;
                foreach (var user in db.Users)
                {
                    var isStudent =
                        user.Is_Student
                        || studentDeviceIds.Contains(user.DeviceID)
                        || string.Equals(user.Designation, "Student", StringComparison.OrdinalIgnoreCase);

                    if (user.Is_Student == isStudent)
                        continue;

                    user.Is_Student = isStudent;
                    changed = true;
                }

                if (changed)
                    db.SaveChanges();
            }

            using (var db = new ModelContext())
                Users = db.Users.ToList();
        }

        public List<int> GetCurrentOndaySchduleIds()
        {
            RefreshUserSchedulesFromDb();

            // Absent only for schedules that are ON today (an off-day row never counts: FilterScheduleDaysForPunch falls back to
            // off-day rows for punch routing) and that have a user on this PC.
            return AbsentRules.DueScheduleIds(Schedules_Get(), User_Schedules, Users.Select(u => u.DeviceID), AbsentRules.Clock());
        }

        /// <summary>The next late-entry time (+ grace) today at which a schedule becomes due for absent generation; null when none is left.</summary>
        public DateTime? GetNextAbsentDueAt()
        {
            RefreshUserSchedulesFromDb();
            return AbsentRules.NextDueAt(Schedules_Get(), User_Schedules, Users.Select(u => u.DeviceID), AbsentRules.Clock());
        }

        public async Task<List<Device>> DeviceListAsync()
        {
            using (var db = new ModelContext())
            {
                return await db.Devices.ToListAsync();
            }
        }

        public async Task GetTodayAttendanceRecords(List<Attendance_Record> records)
        {
            if (records == null || !records.Any())
                return;

            try
            {
                var today = GetAttendanceDateString();
                using (var db = new ModelContext())
                {
                    var todayLocalKeys = new HashSet<string>(
                        db.attendance_Records
                            .AsEnumerable()
                            .Where(a => IsSameAttendanceDate(a.AttendanceDate, today))
                            .Select(a => $"{a.DeviceID}:{a.ScheduleID}"));

                    var additionalServerAttendance = records
                        .Where(u => !todayLocalKeys.Contains($"{u.DeviceID}:{u.ScheduleID}"))
                        .ToList();

                    var attendanceData = additionalServerAttendance
                        .Select(a =>
                        {
                            a.AttendanceDate = AttendanceDateHelper.Normalize(a.AttendanceDate);
                            a.EntryTime = ScheduleTimeHelper.NormalizeForStorage(a.EntryTime);
                            a.ExitTime = ScheduleTimeHelper.NormalizeForStorage(a.ExitTime);
                            return a;
                        })
                        .Where(a => !string.IsNullOrWhiteSpace(a.AttendanceDate) && a.DeviceID > 0)
                        .ToList();

                    foreach (var imported in attendanceData)
                        ScheduleRoutingHelper.CoercePlaceholderPresentToAbs(imported);

                    if (attendanceData.Any())
                    {
                        db.attendance_Records.AddRange(attendanceData);
                        await db.SaveChangesAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                StartupLogger.LogFailure("GetTodayAttendanceRecords", ex);
            }
        }

        /// <summary>
        /// Batch order: rows without a server complaint first, today first, so rows the server keeps
        /// rejecting (Sync_Note set) can never starve the 200-row batch of good rows.
        /// </summary>
        private List<Attendance_Record> UploadOrder(IEnumerable<Attendance_Record> rows)
        {
            var today = GetAttendanceDate().Date;
            return rows
                .Distinct()
                .OrderBy(a => string.IsNullOrWhiteSpace(a.Sync_Note) ? 0 : 1)
                .ThenBy(a => TryParseAttendanceDate(a.AttendanceDate, out var d) && d.Date == today ? 0 : 1)
                .ThenByDescending(a => TryParseAttendanceDate(a.AttendanceDate, out var d2) ? d2 : DateTime.MinValue)
                .ToList();
        }

        public async Task<List<Attendance_Record>> StudentLog_Post()
        {
            var today = GetAttendanceDateString();
            using (var db = new ModelContext())
            {
                var logs = from a in db.attendance_Records
                           join u in db.Users
                           on a.DeviceID equals u.DeviceID
                           where !a.Is_Sent && u.Is_Student
                           select a;

                var list = UploadOrder(await logs.ToListAsync());

                var changed = false;
                foreach (var record in list)
                {
                    if (!ScheduleRoutingHelper.CoercePlaceholderPresentToAbs(record))
                        continue;
                    changed = true;
                }

                if (changed)
                    await db.SaveChangesAsync();

                return list;
            }
        }
        public async Task<List<Attendance_Record>> StudentLog_Put()
        {
            var today = GetAttendanceDateString();
            using (var db = new ModelContext())
            {
                var logs = from a in db.attendance_Records
                           join u in db.Users
                           on a.DeviceID equals u.DeviceID
                           where a.Is_Sent && !a.Is_Updated && u.Is_Student
                           select a;

                return UploadOrder(await logs.ToListAsync())
                    .Where(a =>
                        !ScheduleRoutingHelper.IsPlaceholderEntryTime(a.EntryTime) ||
                        string.Equals(a.AttendanceStatus, "Abs", StringComparison.OrdinalIgnoreCase) ||
                        (a.Is_OUT && !string.IsNullOrWhiteSpace(a.ExitTime)))
                    .ToList();
            }
        }
        public async Task<List<Attendance_Record>> EmpLog_Post()
        {
            var today = GetAttendanceDateString();
            using (var db = new ModelContext())
            {
                var logs = from a in db.attendance_Records
                           join u in db.Users
                           on a.DeviceID equals u.DeviceID
                           where !a.Is_Sent && !u.Is_Student
                           select a;

                var list = UploadOrder(await logs.ToListAsync());

                var changed = false;
                foreach (var record in list)
                {
                    if (!ScheduleRoutingHelper.CoercePlaceholderPresentToAbs(record))
                        continue;
                    changed = true;
                }

                if (changed)
                    await db.SaveChangesAsync();

                return list;
            }
        }
        public async Task<List<Attendance_Record>> EmpLog_Put()
        {
            var today = GetAttendanceDateString();
            using (var db = new ModelContext())
            {
                var logs = from a in db.attendance_Records
                           join u in db.Users
                           on a.DeviceID equals u.DeviceID
                           where a.Is_Sent && !a.Is_Updated && !u.Is_Student
                           select a;

                return UploadOrder(await logs.ToListAsync())
                    .Where(a =>
                        !ScheduleRoutingHelper.IsPlaceholderEntryTime(a.EntryTime) ||
                        string.Equals(a.AttendanceStatus, "Abs", StringComparison.OrdinalIgnoreCase) ||
                        (a.Is_OUT && !string.IsNullOrWhiteSpace(a.ExitTime)))
                    .ToList();
            }
        }

        public void FlagIncompleteRecordsForResync()
        {
            var today = GetAttendanceDateString();
            using (var db = new ModelContext())
            {
                foreach (var record in db.attendance_Records.ToList())
                {
                    if (!IsSameAttendanceDate(record.AttendanceDate, today))
                        continue;

                    if (record.Is_OUT ||
                        string.Equals(record.AttendanceStatus, "Leave", StringComparison.OrdinalIgnoreCase))
                        continue;

                    // Pre + 12:00 AM is not a real student punch — Abs via StudentsUpdate (not POST insert).
                    if (ScheduleRoutingHelper.CoercePlaceholderPresentToAbs(record))
                    {
                        if (!IsFullySynced(record))
                        {
                            record.Is_Sent = false;
                            record.Is_Updated = false;
                        }
                        continue;
                    }

                    // Abs with a real EntryTime is inconsistent (should be Pre/Late/Late Abs) - resync.
                    // Late Abs + real EntryTime is a valid final status - do NOT keep clearing sync flags.
                    var isAbs = string.Equals(record.AttendanceStatus, "Abs", StringComparison.OrdinalIgnoreCase);
                    var isLateAbs = string.Equals(record.AttendanceStatus, "Late Abs", StringComparison.OrdinalIgnoreCase);
                    if (isAbs && !ScheduleRoutingHelper.IsPlaceholderEntryTime(record.EntryTime))
                    {
                        record.Is_Sent = false;
                        record.Is_Updated = false;
                        continue;
                    }

                    // Abs / Late Abs with empty/midnight still need a server row (POST or UPDATE).
                    if ((isAbs || isLateAbs) && ScheduleRoutingHelper.IsPlaceholderEntryTime(record.EntryTime))
                    {
                        // Fresh Abs must POST/insert; UPDATE cannot create a missing server row.
                        if (!IsFullySynced(record))
                        {
                            record.Is_Sent = false;
                            record.Is_Updated = false;
                        }
                        continue;
                    }

                    if (!record.Is_Updated && !string.IsNullOrWhiteSpace(record.EntryTime))
                    {
                        record.Is_Sent = false;
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(record.EntryTime))
                    {
                        record.Is_Sent = false;
                        record.Is_Updated = false;
                    }
                }

                db.SaveChanges();
            }
        }

        /// <summary>
        /// Back-fill ScheduleID on today's rows and re-push to server when legacy sync saved without schedule.
        /// </summary>
        public void RepairTodayScheduleIdsForResync()
        {
            var today = GetAttendanceDateString();
            using (var db = new ModelContext())
            {
                var todayRows = db.attendance_Records
                    .AsEnumerable()
                    .Where(a => IsSameAttendanceDate(a.AttendanceDate, today))
                    .ToList();

                var changed = false;

                foreach (var row in todayRows)
                {
                    var rowChanged = false;
                    var punchAt = GetAttendanceDate();
                    if (!string.IsNullOrWhiteSpace(row.EntryTime) &&
                        ScheduleTimeHelper.TryParse(row.EntryTime, out var entryTime))
                    {
                        punchAt = punchAt.Add(entryTime);
                    }

                    // Multi-schedule safe: an Abs/placeholder row (no real punch) already bound to a
                    // schedule must stay there. Re-routing it by a midnight "punch" would move e.g. the
                    // Coaching Abs row onto the first (Class) schedule, duplicating that row and leaving
                    // Coaching without one, so Abs_Insert would recreate it every cycle.
                    var isPlaceholderRow = ScheduleRoutingHelper.IsPlaceholderEntryTime(row.EntryTime);
                    var schedule = isPlaceholderRow && row.ScheduleID > 0
                        ? GetScheduleRowForPunch(row.ScheduleID, punchAt)
                        : GetActiveSchedule(row.DeviceID, punchAt);

                    if (schedule != null && schedule.ScheduleID > 0 &&
                        row.ScheduleID != schedule.ScheduleID)
                    {
                        var targetSchedule = schedule.ScheduleID;
                        var targetTaken = todayRows.Any(o =>
                            !ReferenceEquals(o, row) &&
                            o.DeviceID == row.DeviceID &&
                            o.ScheduleID == targetSchedule);

                        if (!targetTaken)
                        {
                            row.ScheduleID = targetSchedule;
                            rowChanged = true;
                        }
                        else
                        {
                            // Another row already owns that schedule today - keep this one where it is.
                            schedule = row.ScheduleID > 0 ? GetScheduleRowForPunch(row.ScheduleID, punchAt) : null;
                        }
                    }

                    if (row.ScheduleID <= 0)
                        continue;

                    if (!ScheduleRoutingHelper.IsPlaceholderEntryTime(row.EntryTime) && schedule != null &&
                        TryGetScheduleTimes(schedule, out var start, out var late, out var end) &&
                        ScheduleTimeHelper.TryParse(row.EntryTime, out var time))
                    {
                        var newStatus = ScheduleRoutingHelper.ClassifyEntryStatus(time, start, late, end);

                        if (!string.Equals(newStatus, row.AttendanceStatus, StringComparison.OrdinalIgnoreCase))
                        {
                            row.AttendanceStatus = newStatus;
                            rowChanged = true;
                        }
                    }

                    if (rowChanged)
                    {
                        row.Is_Sent = false;
                        row.Is_Updated = false;
                        changed = true;
                    }
                }

                if (changed)
                    db.SaveChanges();
            }
        }

        public static bool IsFullySynced(Attendance_Record record)
        {
            return record != null && record.Is_Sent && record.Is_Updated;
        }

        /// <summary>
        /// Housekeeping for old local rows: fully-synced rows older than the auto-push window are removed.
        /// Unsynced rows of ANY date stay in attendance_Records (and the Pending list) until the website
        /// confirms them — they are also mirrored into Device Logs for durable backup after a power cut.
        /// </summary>
        public int ArchiveExpiredAttendanceRecords()
        {
            var cutoff = GetAttendanceDate().Date.AddDays(-(AutoPushWindowDays - 1));
            using (var db = new ModelContext())
            {
                var expired = db.attendance_Records
                    .AsEnumerable()
                    .Where(a => TryParseAttendanceDate(a.AttendanceDate, out var d) && d.Date < cutoff)
                    .ToList();

                if (!expired.Any())
                    return 0;

                var archived = 0;
                foreach (var row in expired)
                {
                    if (IsFullySynced(row))
                    {
                        db.attendance_Records.Remove(row);
                        archived++;
                    }

                    // Unsynced rows simply stay pending (they are durable in SQLite). They are no longer
                    // mirrored into Device Data: that mirror ("Pending sync backup" / older "Expired pending
                    // sync") produced a second Device Data copy of a punch that was also backed up from the
                    // device as "Not Current Data" (different time text), i.e. the duplicate rows on the
                    // Device Data page.
                }

                db.SaveChanges();
                return archived;
            }
        }

        public int GetPendingAttendanceCount()
        {
            using (var db = new ModelContext())
            {
                // Fix 5: same user join as the upload (StudentLog_Post / EmpLog_Post join User_Info), so a row
                // for a DeviceID that is not on this PC no longer keeps the badge / push loop non-zero forever.
                var rows = (from a in db.attendance_Records
                            join u in db.Users on a.DeviceID equals u.DeviceID
                            where !a.Is_Sent || !a.Is_Updated
                            select a.RecordID).Distinct().Count();

                // Plus today's punches still held for re-processing (they are pending too).
                return rows + TodayPendingQueue.CountForDate(GetAttendanceDate());
            }
        }

        /// <summary>Only rows the website upload can send (used to measure push progress).</summary>
        public int GetUploadablePendingCount()
        {
            using (var db = new ModelContext())
            {
                return (from a in db.attendance_Records
                        join u in db.Users on a.DeviceID equals u.DeviceID
                        where !a.Is_Sent || !a.Is_Updated
                        select a.RecordID).Distinct().Count();
            }
        }

        public List<Attendance_Record_View> Get_Pending_Attendance_Record()
        {
            using (var db = new ModelContext())
            {
                var logs = from a in db.attendance_Records
                           join u in db.Users
                           on a.DeviceID equals u.DeviceID
                           where !a.Is_Sent || !a.Is_Updated
                           select new Attendance_Record_View()
                           {
                               AttendanceDate = a.AttendanceDate,
                               AttendanceStatus = a.AttendanceStatus,
                               DeviceID = a.DeviceID,
                               ScheduleID = a.ScheduleID,
                               EntryTime = a.EntryTime,
                               ExitStatus = a.ExitStatus,
                               ExitTime = a.ExitTime,
                               ID = u.ID,
                               Name = u.Name,
                               Is_Student = u.Is_Student,
                               Sync_Note = a.Sync_Note
                           };

                var list = logs.AsEnumerable().ToList();

                // Today's held punches (no row yet) with their reason - they never go to Device Data.
                var users = db.Users.ToList().GroupBy(u => u.DeviceID).ToDictionary(g => g.Key, g => g.First());
                foreach (var p in TodayPendingQueue.GetForDate(GetAttendanceDate()))
                {
                    users.TryGetValue(p.DeviceID, out var u);
                    list.Add(new Attendance_Record_View
                    {
                        AttendanceDate = p.Punch_Date,
                        AttendanceStatus = "Waiting",
                        DeviceID = p.DeviceID,
                        EntryTime = p.Punch_Time,
                        ID = u?.ID ?? string.Empty,
                        Name = u?.Name ?? "(not on this PC)",
                        Is_Student = u?.Is_Student ?? false,
                        Sync_Note = $"Held today: {p.Reason} (tries {p.Tries})"
                    });
                }

                // Show ALL unsynced dates — not only the auto-push window.
                return list
                    .OrderByDescending(a => a.dtAttendanceDate)
                    .ThenBy(a => a.Name)
                    .ToList();
            }
        }

        public void ResetAttendanceSyncFlags()
        {
            using (var db = new ModelContext())
            {
                foreach (var record in db.attendance_Records.ToList())
                {
                    record.Is_Sent = false;
                    record.Is_Updated = false;
                }

                db.SaveChanges();
            }
        }

        public List<Log_Backups_View> Get_Log_Backup()
        {
            var logs = new List<Log_Backups_View>();
            using (var db = new ModelContext())
            {
                // Left join: backups of users not on this PC used to be invisible (but still counted).
                var users = db.Users.ToList().GroupBy(u => u.DeviceID).ToDictionary(g => g.Key, g => g.First());
                logs = db.attendanceLog_Backups.ToList()
                    .Select(a =>
                    {
                        users.TryGetValue(a.DeviceID, out var u);
                        return new Log_Backups_View()
                        {
                            LogId = a.LogId,
                            DeviceID = a.DeviceID,
                            Entry_Date = a.Entry_Date,
                            Entry_Time = a.Entry_Time,
                            Backup_Reason = a.Backup_Reason,
                            ID = u?.ID ?? string.Empty,
                            Name = u?.Name ?? "(not on this PC)",
                            Is_Student = u?.Is_Student ?? false
                        };
                    })
                    .OrderByDescending(v => v.dtEntry_Date)
                    .ThenBy(v => v.DeviceID)
                    .ToList();
            }

            return logs;
        }
        public List<LeaveView> Get_Leave()
        {
            using (var db = new ModelContext())
            {
                var logs = from l in db.user_Leave_Records
                           join u in db.Users
                           on l.DeviceID equals u.DeviceID
                           select new LeaveView()
                           {
                               ID = u.ID,
                               Name = u.Name,
                               LeaveDate = l.LeaveDate
                           };

                return logs.ToList();
            }
        }

        public List<UserFP_View> Get_AllUserFP()
        {
            var imageLink = institution?.Image_Link;
            using (var db = new ModelContext())
            {
                var userFp = (from f in db.user_FingerPrints
                             join u in db.Users
                             on f.DeviceID equals u.DeviceID
                             group u by u into g
                             select new
                             {
                                 User = g.Key,
                                 FingerCount = g.Count()
                             }).ToList();

                return userFp.Select(x => new UserFP_View
                {
                    DeviceID = x.User.DeviceID,
                    ID = x.User.ID,
                    Name = x.User.Name,
                    Designation = x.User.Designation,
                    ImgLink = UserPhotoHelper.ResolvePhotoUri(imageLink, x.User.ID),
                    Is_Student = x.User.Is_Student,
                    FingerCount = x.FingerCount
                }).ToList();
            }
        }

        public Finger Get_UserFP(int DeviceID)
        {
            var fingers = new Finger();

            using (var db = new ModelContext())
            {
                var Finger_Indexs = db.user_FingerPrints.Where(f => f.DeviceID == DeviceID).Select(f => f.Finger_Index).ToList();

                foreach (var item in Finger_Indexs)
                {
                    if (item == 3)
                    {
                        fingers.LeftIndex = Brushes.GreenYellow;
                    }
                    else if (item == 4)
                    {
                        fingers.LeftThamb = Brushes.GreenYellow;
                    }
                    else if (item == 5)
                    {
                        fingers.RightIndex = Brushes.GreenYellow;
                    }
                    else if (item == 6)
                    {
                        fingers.RightThamb = Brushes.GreenYellow;
                    }
                }




            }
            return fingers;
        }
        public void Delete_UserFP(int DeviceID, int Index)
        {
            using (var db = new ModelContext())
            {
                var finger = db.user_FingerPrints.Where(f => f.DeviceID == DeviceID && f.Finger_Index == Index).ToList();
                db.user_FingerPrints.RemoveRange(finger);
                db.SaveChanges();
            }
        }

        public async Task AddNotifications(IEnumerable<DataUpdateList> notifications)
        {
            using (var db = new ModelContext())
            {
                db.dataUpdateLists.AddRange(notifications);
                await db.SaveChangesAsync();
            }
        }
        public List<ErrorData_View> GetServerNotifications()
        {
            using (var db = new ModelContext())
            {
                var Errors = from d in db.dataUpdateLists
                             select new ErrorData_View()
                             {
                                 id = d.DateUpdateID,
                                 ErrorType = d.UpdateType,
                                 ErrorDescription = d.UpdateDescription,
                                 ErrorDate = d.UpdateDate
                             };

                return Errors.OrderByDescending(a => a.id).ToList();
            }
        }
        public void DeleteNotifications()
        {
            using (var db = new ModelContext())
            {
                db.dataUpdateLists.Clear();
                db.SaveChanges();
            }
        }
        public void Delete_Log_Backup(DateTime fdate, DateTime tdate, List<int> DeviceIDs)
        {
            using (var db = new ModelContext())
            {
                var logs = db.attendanceLog_Backups.ToList().Where(a =>
                    AttendanceDateHelper.TryParse(a.Entry_Date, out var entryDate) &&
                    entryDate >= fdate.Date &&
                    entryDate <= tdate.Date &&
                    (DeviceIDs == null || !DeviceIDs.Any() || DeviceIDs.Contains(a.DeviceID)));

                db.attendanceLog_Backups.RemoveRange(logs);
                db.SaveChanges();
            }
        }

        public void RecalculateTodayEntryStatusesFromSchedules()
        {
            var today = GetAttendanceDateString();
            using (var db = new ModelContext())
            {
                var schedules = db.attendance_Schedule_Days.ToList();
                var changed = false;
                foreach (var row in db.attendance_Records.ToList())
                {
                    if (!IsSameAttendanceDate(row.AttendanceDate, today))
                        continue;
                    if (row.Is_OUT ||
                        string.Equals(row.AttendanceStatus, "Leave", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(row.AttendanceStatus, "Abs", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (ScheduleRoutingHelper.IsPlaceholderEntryTime(row.EntryTime))
                        continue;
                    if (!ScheduleTimeHelper.TryParse(row.EntryTime, out var time))
                        continue;

                    var schedule = schedules
                        .Where(s => s.ScheduleID == row.ScheduleID)
                        .OrderByDescending(s => s.Is_OnDay)
                        .FirstOrDefault();
                    if (schedule == null || !TryGetScheduleTimes(schedule, out var start, out var late, out var end))
                        continue;

                    var newStatus = ScheduleRoutingHelper.ClassifyEntryStatus(time, start, late, end);
                    if (!string.Equals(newStatus, row.AttendanceStatus, StringComparison.OrdinalIgnoreCase))
                    {
                        row.AttendanceStatus = newStatus;
                        row.Is_Sent = false;
                        row.Is_Updated = false;
                        changed = true;
                    }
                }
                if (changed)
                    db.SaveChanges();
            }
            InvalidateScheduleCache();
        }

        /// <summary>
        /// Removes a Device Data backup only when its punch is already inside an attendance row that the
        /// website confirmed (Is_Sent + Is_Updated), or when it is older than
        /// <see cref="UnappliedBackupRetentionDays"/>. Unapplied punches ("Not Current Data", "No active
        /// schedule", ...) are never dropped just because the person has some other attendance that day.
        /// </summary>
        public int CleanupSyncedLogBackups()
        {
            using (var db = new ModelContext())
            {
                var backups = db.attendanceLog_Backups.ToList();
                var logs = db.attendance_Records.ToList();
                var remove = new List<AttendanceLog_Backup>();

                foreach (var b in backups)
                {
                    // Keep every unapplied backup (full device history). Drop only after website confirm.
                    if (IsBackupReflectedInRecord(b, logs, requireSynced: true))
                        remove.Add(b);
                }

                if (remove.Count == 0)
                    return 0;

                db.attendanceLog_Backups.RemoveRange(remove);
                db.SaveChanges();
                return remove.Count;
            }
        }

        /// <summary>
        /// True when the backup's punch is covered by a local attendance row of the same device and date:
        /// it lies between the row's entry (minus the duplicate window) and its last punch (exit, or entry)
        /// plus the duplicate window. Punches the handler ignored as duplicates or superseded exits count
        /// as covered; a punch in a gap outside every row does not.
        /// </summary>
        internal static bool IsBackupReflectedInRecord(
            AttendanceLog_Backup backup,
            IEnumerable<Attendance_Record> records,
            bool requireSynced)
        {
            if (backup == null || records == null || !ScheduleTimeHelper.TryParse(backup.Entry_Time, out var punch))
                return false;

            punch = new TimeSpan(punch.Hours, punch.Minutes, 0);
            var window = TimeSpan.FromMinutes(DuplicatePunchMinutes);

            foreach (var a in records)
            {
                if (a == null || a.DeviceID != backup.DeviceID)
                    continue;
                if (!AttendanceDateHelper.DatesMatch(a.AttendanceDate, backup.Entry_Date))
                    continue;
                if (requireSynced && !IsFullySynced(a))
                    continue;
                if (ScheduleRoutingHelper.IsPlaceholderEntryTime(a.EntryTime) ||
                    !ScheduleTimeHelper.TryParse(a.EntryTime, out var entry))
                    continue;

                entry = new TimeSpan(entry.Hours, entry.Minutes, 0);
                var last = entry;
                if (a.Is_OUT && ScheduleTimeHelper.TryParse(a.ExitTime, out var exit))
                {
                    exit = new TimeSpan(exit.Hours, exit.Minutes, 0);
                    if (exit > last)
                        last = exit;
                }

                if (punch >= entry - window && punch <= last + window)
                    return true;
            }

            return false;
        }

        public void Abs_Insert(List<int> scheduleIDs, string date, Institution ins)
        {
            if (scheduleIDs == null || !scheduleIDs.Any())
                return;

            if (string.IsNullOrWhiteSpace(date))
                date = GetAttendanceDateString();

            var scheduleUsers = new List<User_Schedule>();

            if (ins.Is_Employee_Attendance_Enable && ins.Is_Student_Attendance_Enable)
                scheduleUsers = User_Schedules.Where(u => scheduleIDs.Contains(u.ScheduleID)).ToList();
            else if (ins.Is_Employee_Attendance_Enable)
                scheduleUsers = User_Schedules.Where(u => scheduleIDs.Contains(u.ScheduleID) && !u.Is_Student).ToList();
            else if (ins.Is_Student_Attendance_Enable)
                scheduleUsers = User_Schedules.Where(u => scheduleIDs.Contains(u.ScheduleID) && u.Is_Student).ToList();

            using (var db = new ModelContext())
            {
                // Same user set that can actually be uploaded: StudentLog_Post / EmpLog_Post join User_Info,
                // so an Abs row for a DeviceID that is not on this PC would stay pending forever.
                var localDeviceIds = db.Users.Select(u => u.DeviceID).ToList().ToHashSet();
                scheduleUsers = scheduleUsers
                    .Where(u => localDeviceIds.Contains(u.DeviceID))
                    .GroupBy(u => new { u.DeviceID, u.ScheduleID })
                    .Select(g => g.First())
                    .ToList();

                var logs = db.attendance_Records.ToList();
                var attRecords = new List<Attendance_Record>();
                var completedScheduleIds = new List<int>();

                // People on leave today get no Abs (LeaveDataHandling writes Leave rows with ScheduleID 0, so the per-schedule
                // "has a row" check below never saw them). A schedule whose users are all on leave counts as complete.
                var leaveIds = AbsentRules.LeaveDeviceIds(db.user_Leave_Records.ToList(), logs, date);
                var leaveOnlySchedules = new HashSet<int>();
                if (leaveIds.Count > 0)
                {
                    leaveOnlySchedules = new HashSet<int>(scheduleUsers
                        .GroupBy(u => u.ScheduleID)
                        .Where(g => g.All(u => leaveIds.Contains(u.DeviceID)))
                        .Select(g => g.Key));
                    scheduleUsers = scheduleUsers.Where(u => !leaveIds.Contains(u.DeviceID)).ToList();
                }

                // Users whose punch for today is still held (holiday flag / schedule / assignment not synced
                // yet) must not be marked absent meanwhile; their row is created when the punch resolves.
                var heldToday = AttendanceDateHelper.TryParse(date, out var absDate)
                    ? TodayPendingQueue.GetForDate(absDate)
                        .Where(p => (p.Reason ?? string.Empty).IndexOf("Exit punch outside", StringComparison.OrdinalIgnoreCase) < 0)
                        .ToList()
                    : new List<TodayPendingPunch>();
                var schedulesById = db.attendance_Schedule_Days.ToList();

                bool HasHeldEntry(User_Schedule us)
                {
                    var held = heldToday.Where(p => p.DeviceID == us.DeviceID).ToList();
                    if (!held.Any())
                        return false;
                    var sch = schedulesById.Where(s => s.ScheduleID == us.ScheduleID)
                        .OrderByDescending(s => s.Is_OnDay).FirstOrDefault();
                    if (sch == null || !TryGetScheduleTimes(sch, out _, out _, out var end))
                        return true;
                    return held.Any(p => p.PunchDateTime.TimeOfDay <= end);
                }

                // Only schedules that are on-day for this date (an off-day row never creates Abs).
                foreach (var scheduleId in AbsentRules.OnDayOnly(scheduleIDs, db.attendance_Schedule_Days.ToList(), date))
                {
                    var usersForSchedule = scheduleUsers.Where(u => u.ScheduleID == scheduleId).ToList();
                    if (!usersForSchedule.Any())
                    {
                        if (leaveOnlySchedules.Contains(scheduleId))
                            completedScheduleIds.Add(scheduleId);
                        continue;
                    }

                    var missing = usersForSchedule
                        .Where(us => !logs.Any(a =>
                            a.DeviceID == us.DeviceID &&
                            a.ScheduleID == us.ScheduleID &&
                            AttendanceDateHelper.DatesMatch(a.AttendanceDate, date)))
                        .Where(us => !HasHeldEntry(us))
                        .ToList();

                    attRecords.AddRange(missing.Select(us => new Attendance_Record
                    {
                        AttendanceDate = date,
                        DeviceID = us.DeviceID,
                        ScheduleID = us.ScheduleID,
                        AttendanceStatus = "Abs",
                        Is_Sent = false,
                        Is_Updated = false
                    }));

                    var allHaveRow = usersForSchedule.All(us =>
                        logs.Any(a =>
                            a.DeviceID == us.DeviceID &&
                            a.ScheduleID == us.ScheduleID &&
                            AttendanceDateHelper.DatesMatch(a.AttendanceDate, date))
                        || missing.Any(m => m.DeviceID == us.DeviceID && m.ScheduleID == us.ScheduleID));
                    if (allHaveRow)
                        completedScheduleIds.Add(scheduleId);
                }

                if (completedScheduleIds.Any())
                {
                    var schs = db.attendance_Schedule_Days
                        .Where(s => completedScheduleIds.Contains(s.ScheduleID))
                        .ToList();
                    schs.ForEach(s => s.Is_Abs_Count = true);
                }

                if (attRecords.Any())
                    db.attendance_Records.AddRange(attRecords);

                db.SaveChanges();

                if (completedScheduleIds.Any())
                    InvalidateScheduleCache(); // the Is_Abs_Count flags just written must be seen by the next due-schedule check
            }
        }

        public bool IsUserExist()
        {
            using (var db = new ModelContext())
            {
                return db.Users.Any();
            }
        }

        public bool IsDeviceExist()
        {
            using (var db = new ModelContext())
            {
                return db.Devices.Any();
            }
        }

        public async Task InstitutionUpdate(Institution data)
        {
            if (data == null)
                return;

            var currentDateTime = data.Current_Datetime;

            using (var db = new ModelContext())
            {
                var existing = data.Id > 0
                    ? await db.Institutions.FindAsync(data.Id)
                    : null;

                if (existing == null)
                    existing = await db.Institutions.FirstOrDefaultAsync();

                if (existing == null)
                {
                    data.Id = 0;
                    db.Institutions.Add(data);
                }
                else
                {
                    data.Id = existing.Id;
                    db.Entry(existing).CurrentValues.SetValues(data);
                    data = existing;
                }

                await db.SaveChangesAsync();
            }

            institution = data;
            if (currentDateTime != default(DateTime))
                institution.Current_Datetime = currentDateTime;
        }

        public async Task LeaveDataHandling(List<User_Leave_Record> data)
        {
            using (var db = new ModelContext())
            {

                //For deleting all previous data
                db.user_Leave_Records.Clear();

                foreach (var item in data)
                {
                    // Insert attendance records if new record
                    if (!db.attendance_Records.Any(a =>
                        a.AttendanceDate == item.LeaveDate && a.DeviceID == item.DeviceID))
                    {
                        var attRecord = new Attendance_Record
                        {
                            AttendanceDate = item.LeaveDate,
                            DeviceID = item.DeviceID,
                            ScheduleID = 0,
                            AttendanceStatus = "Leave"
                        };

                        db.attendance_Records.Add(attRecord);
                    }

                    db.user_Leave_Records.Add(item);
                }

                await db.SaveChangesAsync();
            }
        }

        /// <summary>
        /// Replaces local schedule-day rows (main-branch behaviour).
        /// Returns true when a local user is assigned to a schedule not present in the download.
        /// </summary>
        public async Task<bool> ScheduleDataHandling(List<Attendance_Schedule_Day> data)
        {
            if (data == null || !data.Any())
                return false;

            SqliteMultiScheduleMigration.EnsureApplied();

            foreach (var item in data)
            {
                item.StartTime = ScheduleTimeHelper.NormalizeForStorage(item.StartTime);
                item.LateEntryTime = ScheduleTimeHelper.NormalizeForStorage(item.LateEntryTime);
                item.EndTime = ScheduleTimeHelper.NormalizeForStorage(item.EndTime);
                if (string.IsNullOrWhiteSpace(item.ScheduleName))
                    item.ScheduleName = $"Schedule {item.ScheduleID}";
            }

            using (var db = new ModelContext())
            using (var tx = db.Database.BeginTransaction())
            {
                try
                {
                    db.attendance_Schedule_Days.Clear();

                    foreach (var item in data)
                        db.attendance_Schedule_Days.Add(item);

                    await db.SaveChangesAsync();
                    tx.Commit();
                }
                catch
                {
                    tx.Rollback();
                    throw;
                }
            }

            InvalidateScheduleCache();

            var scheduleIds = data.Select(s => s.ScheduleID).Distinct().ToArray();

            using (var db = new ModelContext())
            {
                var legacyUserMismatch = await db.Users.AnyAsync(u =>
                    u.ScheduleID > 0 && !scheduleIds.Contains(u.ScheduleID));

                if (legacyUserMismatch)
                    return true;

                if (db.User_Schedules.Any())
                {
                    return await db.User_Schedules.AnyAsync(us =>
                        us.ScheduleID > 0 && !scheduleIds.Contains(us.ScheduleID));
                }
            }

            return false;
        }

        public async Task UserScheduleDataHandling(List<User_Schedule> data, bool fromServer = false)
        {
            using (var db = new ModelContext())
            {
                if (data != null && data.Any())
                {
                    await db.Database.ExecuteSqlCommandAsync("DELETE FROM User_Schedule");

                    foreach (var item in data.Where(d => d.DeviceID > 0 && d.ScheduleID > 0))
                    {
                        if (fromServer)
                        {
                            db.User_Schedules.Add(new User_Schedule
                            {
                                DeviceID = item.DeviceID,
                                ScheduleID = item.ScheduleID,
                                Is_Student = item.Is_Student
                            });
                            continue;
                        }

                        var user = db.Users.FirstOrDefault(u => u.DeviceID == item.DeviceID);
                        if (user == null)
                            continue;

                        item.Is_Student = user.Is_Student;
                        db.User_Schedules.Add(item);
                    }

                    if (fromServer)
                        ResetAbsCountForIncompleteSchedules(db, data.Select(d => d.ScheduleID));
                }
                else if (!db.User_Schedules.Any())
                {
                    EnsureUserScheduleSeeded();
                }

                await db.SaveChangesAsync();
                User_Schedules = db.User_Schedules.ToList();
                ApplyStudentFlagsFromUserSchedules(db);
                await db.SaveChangesAsync();
                Users = db.Users.ToList();
                RebuildUserViewCache();
            }
        }

        private void ResetAbsCountForIncompleteSchedules(ModelContext db, IEnumerable<int> scheduleIds)
        {
            var today = GetAttendanceDateString();
            var logs = db.attendance_Records.ToList();

            foreach (var scheduleId in scheduleIds.Distinct())
            {
                var assigned = db.User_Schedules.Where(u => u.ScheduleID == scheduleId).ToList();
                if (!assigned.Any())
                    continue;

                var allMarked = assigned.All(us => logs.Any(a =>
                    a.DeviceID == us.DeviceID &&
                    a.ScheduleID == us.ScheduleID &&
                    DatesMatch(a.AttendanceDate, today)));

                if (allMarked)
                    continue;

                foreach (var row in db.attendance_Schedule_Days.Where(s => s.ScheduleID == scheduleId))
                    row.Is_Abs_Count = false;
            }

            InvalidateScheduleCache();
        }

        private static bool DatesMatch(string left, string right)
        {
            return AttendanceDateHelper.DatesMatch(left, right);
        }

        private static void ApplyStudentFlagsFromUserSchedules(ModelContext db)
        {
            var studentScheduleDeviceIds = new HashSet<int>(
                db.User_Schedules.Where(s => s.Is_Student).Select(s => s.DeviceID));

            var employeeScheduleDeviceIds = new HashSet<int>(
                db.User_Schedules.Where(s => !s.Is_Student).Select(s => s.DeviceID));

            foreach (var user in db.Users)
            {
                var designatedStudent = string.Equals(user.Designation, "Student", StringComparison.OrdinalIgnoreCase);

                if (studentScheduleDeviceIds.Contains(user.DeviceID) || designatedStudent)
                    user.Is_Student = true;
                else if (employeeScheduleDeviceIds.Contains(user.DeviceID))
                    user.Is_Student = false;
                else
                    user.Is_Student = designatedStudent;
            }

            SeedMissingUserScheduleFallback(db);
        }

        /// <summary>
        /// Only back-fill User_Schedule when a user has none (legacy Users.ScheduleID).
        /// Never assign every schedule to every student.
        /// </summary>
        private static void SeedMissingUserScheduleFallback(ModelContext db)
        {
            var devicesWithAssignments = db.User_Schedules
                .Select(us => us.DeviceID)
                .Distinct()
                .ToHashSet();

            foreach (var user in db.Users.Where(u => u.ScheduleID > 0))
            {
                if (devicesWithAssignments.Contains(user.DeviceID))
                    continue;

                db.User_Schedules.Add(new User_Schedule
                {
                    DeviceID = user.DeviceID,
                    ScheduleID = user.ScheduleID,
                    Is_Student = user.Is_Student
                });
            }
        }

        public List<User_FingerPrint> FingerPrintData()
        {
            var fpList = new List<User_FingerPrint>();
            using (var db = new ModelContext())
            {
                fpList = db.user_FingerPrints.ToList();
            }
            return fpList;
        }

        public async Task ResetApp()
        {
            using (var db = new ModelContext())
            {
                db.attendanceLog_Backups.Clear();
                db.attendance_Records.Clear();
                db.attendance_Schedule_Days.Clear();
                db.user_Leave_Records.Clear();
                db.dataUpdateLists.Clear();
                db.user_FingerPrints.Clear();
                db.Devices.Clear();
                db.Users.Clear();
                db.Institutions.Clear();

                if (db.User_Schedules.Any())
                    await db.Database.ExecuteSqlCommandAsync("DELETE FROM User_Schedule");

                await db.SaveChangesAsync();
            }

            institution = null;
            Users = new List<User>();
            User_Schedules = new List<User_Schedule>();
        }
    }

    public enum Error_Type
    {
        NoError,
        DeviceInfoPage,
        UserInfoPage,
        SchedulePage,
    }
    public class Setting_Error
    {
        public Error_Type Type { get; set; }
        public string Message { get; set; }
    }
    public class Finger
    {
        public SolidColorBrush LeftIndex { get; set; } = Brushes.White;
        public SolidColorBrush LeftThamb { get; set; } = Brushes.White;
        public SolidColorBrush RightIndex { get; set; } = Brushes.White;
        public SolidColorBrush RightThamb { get; set; } = Brushes.White;

    }
}
