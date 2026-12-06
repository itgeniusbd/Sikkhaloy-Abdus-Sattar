using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Sikkhaloy.Shared.Push;

namespace Sikkhaloy.LocalData.Sync;

/// <summary>Online-only client for free Web Push (api/push). Never queued offline.</summary>
public interface IPushApiClient
{
    Task<PushConfigDto> GetConfigAsync(string accessToken, CancellationToken ct = default);
    Task<PushResult> SubscribeAsync(string accessToken, PushSubscribeRequest request, CancellationToken ct = default);
    Task<PushResult> RegisterFcmAsync(string accessToken, PushFcmRequest request, CancellationToken ct = default);
    Task<PushResult> UnregisterFcmAsync(string accessToken, PushFcmRequest request, CancellationToken ct = default);
    Task<PushResult> UnsubscribeAsync(string accessToken, PushUnsubscribeRequest request, CancellationToken ct = default);
    Task<PushResult> TestAsync(string accessToken, CancellationToken ct = default);
    Task<PushAdminPageDto> GetAdminAsync(string accessToken, CancellationToken ct = default);
    Task<PushResult> SaveSettingsAsync(string accessToken, PushSettingsDto request, CancellationToken ct = default);
    Task<PushResult> SendAsync(string accessToken, PushSendRequest request, CancellationToken ct = default);
    Task<List<PushStudentHitDto>> SearchStudentsAsync(string accessToken, string query, CancellationToken ct = default);
    Task<PushLogDto?> GetLogAsync(string accessToken, long id, CancellationToken ct = default);
    Task<PushInboxPageDto> GetInboxAsync(string accessToken, CancellationToken ct = default);
    Task<PushResult> MarkInboxReadAsync(string accessToken, long id, CancellationToken ct = default);
    Task<PushResult> MarkInboxAllReadAsync(string accessToken, CancellationToken ct = default);
    Task<PushResult> UploadAudioAsync(string accessToken, byte[] bytes, string fileName, CancellationToken ct = default);
    Task<PushPresetPageDto> GetPresetsAsync(string accessToken, CancellationToken ct = default);
    Task<PushResult> SavePresetAsync(string accessToken, PushPresetSaveRequest request, CancellationToken ct = default);
    /// <summary>নেট কল: which of these students have an active app device (api/netcall/devices).</summary>
    Task<NetCallDevicesDto> GetNetCallDevicesAsync(string accessToken, IReadOnlyCollection<int> studentIds, CancellationToken ct = default);
    /// <summary>নেট কল: ring the student's app and get the caller's call id / key / ICE servers (api/netcall/start).</summary>
    Task<NetCallStartResult> StartNetCallAsync(string accessToken, int studentId, CancellationToken ct = default);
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

    public Task<PushResult> RegisterFcmAsync(string accessToken, PushFcmRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/push/fcm", accessToken, request, e => new PushResult { Error = e }, ct);

    public Task<PushResult> UnregisterFcmAsync(string accessToken, PushFcmRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/push/fcm/unregister", accessToken, request, e => new PushResult { Error = e }, ct);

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

    public Task<List<PushStudentHitDto>> SearchStudentsAsync(string accessToken, string query, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/push/admin/students?q=" + Uri.EscapeDataString(query ?? ""), accessToken, null,
            _ => new List<PushStudentHitDto>(), ct);

    public Task<PushLogDto?> GetLogAsync(string accessToken, long id, CancellationToken ct = default) =>
        SendAsync<PushLogDto?>(HttpMethod.Get, $"api/push/admin/log/{id}", accessToken, null, _ => null, ct);

    public Task<PushInboxPageDto> GetInboxAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/push/inbox", accessToken, null, e => new PushInboxPageDto { Error = e }, ct);

    public Task<NetCallDevicesDto> GetNetCallDevicesAsync(string accessToken, IReadOnlyCollection<int> studentIds, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/netcall/devices?ids=" + string.Join(",", studentIds.Where(x => x > 0).Distinct().Take(300)),
            accessToken, null, e => new NetCallDevicesDto { Error = e }, ct);

    public Task<NetCallStartResult> StartNetCallAsync(string accessToken, int studentId, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/netcall/start", accessToken, new NetCallStartRequest { StudentID = studentId },
            e => new NetCallStartResult { Error = e }, ct);

    public Task<PushResult> MarkInboxReadAsync(string accessToken, long id, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, $"api/push/inbox/{id}/read", accessToken, new { }, e => new PushResult { Error = e }, ct);

    public Task<PushResult> MarkInboxAllReadAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/push/inbox/read-all", accessToken, new { }, e => new PushResult { Error = e }, ct);

    public Task<PushPresetPageDto> GetPresetsAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/push/admin/presets", accessToken, null, e => new PushPresetPageDto { Error = e }, ct);

    public Task<PushResult> SavePresetAsync(string accessToken, PushPresetSaveRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/push/admin/presets", accessToken, request, e => new PushResult { Error = e }, ct);

    public async Task<PushResult> UploadAudioAsync(string accessToken, byte[] bytes, string fileName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
            return new PushResult { Error = "auth.expired" };
        try
        {
            using var content = new MultipartFormDataContent();
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            content.Add(file, "file", string.IsNullOrWhiteSpace(fileName) ? "voice.mp3" : fileName);
            using var message = new HttpRequestMessage(HttpMethod.Post, "api/push/admin/audio") { Content = content };
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            var http = _httpFactory.CreateClient(SyncApiClient.HttpClientName);
            using var response = await http.SendAsync(message, ct);
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized)
                return new PushResult { Error = "auth.expired" };
            if (response.StatusCode is System.Net.HttpStatusCode.Forbidden)
                return new PushResult { Error = "auth.forbidden" };
            var parsed = await response.Content.ReadFromJsonAsync<PushResult>(JsonOptions, ct);
            return parsed ?? new PushResult { Error = "push.badReply" };
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException)
        {
            return new PushResult { Error = NetworkError };
        }
    }
}
