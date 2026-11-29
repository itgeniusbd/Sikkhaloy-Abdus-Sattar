using System.Net;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;

namespace Sikkhaloy.SyncApi.Services.Push;

public enum PushSendStatus
{
    /// <summary>The push service accepted the message (201/202).</summary>
    Sent,
    /// <summary>404 / 410: the subscription is gone (app uninstalled, permission removed, expired) - deactivate it.</summary>
    Gone,
    /// <summary>Anything else after the retries (5xx, 429, network, 400/403 ...). The subscription is kept.</summary>
    Failed,
    /// <summary>No VAPID keys / push switched off in config.</summary>
    NotConfigured,
    /// <summary>Endpoint host is not a known browser push service (never contacted).</summary>
    Rejected
}

public readonly record struct PushSendOutcome(PushSendStatus Status, int HttpStatus, string? Error);

/// <summary>A device (one row of dbo.Hybrid_Push_Subscription).</summary>
public sealed class PushTarget
{
    public long Id { get; init; }
    public string Endpoint { get; init; } = "";
    public string P256dh { get; init; } = "";
    public string Auth { get; init; } = "";
}

/// <summary>
/// Sends one Web Push message (RFC 8030 + RFC 8291 aes128gcm + RFC 8292 VAPID) with Lib.Net.Http.WebPush.
/// Keys only from configuration (appsettings.Secrets.json on the server / environment variables), never from the DB:
///   WebPush:PublicKey   base64url uncompressed P-256 public key (also handed to the browser)
///   WebPush:PrivateKey  base64url P-256 private key (secret)
///   WebPush:Subject     "mailto:..." or "https://..." contact for the push services
///   WebPush:Enabled     optional kill switch (default true when the keys are set)
///   WebPush:AllowedHosts optional extra endpoint host suffixes (comma separated) besides the known push services
/// Retries 429 / 5xx / network errors up to 3 attempts with backoff (Retry-After honoured, capped).
/// </summary>
public sealed class WebPushSender
{
    public const string HttpClientName = "webpush";
    private const int MaxAttempts = 3;
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(20);

    /// <summary>Endpoint host suffixes of the browser push services (SSRF guard: the server only POSTs there).</summary>
    private static readonly string[] KnownPushHosts =
    [
        "fcm.googleapis.com",            // Chrome, Android, Samsung Internet, Opera, Brave
        "android.googleapis.com",        // old Chrome endpoints
        "push.services.mozilla.com",     // Firefox
        "push.apple.com",                // Safari 16+, iOS/iPadOS 16.4+ home-screen apps (web.push.apple.com)
        "notify.windows.com"             // Edge (wns2-*.notify.windows.com)
    ];

    private readonly IConfiguration _config;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ILogger<WebPushSender> _log;

    public WebPushSender(IConfiguration config, IHttpClientFactory httpFactory, ILogger<WebPushSender> log)
    {
        _config = config;
        _httpFactory = httpFactory;
        _log = log;
    }

    public string PublicKey => (_config["WebPush:PublicKey"] ?? "").Trim();
    private string PrivateKey => (_config["WebPush:PrivateKey"] ?? "").Trim();
    private string Subject
    {
        get
        {
            var subject = (_config["WebPush:Subject"] ?? "").Trim();
            return subject.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
                   || subject.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? subject
                : "mailto:info@sikkhaloy.com";
        }
    }

    public bool IsConfigured =>
        _config.GetValue("WebPush:Enabled", true)
        && PublicKey.Length > 40 && PrivateKey.Length > 20;

    /// <summary>https only, and the host must be a browser push service (or a WebPush:AllowedHosts suffix).</summary>
    public bool IsAllowedEndpoint(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint) || endpoint.Length > 2000
            || !Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri))
            return false;
        var extra = (_config["WebPush:AllowedHosts"] ?? "")
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // a test host from WebPush:AllowedHosts may be plain http (local fake push service in tests only)
        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && extra.Any(h => HostMatches(uri.Host, h))))
            return false;
        return KnownPushHosts.Concat(extra).Any(h => HostMatches(uri.Host, h));
    }

    private static bool HostMatches(string host, string suffix)
    {
        suffix = suffix.Trim().TrimStart('.');
        return suffix.Length > 0
               && (host.Equals(suffix, StringComparison.OrdinalIgnoreCase)
                   || host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A fresh instance per send: VapidAuthentication holds an ECDsa key that is not safe to share across threads.</summary>
    private VapidAuthentication Vapid() => new(PublicKey, PrivateKey) { Subject = Subject };

    /// <param name="ttlSeconds">How long the push service keeps the message for an offline phone.</param>
    /// <param name="topic">Optional collapse key (a newer message with the same topic replaces an undelivered one).</param>
    public async Task<PushSendOutcome> SendAsync(
        PushTarget target, string payloadJson, int ttlSeconds, bool urgent, string? topic, CancellationToken ct)
    {
        if (!IsConfigured)
            return new PushSendOutcome(PushSendStatus.NotConfigured, 0, "push.notConfigured");
        if (!IsAllowedEndpoint(target.Endpoint))
            return new PushSendOutcome(PushSendStatus.Rejected, 0, "push.badEndpoint");

        VapidAuthentication? vapid;
        try
        {
            vapid = Vapid();
        }
        catch (Exception ex)
        {
            _log.LogError("WebPush: VAPID keys could not be loaded ({Type}). Check WebPush:PublicKey / PrivateKey.", ex.GetType().Name);
            return new PushSendOutcome(PushSendStatus.NotConfigured, 0, "push.badKeys");
        }
        using var vapidScope = vapid;

        var subscription = new PushSubscription { Endpoint = target.Endpoint.Trim() };
        subscription.SetKey(PushEncryptionKeyName.P256DH, target.P256dh);
        subscription.SetKey(PushEncryptionKeyName.Auth, target.Auth);

        string? lastError = null;
        var lastStatus = 0;
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            TimeSpan? retryAfter = null;
            try
            {
                var http = _httpFactory.CreateClient(HttpClientName);
                var client = new PushServiceClient(http)
                {
                    AutoRetryAfter = false,
                    DefaultAuthentication = vapid,
                    DefaultAuthenticationScheme = VapidAuthenticationScheme.Vapid
                };
                var message = new PushMessage(payloadJson)
                {
                    TimeToLive = Math.Clamp(ttlSeconds, 60, 28 * 24 * 3600),
                    Urgency = urgent ? PushMessageUrgency.High : PushMessageUrgency.Normal,
                    Topic = CleanTopic(topic)
                };
                await client.RequestPushMessageDeliveryAsync(subscription, message, ct);
                return new PushSendOutcome(PushSendStatus.Sent, 201, null);
            }
            catch (PushServiceClientException ex)
            {
                lastStatus = (int)ex.StatusCode;
                lastError = Trim($"HTTP {lastStatus}: {ex.Body ?? ex.Message}");
                if (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                    return new PushSendOutcome(PushSendStatus.Gone, lastStatus, lastError);
                var retryable = ex.StatusCode == HttpStatusCode.TooManyRequests || lastStatus >= 500;
                if (!retryable)
                    return new PushSendOutcome(PushSendStatus.Failed, lastStatus, lastError);
                retryAfter = ex.Headers?.RetryAfter?.Delta
                             ?? (ex.Headers?.RetryAfter?.Date is { } at ? at - DateTimeOffset.UtcNow : null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new PushSendOutcome(PushSendStatus.Failed, lastStatus, lastError ?? "cancelled");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                lastStatus = 0;
                lastError = Trim(ex.GetType().Name + ": " + ex.Message);
            }
            catch (Exception ex)
            {
                // bad subscription keys (not a P-256 point etc.) - retrying will not help
                return new PushSendOutcome(PushSendStatus.Failed, 0, Trim(ex.GetType().Name + ": " + ex.Message));
            }

            if (attempt == MaxAttempts)
                break;
            var delay = retryAfter is { } ra && ra > TimeSpan.Zero
                ? (ra > MaxRetryDelay ? MaxRetryDelay : ra)
                : TimeSpan.FromMilliseconds(Math.Pow(2, attempt - 1) * 1000 + Random.Shared.Next(0, 400));
            try
            {
                await Task.Delay(delay, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        return new PushSendOutcome(PushSendStatus.Failed, lastStatus, lastError);
    }

    /// <summary>Topic header: max 32 chars of the URL-safe base64 alphabet.</summary>
    private static string? CleanTopic(string? topic)
    {
        if (string.IsNullOrWhiteSpace(topic))
            return null;
        var clean = new string(topic.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').ToArray());
        return clean.Length == 0 ? null : clean.Length > 32 ? clean[..32] : clean;
    }

    private static string Trim(string text) => text.Length > 380 ? text[..380] : text;
}
