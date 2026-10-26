using AttendanceDevice.Config_Class;
using System;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace AttendanceDevice
{
    /// <summary>
    /// Absent at the late-entry time: a one-shot timer that fires <see cref="AbsentRules.Grace"/> after the next late-entry time of an
    /// on-day schedule and runs the normal display cycle (same preconditions: device attendance on, not a holiday, every device
    /// connected, today's device logs imported, held punches processed), which calls LocalData.Abs_Insert and uploads. The 5-minute
    /// cycle stays as the safety net. Also keeps the timers alive when the display page cannot load (offline).
    /// </summary>
    public partial class DisplayWindow
    {
        private static readonly TimeSpan AbsentMaxWait = TimeSpan.FromMinutes(15);
        private static readonly TimeSpan AbsentBusyRetry = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan AbsentRetry = TimeSpan.FromMinutes(2);

        private DispatcherTimer _absentTmr;
        private DateTime _absentLastInsertAt = DateTime.MinValue;
        private DateTime _absentArmedFor = DateTime.MinValue;
        private bool _displayClosed;

        /// <summary>(Re)arms the one-shot timer for the next late-entry time, or for <paramref name="retryIn"/> after a blocked run.</summary>
        private void ArmAbsentTimer(TimeSpan? retryIn = null)
        {
            if (_displayClosed)
                return;

            try
            {
                var now = AbsentRules.Clock();
                var wait = retryIn.HasValue
                    ? AbsentRules.WaitUntil(now + retryIn.Value, now, AbsentMaxWait)
                    : AbsentRules.WaitUntil(LocalData.Instance.GetNextAbsentDueAt(), now, AbsentMaxWait);

                if (_absentTmr == null)
                {
                    _absentTmr = new DispatcherTimer();
                    _absentTmr.Tick += AbsentTimer_Tick;
                }

                _absentTmr.Stop();
                _absentTmr.Interval = wait;
                _absentTmr.Start();
                _absentArmedFor = now + wait;
            }
            catch (Exception ex)
            {
                StartupLogger.LogFailure("display: arm absent timer", ex);
            }
        }

        private void StopAbsentTimer()
        {
            _displayClosed = true;
            if (_absentTmr != null)
            {
                _absentTmr.Stop();
                _absentTmr.Tick -= AbsentTimer_Tick;
                _absentTmr = null;
            }
        }

        private async void AbsentTimer_Tick(object sender, EventArgs e)
        {
            _absentTmr?.Stop();
            TimeSpan? retry = null;
            try
            {
                var ins = LocalData.Instance.institution;
                if (ins != null && LocalData.Instance.GetCurrentOndaySchduleIds().Count > 0)
                {
                    var before = _absentLastInsertAt;
                    if (_timerBusy)
                    {
                        retry = AbsentBusyRetry;
                    }
                    else
                    {
                        await RunDisplaySyncCycleAsync(reloadAfterSync: false);
                        // The cycle did not reach Abs_Insert (device not read / not connected yet): try again soon, as long as it can ever work today.
                        if (_absentLastInsertAt <= before && AbsentGenerationPossible(ins))
                            retry = AbsentRetry;
                    }
                }
            }
            catch (Exception ex)
            {
                StartupLogger.LogFailure("display: absent timer", ex);
            }
            finally
            {
                ArmAbsentTimer(retry);
            }
        }

        private static bool AbsentGenerationPossible(Model.Institution ins)
        {
            return ins.Is_Device_Attendance_Enable
                   && !(ins.Is_Today_Holiday && !ins.Holiday_NotActive)
                   && (ins.Is_Student_Attendance_Enable || ins.Is_Employee_Attendance_Enable);
        }

        // ---- display page load: the timers must not depend on it (offline start) -------------------------------

        private async Task TryInitializeWebViewAsync()
        {
            try
            {
                await InitializeAsync();
            }
            catch (Exception ex)
            {
                StartupLogger.LogFailure("display: web view init", ex);
                _webViewNavigationReady = false;
                DeviceError.Text = "Display page could not start - attendance and absent marking keep running";
                EnsureTimersStarted();
            }
        }

        private void NavigateDisplay(string url)
        {
            if (webView?.CoreWebView2 == null)
            {
                _webViewIsNavigating = false;
                EnsureTimersStarted();
                return;
            }

            webView.CoreWebView2.Navigate(url);

            // Safety net: when the page reports nothing at all, the timers still start.
            _ = Task.Delay(TimeSpan.FromSeconds(30)).ContinueWith(_ =>
                Dispatcher.BeginInvoke(new Action(EnsureTimersStarted)));
        }

        private void OnNavigationFinished(bool isSuccess, string errorStatus)
        {
            _webViewIsNavigating = false;
            _webViewNavigationReady = isSuccess;

            if (!isSuccess)
            {
                DeviceError.Text = $"Display load failed ({errorStatus})";
                EnsureTimersStarted();   // offline: the display page is gone, absent marking and the upload retries are not
                return;
            }

            if (DeviceError.Text.StartsWith("Display load failed", StringComparison.Ordinal))
                DeviceError.Text = "";

            _ = SyncScheduleFilterPanelAsync();
            EnsureTimersStarted();
        }

        private void EnsureTimersStarted()
        {
            if (_displayClosed || _syncTimerStarted)
                return;

            StartSyncTimerIfNeeded();
        }
    }
}