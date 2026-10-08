using System.IO;
using Sikkhaloy.App.Services;
using Sikkhaloy.LocalData.Background;

namespace Sikkhaloy.Client.Background;

/// <summary>
/// The app's side of background sync: keeps this Windows user's start-at-logon entry in line with the setting, starts
/// the agent (it idles while the app is open and takes over when the app is closed) and records who is logged in.
/// </summary>
public sealed class DesktopBackgroundSync : IBackgroundSyncControl
{
    private readonly AppSession _session;
    private bool _hadSession;
    private string? _recordedUser;

    public DesktopBackgroundSync(AppSession session)
    {
        _session = session;
    }

    private static string? AgentExe => BackgroundAgentStartup.FindAgentExe();

    public bool AgentInstalled => AgentExe is not null;

    public bool IsDevBuild => IsDevFolder;

    public bool StartsWithWindows => BackgroundAgentStartup.ReadStartupCommand() is not null;

    public bool IsAgentRunning => SyncCoordinator.IsAgentRunning();

    /// <summary>A build output folder (…\bin\Debug\…, …\bin\Release\…) instead of an installed copy.</summary>
    public static bool IsDevFolder =>
        AppContext.BaseDirectory.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public BackgroundSyncSettings LoadSettings() => BackgroundSyncSettings.Load();

    public BackgroundSyncStatus? LoadStatus() => BackgroundSyncStatus.Load();

    public Task ApplyAsync(BackgroundSyncSettings settings) => Task.Run(() =>
    {
        var before = BackgroundSyncSettings.Load();
        var saved = before.Clone();
        saved.Enabled = settings.Enabled;
        saved.IntervalMinutes = BackgroundSyncSettings.ClampInterval(settings.IntervalMinutes);
        saved.AllowMetered = settings.AllowMetered;
        saved.ShowTrayIcon = settings.ShowTrayIcon;
        saved.Save();
        Ensure(saved);
        // a running agent re-reads the settings (interval, tray icon) when woken
        if (saved.Enabled)
            SyncCoordinator.Signal(SyncCoordinator.SyncNowEventName);
    });

    /// <summary>App start: start-at-logon entry per setting, agent started, login / logout recorded for the agent.</summary>
    public void OnAppStarted()
    {
        _session.Changed += OnSession;
        _session.Mutated += OnSession;
        OnSession();
        _ = Task.Run(() =>
        {
            try
            {
                Ensure(BackgroundSyncSettings.Load());
            }
            catch
            {
            }
        });
    }

    /// <summary>Before the installer runs: the agent must let go of its files.</summary>
    public static void StopAgentForUpdate()
    {
        try
        {
            BackgroundAgentStartup.StopAgent(TimeSpan.FromSeconds(15));
        }
        catch
        {
        }
    }

    private static void Ensure(BackgroundSyncSettings settings)
    {
        var exe = AgentExe;
        if (!IsDevFolder)
            BackgroundAgentStartup.SetStartup(settings.Enabled && exe is not null, exe);
        if (!settings.Enabled || exe is null)
        {
            BackgroundAgentStartup.StopAgent(TimeSpan.FromSeconds(10));
            return;
        }
        BackgroundAgentStartup.StartAgent(exe, delaySeconds: 20, parentProcessId: IsDevFolder ? Environment.ProcessId : null);
    }

    private void OnSession()
    {
        try
        {
            var current = _session.Current;
            if (current is null)
            {
                if (_hadSession)
                {
                    _hadSession = false;
                    _recordedUser = null;
                    BackgroundSyncSettings.RecordActiveUser(null);
                }
                return;
            }

            _hadSession = true;
            if (_session.IsImpersonating)
                return;
            if (string.Equals(_recordedUser, current.UserName, StringComparison.OrdinalIgnoreCase))
                return;
            _recordedUser = current.UserName;
            BackgroundSyncSettings.RecordActiveUser(current.UserName);
        }
        catch
        {
        }
    }
}
