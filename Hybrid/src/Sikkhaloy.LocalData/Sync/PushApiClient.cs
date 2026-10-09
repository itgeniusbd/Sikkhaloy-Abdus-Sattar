using System.Net.Http.Json;
using System.Text.Json;
using Sikkhaloy.Shared.Push;

namespace Sikkhaloy.LocalData.Sync;

/// <summary>Online-only client for free Web Push (api/push). Never queued offline.</summary>
public interface IPushApiClient
{
    Task<PushConfigDto> GetConfigAsync(string accessToken, CancellationToken ct = default);
    Task<PushResult> SubscribeAsync(string accessToken, PushSubscribeRequest request, CancellationToken ct = default);
    Task<PushResult> UnsubscribeAsync(string accessToken, PushUnsubscribeRequest request, CancellationToken ct = default);
    Task<PushResult> TestAsync(string accessToken, CancellationToken ct = default);
    Task<PushAdminPageDto> GetAdminAsync(string accessToken, CancellationToken ct = default);
    Task<PushResult> SaveSettingsAsync(string accessToken, PushSettingsDto request, CancellationToken ct = default);
    Task<PushResult> SendAsync(string accessToken, PushSendRequest request, CancellationToken ct = default);
    Task<PushLogDto?> GetLogAsync(string accessToken, long id, CancellationToken ct = default);
}

public sealed class PushApiClient : IPushApiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private const string NetworkError = "সার্ভারের সাথে সংযোগ হয়নি। ইন্টারনেট সংযোগ দেখে আবার চেষ্টা করুন।";

    private readonly IHttpClientFactory _httpFactory;

    public PushApiClient(IHttpClientFactory httpFactory) => _httpFactory = httpFactory;

    private async Task<T> SendAsync<T>(HttpMethod method, string url, string accessToken, object? body, Func<string, T> onError,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
            return onError("auth.expired");
        try
        {
            using var message = new HttpRequestMessage(method, url);
            if (body is not null)
                message.Content = JsonContent.Create(body, body.GetType());
            message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            var http = _httpFactory.CreateClient(SyncApiClient.HttpClientName);
            using var response = await http.SendAsync(message, ct);
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized)
                return onError("auth.expired");
            if (response.StatusCode is System.Net.HttpStatusCode.Forbidden)
                return onError("auth.forbidden");
            if (response.StatusCode is System.Net.HttpStatusCode.NotFound)
                return onError("push.notAvailable"); // older SyncApi without api/push
            var parsed = await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct);
            if (parsed is not null)
                return parsed;
            return onError(response.IsSuccessStatusCode ? "push.badReply" : $"HTTP {(int)response.StatusCode}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return onError(NetworkError);
        }
        catch (HttpRequestException)
        {
            return onError(NetworkError);
        }
        catch (JsonException)
        {
            return onError("push.badReply");
        }
        catch (NotSupportedException)
        {
            return onError("push.badReply");
        }
    }

    public Task<PushConfigDto> GetConfigAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/push/config", accessToken, null, e => new PushConfigDto { Error = e }, ct);

    public Task<PushResult> SubscribeAsync(string accessToken, PushSubscribeRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/push/subscribe", accessToken, request, e => new PushResult { Error = e }, ct);

    public Task<PushResult> UnsubscribeAsync(string accessToken, PushUnsubscribeRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/push/unsubscribe", accessToken, request, e => new PushResult { Error = e }, ct);

    public Task<PushResult> TestAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/push/test", accessToken, new { }, e => new PushResult { Error = e }, ct);

    public Task<PushAdminPageDto> GetAdminAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/push/admin", accessToken, null, e => new PushAdminPageDto { LoadError = e }, ct);

    public Task<PushResult> SaveSettingsAsync(string accessToken, PushSettingsDto request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/push/admin/settings", accessToken, request, e => new PushResult { Error = e }, ct);

    public Task<PushResult> SendAsync(string accessToken, PushSendRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/push/admin/send", accessToken, request, e => new PushResult { Error = e }, ct);

    public Task<PushLogDto?> GetLogAsync(string accessToken, long id, CancellationToken ct = default) =>
        SendAsync<PushLogDto?>(HttpMethod.Get, $"api/push/admin/log/{id}", accessToken, null, _ => null, ct);
}
