using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Sikkhaloy.SyncApi.Services;

var builder = WebApplication.CreateBuilder(args);

// Local secrets (gitignored, optional): ShurjoPay merchant login etc. Keep real values out of tracked files.
builder.Configuration.AddJsonFile("appsettings.Secrets.json", optional: true, reloadOnChange: true);

builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddHttpLogging();
builder.Services.AddHttpLoggingInterceptor<Sikkhaloy.SyncApi.Services.DevicePush.DevicePushHttpLogGuard>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddHttpClient();
builder.Services.AddSingleton<EduConnectionFactory>();
builder.Services.AddSingleton<LocalOfficeMode>();
builder.Services.AddSingleton<JwtTokenService>();
builder.Services.AddSingleton<RefreshTokenStore>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<StudentSyncService>();
builder.Services.AddScoped<ClassStructureService>();
builder.Services.AddScoped<PageAccessService>();
builder.Services.AddScoped<SubAdminService>();
builder.Services.AddScoped<SubjectService>();
builder.Services.AddScoped<SubjectAssignService>();
builder.Services.AddScoped<InstitutionService>();
builder.Services.AddScoped<WebsitePublicService>();
builder.Services.AddScoped<HolidayService>();
builder.Services.AddScoped<EducationYearService>();
builder.Services.AddScoped<EmployeeService>();
builder.Services.AddScoped<SalaryService>();
builder.Services.AddScoped<StudentInfoService>();
builder.Services.AddScoped<StudentManagementService>();
builder.Services.AddScoped<HomeworkAmalService>();
builder.Services.AddScoped<AttendanceService>();
builder.Services.AddScoped<OfficeSmsGateway>();
builder.Services.AddScoped<PaymentSmsService>();
builder.Services.AddScoped<AccountsService>();
builder.Services.AddScoped<ReportsService>();
builder.Services.AddScoped<BalanceSubmissionService>();
builder.Services.AddSingleton<SchoolLinkAccessService>();
builder.Services.AddScoped<HifzService>();
builder.Services.AddScoped<MasterDataService>();
builder.Services.AddScoped<ExamService>();
builder.Services.AddScoped<DashboardService>();
builder.Services.AddScoped<StudentPortalService>();
builder.Services.AddScoped<StudentFeedbackService>();
builder.Services.AddScoped<TeacherPortalService>();
builder.Services.AddScoped<SmsOfficeService>();
builder.Services.AddScoped<SmsTemplateService>();
builder.Services.AddScoped<RoutineService>();
builder.Services.AddScoped<CommitteeService>();
builder.Services.AddScoped<InventoryService>();
builder.Services.AddScoped<PlatformInvoiceService>();
builder.Services.AddScoped<ShurjoPayCallbackService>();
builder.Services.AddScoped<SupportService>();
builder.Services.AddScoped<AuthorityService>();
// Background reset/purge jobs (authority > reset-data); singleton so jobs outlive the HTTP request.
builder.Services.AddSingleton<InstitutionResetRunner>();
builder.Services.AddSingleton<AuthorityPageGuard>();
builder.Services.AddScoped<AuthorityBasicService>();
builder.Services.AddScoped<AuthorityInvoiceService>();
builder.Services.AddScoped<AuthorityAdminService>();
// AI assistant (Phase 1): provider keys only from config (appsettings.Secrets.json / env), never from DB or client.
builder.Services.AddSingleton<Sikkhaloy.SyncApi.Services.Agent.IAiProviderStatus, Sikkhaloy.SyncApi.Services.Agent.ConfigAiProviderStatus>();
builder.Services.AddScoped<Sikkhaloy.SyncApi.Services.Agent.ShurjoPayOrderClient>();
builder.Services.AddScoped<Sikkhaloy.SyncApi.Services.Agent.AiBillingService>();
builder.Services.AddScoped<Sikkhaloy.SyncApi.Services.Agent.AiAuthorityService>();
builder.Services.AddSingleton<Sikkhaloy.SyncApi.Services.Agent.Llm.ILlmProvider, Sikkhaloy.SyncApi.Services.Agent.Llm.GeminiProvider>();
builder.Services.AddSingleton<Sikkhaloy.SyncApi.Services.Agent.Llm.LlmProviderFactory>();
builder.Services.AddScoped<Sikkhaloy.SyncApi.Services.Agent.AgentPermissionGuard>();
builder.Services.AddScoped<Sikkhaloy.SyncApi.Services.Agent.AgentStore>();
builder.Services.AddScoped<Sikkhaloy.SyncApi.Services.Agent.AgentTools>();
builder.Services.AddScoped<Sikkhaloy.SyncApi.Services.Agent.AgentService>();
// AI assistant conversation mode: spoken replies (school's Face voice) + optional server speech-to-text (AgentVoice:Stt:Enabled, off by default)
builder.Services.AddSingleton<Sikkhaloy.SyncApi.Services.Agent.IAgentSpeechToText, Sikkhaloy.SyncApi.Services.Agent.ElevenScribeSpeechToText>();
builder.Services.AddScoped<Sikkhaloy.SyncApi.Services.Agent.AgentVoiceService>();
builder.Services.AddScoped<LegacyEndpointGuard>();
// Free Web Push (VAPID keys only from config: WebPush:PublicKey / PrivateKey / Subject). Singletons + one background
// queue, so fee / attendance / notice requests never wait for the browser push services.
builder.Services.AddHttpClient(Sikkhaloy.SyncApi.Services.Push.WebPushSender.HttpClientName,
    client => client.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddHttpClient(Sikkhaloy.SyncApi.Services.Push.FcmSender.HttpClientName,
    client => client.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddSingleton<Sikkhaloy.SyncApi.Services.Push.FcmSender>();
builder.Services.AddSingleton<Sikkhaloy.SyncApi.Services.Push.PushHeardLink>();
builder.Services.AddSingleton<Sikkhaloy.SyncApi.Services.Push.WebPushSender>();
builder.Services.AddSingleton<Sikkhaloy.SyncApi.Services.Push.PushStore>();
builder.Services.AddSingleton<Sikkhaloy.SyncApi.Services.Push.PushVoiceMaker>();
builder.Services.AddSingleton<Sikkhaloy.SyncApi.Services.Push.PushDispatcher>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Sikkhaloy.SyncApi.Services.Push.PushDispatcher>());
builder.Services.AddSingleton<Sikkhaloy.SyncApi.Services.Push.PushNotifier>();
builder.Services.AddHostedService<Sikkhaloy.SyncApi.Services.Push.AutoDuePushWorker>();
// Net call: in-app WebRTC voice call to the guardian's school app (FCM ring + polling signaling + own coturn TURN).
// TURN settings only from config section NetCall (TurnUrls / TurnSecret in appsettings.Secrets.json).
builder.Services.AddSingleton<Sikkhaloy.SyncApi.Services.NetCall.NetCallOptions>();
builder.Services.AddSingleton<Sikkhaloy.SyncApi.Services.NetCall.NetCallService>();

// Face + GPS attendance (gate tablet and teacher phone)
// ElevenLabs voice is paid with the school's AI credits (AI_School_Wallet / AI_Credit_Ledger); needs AI_Voice_Credits_Migration.sql, without it ElevenLabs falls back to the normal voice
builder.Services.AddSingleton<Sikkhaloy.SyncApi.Services.Face.Voice.IFaceVoiceCredits, Sikkhaloy.SyncApi.Services.Face.Voice.FaceVoiceCredits>();
builder.Services.AddSingleton<Sikkhaloy.SyncApi.Services.Face.FaceAttendanceService>();
// Natural kiosk voice (Azure neural / ElevenLabs / VoiceStudio): keys only from config section FaceVoice (appsettings.Secrets.json / env), audio cached on disk
builder.Services.AddHttpClient(Sikkhaloy.SyncApi.Services.Face.Voice.FaceVoiceService.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(60));
builder.Services.AddSingleton(sp => new Sikkhaloy.SyncApi.Services.Face.Voice.FaceVoiceService(
    sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<IWebHostEnvironment>().ContentRootPath,
    sp.GetRequiredService<ILogger<Sikkhaloy.SyncApi.Services.Face.Voice.FaceVoiceService>>(),
    sp.GetRequiredService<Sikkhaloy.SyncApi.Services.Face.Voice.IFaceVoiceCredits>()));
builder.Services.AddSingleton(sp => new Sikkhaloy.SyncApi.Services.Face.Voice.ElevenVoiceCatalog(
    () => sp.GetRequiredService<Sikkhaloy.SyncApi.Services.Face.Voice.FaceVoiceService>().Options, sp.GetRequiredService<IHttpClientFactory>(),
    sp.GetRequiredService<ILogger<Sikkhaloy.SyncApi.Services.Face.Voice.ElevenVoiceCatalog>>()));
// Server-side absent after the late-entry time for schools with face attendance (no kiosk page needs to be open)
builder.Services.AddHostedService<Sikkhaloy.SyncApi.Services.Face.FaceAutoAbsentWorker>();
// Third attendance path: devices (ZKTeco ADMS push) send punches straight to /iclock/cdata; same decision and notification code as the face path
builder.Services.AddSingleton<Sikkhaloy.SyncApi.Services.DevicePush.DevicePushService>();
// Security PUSH (3.x) dialect detection per device serial, and a raw request trace per serial (App_Data/device-push/)
builder.Services.AddSingleton<Sikkhaloy.SyncApi.Services.DevicePush.DevicePushSecurity>();
builder.Services.AddSingleton<Sikkhaloy.SyncApi.Services.DevicePush.DevicePushTrace>();
builder.Services.AddHostedService<Sikkhaloy.SyncApi.Services.Face.FaceProofCleanupWorker>();

var jwtKey = builder.Configuration["Jwt:Key"]
             ?? throw new InvalidOperationException("Jwt:Key is missing. Set it in user secrets or environment.");
var jwtIssuer = builder.Configuration["Jwt:Issuer"] ?? "sikkhaloy-hybrid";

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtIssuer,
            ValidAudience = jwtIssuer,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
            NameClaimType = ClaimTypes.Name,
            RoleClaimType = JwtTokenService.RoleClaim
        };
    });
builder.Services.AddAuthorization();

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
        policy.AllowAnyHeader().AllowAnyMethod().AllowAnyOrigin());
});

var app = builder.Build();

app.UseHttpLogging();
// records method, path, query, body and reply of every /iclock call per serial (diagnostic; DevicePush:Trace=false turns it off)
app.UseMiddleware<Sikkhaloy.SyncApi.Services.DevicePush.DevicePushTraceMiddleware>();

app.UseExceptionHandler(errorApp =>
{
    errorApp.Run(async context =>
    {
        var error = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new { error = error?.Message ?? "Unexpected error." });
    });
});

if (app.Environment.IsDevelopment())
    app.MapOpenApi();

app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true)
    {
        var role = context.User.FindFirst(JwtTokenService.RoleClaim)?.Value;
        var path = context.Request.Path.Value ?? "";
        if (string.Equals(role, "Student", StringComparison.OrdinalIgnoreCase)
            && path.StartsWith("/api/sync", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith("/api/sync/student-portal", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith("/api/sync/homework-amal", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith("/api/sync/hifz", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith("/api/sync/tutor-sso", StringComparison.OrdinalIgnoreCase)
            && !path.Equals("/api/sync/profile/password", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { error = "auth.forbidden" });
            return;
        }

        if (string.Equals(role, "Teacher", StringComparison.OrdinalIgnoreCase)
            && path.StartsWith("/api/sync", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith("/api/sync/teacher-portal", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith("/api/sync/homework-amal", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith("/api/sync/hifz", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith("/api/sync/tutor-sso", StringComparison.OrdinalIgnoreCase)
            && !path.Equals("/api/sync/profile/password", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { error = "auth.forbidden" });
            return;
        }

        if (string.Equals(role, "Donor", StringComparison.OrdinalIgnoreCase)
            && path.StartsWith("/api/sync", StringComparison.OrdinalIgnoreCase)
            && !path.Equals("/api/sync/profile/password", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { error = "auth.forbidden" });
            return;
        }
    }

    await next();
});
app.MapControllers();
app.Run();
