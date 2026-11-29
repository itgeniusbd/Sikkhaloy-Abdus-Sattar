using AttendanceDevice.Model;
using AttendanceDevice.ViewModel;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace AttendanceDevice.Config_Class
{
    public static class Machine
    {
        public static readonly int Number = 1;

        public sealed class SaveLogsResult
        {
            public int TodayApplied { get; set; }
            public int TodayHeld { get; set; }
            public int PastApplied { get; set; }
            public int PastBackedUp { get; set; }
        }

        // One writer at a time for queue re-processing (display cycle, 2-minute retry, Sync Record).
        private static readonly System.Threading.SemaphoreSlim ReprocessLock = new System.Threading.SemaphoreSlim(1, 1);

        /// <summary>
        /// Apply device punches as local attendance.
        /// Rule (v4.0.94): TODAY's punches never go to Device Data backup. A today punch that cannot be
        /// applied yet (user not on PC, no active schedule, holiday / disabled flags, invalid schedule, exit
        /// outside window) is held in <see cref="TodayPendingQueue"/> and retried every cycle; only past-date
        /// punches are written to Device Data.
        /// </summary>
        public static async Task<SaveLogsResult> SaveLogsOrAttendanceInPc(
            List<LogView> prevLog,
            List<LogView> todayLog,
            Institution institution,
            Device device,
            bool useSessionLedger = true,
            bool applyAllDates = false)
        {
            var DuplicatePunchCountableMin = 10;
            var outcome = new SaveLogsResult();
            prevLog = prevLog ?? new List<LogView>();
            todayLog = todayLog ?? new List<LogView>();

            LocalData.Instance.EnsureScheduleDataForPunch();
            await LocalData.Instance.EnsureScheduleBootstrapFromNetworkIfStaleAsync();

            var todayString = LocalData.Instance.GetAttendanceDateString();
            var todayDate = LocalData.Instance.GetAttendanceDate().Date;

            using (var db = new ModelContext())
            {
                var existingBackups = db.attendanceLog_Backups.ToList();
                var localDeviceIds = new HashSet<int>(db.Users.Select(u => u.DeviceID).ToList());

                // Today = attendance date; anything dated today that arrived in prevLog is treated as today.
                var todayFromPrev = prevLog.Where(l => l.EntryDateTime.Date == todayDate).ToList();
                if (todayFromPrev.Any())
                {
                    prevLog = prevLog.Except(todayFromPrev).ToList();
                    todayLog = todayLog.Concat(todayFromPrev).ToList();
                }

                void Hold(LogView l, string reason)
                {
                    TodayPendingQueue.AddOrUpdate(l.DeviceId, l.EntryDateTime, reason);
                    outcome.TodayHeld++;
                }

                void BackupPast(LogView l, string entryTime, string entryDay, string reason)
                {
                    if (AddBackupIfMissing(db, existingBackups, l.DeviceId, l.EntryDate, entryTime, entryDay, reason))
                        outcome.PastBackedUp++;
                }

                // Live path: only the auto-push window is applied as attendance; older punches stay in Device
                // Data. Sync Record (applyAllDates): every known user's past punch is applied to its own date.
                var recoverablePrev = new List<LogView>();
                foreach (var a in prevLog.OrderBy(l => l.EntryDateTime))
                {
                    var knownUser = localDeviceIds.Contains(a.DeviceId);
                    var isPast = a.EntryDateTime.Date < todayDate;
                    var inWindow = LocalData.Instance.IsInRecoveryWindow(a.EntryDateTime.Date);
                    var isRecoverable = institution.Is_Device_Attendance_Enable &&
                                        knownUser &&
                                        isPast &&
                                        (applyAllDates || inWindow);
                    if (isRecoverable)
                    {
                        recoverablePrev.Add(a);
                        continue;
                    }

                    BackupPast(a, a.EntryTime.ToString(), a.EntryDay,
                        knownUser ? "Not Current Data" : TodayPendingQueue.ReasonUserNotOnPc);
                }

                if (!institution.Is_Device_Attendance_Enable)
                {
                    foreach (var a in todayLog)
                    {
                        if (useSessionLedger && !PunchLedger.TryClaim(a.DeviceId, a.EntryDateTime)) continue;
                        Hold(a, "Device Attendance Disable");
                    }
                }
                else
                {
                    foreach (var log in recoverablePrev.Concat(todayLog.OrderBy(l => l.EntryDateTime)))
                    {
                        var dt = log.EntryDateTime;
                        var time = log.EntryTime;

                        var isToday = AttendanceDateHelper.DatesMatch(log.EntryDate, todayString);
                        if (!isToday && !recoverablePrev.Contains(log)) continue;

                        // Same physical punch already processed this session (realtime or earlier import).
                        if (useSessionLedger && !PunchLedger.TryClaim(log.DeviceId, dt)) continue;

                        var user = await db.Users.FirstOrDefaultAsync(u => u.DeviceID == log.DeviceId);
                        if (user == null)
                        {
                            // Was a silent drop: keep it until the user list syncs (today) or as old data.
                            if (isToday)
                                Hold(log, TodayPendingQueue.ReasonUserNotOnPc);
                            else
                                BackupPast(log, dt.ToShortTimeString(), dt.ToString("dddd"), TodayPendingQueue.ReasonUserNotOnPc);
                            continue;
                        }

                        var activeSchedule = LocalData.Instance.ResolveScheduleForPunch(log.DeviceId, dt);

                        var isStuDisable = user.Is_Student && !institution.Is_Student_Attendance_Enable;
                        var isEmpDisable = !user.Is_Student && !institution.Is_Employee_Attendance_Enable;

                        string notApplied = null;
                        if (activeSchedule == null)
                            notApplied = "No active schedule for this time";
                        else if (isStuDisable)
                            notApplied = "Student Attendance Disable";
                        else if (isEmpDisable)
                            notApplied = "Employee Attendance Disable";
                        //Holiday attendance disable (today's flag only; a past day's holiday is not known on the PC)
                        else if (isToday && institution.Is_Today_Holiday && !institution.Holiday_NotActive)
                            notApplied = "Holiday attendance disable";
                        // A previous day is applied only to a schedule that was ON for that weekday.
                        else if (!isToday &&
                                 !(activeSchedule.Is_OnDay && ScheduleDayHelper.IsSameDay(activeSchedule.Day, dt)))
                            notApplied = "Not Current Data (schedule off that day)";

                        if (notApplied != null)
                        {
                            if (isToday)
                                Hold(log, notApplied);
                            else
                                BackupPast(log, dt.ToShortTimeString(), dt.ToString("dddd"), notApplied);
                            continue;
                        }

                        // Insert or Update Attendance Records
                        var deviceRecords = await db.attendance_Records
                            .Where(a => a.DeviceID == log.DeviceId)
                            .ToListAsync();
                        var todayDeviceRecords = deviceRecords
                            .Where(a => AttendanceDateHelper.DatesMatch(a.AttendanceDate, log.EntryDate))
                            .ToList();
                        var attRecord = todayDeviceRecords.FirstOrDefault(a => a.ScheduleID == activeSchedule.ScheduleID);
                        if (!LocalData.TryGetScheduleTimes(activeSchedule, out var sStartTime, out var sLateTime, out var sEndTime))
                        {
                            if (isToday)
                                Hold(log, "Invalid schedule time on PC");
                            else
                                BackupPast(log, dt.ToShortTimeString(), dt.ToString("dddd"), "Invalid schedule time on PC");
                            continue;
                        }

                        // A punch that already closed/opened another schedule must never also open this one.
                        var opensEntry = attRecord == null || ScheduleRoutingHelper.ShouldApplyAsFirstEntry(
                            attRecord.AttendanceStatus, attRecord.EntryTime, attRecord.Is_OUT);
                        if (opensEntry && ScheduleRoutingHelper.IsPunchAlreadyAppliedToOtherSchedule(
                                todayDeviceRecords, activeSchedule.ScheduleID, time))
                        {
                            StartupLogger.LogStage($"log punch ignored (already applied to another schedule): device {log.DeviceId} at {dt:HH:mm:ss}, target schedule {activeSchedule.ScheduleID}");
                            if (isToday) TodayPendingQueue.Resolve(log.DeviceId, dt);
                            continue;
                        }

                        if (attRecord == null)
                        {
                            attRecord = new Attendance_Record
                            {
                                AttendanceDate = log.EntryDate,
                                DeviceID = log.DeviceId,
                                ScheduleID = activeSchedule.ScheduleID,
                                EntryTime = time.ToString()
                            };

                            if (time > sEndTime)
                            {
                                //Enroll after end time (as first enroll)
                                attRecord.AttendanceStatus = "Late Abs";
                            }
                            else
                            {
                                attRecord.AttendanceStatus = ScheduleRoutingHelper.ClassifyEntryStatus(
                                    time, sStartTime, sLateTime, sEndTime);

                            }
                            attRecord.Is_Sent = false;
                            attRecord.Is_Updated = false;
                            db.attendance_Records.Add(attRecord);
                            db.Entry(attRecord).State = EntityState.Added;
                        }
                        else
                        {
                            var isDuplicatePunch = false;
                            var hasNoEntryYet = ScheduleRoutingHelper.ShouldApplyAsFirstEntry(
                                attRecord.AttendanceStatus, attRecord.EntryTime, attRecord.Is_OUT);

                            if (!hasNoEntryYet)
                            {
                                if (attRecord.Is_OUT)
                                {
                                    if (TimeSpan.TryParse(attRecord.ExitTime, out var previousOutTime))
                                    {
                                        isDuplicatePunch = previousOutTime.TotalMinutes + DuplicatePunchCountableMin > time.TotalMinutes;
                                    }
                                }
                                else if (ScheduleTimeHelper.TryParse(attRecord.EntryTime, out var previousTime))
                                {
                                    isDuplicatePunch = previousTime.TotalMinutes + DuplicatePunchCountableMin > time.TotalMinutes;
                                }
                            }

                            if (!hasNoEntryYet && isDuplicatePunch)
                            {
                                StartupLogger.LogStage($"log punch ignored (duplicate within {DuplicatePunchCountableMin} min): device {log.DeviceId} at {dt:HH:mm:ss}, schedule {activeSchedule.ScheduleID}");
                            }

                            if (hasNoEntryYet || !isDuplicatePunch)
                            {
                                if (hasNoEntryYet)
                                {
                                    attRecord.EntryTime = time.ToString();

                                    attRecord.AttendanceStatus = ScheduleRoutingHelper.ClassifyEntryStatus(
                                time, sStartTime, sLateTime, sEndTime);

                                    attRecord.Is_Sent = false;
                                    attRecord.Is_Updated = false;
                                }
                                else if (attRecord.AttendanceStatus == "Leave")
                                {
                                    // no insert
                                }
                                else
                                {
                                    // Check the window BEFORE touching the tracked row (it used to set ExitStatus
                                    // and then skip, and the final SaveChanges persisted the half-change).
                                    if (!ScheduleRoutingHelper.CanMarkExit(
                                            time,
                                            sStartTime,
                                            sEndTime,
                                            activeSchedule.StartTime,
                                            attRecord.EntryTime))
                                    {
                                        if (isToday)
                                            Hold(log, "Exit punch outside schedule window");
                                        else
                                            BackupPast(log, dt.ToShortTimeString(), dt.ToString("dddd"), "Exit punch outside schedule window");
                                        continue;
                                    }

                                    if (time > sLateTime && time < sEndTime)
                                    {
                                        attRecord.ExitStatus = "Early Leave";
                                    }
                                    else if (time > sEndTime)
                                    {
                                        attRecord.ExitStatus = "Out";
                                    }

                                    attRecord.Is_Updated = false;
                                    attRecord.ExitTime = time.ToString();
                                    attRecord.Is_OUT = true;
                                }

                                db.Entry(attRecord).State = EntityState.Modified;
                            }
                        }

                        // Persist before the next punch: ResolveScheduleForPunch reads committed rows.
                        await db.SaveChangesAsync();

                        if (isToday)
                        {
                            TodayPendingQueue.Resolve(log.DeviceId, dt);
                            outcome.TodayApplied++;
                        }
                        else
                        {
                            outcome.PastApplied++;
                        }
                    }

                    await db.SaveChangesAsync();
                }

                // Backups added for past dates (AddBackupIfMissing only stages them).
                await db.SaveChangesAsync();

                //Device last update time record
                var allLogs = prevLog.Concat(todayLog).ToList();
                var maxDateTime = DateTime.Now;

                if (allLogs.Count > 0)
                {
                    maxDateTime = allLogs.Max(l => l.EntryDateTime).AddSeconds(1);
                }

                if (device != null)
                {
                    device.Last_Down_Log_Time = maxDateTime.ToString("yyyy-MM-dd HH:mm:ss");

                    db.Devices.Add(device);
                    db.Entry(device).State = EntityState.Modified;

                    await db.SaveChangesAsync();
                }
            }

            return outcome;
        }

        /// <summary>Stages a past-date backup unless the same DeviceID + date + minute exists (any reason).</summary>
        private static bool AddBackupIfMissing(
            ModelContext db,
            List<AttendanceLog_Backup> existingBackups,
            int deviceId,
            string entryDate,
            string entryTime,
            string entryDay,
            string reason)
        {
            if (!ScheduleTimeHelper.TryParse(entryTime, out var time))
                return false;

            if (DeviceDataCleanup.BackupExistsForMinute(existingBackups, deviceId, entryDate, time))
                return false;

            var backup = new AttendanceLog_Backup
            {
                DeviceID = deviceId,
                Entry_Date = entryDate,
                Entry_Time = entryTime,
                Entry_Day = entryDay,
                Backup_Reason = reason
            };
            existingBackups.Add(backup);
            db.attendanceLog_Backups.Add(backup);
            return true;
        }

        /// <summary>
        /// Re-process today's held punches (after schedule / assignment / user / school-status refresh).
        /// Non-blocking: returns -1 when another re-process is already running.
        /// </summary>
        public static async Task<int> ProcessTodayPendingAsync(Institution institution)
        {
            if (institution == null)
                return 0;
            if (!await ReprocessLock.WaitAsync(0))
                return -1;
            try
            {
                var today = LocalData.Instance.GetAttendanceDate().Date;
                TodayPendingQueue.MovePastDaysToBackup(today);

                var held = TodayPendingQueue.GetForDate(today);
                if (!held.Any())
                    return 0;

                var logs = held.Select(TodayPendingQueue.ToLogView).OrderBy(l => l.EntryDateTime).ToList();
                var r = await SaveLogsOrAttendanceInPc(new List<LogView>(), logs, institution, null, useSessionLedger: false);
                if (r.TodayApplied > 0)
                    StartupLogger.LogStage($"today-pending: applied {r.TodayApplied}, still held {TodayPendingQueue.CountForDate(today)}");
                return r.TodayApplied;
            }
            finally
            {
                ReprocessLock.Release();
            }
        }

        internal sealed class BackupReplayResult
        {
            public int Applied { get; set; }
            public int StillWaiting { get; set; }
            public int TodayApplied { get; set; }
            public SortedDictionary<DateTime, int> AppliedByDate { get; } = new SortedDictionary<DateTime, int>();

            public string AppliedByDateText =>
                AppliedByDate.Count == 0
                    ? string.Empty
                    : " (" + string.Join(", ", AppliedByDate.Select(kv => $"{kv.Key:dd-MMM}: {kv.Value}")) + ")";
        }

        /// <summary>
        /// Re-process today's held punches and re-apply past Device Data backups (replayable reasons, last
        /// <see cref="LocalData.AutoPushWindowDays"/> days) as attendance of their own date.
        /// </summary>
        public static async Task<int> ReplayRejectedLogsAsAttendance(
            Institution institution,
            bool refreshSchedulesFromNetwork = true)
        {
            var result = await ReplayBackupLogsAsync(institution, refreshSchedulesFromNetwork);
            return result.Applied + result.TodayApplied;
        }

        internal static async Task<BackupReplayResult> ReplayBackupLogsAsync(
            Institution institution,
            bool refreshSchedulesFromNetwork = true,
            bool allDates = false)
        {
            var result = new BackupReplayResult();
            if (institution == null)
                return result;

            LocalData.Instance.EnsureScheduleDataForPunch();
            if (refreshSchedulesFromNetwork)
                await LocalData.Instance.EnsureScheduleBootstrapAsync(forceNetwork: true);

            // Legacy today backups move to the today queue; duplicates collapse (AutoPurge), then the queue runs.
            DeviceDataCleanup.AutoPurge();
            var todayApplied = await ProcessTodayPendingAsync(institution);
            result.TodayApplied = Math.Max(0, todayApplied);

            var today = LocalData.Instance.GetAttendanceDate().Date;
            var pastLogs = new List<LogView>();
            var candidateIds = new HashSet<int>();
            var alreadyReflected = new HashSet<int>();

            using (var db = new ModelContext())
            {
                var recordsBefore = db.attendance_Records.ToList();
                foreach (var backup in db.attendanceLog_Backups.ToList())
                {
                    if (!AttendanceDateHelper.TryParse(backup.Entry_Date, out var date))
                        continue;
                    if (date.Date >= today)
                        continue; // today's punches live in the today queue, never here
                    if (!allDates && !LocalData.Instance.IsInRecoveryWindow(date))
                        continue;

                    if (!DeviceDataCleanup.IsReplayableReason(backup.Backup_Reason))
                        continue;

                    if (!ScheduleTimeHelper.TryParse(backup.Entry_Time, out var time) ||
                        ScheduleRoutingHelper.IsPlaceholderEntryTime(backup.Entry_Time))
                        continue;

                    candidateIds.Add(backup.LogId);
                    if (LocalData.IsBackupReflectedInRecord(backup, recordsBefore, requireSynced: false))
                        alreadyReflected.Add(backup.LogId);

                    pastLogs.Add(new LogView
                    {
                        DeviceId = backup.DeviceID,
                        EntryTime = time,
                        EntryDate = date.ToString("dd-MMM-yy"),
                        EntryDay = date.ToString("dddd"),
                        EntryDateTime = date.Date.Add(time)
                    });
                }
            }

            if (!candidateIds.Any())
                return result;

            await SaveLogsOrAttendanceInPc(
                pastLogs.OrderBy(l => l.EntryDateTime).ToList(),
                new List<LogView>(),
                institution,
                null,
                useSessionLedger: false,
                applyAllDates: allDates);

            using (var db = new ModelContext())
            {
                var records = db.attendance_Records.ToList();
                var remove = new List<AttendanceLog_Backup>();
                foreach (var backup in db.attendanceLog_Backups.ToList())
                {
                    if (!candidateIds.Contains(backup.LogId))
                        continue;

                    if (!LocalData.IsBackupReflectedInRecord(backup, records, requireSynced: false))
                    {
                        result.StillWaiting++;
                        continue;
                    }

                    // Count only punches this replay newly applied (not ones already inside a row).
                    if (!alreadyReflected.Contains(backup.LogId))
                    {
                        result.Applied++;
                        if (AttendanceDateHelper.TryParse(backup.Entry_Date, out var date))
                        {
                            result.AppliedByDate.TryGetValue(date.Date, out var n);
                            result.AppliedByDate[date.Date] = n + 1;
                        }
                    }

                    // Keep the backup until the row holding this punch is confirmed by the website.
                    if (LocalData.IsBackupReflectedInRecord(backup, records, requireSynced: true))
                        remove.Add(backup);
                }

                if (remove.Any())
                {
                    db.attendanceLog_Backups.RemoveRange(remove);
                    await db.SaveChangesAsync();
                }
            }

            return result;
        }

        public static List<Attendance_view> GetDailyAttendanceRecords(AttType attType)
        {
            var attendanceRecords = new List<Attendance_view>();
            var imageLink = LocalData.Instance.institution?.Image_Link;
            using (var db = new ModelContext())
            {
                var q = from a in db.attendance_Records
                        join u in db.Users
                            on a.DeviceID equals u.DeviceID
                        select new Attendance_view
                        {
                            DeviceID = u.DeviceID,
                            ID = u.ID,
                            Name = u.Name,
                            Designation = u.Designation,
                            AttendanceStatus = a.AttendanceStatus,
                            AttendanceDate = a.AttendanceDate,
                            Is_OUT = a.Is_OUT,
                            Is_Student = u.Is_Student,
                            EntryTime = a.EntryTime,
                            ExitTime = a.ExitTime
                        };

                switch (attType)
                {
                    case AttType.All:
                        attendanceRecords = q.ToList();
                        break;
                    case AttType.AllStudent:
                        attendanceRecords = q.Where(a => a.Is_Student)
                            .ToList();
                        break;
                    case AttType.StudentIn:
                        attendanceRecords = q.Where(a => a.Is_Student && !a.Is_OUT)
                            .ToList();
                        break;
                    case AttType.StudentOut:
                        attendanceRecords = q.Where(a => a.Is_Student && a.Is_OUT)
                            .ToList();
                        break;
                    case AttType.AllEmployee:
                        attendanceRecords = q.Where(a => !a.Is_Student)
                            .ToList();
                        break;
                    case AttType.EmployeeIn:
                        attendanceRecords = q.Where(a => !a.Is_Student && !a.Is_OUT)
                            .ToList();
                        break;
                    case AttType.EmployeeOut:
                        attendanceRecords = q.Where(a => !a.Is_Student && a.Is_OUT)
                            .ToList();
                        break;
                    case AttType.AllIn:
                        attendanceRecords = q.Where(a => a.AttendanceStatus != "Abs" && !a.Is_OUT)
                            .ToList();
                        break;
                    case AttType.AllOut:
                        attendanceRecords = q.Where(a => a.Is_OUT)
                            .ToList();
                        break;
                }
            }


            return attendanceRecords
                .Where(a => AttendanceDateHelper.IsSameDay(a.AttendanceDate, DateTime.Today))
                .OrderByDescending(a => a.EntryTime)
                .ThenBy(a => a.ID)
                .Select(a =>
                {
                    a.ImgLink = UserPhotoHelper.ResolvePhotoUri(imageLink, a.ID);
                    a.EntryTime = ScheduleTimeHelper.FormatDisplayTime(a.EntryTime);
                    a.ExitTime = ScheduleTimeHelper.FormatDisplayTime(a.ExitTime);

                    return a;
                })
                .ToList();
        }
    }
}
