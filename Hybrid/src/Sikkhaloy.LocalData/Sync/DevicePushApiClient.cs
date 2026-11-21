using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Sikkhaloy.Shared.DevicePush;

namespace Sikkhaloy.LocalData.Sync;

/// <summary>Online-only client of the device push admin page (api/devicepush/admin). Needs the server, never queued offline.</summary>
public interface IDevicePushApiClient
{
    Task<DevicePushPageDto> GetDevicesAsync(string accessToken, CancellationToken ct = default);
    Task<DevicePushCreateResult> CreateAsync(string accessToken, DevicePushCreateRequest request, CancellationToken ct = default);
    Task<DevicePushResult> UpdateAsync(string accessToken, DevicePushUpdateRequest request, CancellationToken ct = default);
    Task<DevicePushCreateResult> NewTokenAsync(string accessToken, int deviceId, CancellationToken ct = default, bool shortCode = false);
    Task<DevicePushResult> DeleteAsync(string accessToken, int deviceId, CancellationToken ct = default);
    Task<DevicePushUnmappedPageDto> GetUnmappedAsync(string accessToken, CancellationToken ct = default);
    Task<DevicePushRecentPageDto> GetRecentAsync(string accessToken, int take, string? scope = null, CancellationToken ct = default);
    Task<DevicePushResult> ReprocessAsync(string accessToken, CancellationToken ct = default);
    Task<DevicePushStuckDto> GetStuckAsync(string accessToken, CancellationToken ct = default);
    Task<DevicePushResult> DeleteLogsAsync(string accessToken, DevicePushLogIdsRequest request, CancellationToken ct = default);
    Task<DevicePushResult> PurgeStuckAsync(string accessToken, DevicePushPurgeRequest request, CancellationToken ct = default);
    Task<DevicePushResult> ProcessLogsAsync(string accessToken, DevicePushLogIdsRequest request, CancellationToken ct = default);
    Task<DevicePushUserOptionsDto> GetUserOptionsAsync(string accessToken, CancellationToken ct = default);
    Task<DevicePushUserPeopleDto> GetUserPeopleAsync(string accessToken, string? type, int classId, int sectionId, string? search, CancellationToken ct = default);
    Task<DevicePushUserSendResult> SendUsersAsync(string accessToken, DevicePushUserSendRequest request, CancellationToken ct = default);
    Task<DevicePushCommandPageDto> GetCommandsAsync(string accessToken, int deviceId, string? status, int take, CancellationToken ct = default);
    Task<DevicePushResult> CommandActionAsync(string accessToken, DevicePushCommandActionRequest request, CancellationToken ct = default);
    Task<DevicePushResult> SetAutoSyncAsync(string accessToken, DevicePushAutoSyncRequest request, CancellationToken ct = default);
    Task<DevicePushAssignPinResult> AssignPinAsync(string accessToken, DevicePushAssignPinRequest request, CancellationToken ct = default);
    Task<DevicePushCompareDto> GetCompareAsync(string accessToken, int deviceId, CancellationToken ct = default);
    Task<DevicePushResult> AskDeviceUsersAsync(string accessToken, DevicePushCompareRequest request, CancellationToken ct = default);
    Task<DevicePushResult> RemoveDeviceExtrasAsync(string accessToken, DevicePushCompareRemoveRequest request, CancellationToken ct = default);
    Task<DevicePushCompareCardResult> SaveDeviceCardsAsync(string accessToken, DevicePushCompareCardRequest request, CancellationToken ct = default);
    Task<DevicePushResult> PushCompareAsync(string accessToken, DevicePushComparePushRequest request, CancellationToken ct = default);
    Task<DevicePushBioStatusDto> GetBioStatusAsync(string accessToken, CancellationToken ct = default);
    Task<DevicePushResult> AskBioBackupAsync(string accessToken, DevicePushBioAskRequest request, CancellationToken ct = default);
    Task<DevicePushBioRestoreResult> RestoreBioAsync(string accessToken, DevicePushBioRestoreRequest request, CancellationToken ct = default);
    Task<DevicePushResult> SetAutoBackupAsync(string accessToken, DevicePushAutoSyncRequest request, CancellationToken ct = default);
}

public sealed class DevicePushApiClient : IDevicePushApiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly IHttpClientFactory _httpFactory;

    public DevicePushApiClient(IHttpClientFactory httpFactory) => _httpFactory = httpFactory;

    // Error codes are the ones FaceApiClient uses (auth.expired, face.networkError, face.notAvailable, face.badReply) so one translation serves both.
    private async Task<T> SendAsync<T>(HttpMethod method, string url, string accessToken, object? body, Func<string, T> onError, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
            return onError("auth.expired");
        try
        {
            using var message = new HttpRequestMessage(method, url);
            if (body is not null)
                message.Content = JsonContent.Create(body, body.GetType());
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            var http = _httpFactory.CreateClient(SyncApiClient.HttpClientName);
            using var response = await http.SendAsync(message, ct);
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized)
                return onError("auth.expired");
            if (response.StatusCode is System.Net.HttpStatusCode.NotFound)
                return onError("face.notAvailable");
            var parsed = await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct);
            if (parsed is not null)
                return parsed;
            return onError(response.IsSuccessStatusCode ? "face.badReply" : $"HTTP {(int)response.StatusCode}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return onError("face.networkError");
        }
        catch (HttpRequestException)
        {
            return onError("face.networkError");
        }
        catch (JsonException)
        {
            return onError("face.badReply");
        }
        catch (NotSupportedException)
        {
            return onError("face.badReply");
        }
    }

    private static DevicePushResult ResultError(string error) => new() { Error = error };
    private static DevicePushCreateResult CreateError(string error) => new() { Error = error };

    public Task<DevicePushPageDto> GetDevicesAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/devicepush/admin/devices", accessToken, null, e => new DevicePushPageDto { LoadError = e }, ct);

    public Task<DevicePushCreateResult> CreateAsync(string accessToken, DevicePushCreateRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/devicepush/admin/devices", accessToken, request, CreateError, ct);

    public Task<DevicePushResult> UpdateAsync(string accessToken, DevicePushUpdateRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/devicepush/admin/devices/update", accessToken, request, ResultError, ct);

    public Task<DevicePushCreateResult> NewTokenAsync(string accessToken, int deviceId, CancellationToken ct = default, bool shortCode = false) =>
        SendAsync(HttpMethod.Post, $"api/devicepush/admin/devices/{deviceId}/token", accessToken, new DevicePushNewTokenRequest { ShortCode = shortCode }, CreateError, ct);

    public Task<DevicePushResult> DeleteAsync(string accessToken, int deviceId, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, $"api/devicepush/admin/devices/{deviceId}/delete", accessToken, new { }, ResultError, ct);

    public Task<DevicePushUnmappedPageDto> GetUnmappedAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/devicepush/admin/unmapped", accessToken, null, e => new DevicePushUnmappedPageDto { LoadError = e }, ct);

    public Task<DevicePushRecentPageDto> GetRecentAsync(string accessToken, int take, string? scope = null, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, $"api/devicepush/admin/recent?take={take}" + (string.IsNullOrEmpty(scope) ? "" : "&scope=" + Uri.EscapeDataString(scope)), accessToken, null, e => new DevicePushRecentPageDto { LoadError = e }, ct);

    public Task<DevicePushResult> ReprocessAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/devicepush/admin/reprocess", accessToken, new { }, ResultError, ct);

    public Task<DevicePushStuckDto> GetStuckAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/devicepush/admin/log/stuck", accessToken, null, e => new DevicePushStuckDto { LoadError = e }, ct);

    public Task<DevicePushResult> DeleteLogsAsync(string accessToken, DevicePushLogIdsRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/devicepush/admin/log/delete", accessToken, request, ResultError, ct);

    public Task<DevicePushResult> PurgeStuckAsync(string accessToken, DevicePushPurgeRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/devicepush/admin/log/purge", accessToken, request, ResultError, ct);

    public Task<DevicePushResult> ProcessLogsAsync(string accessToken, DevicePushLogIdsRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/devicepush/admin/log/process", accessToken, request, ResultError, ct);

    public Task<DevicePushUserOptionsDto> GetUserOptionsAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/devicepush/admin/users/options", accessToken, null, e => new DevicePushUserOptionsDto { LoadError = e }, ct);

    public Task<DevicePushUserPeopleDto> GetUserPeopleAsync(string accessToken, string? type, int classId, int sectionId, string? search, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, $"api/devicepush/admin/users/people?type={Uri.EscapeDataString(type ?? "")}&classId={classId}&sectionId={sectionId}&q={Uri.EscapeDataString(search ?? "")}",
            accessToken, null, e => new DevicePushUserPeopleDto { LoadError = e }, ct);

    public Task<DevicePushUserSendResult> SendUsersAsync(string accessToken, DevicePushUserSendRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/devicepush/admin/users/send", accessToken, request, e => new DevicePushUserSendResult { Error = e }, ct);

    public Task<DevicePushCommandPageDto> GetCommandsAsync(string accessToken, int deviceId, string? status, int take, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, $"api/devicepush/admin/users/commands?deviceId={deviceId}&take={take}" + (string.IsNullOrEmpty(status) ? "" : "&status=" + Uri.EscapeDataString(status)),
            accessToken, null, e => new DevicePushCommandPageDto { LoadError = e }, ct);

    public Task<DevicePushResult> CommandActionAsync(string accessToken, DevicePushCommandActionRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/devicepush/admin/users/commands/action", accessToken, request, ResultError, ct);

    public Task<DevicePushResult> SetAutoSyncAsync(string accessToken, DevicePushAutoSyncRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/devicepush/admin/users/autosync", accessToken, request, ResultError, ct);

    public Task<DevicePushAssignPinResult> AssignPinAsync(string accessToken, DevicePushAssignPinRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/devicepush/admin/users/pin", accessToken, request, e => new DevicePushAssignPinResult { Error = e, Key = request.Key }, ct);

    public Task<DevicePushCompareDto> GetCompareAsync(string accessToken, int deviceId, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, $"api/devicepush/admin/users/compare?deviceId={deviceId}", accessToken, null, e => new DevicePushCompareDto { LoadError = e, DeviceId = deviceId }, ct);

    public Task<DevicePushResult> AskDeviceUsersAsync(string accessToken, DevicePushCompareRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/devicepush/admin/users/compare/ask", accessToken, request, ResultError, ct);

    public Task<DevicePushResult> RemoveDeviceExtrasAsync(string accessToken, DevicePushCompareRemoveRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/devicepush/admin/users/compare/remove", accessToken, request, ResultError, ct);

    public Task<DevicePushCompareCardResult> SaveDeviceCardsAsync(string accessToken, DevicePushCompareCardRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/devicepush/admin/users/compare/cards", accessToken, request, e => new DevicePushCompareCardResult { Error = e }, ct);

    public Task<DevicePushResult> PushCompareAsync(string accessToken, DevicePushComparePushRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/devicepush/admin/users/compare/push", accessToken, request, ResultError, ct);

    public Task<DevicePushBioStatusDto> GetBioStatusAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/devicepush/admin/users/bio", accessToken, null, e => new DevicePushBioStatusDto { LoadError = e }, ct);

    public Task<DevicePushResult> AskBioBackupAsync(string accessToken, DevicePushBioAskRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/devicepush/admin/users/bio/backup", accessToken, request, ResultError, ct);

    public Task<DevicePushBioRestoreResult> RestoreBioAsync(string accessToken, DevicePushBioRestoreRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/devicepush/admin/users/bio/restore", accessToken, request, e => new DevicePushBioRestoreResult { Error = e }, ct);

    public Task<DevicePushResult> SetAutoBackupAsync(string accessToken, DevicePushAutoSyncRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/devicepush/admin/users/bio/auto", accessToken, request, ResultError, ct);
}
