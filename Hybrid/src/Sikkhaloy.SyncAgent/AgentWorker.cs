using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sikkhaloy.LocalData;
using Sikkhaloy.LocalData.Auth;
using Sikkhaloy.LocalData.Background;
using Sikkhaloy.LocalData.Sync;

namespace Sikkhaloy.SyncAgent;

/// <summary>
/// The background loop: every N minutes (when there is internet, the app is closed and a saved login is usable) it
/// runs one sync pass with the app's own sync engine, writes background-sync-status.json and sleeps. All waiting is on
/// named events, so "Sync now", "Exit" and the app's "give me the database" are answered at once.
/// </summary>
internal sealed class AgentWorker
{
    private static readonly TimeSpan OfflineRecheck = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(4);
    private static readonly TimeSpan FullCacheEvery = TimeSpan.FromHours(12);
    private static readonly TimeSpan RefreshTokenEvery = TimeSpan.FromMinutes(55);
    private static readonly TimeSpan RefreshTokenUrgent = TimeSpan.FromMinutes(75);

    private readonly IServiceProvider _services;
    private readonly EventWaitHandle _exit;
    private readonly EventWaitHandle _syncNow;
    private readonly EventWaitHandle _yield;
    private readonly DateTime _startedUtc = DateTime.UtcNow;
    private bool _schemaChecked;
    private string? _refusedTokenHash;
    private bool _expiryNoticeShown;

    public AgentWorker(IServiceProvider services, EventWaitHandle exit, EventWaitHandle syncNow, EventWaitHandle yield)
    {
        _services = services;
        _exit = exit;
        _syncNow = syncNow;
        _yield = yield;
    }

    /// <summary>Raised after every pass (status already saved).</summary>
    public event Action<BackgroundSyncStatus>? PassFinished;

    /// <summary>Raised once when the saved login can no longer be used (tray balloon).</summary>
    public event Action? LoginNeeded;

    /// <summary>Raised when the settings ask for the tray icon to be shown / hidden.</summary>
    public event Action<bool>? TrayVisibilityChanged;

    public void Run(TimeSpan firstDelay)
    {
        var delay = firstDelay;
        var status = BackgroundSyncStatus.Load() ?? new BackgroundSyncStatus();
        status.AgentProcessId = Environment.ProcessId;
        status.AgentVersion = Version;
        status.AgentStartedUtc = _startedUtc;
        status.Result ??= BackgroundSyncStatus.ResultStarting;
        status.NextRunUtc = DateTime.UtcNow + delay;
        TrySave(status);

        var handles = new WaitHandle[] { _exit, _syncNow };
        while (true)
        {
            var signalled = WaitHandle.WaitAny(handles, delay);
            if (signalled == 0)
            {
                AgentLog.Write("exit requested");
                return;
            }

            var settings = BackgroundSyncSettings.Load();
            TrayVisibilityChanged?.Invoke(settings.ShowTrayIcon);
            if (!settings.Enabled)
            {
                status = BackgroundSyncStatus.Load() ?? status;
                status.Result = BackgroundSyncStatus.ResultDisabled;
                status.NextRunUtc = null;
                TrySave(status);
                AgentLog.Write("background sync is turned off - exiting");
                return;
            }

            delay = RunPass(settings, manual: signalled == 1);
        }
    }

    /// <summary>One pass; returns how long to wait before the next one.</summary>
    public TimeSpan RunPass(BackgroundSyncSettings settings, bool manual)
    {
        var interval = settings.Interval;
        var status = BackgroundSyncStatus.Load() ?? new BackgroundSyncStatus();
        status.AgentProcessId = Environment.ProcessId;
        status.AgentVersion = Version;
        status.AgentStartedUtc = _startedUtc;
        status.LastAttemptUtc = DateTime.UtcNow;
        status.Error = null;
        TimeSpan next;

        try
        {
            next = RunPassCore(settings, status, manual, interval);
        }
        catch (Exception ex)
        {
            status.Result = BackgroundSyncStatus.ResultFailed;
            status.Error = ex.GetType().Name + ": " + ex.Message;
            status.ConsecutiveFailures++;
            next = Backoff(interval, status.ConsecutiveFailures);
            AgentLog.Write("pass failed: " + status.Error);
        }

        status.NextRunUtc = DateTime.UtcNow + next;
        TrySave(status);
        try { PassFinished?.Invoke(status); } catch { }
        Trim();
        return next;
    }

    private TimeSpan RunPassCore(BackgroundSyncSettings settings, BackgroundSyncStatus status, bool manual, TimeSpan interval)
    {
        if (!NetworkCost.IsNetworkAvailable())
            return Skip(status, BackgroundSyncStatus.ResultOffline, Min(OfflineRecheck, interval), "no network");
        if (!settings.AllowMetered && NetworkCost.IsMetered())
            return Skip(status, BackgroundSyncStatus.ResultMetered, interval, "metered connection - skipped");

        // the app has the database (it syncs by itself while open): stay out of its way
        _yield.Reset();
        using var held = SyncCoordinator.TryAcquire();
        if (held is null)
            return Skip(status, BackgroundSyncStatus.ResultAppOpen, interval, null);

        var auth = _services.GetRequiredService<OfflineAuthService>();
        var engine = _services.GetRequiredService<SyncEngine>();
        var api = _services.GetRequiredService<ISyncApiClient>();

        if (settings.ActiveUserRecorded && string.IsNullOrWhiteSpace(settings.ActiveUser))
            return Skip(status, BackgroundSyncStatus.ResultLoggedOut, interval, "logged out in the app - nothing to do");

        EnsureSchema();
        var login = Wait(auth.GetSavedLoginAsync(settings.ActiveUserRecorded ? settings.ActiveUser : null));
        if (login is null)
            return Skip(status, BackgroundSyncStatus.ResultLoggedOut, interval, "no saved login on this PC");

        status.UserName = login.Session.UserName;
        if (login.Session.IsAuthority || login.Session.IsStudent || login.Session.SchoolID <= 0)
            return Skip(status, BackgroundSyncStatus.ResultNotApplicable, interval, $"role {login.Session.Role} - not synced in the background");

        var token = login.AccessToken;
        var expires = login.ExpiresAt;
        var now = DateTimeOffset.UtcNow;
        if (string.Equals(Hash(token), _refusedTokenHash, StringComparison.Ordinal))
            return Expired(status, interval, "saved login has expired - open the app and log in");

        // Keep the saved login alive while the PC is on: renew about once an hour (the server only re-checks the account,
        // read-only), so after a shutdown the saved login still has almost its full lifetime (24 h) left. A login that
        // ran out while the PC was off is sent for renewal too; the server accepts it only within its grace window
        // (Jwt:RefreshGraceHours) and up to Jwt:MaxSessionDays after the last password login.
        var expired = expires <= now.AddMinutes(2);
        var left = expires - now;
        var lastRefresh = status.LastTokenRefreshUtc;
        if (expired || left < RefreshTokenUrgent || lastRefresh is null || DateTime.UtcNow - lastRefresh.Value > RefreshTokenEvery)
        {
            status.LastTokenRefreshUtc = DateTime.UtcNow;
            try
            {
                var renewed = Wait(api.RefreshTokenAsync(token));
                if (renewed is { Succeeded: true } && !string.IsNullOrWhiteSpace(renewed.AccessToken) && renewed.ExpiresAt > expires)
                {
                    Wait(auth.UpdateCachedTokenAsync(login.Session.UserName, renewed.AccessToken, renewed.ExpiresAt));
                    token = renewed.AccessToken;
                    expires = renewed.ExpiresAt;
                    expired = expires <= DateTimeOffset.UtcNow.AddMinutes(2);
                    AgentLog.Write($"login renewed, valid until {expires.ToLocalTime():yyyy-MM-dd HH:mm}");
                }
                else if (renewed is { Succeeded: false })
                {
                    AgentLog.Write("login renewal refused: " + renewed.Error);
                    if (renewed.Error is "login.expired" or "login.notApproved" or "login.locked" or "login.userNotFound")
                    {
                        _refusedTokenHash = Hash(token);
                        return Expired(status, interval, "server refused the saved login (" + renewed.Error + ")");
                    }

                    if (expired)
                        return Skip(status, BackgroundSyncStatus.ResultFailed, interval,
                            "saved login ran out and renewal failed (" + renewed.Error + ") - will retry");
                }
                else if (renewed is null && expired)
                {
                    // the server has no renewal yet (older SyncApi): only a new login in the app helps
                    _refusedTokenHash = Hash(token);
                }
            }
            catch (Exception ex)
            {
                AgentLog.Write("login renewal not possible now: " + ex.GetType().Name);
                if (expired)
                    return Skip(status, BackgroundSyncStatus.ResultOffline, Min(OfflineRecheck, interval),
                        "saved login ran out and the server cannot be reached to renew it - will retry");
            }
        }

        if (expired)
            return Expired(status, interval, "saved login has expired - open the app and log in");

        using var stop = new CancellationTokenSource();
        var onYield = ThreadPool.RegisterWaitForSingleObject(_yield, (_, _) => SafeCancel(stop), null, Timeout.Infinite, true);
        var onExit = ThreadPool.RegisterWaitForSingleObject(_exit, (_, _) => SafeCancel(stop), null, Timeout.Infinite, true);
        try
        {
            return FinishPass(engine, status, login, token, interval, manual, stop);
        }
        finally
        {
            onYield.Unregister(null);
            onExit.Unregister(null);
        }
    }

    private TimeSpan FinishPass(SyncEngine engine, BackgroundSyncStatus status, SavedLogin login, string token,
        TimeSpan interval, bool manual, CancellationTokenSource stop)
    {
        var fullCache = status.LastFullCacheUtc is null || DateTime.UtcNow - status.LastFullCacheUtc.Value > FullCacheEvery;
        var feeMaxAge = TimeSpan.FromMinutes(Math.Max(10, interval.TotalMinutes - 2));
        var watch = Stopwatch.StartNew();
        AgentLog.Write($"pass start ({(manual ? "manual" : "timer")}): user {login.Session.UserName}, school {login.Session.SchoolID}{(fullCache ? ", full cache" : "")}");

        BackgroundCycleResult result;
        try
        {
            result = Wait(engine.RunBackgroundCycleAsync(login.Session, token, feeMaxAge, fullCache, stop.Token));
        }
        catch (OperationCanceledException)
        {
            return Skip(status, BackgroundSyncStatus.ResultAppOpen, interval, "stopped: the app was opened");
        }

        status.PendingCount = result.PendingCount;
        status.ConflictCount = result.ConflictCount;
        if (result.FeeDataUtc is not null)
            status.FeeDataUtc = result.FeeDataUtc;

        if (result.Succeeded)
        {
            status.Result = BackgroundSyncStatus.ResultOk;
            status.LastSuccessUtc = DateTime.UtcNow;
            status.ConsecutiveFailures = 0;
            if (result.FullCacheDone)
                status.LastFullCacheUtc = DateTime.UtcNow;
            _expiryNoticeShown = false;
            AgentLog.Write($"pass ok in {watch.Elapsed.TotalSeconds:0}s: queue {result.PendingCount}, conflicts {result.ConflictCount}"
                           + (result.Cancelled ? " (cache refresh stopped early: app opened)" : "")
                           + (result.FullCacheDone ? ", full cache refreshed" : ""));
            return interval;
        }

        if (result.LoginExpired)
        {
            _refusedTokenHash = Hash(token);
            return Expired(status, interval, "server says the saved login has expired");
        }

        status.Result = result.ReachedServer ? BackgroundSyncStatus.ResultFailed : BackgroundSyncStatus.ResultOffline;
        status.Error = result.Error;
        status.ConsecutiveFailures++;
        var wait = Backoff(interval, status.ConsecutiveFailures);
        AgentLog.Write($"pass {(result.ReachedServer ? "failed" : "could not reach the server")} ({result.Error}); next try in {wait.TotalMinutes:0} min");
        return wait;
    }

    private TimeSpan Expired(BackgroundSyncStatus status, TimeSpan interval, string why)
    {
        status.Result = BackgroundSyncStatus.ResultLoginExpired;
        if (!_expiryNoticeShown)
        {
            _expiryNoticeShown = true;
            AgentLog.Write(why);
            try { LoginNeeded?.Invoke(); } catch { }
        }
        return interval;
    }

    private static TimeSpan Skip(BackgroundSyncStatus status, string result, TimeSpan next, string? why)
    {
        if (!string.Equals(status.Result, result, StringComparison.Ordinal) && why is not null)
            AgentLog.Write(why);
        status.Result = result;
        return next;
    }

    private void EnsureSchema()
    {
        if (_schemaChecked)
            return;
        var factory = _services.GetRequiredService<IDbContextFactory<LocalDbContext>>();
        using var db = factory.CreateDbContext();
        Wait(LocalDbContext.EnsureSchemaAsync(db));
        _schemaChecked = true;
    }

    private static TimeSpan Backoff(TimeSpan interval, int failures)
    {
        var factor = Math.Pow(2, Math.Clamp(failures - 1, 0, 4));
        var wait = TimeSpan.FromMinutes(interval.TotalMinutes * factor);
        return wait > MaxBackoff ? MaxBackoff : wait;
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private static void SafeCancel(CancellationTokenSource cts)
    {
        try { cts.Cancel(); } catch { }
    }

    private static T Wait<T>(Task<T> task) => task.ConfigureAwait(false).GetAwaiter().GetResult();

    private static void Wait(Task task) => task.ConfigureAwait(false).GetAwaiter().GetResult();

    private static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token ?? "")))[..16];

    private static void TrySave(BackgroundSyncStatus status)
    {
        try { status.Save(); } catch (Exception ex) { AgentLog.Write("status not saved: " + ex.Message); }
    }

    /// <summary>Gives memory back after a pass (the agent idles most of the time).</summary>
    private static void Trim()
    {
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            using var self = Process.GetCurrentProcess();
            SetProcessWorkingSetSize(self.Handle, -1, -1);
        }
        catch
        {
        }
    }

    public static string Version =>
        typeof(AgentWorker).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, nint minimumWorkingSetSize, nint maximumWorkingSetSize);
}
