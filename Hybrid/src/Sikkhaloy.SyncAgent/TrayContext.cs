using System.Diagnostics;
using Sikkhaloy.LocalData.Background;

namespace Sikkhaloy.SyncAgent;

/// <summary>
/// Message loop of the agent: optional tray icon (Open Sikkhaloy / Sync now / Last synced / Exit) and the worker
/// thread. Exits when the worker returns (Exit signal, background sync turned off) or from the tray menu.
/// </summary>
internal sealed class TrayContext : ApplicationContext
{
    private readonly Control _ui = new();
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _lastItem;
    private readonly EventWaitHandle _exit;
    private readonly EventWaitHandle _syncNow;
    private readonly Thread _thread;

    public TrayContext(AgentWorker worker, EventWaitHandle exit, EventWaitHandle syncNow, bool showIcon, TimeSpan firstDelay)
    {
        _exit = exit;
        _syncNow = syncNow;
        _ui.CreateControl();
        _ = _ui.Handle;

        _lastItem = new ToolStripMenuItem(LastText(BackgroundSyncStatus.Load())) { Enabled = false };
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem("SIKKHALOY Hybrid খুলুন", null, (_, _) => OpenApp()) { Font = new Font(menu.Font, FontStyle.Bold) });
        menu.Items.Add(new ToolStripMenuItem("এখনই হালনাগাদ করুন", null, (_, _) => _syncNow.Set()));
        menu.Items.Add(_lastItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("পেছনের হালনাগাদ এখন বন্ধ করুন (Exit)", null, (_, _) => _exit.Set()));
        menu.Opening += (_, _) => _lastItem.Text = LastText(BackgroundSyncStatus.Load());

        _icon = new NotifyIcon
        {
            Icon = LoadIcon(),
            Text = TipText(BackgroundSyncStatus.Load()),
            ContextMenuStrip = menu,
            Visible = showIcon
        };
        _icon.DoubleClick += (_, _) => OpenApp();

        worker.PassFinished += status => OnUi(() =>
        {
            _icon.Text = TipText(status);
            _lastItem.Text = LastText(status);
        });
        worker.LoginNeeded += () => OnUi(() =>
        {
            if (_icon.Visible)
                _icon.ShowBalloonTip(10000, "SIKKHALOY Hybrid",
                    "লগইনের মেয়াদ শেষ। পেছনের হালনাগাদ চালু রাখতে SIKKHALOY Hybrid খুলে লগইন করুন।", ToolTipIcon.Info);
        });
        worker.TrayVisibilityChanged += visible => OnUi(() => _icon.Visible = visible);

        _thread = new Thread(() =>
        {
            try
            {
                worker.Run(firstDelay);
            }
            catch (Exception ex)
            {
                AgentLog.Write("worker stopped: " + ex);
            }
            OnUi(ExitThread);
        })
        {
            IsBackground = true,
            Name = "SyncAgentWorker",
            Priority = ThreadPriority.BelowNormal
        };
        _thread.Start();
    }

    private void OnUi(Action action)
    {
        try
        {
            if (_ui.IsHandleCreated && !_ui.IsDisposed)
                _ui.BeginInvoke(action);
        }
        catch
        {
        }
    }

    protected override void ExitThreadCore()
    {
        _exit.Set();
        _thread.Join(TimeSpan.FromSeconds(30));
        _icon.Visible = false;
        _icon.Dispose();
        _ui.Dispose();
        base.ExitThreadCore();
    }

    private static void OpenApp()
    {
        try
        {
            var exe = Path.Combine(AppContext.BaseDirectory, "SikkhaloyHybrid.exe");
            if (!File.Exists(exe))
                return;
            using var self = Process.GetCurrentProcess();
            var running = Process.GetProcessesByName("SikkhaloyHybrid");
            var open = running.Any(p => { try { return p.SessionId == self.SessionId; } catch { return false; } });
            foreach (var p in running)
                p.Dispose();
            if (open)
                return;
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = AppContext.BaseDirectory });
        }
        catch (Exception ex)
        {
            AgentLog.Write("open app failed: " + ex.Message);
        }
    }

    private static Icon LoadIcon()
    {
        try
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(path))
            {
                var icon = Icon.ExtractAssociatedIcon(path);
                if (icon is not null)
                    return icon;
            }
        }
        catch
        {
        }
        return SystemIcons.Application;
    }

    private static string LastText(BackgroundSyncStatus? status) =>
        "সর্বশেষ হালনাগাদ: " + (status?.LastSuccessUtc is { } t ? t.ToLocalTime().ToString("dd MMM, hh:mm tt") : "এখনও হয়নি");

    internal static string TipText(BackgroundSyncStatus? status)
    {
        var line = status?.Result switch
        {
            BackgroundSyncStatus.ResultAppOpen => "অ্যাপ খোলা আছে",
            BackgroundSyncStatus.ResultOffline => "ইন্টারনেট নেই",
            BackgroundSyncStatus.ResultMetered => "মিটারড সংযোগ",
            BackgroundSyncStatus.ResultLoginExpired => "লগইন দরকার",
            BackgroundSyncStatus.ResultLoggedOut => "লগআউট করা",
            BackgroundSyncStatus.ResultFailed => "শেষবার ব্যর্থ",
            _ => null
        };
        var text = "SIKKHALOY পেছনের হালনাগাদ\n"
                   + (status?.LastSuccessUtc is { } t ? "সর্বশেষ: " + t.ToLocalTime().ToString("dd MMM hh:mm tt") : "এখনও হালনাগাদ হয়নি")
                   + (line is null ? "" : "\n" + line);
        return text.Length > 120 ? text[..120] : text;
    }
}
