using AttendanceDevice.Model;
using AttendanceDevice.ViewModel;
using RestSharp;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace AttendanceDevice.Config_Class
{
    internal sealed class AttendanceWebsiteSyncResult
    {
        public bool Changed { get; set; }
        public bool Skipped { get; set; }
        public int StudentPosted { get; set; }
        public int StudentUpdated { get; set; }
        public int EmployeePosted { get; set; }
        public int EmployeeUpdated { get; set; }
        public int TodayHeldApplied { get; set; }
        public int ServerRejected { get; set; }
        public string Message { get; set; }
        public List<string> Notes { get; } = new List<string>();

        public int TotalPushed => StudentPosted + StudentUpdated + EmployeePosted + EmployeeUpdated;
    }

    /// <summary>
    /// Sends local attendance (any date) to sikkhaloy.com.
    /// POST inserts new rows; UPDATE overwrites Abs / Late Abs + 12:00 AM placeholders.
    /// Fix 6: a row is marked synced only when the server confirms its RecordID (API 4.0.94+); rows the
    /// server did not confirm stay pending with a visible Sync_Note. Older APIs fall back to DeviceID marking.
    /// </summary>
    internal static class AttendanceWebsiteSync
    {
        // One push at a time: the display timer, the 2-minute retry and the Settings buttons must not upload
        // (and mark) the same rows concurrently.
        private static readonly SemaphoreSlim PushLock = new SemaphoreSlim(1, 1);

        public static async Task<AttendanceWebsiteSyncResult> PushPendingAsync(
            Institution institution,
            Action<string> progress = null)
        {
            await PushLock.WaitAsync();
            try
            {
                return await PushPendingCoreAsync(institution, progress);
            }
            finally
            {
                PushLock.Release();
            }
        }

        /// <summary>
        /// The 2-minute pending retry (<see cref="PerformanceSettings.PendingRetryInterval"/>): re-process
        /// today's held punches, then upload pending rows. Never waits: if a push (or another retry) is still
        /// running the call is skipped (Skipped = true). Safe to run on a background thread.
        /// </summary>
        public static async Task<AttendanceWebsiteSyncResult> TryRunPendingRetryAsync(Institution institution)
        {
            if (!await PushLock.WaitAsync(0))
                return new AttendanceWebsiteSyncResult { Skipped = true, Message = "previous sync still running" };
            try
            {
                return await PushPendingCoreAsync(institution, null);
            }
            finally
            {
                PushLock.Release();
            }
        }

        private static async Task<AttendanceWebsiteSyncResult> PushPendingCoreAsync(
            Institution institution,
            Action<string> progress)
        {
            var result = new AttendanceWebsiteSyncResult();
            if (institution == null)
            {
                result.Message = "Institution is not loaded.";
                return result;
            }

            // Today's held punches are re-processed even offline (they only need local data).
            progress?.Invoke("Re-processing today's held punches and Device Logs...");
            try
            {
                LocalData.Instance.RepairStudentUserFlags();
                var replayed = await Machine.ReplayRejectedLogsAsAttendance(institution, refreshSchedulesFromNetwork: false);
                result.TodayHeldApplied = replayed;
                if (replayed > 0)
                    result.Changed = true;
            }
            catch (Exception ex)
            {
                StartupLogger.LogFailure("push: replay held / backups", ex);
            }

            var internet = await ApiUrl.IsNoNetConnection();
            if (internet)
            {
                result.Message = "No Internet";
                return result;
            }

            var server = await ApiUrl.IsServerUnavailable();
            if (server)
            {
                result.Message = "Server unavailable";
                return result;
            }

            var client = new RestClient(ApiUrl.EndPoint);
            LocalData.Instance.FlagIncompleteRecordsForResync();
            LocalData.Instance.RecalculateTodayEntryStatusesFromSchedules();

            // Loop in batches until every unsynced row of any date is sent (or a batch makes no progress).
            const int maxRounds = 50;
            for (var round = 1; round <= maxRounds; round++)
            {
                var before = LocalData.Instance.GetUploadablePendingCount();
                if (before == 0)
                    break;

                progress?.Invoke($"Uploading batch {round} ({before} pending)...");
                using (var db = new ModelContext())
                {
                    result.StudentPosted += await PostStudentsAsync(db, client, institution, result);
                    result.StudentUpdated += await PutStudentsAsync(db, client, institution, result);
                    result.EmployeePosted += await PostEmployeesAsync(db, client, institution, result);
                    result.EmployeeUpdated += await PutEmployeesAsync(db, client, institution, result);
                }

                var after = LocalData.Instance.GetUploadablePendingCount();
                if (after >= before)
                    break; // no progress (server reject / DeviceID mismatch) — stop to avoid a loop
            }

            var remaining = LocalData.Instance.GetPendingAttendanceCount();

            if (result.TotalPushed > 0)
            {
                AddNote(result,
                    remaining > 0
                        ? $"Pending sync uploaded {result.TotalPushed} record(s). Still pending: {remaining}."
                        : $"Pending sync uploaded {result.TotalPushed} record(s). Pending clear.");
            }
            else if (remaining > 0)
            {
                AddNote(result,
                    $"No records uploaded. Pending {remaining}. See the reason column on the Pending page.");
            }

            if (result.ServerRejected > 0)
                AddNote(result, $"{result.ServerRejected} row(s) not confirmed by the server - kept pending with the reason.");

            if (result.Notes.Count > 0)
                result.Message = string.Join("\n", result.Notes.Distinct());
            else if (string.IsNullOrWhiteSpace(result.Message))
            {
                result.Message = remaining > 0
                    ? $"No records were uploaded. {remaining} pending record(s) remain - check internet/server or DeviceID match."
                    : "No pending attendance to send. Download today's punches from the device first.";
            }

            try { DeviceDataCleanup.AutoPurge(); } catch { /* best-effort */ }
            return result;
        }

        private static bool IsAccepted(IRestResponse response, AttendanceSyncResultDto syncResult)
        {
            return response.StatusCode == HttpStatusCode.OK &&
                   (AttendanceSyncResponseParser.IsLegacyEmptyOk(response) ||
                    (syncResult != null && (syncResult.Matched > 0 || syncResult.Inserted > 0 ||
                                            (syncResult.MatchedRecordIds != null && syncResult.MatchedRecordIds.Length > 0))));
        }

        private static async Task<int> PostStudentsAsync(
            ModelContext db,
            RestClient client,
            Institution institution,
            AttendanceWebsiteSyncResult result)
        {
            var studentLog = (await LocalData.Instance.StudentLog_Post())
                .Take(LocalData.WebsiteSyncBatchSize).ToList();
            if (studentLog.Count == 0)
                return 0;

            var request = new RestRequest("api/Attendance/{id}/Students", Method.POST);
            request.AddUrlSegment("id", institution.SchoolID);
            ApiRequestHelper.AddAuthorizedJsonHeaders(request, institution.Token);
            ApiRequestHelper.AddCamelCaseJsonBody(request, AttendanceRecordMapper.ToApiPayload(studentLog));

            var response = await client.ExecutePostTaskAsync(request);
            var syncResult = AttendanceSyncResponseParser.Parse(response);

            if (IsAccepted(response, syncResult))
            {
                var synced = FilterSyncedLogs(studentLog, syncResult, syncResult);
                await MarkAttendanceRecordsAsync(db, synced, markSent: true, markUpdated: true);
                await ApplyServerNotesAsync(studentLog, synced, syncResult, result);
                result.Changed = true;
                var partial = BuildPartialSyncMessage("Student", studentLog.Count, synced.Count, syncResult);
                if (!string.IsNullOrWhiteSpace(partial))
                    AddNote(result, partial);
                return synced.Count;
            }

            if (response.StatusCode == HttpStatusCode.OK)
                await ApplyServerNotesAsync(studentLog, new List<Attendance_Record>(), syncResult, result);

            var backupCount = await PostStudentsViaBackupAsync(db, client, institution, studentLog, result);
            if (backupCount > 0)
            {
                result.Changed = true;
                AddNote(result, $"Student backup sync sent {backupCount} record(s).");
                return backupCount;
            }

            if (AttendanceSyncResponseParser.TryGetStudentPostFailureMessage(
                response, syncResult, out var failureMessage))
            {
                AddNote(result, failureMessage);
            }

            return 0;
        }

        private static async Task<int> PutStudentsAsync(
            ModelContext db,
            RestClient client,
            Institution institution,
            AttendanceWebsiteSyncResult result)
        {
            var studentLogUpdate = (await LocalData.Instance.StudentLog_Put())
                .Take(LocalData.WebsiteSyncBatchSize).ToList();
            if (studentLogUpdate.Count == 0)
                return 0;

            var request = new RestRequest("api/Attendance/{id}/StudentsUpdate", Method.POST);
            request.AddUrlSegment("id", institution.SchoolID);
            ApiRequestHelper.AddAuthorizedJsonHeaders(request, institution.Token);
            ApiRequestHelper.AddCamelCaseJsonBody(request, AttendanceRecordMapper.ToApiPayload(studentLogUpdate));

            var response = await client.ExecutePostTaskAsync(request);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var syncResult = AttendanceSyncResponseParser.Parse(response);
                var synced = FilterByRecordIds(studentLogUpdate, syncResult) ?? studentLogUpdate;
                await MarkAttendanceRecordsAsync(db, synced, markSent: true, markUpdated: true);
                await ApplyServerNotesAsync(studentLogUpdate, synced, syncResult, result);
                result.Changed = true;
                return synced.Count;
            }

            AddNote(result, string.IsNullOrWhiteSpace(response.Content)
                ? $"Student update failed ({(int)response.StatusCode})"
                : $"Student update failed ({(int)response.StatusCode}): {response.Content}");
            return 0;
        }

        private static async Task<int> PostStudentsViaBackupAsync(
            ModelContext db,
            RestClient client,
            Institution institution,
            List<Attendance_Record> studentLog,
            AttendanceWebsiteSyncResult result)
        {
            var payload = new List<object>();
            var sent = new List<Attendance_Record>();
            foreach (var record in studentLog)
            {
                if (ScheduleRoutingHelper.IsPlaceholderEntryTime(record.EntryTime))
                    continue;
                if (!AttendanceDateHelper.TryParse(record.AttendanceDate, out var date))
                    date = LocalData.Instance.GetAttendanceDate();
                if (!ScheduleTimeHelper.TryParse(record.EntryTime, out var time))
                    continue;

                payload.Add(new
                {
                    RecordID = record.RecordID,   // API 4.0.94+ echoes it back in matchedRecordIds
                    DeviceID = record.DeviceID,
                    EntryTime = time,
                    EntryDate = date.Date,
                    EntryDay = ScheduleDayHelper.EnglishDayName(date),
                    Is_Student = true,
                    ScheduleID = record.ScheduleID
                });
                sent.Add(record);
            }

            if (payload.Count == 0)
                return 0;

            var request = new RestRequest("api/Attendance/{id}/backup_data", Method.POST);
            request.AddUrlSegment("id", institution.SchoolID);
            ApiRequestHelper.AddAuthorizedJsonHeaders(request, institution.Token);
            ApiRequestHelper.AddCamelCaseJsonBody(request, payload);

            var response = await client.ExecutePostTaskAsync(request);
            if (response.StatusCode != HttpStatusCode.OK)
                return 0;

            // Fix 6: was "mark every row sent" although backup_data silently skipped unknown users,
            // missing schedules, holidays and off days.
            var syncResult = AttendanceSyncResponseParser.Parse(response);
            var applied = FilterByRecordIds(sent, syncResult) ?? sent;
            await MarkAttendanceRecordsAsync(db, applied, markSent: true, markUpdated: true);
            await ApplyServerNotesAsync(sent, applied, syncResult, result);
            return applied.Count;
        }

        private static async Task<int> PostEmployeesAsync(
            ModelContext db,
            RestClient client,
            Institution institution,
            AttendanceWebsiteSyncResult result)
        {
            var empLog = (await LocalData.Instance.EmpLog_Post())
                .Take(LocalData.WebsiteSyncBatchSize).ToList();
            if (empLog.Count == 0)
                return 0;

            var request = new RestRequest("api/Attendance/{id}/Employees", Method.POST);
            request.AddUrlSegment("id", institution.SchoolID);
            ApiRequestHelper.AddAuthorizedJsonHeaders(request, institution.Token);
            ApiRequestHelper.AddCamelCaseJsonBody(request, AttendanceRecordMapper.ToApiPayload(empLog));

            var response = await client.ExecutePostTaskAsync(request);
            var syncResult = AttendanceSyncResponseParser.Parse(response);

            if (IsAccepted(response, syncResult))
            {
                var synced = FilterSyncedLogs(empLog, syncResult, syncResult);
                await MarkAttendanceRecordsAsync(db, synced, markSent: true, markUpdated: true);
                await ApplyServerNotesAsync(empLog, synced, syncResult, result);
                result.Changed = true;
                var partial = BuildPartialSyncMessage("Employee", empLog.Count, synced.Count, syncResult);
                if (!string.IsNullOrWhiteSpace(partial))
                    AddNote(result, partial);
                return synced.Count;
            }

            if (response.StatusCode == HttpStatusCode.OK)
                await ApplyServerNotesAsync(empLog, new List<Attendance_Record>(), syncResult, result);

            if (AttendanceSyncResponseParser.TryGetEmployeePostFailureMessage(
                response, syncResult, out var failureMessage))
            {
                AddNote(result, failureMessage);
            }

            return 0;
        }

        private static async Task<int> PutEmployeesAsync(
            ModelContext db,
            RestClient client,
            Institution institution,
            AttendanceWebsiteSyncResult result)
        {
            var empLogUpdate = (await LocalData.Instance.EmpLog_Put())
                .Take(LocalData.WebsiteSyncBatchSize).ToList();
            if (empLogUpdate.Count == 0)
                return 0;

            var request = new RestRequest("api/Attendance/{id}/EmployeesUpdate", Method.POST);
            request.AddUrlSegment("id", institution.SchoolID);
            ApiRequestHelper.AddAuthorizedJsonHeaders(request, institution.Token);
            ApiRequestHelper.AddCamelCaseJsonBody(request, AttendanceRecordMapper.ToApiPayload(empLogUpdate));

            var response = await client.ExecutePostTaskAsync(request);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                AddNote(result, string.IsNullOrWhiteSpace(response.Content)
                    ? $"Employee update failed ({(int)response.StatusCode})"
                    : $"Employee update failed ({(int)response.StatusCode}): {response.Content}");
                return 0;
            }

            var syncResult = AttendanceSyncResponseParser.Parse(response);
            var synced = FilterByRecordIds(empLogUpdate, syncResult) ?? empLogUpdate;
            await MarkAttendanceRecordsAsync(db, synced, markSent: true, markUpdated: true);
            await ApplyServerNotesAsync(empLogUpdate, synced, syncResult, result);
            result.Changed = true;
            return synced.Count;
        }

        /// <summary>
        /// API 4.0.94+: only rows whose RecordID the server confirmed. Null = older API without the list
        /// (caller keeps its legacy behaviour).
        /// </summary>
        private static List<Attendance_Record> FilterByRecordIds(List<Attendance_Record> logs, AttendanceSyncResultDto syncResult)
        {
            if (syncResult?.MatchedRecordIds == null)
                return null;
            var ids = new HashSet<int>(syncResult.MatchedRecordIds);
            return logs.Where(l => ids.Contains(l.RecordID)).ToList();
        }

        /// <summary>
        /// Rows that were sent but not confirmed stay pending with a visible reason. A row the server could
        /// not find for UPDATE is switched back to POST (Is_Sent = false) so it is inserted next round.
        /// </summary>
        private static async Task ApplyServerNotesAsync(
            List<Attendance_Record> sent,
            List<Attendance_Record> confirmed,
            AttendanceSyncResultDto syncResult,
            AttendanceWebsiteSyncResult result)
        {
            if (sent == null || sent.Count == 0)
                return;
            // Without per-row data (old API) nothing reliable can be said per row.
            if (syncResult == null || (syncResult.MatchedRecordIds == null && syncResult.Unmatched == null))
                return;

            var confirmedIds = new HashSet<int>((confirmed ?? new List<Attendance_Record>()).Select(c => c.RecordID));
            var byRecord = (syncResult.Unmatched ?? new List<AttendanceSyncUnmatchedDto>())
                .Where(u => u.RecordId > 0)
                .GroupBy(u => u.RecordId)
                .ToDictionary(g => g.Key, g => g.First());

            using (var fresh = new ModelContext())
            {
                var changed = false;
                foreach (var row in sent)
                {
                    if (confirmedIds.Contains(row.RecordID))
                        continue;
                    var record = await fresh.attendance_Records.SingleOrDefaultAsync(r => r.RecordID == row.RecordID);
                    if (record == null)
                        continue;

                    byRecord.TryGetValue(row.RecordID, out var info);
                    var note = SyncNotes.FromServer(info?.Code, info?.Reason);
                    if (info != null && string.Equals(info.Code, "row_not_found", StringComparison.OrdinalIgnoreCase))
                        record.Is_Sent = false; // re-send as a new row (POST) next round

                    if (!string.Equals(record.Sync_Note, note, StringComparison.Ordinal))
                    {
                        record.Sync_Note = note;
                        changed = true;
                    }
                    if (info != null && string.Equals(info.Code, "row_not_found", StringComparison.OrdinalIgnoreCase))
                        changed = true;
                    result.ServerRejected++;
                }

                if (changed)
                    await fresh.SaveChangesAsync();
            }
        }

        /// <summary>
        /// Marks uploaded rows as synced, reading them fresh from SQLite (not from the long-lived push
        /// context, which would return stale tracked copies). A row that changed while the request was in
        /// flight (e.g. the teacher's first punch landed on a row that was being uploaded as Abs) is NOT
        /// marked: it stays pending and is uploaded with its new entry time in the next cycle.
        /// </summary>
        private static async Task MarkAttendanceRecordsAsync(
            ModelContext db,
            IEnumerable<Attendance_Record> logs,
            bool markSent,
            bool markUpdated)
        {
            using (var fresh = new ModelContext())
            {
                foreach (var log in logs)
                {
                    if (!log.Is_OUT &&
                        !string.Equals(log.AttendanceStatus, "Abs", StringComparison.OrdinalIgnoreCase) &&
                        string.IsNullOrWhiteSpace(log.EntryTime))
                        continue;

                    var record = log.RecordID > 0
                        ? await fresh.attendance_Records.SingleOrDefaultAsync(r => r.RecordID == log.RecordID)
                        : null;

                    if (record == null)
                    {
                        record = await fresh.attendance_Records.FirstOrDefaultAsync(r =>
                            r.DeviceID == log.DeviceID &&
                            r.ScheduleID == log.ScheduleID &&
                            r.AttendanceDate == log.AttendanceDate);
                    }

                    if (record == null) continue;

                    if (!IsSameUploadedState(record, log))
                    {
                        StartupLogger.LogStage(
                            $"sync: row changed during upload, kept pending: device {record.DeviceID}, {record.AttendanceDate}, " +
                            $"sent {log.AttendanceStatus} {log.EntryTime}/{log.ExitTime}, now {record.AttendanceStatus} {record.EntryTime}/{record.ExitTime}");
                        continue;
                    }

                    if (markSent) record.Is_Sent = true;
                    if (markUpdated) record.Is_Updated = true;
                    record.Sync_Note = null;
                }

                await fresh.SaveChangesAsync();
            }
        }

        private static bool IsSameUploadedState(Attendance_Record current, Attendance_Record sent)
        {
            return current.ScheduleID == sent.ScheduleID &&
                   current.Is_OUT == sent.Is_OUT &&
                   string.Equals(current.AttendanceStatus ?? string.Empty, sent.AttendanceStatus ?? string.Empty,
                       StringComparison.OrdinalIgnoreCase) &&
                   SameTime(current.EntryTime, sent.EntryTime) &&
                   SameTime(current.ExitTime, sent.ExitTime);
        }

        private static bool SameTime(string left, string right)
        {
            var leftEmpty = ScheduleRoutingHelper.IsPlaceholderEntryTime(left);
            var rightEmpty = ScheduleRoutingHelper.IsPlaceholderEntryTime(right);
            if (leftEmpty || rightEmpty)
                return leftEmpty == rightEmpty;

            return ScheduleTimeHelper.TryParse(left, out var l) &&
                   ScheduleTimeHelper.TryParse(right, out var r) &&
                   l == r;
        }

        private static void AddNote(AttendanceWebsiteSyncResult result, string note)
        {
            if (result == null || string.IsNullOrWhiteSpace(note))
                return;
            result.Notes.Add(note.Trim());
        }

        private static List<Attendance_Record> FilterSyncedLogs(
            List<Attendance_Record> logs,
            AttendanceSyncResultDto syncResult,
            AttendanceSyncResultDto syncMeta = null)
        {
            if (logs == null || logs.Count == 0)
                return logs ?? new List<Attendance_Record>();

            syncMeta = syncMeta ?? syncResult;

            // API 4.0.94+: exact per-row confirmation.
            var byRecordId = FilterByRecordIds(logs, syncResult);
            if (byRecordId != null)
                return byRecordId;

            if (syncResult?.MatchedDeviceIds != null && syncResult.MatchedDeviceIds.Length > 0)
            {
                var matched = new HashSet<int>(syncResult.MatchedDeviceIds);
                var filtered = logs.Where(l => matched.Contains(l.DeviceID)).ToList();
                // Server said it matched/inserted rows but DeviceID list did not align — mark all sent rows.
                if (filtered.Count == 0 && syncMeta != null && (syncMeta.Matched > 0 || syncMeta.Inserted > 0))
                    return logs;
                return filtered;
            }

            return logs;
        }

        private static string BuildPartialSyncMessage(
            string entityLabel,
            int sentCount,
            int syncedCount,
            AttendanceSyncResultDto syncResult)
        {
            if (syncResult == null || string.IsNullOrWhiteSpace(syncResult.Message))
                return string.Empty;

            // Only surface server text when some rows did not sync.
            if (syncedCount >= sentCount)
                return string.Empty;

            return $"{entityLabel} partial sync ({syncedCount}/{sentCount}): {syncResult.Message}";
        }
    }
}
