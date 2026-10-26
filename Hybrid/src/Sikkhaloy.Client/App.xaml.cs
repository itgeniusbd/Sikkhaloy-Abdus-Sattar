using System.Windows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Sikkhaloy.App.Services;
using Sikkhaloy.Client.Background;
using Sikkhaloy.Client.Updates;
using Sikkhaloy.LocalData;
using Sikkhaloy.LocalData.Auth;
using Sikkhaloy.LocalData.Background;
using Sikkhaloy.LocalData.Sync;

namespace Sikkhaloy.Client;

public partial class App : System.Windows.Application
{
    private SyncLoopService? _syncLoop;
    private HybridUpdateService? _updater;
    private IDisposable? _syncLock;
    private readonly CancellationTokenSource _lockCts = new();

    public App()
    {
        var services = BuildServices();
        Resources.Add("services", services);
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var services = (IServiceProvider)Resources["services"];
        var dbFactory = services.GetRequiredService<IDbContextFactory<LocalDbContext>>();
        await using (var db = await dbFactory.CreateDbContextAsync())
            await LocalDbContext.EnsureSchemaAsync(db);

        _syncLoop = services.GetRequiredService<SyncLoopService>();
        // the background agent (SikkhaloyHybrid.SyncAgent) stops for the app: take the sync lock first, then sync
        _ = StartSyncLoopAsync(_syncLoop);
        services.GetRequiredService<DesktopBackgroundSync>().OnAppStarted();

        var window = new MainWindow();
        window.Show();

        // Desktop auto-update: silent when offline or already up to date; shows a banner when a newer version exists.
        _updater = services.GetRequiredService<HybridUpdateService>();
        window.AttachUpdater(_updater);
        _updater.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _updater?.Dispose();
        _syncLoop?.Dispose();
        _lockCts.Cancel();
        _syncLock?.Dispose();
        base.OnExit(e);
    }

    private async Task StartSyncLoopAsync(SyncLoopService loop)
    {
        try
        {
            _syncLock = await SyncCoordinator.AcquireForAppAsync(TimeSpan.FromSeconds(45), _lockCts.Token);
        }
        catch
        {
        }
        if (!_lockCts.IsCancellationRequested)
            loop.Start();
    }

    private static IServiceProvider BuildServices()
    {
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
        collection.AddWpfBlazorWebView();
#if DEBUG
        collection.AddBlazorWebViewDeveloperTools();
#endif
        collection.AddSingleton(configuration);
        collection.AddSingleton(AppHostInfo.Desktop);
        collection.AddSingleton<AppSession>();
        collection.AddSingleton<AppLocale>();
        collection.AddSingleton<StudentNoticeInbox>();
        collection.AddSingleton<AdminFeedbackInbox>();
        collection.AddSingleton<TeacherFeedbackInbox>();
        collection.AddSingleton<PushInbox>();
        collection.AddDbContextFactory<LocalDbContext>(options =>
            options.UseSqlite($"Data Source={LocalDbContext.DefaultDatabasePath()}"));
        collection.AddSingleton<OfflineAuthService>();
        collection.AddSingleton<ISyncApiClient, SyncApiClient>();
        collection.AddSingleton<IAgentApiClient, AgentApiClient>();
        collection.AddSingleton<IPushApiClient, PushApiClient>();
        collection.AddSingleton<IFaceApiClient, FaceApiClient>();
        collection.AddSingleton<IDevicePushApiClient, DevicePushApiClient>();
        // scoped like the page drivers: needs that view's IJSRuntime (push itself is web only, a no-op here)
        collection.AddScoped<Sikkhaloy.App.Services.PushDeviceService>();
        collection.AddSingleton<Sikkhaloy.App.Services.AiAssistantState>();
        collection.AddSingleton<Sikkhaloy.App.Services.AuthorityAccess>();
        // scoped: one per BlazorWebView (needs that view's NavigationManager / IJSRuntime)
        collection.AddScoped<Sikkhaloy.App.Services.AgentPageDriver>();
        collection.AddScoped<Sikkhaloy.App.Services.AgentPageCatalog>();
        collection.AddScoped<Sikkhaloy.App.Services.AgentUiDriver>();
        collection.AddSingleton<SyncEngine>();
        collection.AddSingleton<SyncLoopService>();
        collection.AddSingleton<DesktopBackgroundSync>();
        collection.AddSingleton<IBackgroundSyncControl>(sp => sp.GetRequiredService<DesktopBackgroundSync>());
        collection.AddSingleton(sp => new HybridUpdateService(configuration["Update:InfoUrl"], sp.GetRequiredService<SyncEngine>()));
        collection.AddHttpClient(SyncApiClient.HttpClientName, client =>
        {
            client.BaseAddress = new Uri(baseUrl);
            client.Timeout = TimeSpan.FromMinutes(2);
        }).ConfigurePrimaryHttpMessageHandler(SyncApiClient.CreateHandler);

        return collection.BuildServiceProvider();
    }
}
