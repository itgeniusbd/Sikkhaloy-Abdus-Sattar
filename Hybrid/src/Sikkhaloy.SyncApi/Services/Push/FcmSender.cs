using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sikkhaloy.SyncApi.Services.Push;

/// <summary>
/// Sends a notification to a school Android app (Firebase Cloud Messaging HTTP v1).
/// One Firebase project covers every institution app. The service-account JSON lives only on the server:
///   Firebase:ServiceAccountPath  (default App_Data/firebase-adminsdk.json)
/// Never commit that JSON. Public media URLs use Firebase:PublicApiBaseUrl when a relative path is given.
/// </summary>
public sealed class FcmSender
{
    public const string HttpClientName = "fcm";
    private const string Scope = "https://www.googleapis.com/auth/firebase.messaging";

    public sealed class FcmMessage
    {
        public required string Title { get; init; }
        public required string Body { get; init; }
        public required string Url { get; init; }
        public string? CollapseKey { get; init; }
        public bool Call { get; init; }
        public string? Type { get; init; }
        public string? AudioUrl { get; init; }
        public string? RingtoneUrl { get; init; }
        public string? LogId { get; init; }
        public string? SchoolName { get; init; }
        public string? PhotoUrl { get; init; }
        public string? LogoUrl { get; init; }
        public string? HeardUrl { get; init; }
        /// <summary>Full notice text for on-device TTS if audio cannot be played. May be longer than Body.</summary>
        public string? Speech { get; init; }
        /// <summary>Android TTL for non-call messages (net_call ring / end). Voice calls always use 180s.</summary>
        public int? TtlSeconds { get; init; }
    }

    private readonly IConfiguration _config;
    private readonly IWebHostEnvironment _env;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ILogger<FcmSender> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _access;
    private DateTime _accessUntil;
    private string? _projectId;
    private string? _email;
    private string? _pem;
    private bool _loaded;

    public FcmSender(IConfiguration config, IWebHostEnvironment env, IHttpClientFactory httpFactory, ILogger<FcmSender> log)
    {
        _config = config;
        _env = env;
        _httpFactory = httpFactory;
        _log = log;
    }

    public bool IsConfigured
    {
        get
        {
            EnsureLoaded();
            return _projectId is not null && _email is not null && _pem is not null;
        }
    }

    public Task<PushSendOutcome> SendAsync(string token, string title, string body, string url, string? collapseKey, CancellationToken ct) =>
        SendAsync(token, new FcmMessage { Title = title, Body = body, Url = url, CollapseKey = collapseKey }, ct);

    public async Task<PushSendOutcome> SendAsync(string token, FcmMessage message, CancellationToken ct)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(token) || message is null)
            return new PushSendOutcome(PushSendStatus.NotConfigured, 0, null);
        try
        {
            var access = await AccessTokenAsync(ct);
            if (string.IsNullOrWhiteSpace(access))
                return new PushSendOutcome(PushSendStatus.Failed, 0, "fcm.auth");

            var data = new Dictionary<string, string>
            {
                ["title"] = message.Title ?? "",
                ["body"] = message.Body ?? "",
                ["url"] = message.Url ?? ""
            };
            if (message.Call)
            {
                data["call"] = "true";
                data["type"] = string.IsNullOrWhiteSpace(message.Type) ? "voice_call" : message.Type!;
            }
            else if (!string.IsNullOrWhiteSpace(message.Type))
            {
                data["type"] = message.Type!;
            }
            void Add(string key, string? value)
            {
                var text = Absolutize(value);
                if (!string.IsNullOrWhiteSpace(text))
                    data[key] = text;
            }
            Add("audioUrl", message.AudioUrl);
            Add("ringtoneUrl", message.RingtoneUrl);
            if (!string.IsNullOrWhiteSpace(message.LogId))
                data["logId"] = message.LogId!;
            if (!string.IsNullOrWhiteSpace(message.SchoolName))
                data["schoolName"] = message.SchoolName!;
            Add("photoUrl", message.PhotoUrl);
            Add("logoUrl", message.LogoUrl);
            Add("heardUrl", message.HeardUrl);
            if (!string.IsNullOrWhiteSpace(message.Speech))
                data["speech"] = message.Speech!;
            FitData(data, 4096);

            var android = new Dictionary<string, object?> { ["priority"] = "HIGH" };
            if (!string.IsNullOrWhiteSpace(message.CollapseKey))
                android["collapse_key"] = message.CollapseKey;
            if (message.Call)
                android["ttl"] = "180s";
            else if (message.TtlSeconds is > 0 and var ttl)
                android["ttl"] = ttl + "s";

            var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["message"] = new Dictionary<string, object?>
                {
                    ["token"] = token.Trim(),
                    ["data"] = data,
                    ["android"] = android
                }
            });
            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"https://fcm.googleapis.com/v1/projects/{_projectId}/messages:send")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", access);
            var http = _httpFactory.CreateClient(HttpClientName);
            using var response = await http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
                return new PushSendOutcome(PushSendStatus.Sent, (int)response.StatusCode, null);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (response.StatusCode == HttpStatusCode.NotFound || text.Contains("UNREGISTERED", StringComparison.OrdinalIgnoreCase))
                return new PushSendOutcome(PushSendStatus.Gone, (int)response.StatusCode, "gone");
            _log.LogInformation("FCM send failed {Status}: {Body}", (int)response.StatusCode, text.Length > 300 ? text[..300] : text);
            return new PushSendOutcome(PushSendStatus.Failed, (int)response.StatusCode, "fcm." + (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "FCM send failed.");
            return new PushSendOutcome(PushSendStatus.Failed, 0, "fcm.error");
        }
    }

    /// <summary>Keep an FCM data payload under 4 KB, preferring audio and speech over decorative URLs.</summary>
    private static void FitData(Dictionary<string, string> data, int limit)
    {
        int Size()
        {
            var n = 0;
            foreach (var kv in data)
                n += Encoding.UTF8.GetByteCount(kv.Key) + Encoding.UTF8.GetByteCount(kv.Value);
            return n;
        }

        static string Cut(string text, int keep)
        {
            if (keep < 8) keep = 8;
            if (text.Length <= keep) return text;
            return text[..keep].TrimEnd() + "…";
        }

        foreach (var field in new[] { "speech", "body" })
        {
            while (Size() > limit && data.TryGetValue(field, out var text) && text.Length > 8)
            {
                var overflow = Size() - limit;
                var keep = Math.Max(8, text.Length - Math.Max(16, overflow));
                data[field] = Cut(text, keep);
            }
        }
        foreach (var field in new[] { "ringtoneUrl", "logoUrl", "photoUrl" })
        {
            if (Size() <= limit)
                break;
            data.Remove(field);
        }
    }

    private string? Absolutize(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;
        url = url.Trim();
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return url;
        var root = (_config["Firebase:PublicApiBaseUrl"] ?? "").Trim().TrimEnd('/');
        if (root.Length == 0)
            root = "https://hybridapi.sikkhaloy.com";
        return root + "/" + url.TrimStart('/');
    }

    private void EnsureLoaded()
    {
        if (_loaded)
            return;
        _loaded = true;
        try
        {
            var path = (_config["Firebase:ServiceAccountPath"] ?? "App_Data/firebase-adminsdk.json").Trim();
            if (!Path.IsPathRooted(path))
                path = Path.Combine(_env.ContentRootPath, path);
            if (!File.Exists(path))
                return;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            _projectId = root.TryGetProperty("project_id", out var project) ? project.GetString() : null;
            _email = root.TryGetProperty("client_email", out var email) ? email.GetString() : null;
            _pem = root.TryGetProperty("private_key", out var key) ? key.GetString() : null;
            if (string.IsNullOrWhiteSpace(_projectId) || string.IsNullOrWhiteSpace(_email) || string.IsNullOrWhiteSpace(_pem))
            {
                _projectId = _email = _pem = null;
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Firebase service account could not be read.");
            _projectId = _email = _pem = null;
        }
    }

    private async Task<string?> AccessTokenAsync(CancellationToken ct)
    {
        if (_access is not null && _accessUntil > DateTime.UtcNow.AddMinutes(2))
            return _access;
        await _gate.WaitAsync(ct);
        try
        {
            if (_access is not null && _accessUntil > DateTime.UtcNow.AddMinutes(2))
                return _access;
            var jwt = Sign();
            using var body = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                ["assertion"] = jwt
            });
            var http = _httpFactory.CreateClient(HttpClientName);
            using var response = await http.PostAsync("https://oauth2.googleapis.com/token", body, ct);
            var json = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                _log.LogWarning("Firebase auth failed {Status}: {Body}", (int)response.StatusCode, json.Length > 300 ? json[..300] : json);
                return null;
            }
            using var doc = JsonDocument.Parse(json);
            _access = doc.RootElement.GetProperty("access_token").GetString();
            var seconds = doc.RootElement.TryGetProperty("expires_in", out var exp) ? exp.GetInt32() : 3600;
            _accessUntil = DateTime.UtcNow.AddSeconds(Math.Max(60, seconds - 60));
            return _access;
        }
        finally
        {
            _gate.Release();
        }
    }

    private string Sign()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var header = B64(Encoding.UTF8.GetBytes("{\"alg\":\"RS256\",\"typ\":\"JWT\"}"));
        var claim = B64(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            iss = _email,
            scope = Scope,
            aud = "https://oauth2.googleapis.com/token",
            iat = now,
            exp = now + 3600
        })));
        var unsigned = header + "." + claim;
        using var rsa = RSA.Create();
        rsa.ImportFromPem(_pem);
        var sig = rsa.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return unsigned + "." + B64(sig);
    }

    private static string B64(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
