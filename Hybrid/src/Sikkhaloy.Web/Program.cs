using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Sikkhaloy.App.Services;
using Sikkhaloy.LocalData;
using Sikkhaloy.LocalData.Auth;
using Sikkhaloy.LocalData.Sync;
using Sikkhaloy.Web;
using Sikkhaloy.Web.Services;

var builder = WebApplication.CreateBuilder(args);

var dataProtectionKeys = Path.Combine(builder.Environment.ContentRootPath, "App_Data", "DataProtection-Keys");
Directory.CreateDirectory(dataProtectionKeys);
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeys))
    .SetApplicationName("Sikkhaloy.Web");

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    .AddHubOptions(options => options.MaximumReceiveMessageSize = 8 * 1024 * 1024);

var baseUrl = SyncApiClient.NormalizeBaseUrl(builder.Configuration["SyncApi:BaseUrl"]);

builder.Services.AddSingleton(AppHostInfo.Web);
builder.Services.AddScoped<AppSession>();
builder.Services.AddScoped<SessionPersist>();
builder.Services.AddScoped<SessionTokenRefresh>();
builder.Services.AddScoped<AppLocale>();
builder.Services.AddScoped<StudentNoticeInbox>();
builder.Services.AddScoped<AdminFeedbackInbox>();
builder.Services.AddScoped<TeacherFeedbackInbox>();
builder.Services.AddScoped<PushInbox>();
builder.Services.AddScoped<OfflineAuthService>();
builder.Services.AddScoped<ISyncApiClient, SyncApiClient>();
builder.Services.AddScoped<IAgentApiClient, AgentApiClient>();
builder.Services.AddScoped<IPushApiClient, PushApiClient>();
builder.Services.AddScoped<IFaceApiClient, FaceApiClient>();
builder.Services.AddScoped<IDevicePushApiClient, DevicePushApiClient>();
builder.Services.AddScoped<Sikkhaloy.App.Services.PushDeviceService>();
builder.Services.AddScoped<Sikkhaloy.App.Services.AiAssistantState>();
builder.Services.AddScoped<Sikkhaloy.App.Services.AuthorityAccess>();
builder.Services.AddScoped<Sikkhaloy.App.Services.AgentPageDriver>();
builder.Services.AddScoped<Sikkhaloy.App.Services.AgentPageCatalog>();
builder.Services.AddScoped<Sikkhaloy.App.Services.AgentUiDriver>();
builder.Services.AddScoped<SyncEngine>();
builder.Services.AddScoped<SyncLoopService>();
builder.Services.AddScoped<LocalDbPath>();
builder.Services.AddScoped<IDbContextFactory<LocalDbContext>, ScopedSqliteFactory>();
builder.Services.AddScoped<CircuitHandler, WebSessionCircuitHandler>();
builder.Services.AddHttpClient(SyncApiClient.HttpClientName, client =>
{
    client.BaseAddress = new Uri(baseUrl);
    client.Timeout = TimeSpan.FromMinutes(2);
}).ConfigurePrimaryHttpMessageHandler(SyncApiClient.CreateHandler);

var app = builder.Build();

app.UseStaticFiles(new StaticFileOptions
{
    // the push service worker and the PWA manifest must never be served stale after a deploy
    OnPrepareResponse = context =>
    {
        var path = context.Context.Request.Path.Value;
        if (string.Equals(path, "/sw.js", StringComparison.OrdinalIgnoreCase)
            || string.Equals(path, "/manifest.json", StringComparison.OrdinalIgnoreCase))
        {
            context.Context.Response.Headers.CacheControl = "no-cache";
            if (path!.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
                context.Context.Response.Headers["Service-Worker-Allowed"] = "/";
        }
    }
});
app.UseAntiforgery();
app.MapGet("/push-audio/{schoolId:int}/{name}", async (int schoolId, string name, IHttpClientFactory http) =>
{
    if (schoolId <= 0 || !System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-f0-9]{32}\\.(mp3|m4a|wav|ogg|webm)$"))
        return Results.NotFound();
    var client = http.CreateClient(SyncApiClient.HttpClientName);
    using var response = await client.GetAsync($"api/push/audio/{schoolId}/{name}");
    if (!response.IsSuccessStatusCode)
        return Results.StatusCode((int)response.StatusCode);
    var bytes = await response.Content.ReadAsByteArrayAsync();
    var type = response.Content.Headers.ContentType?.MediaType ?? "audio/mpeg";
    return Results.File(bytes, type);
}).AllowAnonymous();
app.MapFaceKiosk();
app.MapNetCall();
app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(typeof(Sikkhaloy.App.Routes).Assembly);

app.Run();
