using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Sikkhaloy.LocalData;
using Sikkhaloy.LocalData.Auth;
using Sikkhaloy.LocalData.Background;
using Sikkhaloy.LocalData.Sync;

namespace Sikkhaloy.SyncAgent;

/// <summary>
/// SikkhaloyHybrid.SyncAgent.exe
///   --background [--delay N]  run (start-at-logon entry uses this; waits N seconds, default 90, before the first pass)
///   --install                  add the start-at-logon entry (when background sync is on) and start the agent
///   --uninstall                remove the start-at-logon entry and stop the agent
///   --stop                     stop the agent of this Windows session (waits until it has finished its write)
///   --sync-now                 ask the running agent to sync now (starts it when needed)
///   --once                     one pass now, no tray icon, then exit (testing / support)
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var command = args.FirstOrDefault(a => a.StartsWith("--", StringComparison.Ordinal))?.ToLowerInvariant() ?? "--background";
        var delaySeconds = ReadInt(args, "--delay") ?? 90;
        var parentPid = ReadInt(args, "--parent");
        var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, BackgroundAgentStartup.AgentExeName);

        try
        {
            switch (command)
            {
                case "--stop":
                    return BackgroundAgentStartup.StopAgent(TimeSpan.FromSeconds(ReadInt(args, "--wait") ?? 20)) ? 0 : 1;

                case "--install":
                {
                    var settings = BackgroundSyncSettings.Load();
                    BackgroundAgentStartup.SetStartup(settings.Enabled, exe);
                    AgentLog.Write($"install: start-at-logon {(settings.Enabled ? "on" : "off")} ({exe})");
                    if (settings.Enabled)
                        BackgroundAgentStartup.StartAgent(exe, delaySeconds: 30);
                    return 0;
                }

                case "--uninstall":
                    BackgroundAgentStartup.SetStartup(false, null);
                    AgentLog.Write("uninstall: start-at-logon removed");
                    return BackgroundAgentStartup.StopAgent(TimeSpan.FromSeconds(20)) ? 0 : 1;

                case "--sync-now":
                    if (!SyncCoordinator.Signal(SyncCoordinator.SyncNowEventName))
                        BackgroundAgentStartup.StartAgent(exe, delaySeconds: 0);
                    return 0;

                case "--once":
                    return RunOnce();

                default:
                    return RunBackground(TimeSpan.FromSeconds(Math.Clamp(delaySeconds, 0, 3600)), parentPid);
            }
        }
        catch (Exception ex)
        {
            AgentLog.Write($"{command} failed: {ex}");
            return 2;
        }
    }

    private static int RunBackground(TimeSpan firstDelay, int? parentPid)
    {
        using var single = new Mutex(true, SyncCoordinator.AgentMutexName, out var createdNew);
        if (!createdNew)
            return 0;

        var settings = BackgroundSyncSettings.Load();
        if (!settings.Enabled)
        {
            AgentLog.Write("background sync is turned off - not starting");
            return 0;
        }

        using var exit = new EventWaitHandle(false, EventResetMode.ManualReset, SyncCoordinator.ExitEventName);
        using var syncNow = new EventWaitHandle(false, EventResetMode.AutoReset, SyncCoordinator.SyncNowEventName);
        using var yield = new EventWaitHandle(false, EventResetMode.AutoReset, SyncCoordinator.YieldEventName);
        exit.Reset();

        try
        {
            using var self = Process.GetCurrentProcess();
            self.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch
        {
        }

        Process? parent = null;
        if (parentPid is > 0)
        {
            // started by a development build of the app: end together with it (no files left locked in bin\)
            try
            {
                parent = Process.GetProcessById(parentPid.Value);
                parent.EnableRaisingEvents = true;
                parent.Exited += (_, _) => exit.Set();
                if (parent.HasExited)
                    return 0;
            }
            catch
            {
                return 0;
            }
        }

        AgentLog.Write($"agent {AgentWorker.Version} started ({AppContext.BaseDirectory}), interval {settings.Interval.TotalMinutes:0} min, first pass in {firstDelay.TotalSeconds:0}s");
        using var services = BuildServices();
        var worker = new AgentWorker(services, exit, syncNow, yield);

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new TrayContext(worker, exit, syncNow, settings.ShowTrayIcon, firstDelay));

        parent?.Dispose();
        AgentLog.Write("agent stopped");
        return 0;
    }

    private static int RunOnce()
    {
        using var exit = new EventWaitHandle(false, EventResetMode.ManualReset);
        using var syncNow = new EventWaitHandle(false, EventResetMode.AutoReset);
        using var yield = new EventWaitHandle(false, EventResetMode.AutoReset, SyncCoordinator.YieldEventName);
        using var services = BuildServices();
        var worker = new AgentWorker(services, exit, syncNow, yield);
        var settings = BackgroundSyncSettings.Load();
        AgentLog.Write("--once pass");
        worker.RunPass(settings, manual: true);
        var status = BackgroundSyncStatus.Load();
        return status?.Result == BackgroundSyncStatus.ResultOk ? 0 : 3;
    }

    private static ServiceProvider BuildServices()
    {
        // same settings files and API address as the app installed in this folder
        var configBuilder = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false);
#if DEBUG
        configBuilder.AddJsonFile("appsettings.Development.json", optional: true, reloadOnChange: false);
#else
        configBuilder.AddJsonFile("appsettings.Production.json", optional: true, reloadOnChange: false);
#endif
        var configuration = configBuilder.Build();
        var baseUrl = SyncApiClient.NormalizeBaseUrl(configuration["SyncApi:BaseUrl"]);
#if DEBUG
        baseUrl = "http://127.0.0.1:5135/";
#endif

        var collection = new ServiceCollection();
        collection.AddSingleton<IConfiguration>(configuration);
        collection.AddDbContextFactory<LocalDbContext>(options =>
            options.UseSqlite($"Data Source={LocalDbContext.DefaultDatabasePath()}"));
        collection.AddSingleton<OfflineAuthService>();
        collection.AddSingleton<ISyncApiClient, SyncApiClient>();
        collection.AddSingleton<SyncEngine>();
        collection.AddHttpClient(SyncApiClient.HttpClientName, client =>
        {
            client.BaseAddress = new Uri(baseUrl);
            client.Timeout = TimeSpan.FromMinutes(2);
        }).ConfigurePrimaryHttpMessageHandler(SyncApiClient.CreateHandler);
        return collection.BuildServiceProvider();
    }

    private static int? ReadInt(string[] args, string name)
    {
        var index = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
        return index >= 0 && index + 1 < args.Length && int.TryParse(args[index + 1], out var value) ? value : null;
    }
}
