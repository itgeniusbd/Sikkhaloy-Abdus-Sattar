using AttendanceDevice.APIClass;
using AttendanceDevice.Model;
using AttendanceDevice.ViewModel;
using Newtonsoft.Json;
using RestSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace AttendanceDevice.Config_Class
{
    /// <summary>What the last device-log import actually did (Sync dialog / warnings).</summary>
    internal sealed class DeviceImportReport
    {
        public int DevicesConnected { get; set; }
        public int DevicesImported { get; set; }
        public int TodayLogsRead { get; set; }
        public int TodayApplied { get; set; }
        public int TodayHeld { get; set; }
        public int PastLogsRead { get; set; }
        public int PastApplied { get; set; }
        public int PastBackedUp { get; set; }
        public DateTime? ReadFrom { get; set; }
        public List<string> Warnings { get; } = new List<string>();
        public bool Ok => DevicesImported > 0 && DevicesImported == DevicesConnected;
    }

    internal static class StartupHelper
    {
        /// <summary>Last import result (for the Sync Record dialog and the display warning line).</summary>
        public static DeviceImportReport LastImport { get; private set; } = new DeviceImportReport();

        private static DateTime _lastServerStateRefresh = DateTime.MinValue;

        public static Task RunPostScheduleMaintenanceAsync()
        {
            return Task.Run(() =>
            {
                try
                {
                    StartupLogger.LogStage("startup-bg: user schedule reconcile");
                    LocalData.Instance.EnsureUserScheduleAssignmentsFromUsers();
                    StartupLogger.LogStage("startup-bg: archive expired attendance");
                    LocalData.Instance.ArchiveExpiredAttendanceRecords();
                    StartupLogger.LogStage("startup-bg: device data auto purge");
                    DeviceDataCleanup.AutoPurge();
                    StartupLogger.LogStage("startup-bg: repair today schedule ids");
                    LocalData.Instance.RepairTodayScheduleIdsForResync();
                    StartupLogger.LogStage("startup-bg: post-schedule maintenance done");
                }
                catch (Exception ex)
                {
                    StartupLogger.LogFailure("startup-bg: post-schedule maintenance", ex);
                }
            });
        }

        public static async Task<DeviceReturn> ConnectDeviceWithTimeoutAsync(DeviceConnection device)
        {
            if (device == null)
            {
                return new DeviceReturn
                {
                    IsSuccess = false,
                    Code = -1,
                    Message = "Device is missing."
                };
            }

            var connectTask = Task.Run(() => device.ConnectDevice());
            var completed = await Task.WhenAny(
                connectTask,
                Task.Delay(PerformanceSettings.StartupDeviceConnectTimeoutMs));

            if (completed != connectTask)
            {
                StartupLogger.LogStage(
                    $"startup: device connect timeout ({device.Device?.DeviceIP})");
                return new DeviceReturn
                {
                    IsSuccess = false,
                    Code = -1,
                    Message = "Device connection timed out."
                };
            }

            return await connectTask;
        }

        /// <summary>
        /// Fix 3: before punches are applied, pull the server's view of today (holiday / enable flags) and
        /// the schedules + assignments, with a timeout. Offline or slow server = keep the local copy.
        /// Throttled (5 min) because the display cycle may call the import repeatedly.
        /// </summary>
        public static async Task<bool> RefreshServerStateBeforeImportAsync(Institution ins, bool force = false)
        {
            if (ins == null)
                return false;
            if (!force && DateTime.Now - _lastServerStateRefresh < TimeSpan.FromMinutes(5))
                return false;

            try
            {
                if (await ApiUrl.IsNoNetConnection())
                    return false;
            }
            catch
            {
                return false;
            }

            _lastServerStateRefresh = DateTime.Now;
            var work = Task.Run(async () =>
            {
                var client = ApiRequestHelper.CreateClient();
                var token = ins.Token;

                // A stored token may be expired after a night off: get a fresh one first.
                if (!string.IsNullOrWhiteSpace(ins.UserName) && !string.IsNullOrWhiteSpace(ins.Password))
                {
                    var login = await ApiRequestHelper.ExecuteAsync(client, ApiLoginHelper.CreateTokenRequest(ins.UserName, ins.Password));
                    if (login.StatusCode == HttpStatusCode.OK)
                    {
                        var fresh = ApiResponseHelper.GetAccessToken(login);
                        if (!string.IsNullOrWhiteSpace(fresh))
                            token = fresh;
                    }
                }

                if (string.IsNullOrWhiteSpace(token))
                    return false;

                ins.Token = token;
                if (LocalData.Instance.institution != null)
                    LocalData.Instance.institution.Token = token;

                var schoolRequest = new RestRequest("api/school/{id}", Method.GET);
                schoolRequest.AddUrlSegment("id", ins.UserName);
                ApiRequestHelper.AddAuthorizedJsonHeaders(schoolRequest, token);
                var schoolResponse = await client.ExecuteTaskAsync(schoolRequest);
                if (schoolResponse.StatusCode == HttpStatusCode.OK && !string.IsNullOrWhiteSpace(schoolResponse.Content))
                {
                    var api = JsonConvert.DeserializeObject<SchoolApiDto>(schoolResponse.Content);
                    if (api != null)
                    {
                        await LocalData.Instance.ApplySchoolStatusFromApiAsync(api);
                        // The caller's Institution object may be a different instance: copy the flags.
                        ins.Is_Today_Holiday = api.Is_Today_Holiday;
                        ins.Holiday_NotActive = api.Holiday_Active;
                        ins.Is_Device_Attendance_Enable = api.Is_Device_Attendance_Enable;
                        ins.Is_Student_Attendance_Enable = api.Is_Student_Attendance_Enable;
                        ins.Is_Employee_Attendance_Enable = api.Is_Employee_Attendance_Enable;
                    }
                }

                var schoolId = LocalData.Instance.GetEffectiveSchoolId();
                await ScheduleAssignmentSync.SyncScheduleDaysFromServerAsync(client, schoolId, token);
                await ScheduleAssignmentSync.SyncAssignmentsFromServerAsync(client, schoolId, token);
                LocalData.Instance.InvalidateScheduleCache();
                LocalData.Instance.EnsureScheduleDataForPunch();
                return true;
            });

            var timeout = TimeSpan.FromSeconds(PerformanceSettings.StartupScheduleFetchTimeoutSeconds);
            var done = await Task.WhenAny(work, Task.Delay(timeout));
            if (done != work)
            {
                StartupLogger.LogStage("server state refresh: timeout - using local school info / schedules");
                return false;
            }

            try
            {
                var ok = await work;
                StartupLogger.LogStage(ok
                    ? "server state refresh: school status + schedules + assignments updated before import"
                    : "server state refresh: not available - using local copy");
                return ok;
            }
            catch (Exception ex)
            {
                StartupLogger.LogFailure("server state refresh", ex);
                return false;
            }
        }

        /// <summary>
        /// Pull today's punches from each device and apply them locally before any Abs mark.
        /// Device log time is used as-is; the device clock is synced only after logs are read.
        /// Live punches arriving meanwhile wait for this import (<see cref="LivePunchGate"/>).
        /// </summary>
        /// <param name="recoverDays">
        /// 0 = read previous days only from Last_Down_Log_Time (normal start). N &gt; 0 = also re-read the last
        /// N days from the device (Device Data "Sync Record") so punches lost from the PC are recovered.
        /// </param>
        public static async Task<bool> ImportTodayDeviceLogsAsync(
            IEnumerable<DeviceConnection> devices,
            Institution institution,
            int recoverDays = 0)
        {
            if (devices == null || institution == null)
                return false;

            var report = new DeviceImportReport();
            LivePunchGate.BeginImport();
            try
            {
                // Fix 3: fresh holiday / enable flags + schedules + assignments first (timeout, local fallback).
                await RefreshServerStateBeforeImportAsync(institution, force: recoverDays > 0);

                try
                {
                    LocalData.Instance.CheckDayRollover();
                    LocalData.Instance.EnsureScheduleDataForPunch();
                    await LocalData.Instance.EnsureScheduleBootstrapAsync(forceNetwork: false);
                }
                catch (Exception ex)
                {
                    StartupLogger.LogFailure("device logs: schedule bootstrap", ex);
                }

                foreach (var device in devices)
                {
                    try
                    {
                        var status = await ConnectDeviceWithTimeoutAsync(device);
                        if (!status.IsSuccess)
                            continue;

                        report.DevicesConnected++;

                        // Fix 2: real success flag + retries; a failed read is NOT "nobody punched".
                        List<LogView> todayLog = null;
                        var todayOk = await Task.Run(() => device.TryDownloadTodayLogsWithRetry(out todayLog));
                        if (!todayOk)
                        {
                            var warn = $"Could not read today's punches from device {device.Device?.DeviceName} ({device.Device?.DeviceIP}): {device.LastTodayReadError}. Absent marking is paused; retrying next cycle.";
                            report.Warnings.Add(warn);
                            StartupLogger.LogStage("WARNING " + warn);
                            continue;
                        }

                        var fullHistory = recoverDays >= LocalData.FullDeviceHistoryDays;
                        DateTime? recoverFrom = recoverDays > 0
                            ? LocalData.Instance.GetAttendanceDate().Date.AddDays(-recoverDays)
                            : (DateTime?)null;
                        var prevLog = await Task.Run(() => device.DownloadPrevLogs(recoverFrom, allowBeyondWindow: fullHistory));
                        if (device.LastPrevReadFrom.HasValue &&
                            (!report.ReadFrom.HasValue || device.LastPrevReadFrom.Value < report.ReadFrom.Value))
                            report.ReadFrom = device.LastPrevReadFrom;
                        if (prevLog.Any())
                        {
                            var oldest = prevLog.Min(l => l.EntryDateTime).Date;
                            if (!report.ReadFrom.HasValue || oldest < report.ReadFrom.Value)
                                report.ReadFrom = oldest;
                        }

                        var saved = await Machine.SaveLogsOrAttendanceInPc(
                            prevLog, todayLog, institution, device.Device,
                            useSessionLedger: true,
                            applyAllDates: fullHistory);

                        report.DevicesImported++;
                        report.TodayLogsRead += todayLog.Count;
                        report.PastLogsRead += prevLog.Count;
                        report.TodayApplied += saved.TodayApplied;
                        report.TodayHeld += saved.TodayHeld;
                        report.PastApplied += saved.PastApplied;
                        report.PastBackedUp += saved.PastBackedUp;

                        // Fix 1: trim > 7-day logs only now (after they were read and saved), once a day,
                        // and only via DeleteAttlogByTime (never ClearGLog).
                        await Task.Run(() => device.TryTrimOldLogsAfterImport());

                        try
                        {
                            var deviceTime = device.GetDateTime();
                            if (deviceTime.ToString("dd-MM-yyyy hh:mm tt") != DateTime.Now.ToString("dd-MM-yyyy hh:mm tt"))
                                await Task.Run(() => device.SetDateTime());
                        }
                        catch
                        {
                            // Clock sync is optional; punches already use the device log time.
                        }
                    }
                    catch (Exception ex)
                    {
                        report.Warnings.Add($"Device {device.Device?.DeviceIP}: {ex.Message}");
                        StartupLogger.LogFailure(
                            $"device logs ({device.Device?.DeviceIP})",
                            ex);
                    }
                }
            }
            finally
            {
                LivePunchGate.EndImport();
            }

            var ok = report.Ok;
            try
            {
                // Today's held punches + replayable past backups, with the refreshed schedules.
                await Machine.ReplayRejectedLogsAsAttendance(institution, refreshSchedulesFromNetwork: false);
            }
            catch (Exception ex)
            {
                StartupLogger.LogFailure("device logs: replay held / backups", ex);
            }

            // Fix 2: only a real, complete read of every connected device unlocks Abs_Insert.
            if (LocalData.Instance != null)
                LocalData.Instance.TodayDeviceLogsImportedFromDevice = ok;
            LastImport = report;

            StartupLogger.LogStage(
                ok
                    ? $"device logs imported from {report.DevicesImported} device(s): today read {report.TodayLogsRead}, applied {report.TodayApplied}, held {report.TodayHeld}; past read {report.PastLogsRead}"
                    : $"device logs incomplete (imported {report.DevicesImported}/{report.DevicesConnected}) - Abs marking paused");

            return ok;
        }

        /// <summary>
        /// Sync Record: re-read every log the device still holds (chunked by month), apply punches of all
        /// dates as attendance (old ones the PC cannot apply are kept in Device Data), then the caller
        /// uploads unsynced rows.
        /// </summary>
        public static async Task<bool> ImportFullDeviceHistoryAsync(
            IEnumerable<DeviceConnection> devices,
            Institution institution,
            Action<string> progress = null)
        {
            progress?.Invoke("Reading full device history...");
            // The caller (Sync Record) replays Device Data right after this, so its replay count is the real
            // number of backup punches applied (Fix 7) - no hidden replay here.
            return await ImportTodayDeviceLogsAsync(devices, institution, LocalData.FullDeviceHistoryDays);
        }
    }
}
