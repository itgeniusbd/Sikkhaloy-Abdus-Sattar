using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Sikkhaloy.Shared.Face;

namespace Sikkhaloy.LocalData.Sync;

/// <summary>Online-only client for face + GPS attendance (api/face). Never queued offline: a punch needs the server clock.</summary>
public interface IFaceApiClient
{
    Task<FaceSettingsDto> GetSettingsAsync(string accessToken, CancellationToken ct = default);
    Task<FaceResult> SaveSettingsAsync(string accessToken, FaceSettingsDto request, CancellationToken ct = default);
    /// <summary>Speaks one sample with the kiosk voice on the settings form (MP3 as base64); the provider key stays on the server.</summary>
    Task<FaceVoiceTestResult> TestVoiceAsync(string accessToken, FaceVoiceTestRequest request, CancellationToken ct = default);
    /// <summary>The school's bought AI credits and the ElevenLabs rate (Face settings page, Push page).</summary>
    Task<FaceVoiceCreditsDto> GetVoiceCreditsAsync(string accessToken, CancellationToken ct = default);
    /// <summary>The voices of the server's ElevenLabs account for the Voice ID drop-down (Failed = type the Voice ID).</summary>
    Task<FaceVoiceListDto> GetElevenVoicesAsync(string accessToken, CancellationToken ct = default);
    Task<FacePeopleDto> GetPeopleAsync(string accessToken, string kind, int classId, string? query, bool onlyMissing, CancellationToken ct = default);
    Task<FaceProfilePhotoDto> GetProfilePhotoAsync(string accessToken, string kind, int id, CancellationToken ct = default);
    Task<FaceResult> EnrollAsync(string accessToken, FaceEnrollRequest request, CancellationToken ct = default);
    Task<FaceResult> DeleteEnrollmentAsync(string accessToken, string kind, int id, CancellationToken ct = default);
    Task<FaceDevicesPageDto> GetDevicesAsync(string accessToken, CancellationToken ct = default);
    Task<FaceDeviceCreateResult> CreateDeviceAsync(string accessToken, FaceDeviceCreateRequest request, CancellationToken ct = default);
    Task<FaceResult> RevokeDeviceAsync(string accessToken, int deviceId, CancellationToken ct = default);
    /// <summary>Deletes one REVOKED device (an active one is refused: revoke it first).</summary>
    Task<FaceResult> DeleteDeviceAsync(string accessToken, int deviceId, CancellationToken ct = default);
    /// <summary>Deletes every revoked device of the school; <see cref="FaceResult.Id"/> = how many.</summary>
    Task<FaceResult> DeleteRevokedDevicesAsync(string accessToken, CancellationToken ct = default);
    Task<FaceReviewPageDto> GetReviewAsync(string accessToken, string state, int days, CancellationToken ct = default);
    Task<FaceResult> DecideReviewAsync(string accessToken, FaceReviewDecision request, CancellationToken ct = default);
    Task<FaceProofDto> GetProofAsync(string accessToken, long punchId, CancellationToken ct = default);
    Task<FaceSheetDto> GetStaffSheetAsync(string accessToken, int year, int month, CancellationToken ct = default);
    Task<FaceMyStatusDto> GetMyStatusAsync(string accessToken, CancellationToken ct = default);
    Task<FacePunchResult> MyPunchAsync(string accessToken, FacePunchRequest request, CancellationToken ct = default);
    Task<QrSettingsDto> GetQrSettingsAsync(string accessToken, CancellationToken ct = default);
    Task<FaceResult> SaveQrSettingsAsync(string accessToken, QrSettingsSaveRequest request, CancellationToken ct = default);
    Task<QrCardsDto> GetQrCardsAsync(string accessToken, string kind, int classId, string? query, bool photos, CancellationToken ct = default);
    Task<QrRosterDto> GetQrRosterAsync(string accessToken, CancellationToken ct = default);
    /// <summary>One QR card punch of the scan page; Reason "NetworkError" = keep it in the queue and try again.</summary>
    Task<FacePunchResult> QrPunchAsync(string accessToken, FacePunchRequest request, CancellationToken ct = default);
    /// <summary>Today's "attendance done" list of the scan page with small photos.</summary>
    Task<FaceRecentDto> GetQrRecentAsync(string accessToken, int take, CancellationToken ct = default);
    /// <summary>One spoken line with the school's face-kiosk voice (MP3 base64).</summary>
    Task<FaceVoiceTestResult> QrSpeakAsync(string accessToken, FaceVoiceSpeakRequest request, CancellationToken ct = default);
    /// <summary>Small photo (data URL in Message) of a scanned person.</summary>
    Task<FaceResult> GetQrPhotoAsync(string accessToken, string kind, int id, CancellationToken ct = default);
    Task<QrCardSearchDto> SearchQrCardsAsync(string accessToken, string? query, CancellationToken ct = default);
    /// <summary>Cancels one person's QR card; Id = the new revision.</summary>
    Task<FaceResult> CancelQrCardAsync(string accessToken, QrCardCancelRequest request, CancellationToken ct = default);
}

public sealed class FaceApiClient : IFaceApiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private const string NetworkError = "face.networkError";   // an error code: the pages translate it (FaceText.ErrorText)

    private readonly IHttpClientFactory _httpFactory;

    public FaceApiClient(IHttpClientFactory httpFactory) => _httpFactory = httpFactory;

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
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            var http = _httpFactory.CreateClient(SyncApiClient.HttpClientName);
            using var response = await http.SendAsync(message, ct);
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized)
                return onError("auth.expired");
            if (response.StatusCode is System.Net.HttpStatusCode.NotFound)
                return onError("face.notAvailable"); // older SyncApi without api/face
            var parsed = await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct);
            if (parsed is not null)
                return parsed;
            return onError(response.IsSuccessStatusCode ? "face.badReply" : $"HTTP {(int)response.StatusCode}");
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
            return onError("face.badReply");
        }
        catch (NotSupportedException)
        {
            return onError("face.badReply");
        }
    }

    private static FaceResult ResultError(string error) => new FaceResult { Error = error };

    public Task<FaceSettingsDto> GetSettingsAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/face/admin/settings", accessToken, null, e => new FaceSettingsDto { LoadError = e }, ct);

    public Task<FaceResult> SaveSettingsAsync(string accessToken, FaceSettingsDto request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/face/admin/settings", accessToken, request, ResultError, ct);

    public Task<FaceVoiceTestResult> TestVoiceAsync(string accessToken, FaceVoiceTestRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/face/admin/voice/test", accessToken, request, e => new FaceVoiceTestResult { Error = e }, ct);

    public Task<FaceVoiceCreditsDto> GetVoiceCreditsAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/face/admin/voice/credits", accessToken, null, e => new FaceVoiceCreditsDto { LoadError = e }, ct);

    public Task<FaceVoiceListDto> GetElevenVoicesAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/face/admin/voice/voices", accessToken, null, e => new FaceVoiceListDto { LoadError = e, Failed = true }, ct);

    public Task<FacePeopleDto> GetPeopleAsync(
        string accessToken, string kind, int classId, string? query, bool onlyMissing, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get,
            $"api/face/admin/people?kind={Uri.EscapeDataString(kind)}&classId={classId}&q={Uri.EscapeDataString(query ?? "")}&onlyMissing={(onlyMissing ? "true" : "false")}",
            accessToken, null, e => new FacePeopleDto { LoadError = e }, ct);

    public Task<FaceProfilePhotoDto> GetProfilePhotoAsync(string accessToken, string kind, int id, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, $"api/face/admin/profile-photo?kind={Uri.EscapeDataString(kind)}&id={id}", accessToken, null,
            e => new FaceProfilePhotoDto { Error = e }, ct);

    public Task<FaceResult> EnrollAsync(string accessToken, FaceEnrollRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/face/admin/enroll", accessToken, request, ResultError, ct);

    public Task<FaceResult> DeleteEnrollmentAsync(string accessToken, string kind, int id, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, $"api/face/admin/enroll/delete?kind={Uri.EscapeDataString(kind)}&id={id}", accessToken, new { }, ResultError, ct);

    public Task<FaceDevicesPageDto> GetDevicesAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/face/admin/devices", accessToken, null, e => new FaceDevicesPageDto { LoadError = e }, ct);

    public Task<FaceDeviceCreateResult> CreateDeviceAsync(string accessToken, FaceDeviceCreateRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/face/admin/devices", accessToken, request, e => new FaceDeviceCreateResult { Error = e }, ct);

    public Task<FaceResult> RevokeDeviceAsync(string accessToken, int deviceId, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, $"api/face/admin/devices/{deviceId}/revoke", accessToken, new { }, ResultError, ct);

    public Task<FaceResult> DeleteDeviceAsync(string accessToken, int deviceId, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Delete, $"api/face/admin/devices/{deviceId}", accessToken, null, ResultError, ct);

    public Task<FaceResult> DeleteRevokedDevicesAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/face/admin/devices/delete-revoked", accessToken, new { }, ResultError, ct);

    public Task<FaceReviewPageDto> GetReviewAsync(string accessToken, string state, int days, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, $"api/face/admin/review?state={Uri.EscapeDataString(state)}&days={days}", accessToken, null, e => new FaceReviewPageDto { LoadError = e }, ct);

    public Task<FaceResult> DecideReviewAsync(string accessToken, FaceReviewDecision request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/face/admin/review/decide", accessToken, request, ResultError, ct);

    public Task<FaceProofDto> GetProofAsync(string accessToken, long punchId, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, $"api/face/admin/review/proof?id={punchId}", accessToken, null, e => new FaceProofDto { Error = e }, ct);

    public Task<FaceSheetDto> GetStaffSheetAsync(string accessToken, int year, int month, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, $"api/face/admin/sheet?year={year}&month={month}", accessToken, null, e => new FaceSheetDto { Error = e }, ct);

    public Task<FaceMyStatusDto> GetMyStatusAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/face/me", accessToken, null, e => new FaceMyStatusDto { Error = e }, ct);

    public Task<FacePunchResult> MyPunchAsync(string accessToken, FacePunchRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/face/me/punch", accessToken, request, e => new FacePunchResult { Reason = "NetworkError", Message = e }, ct);
    public Task<QrSettingsDto> GetQrSettingsAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/face/admin/qr/settings", accessToken, null, e => new QrSettingsDto { LoadError = e }, ct);

    public Task<FaceResult> SaveQrSettingsAsync(string accessToken, QrSettingsSaveRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/face/admin/qr/settings", accessToken, request, ResultError, ct);

    public Task<QrCardsDto> GetQrCardsAsync(string accessToken, string kind, int classId, string? query, bool photos, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get,
            $"api/face/admin/qr/cards?kind={Uri.EscapeDataString(kind)}&classId={classId}&q={Uri.EscapeDataString(query ?? "")}&photos={(photos ? "true" : "false")}",
            accessToken, null, e => new QrCardsDto { Error = e }, ct);

    public Task<QrRosterDto> GetQrRosterAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/face/qr/roster", accessToken, null, e => new QrRosterDto { Error = e }, ct);

    public Task<FacePunchResult> QrPunchAsync(string accessToken, FacePunchRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/face/qr/punch", accessToken, request, e => new FacePunchResult { Reason = "NetworkError", Message = e }, ct);

    public Task<FaceRecentDto> GetQrRecentAsync(string accessToken, int take, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, $"api/face/qr/recent?take={take}", accessToken, null, e => new FaceRecentDto { Error = e }, ct);

    public Task<QrCardSearchDto> SearchQrCardsAsync(string accessToken, string? query, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, $"api/face/admin/qr/card-search?q={Uri.EscapeDataString(query ?? "")}", accessToken, null, e => new QrCardSearchDto { Error = e }, ct);

    public Task<FaceResult> CancelQrCardAsync(string accessToken, QrCardCancelRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/face/admin/qr/card-cancel", accessToken, request, ResultError, ct);

    public Task<FaceResult> GetQrPhotoAsync(string accessToken, string kind, int id, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, $"api/face/qr/photo?t={Uri.EscapeDataString(kind)}&id={id}", accessToken, null, ResultError, ct);

    public Task<FaceVoiceTestResult> QrSpeakAsync(string accessToken, FaceVoiceSpeakRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/face/qr/tts", accessToken, request, e => new FaceVoiceTestResult { Error = e }, ct);
}