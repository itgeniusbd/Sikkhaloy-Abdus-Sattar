using System.Net.Http.Json;
using System.Text.Json;
using Sikkhaloy.Shared.Agent;

namespace Sikkhaloy.LocalData.Sync;

/// <summary>Online-only client for the AI assistant (api/agent) and AI billing (api/sync/ai). Never queued offline.</summary>
public interface IAgentApiClient
{
    Task<AgentStatusDto> GetStatusAsync(string accessToken, CancellationToken ct = default);
    Task<AgentChatResponse> ChatAsync(string accessToken, AgentChatRequest request, CancellationToken ct = default);
    Task<AgentChatResponse> OcrAsync(string accessToken, AgentOcrRequest request, CancellationToken ct = default);
    Task<AgentOcrProgressDto> OcrProgressAsync(string accessToken, string progressId, CancellationToken ct = default);
    Task<AgentActionResult> ProposeAsync(string accessToken, AgentProposeRequest request, CancellationToken ct = default);
    Task<AgentActionResult> ConfirmAsync(string accessToken, AgentConfirmRequest request, CancellationToken ct = default);
    Task<AgentActionResult> CancelAsync(string accessToken, AgentCancelRequest request, CancellationToken ct = default);
    Task<AgentVisualPlanResult> VisualPlanAsync(string accessToken, AgentVisualRequest request, CancellationToken ct = default);
    Task<AgentActionResult> VisualCommitAsync(string accessToken, AgentVisualRequest request, CancellationToken ct = default);
    Task<AgentActionResult> VisualFinishAsync(string accessToken, AgentVisualFinishRequest request, CancellationToken ct = default);
    Task<AgentChatResponse> ChargeTurnAsync(string accessToken, AgentChargeTurnRequest request, CancellationToken ct = default);
    Task<AgentActionResult> StepCommitAsync(string accessToken, AgentVisualRequest request, CancellationToken ct = default);
    Task<AiMeterDto> GetMeterAsync(string accessToken, CancellationToken ct = default);
    Task<AgentSpeakResult> SpeakAsync(string accessToken, AgentSpeakRequest request, CancellationToken ct = default);
    Task<AgentTranscribeResult> TranscribeAsync(string accessToken, AgentTranscribeRequest request, CancellationToken ct = default);
    Task<AiBillingPageDto> GetBillingAsync(string accessToken, CancellationToken ct = default);
    Task<AiBuyResult> BuyPackAsync(string accessToken, AiBuyRequest request, CancellationToken ct = default);
    Task<AiResult> SelectModelAsync(string accessToken, AiSelectModelRequest request, CancellationToken ct = default);
    Task<AiResult> MarkNotificationsReadAsync(string accessToken, CancellationToken ct = default);

    // Authority (/authority/ai-billing)
    Task<AiAuthorityPageDto> GetAuthorityAiAsync(string accessToken, CancellationToken ct = default);
    Task<AiResult> SaveAuthorityAiSettingsAsync(string accessToken, AiBillingSettingsDto request, CancellationToken ct = default);
    Task<AiResult> SaveAuthorityAiPackAsync(string accessToken, AiSavePackRequest request, CancellationToken ct = default);
    Task<AiResult> DeleteAuthorityAiPackAsync(string accessToken, int packId, CancellationToken ct = default);
    Task<AiResult> SaveAuthorityAiModelAsync(string accessToken, AiSaveModelRequest request, CancellationToken ct = default);
    Task<List<AiInstitutionRowDto>> GetAuthorityAiInstitutionsAsync(string accessToken, string? query, CancellationToken ct = default);
    Task<AiResult> UpdateAuthorityAiInstitutionAsync(string accessToken, AiInstitutionUpdateRequest request, CancellationToken ct = default);
    Task<AiResult> TopUpAuthorityAiAsync(string accessToken, AiTopUpRequest request, CancellationToken ct = default);
    Task<AiReportDto> GetAuthorityAiReportAsync(string accessToken, int months, CancellationToken ct = default);
}

public sealed class AgentApiClient : IAgentApiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private const string NetworkError = "সার্ভারের সাথে সংযোগ হয়নি। ইন্টারনেট সংযোগ দেখে আবার চেষ্টা করুন।";
    private const string TimeoutError = "সার্ভার সময়মতো উত্তর দেয়নি। আবার চেষ্টা করুন।";

    /// <summary>True for the "server unreachable / no internet" (or timeout) text this client returns instead of
    /// throwing; the AI panel, header chip and /ai/billing show their offline state for it (desktop without internet).</summary>
    public static bool IsNetworkError(string? text) =>
        !string.IsNullOrWhiteSpace(text) && (text == NetworkError || text == TimeoutError);

    private readonly IHttpClientFactory _httpFactory;

    public AgentApiClient(IHttpClientFactory httpFactory)
    {
        _httpFactory = httpFactory;
    }

    private HttpClient Http() => _httpFactory.CreateClient(SyncApiClient.HttpClientName);

    private async Task<T> SendAsync<T>(HttpMethod method, string url, string accessToken, object? body, Func<string, T> onError, CancellationToken ct,
        TimeSpan? timeout = null)
    {
        try
        {
            using var message = new HttpRequestMessage(method, url);
            if (body is not null)
                message.Content = JsonContent.Create(body, body.GetType());
            message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            var http = Http();
            if (timeout is { } limit)
                http.Timeout = limit; // a new client instance per call: safe to set before the first request
            using var response = await http.SendAsync(message, ct);
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized)
                return onError("সেশন শেষ হয়েছে। আবার লগইন করুন।");
            if (response.StatusCode is System.Net.HttpStatusCode.Forbidden)
                return onError("এই কাজের অনুমতি আপনার নেই।");
            if (!response.IsSuccessStatusCode)
                return onError($"সার্ভার এরর ({(int)response.StatusCode})।");
            return await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct) ?? onError("সার্ভার উত্তর পড়া যায়নি।");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return onError(TimeoutError);
        }
        catch (HttpRequestException)
        {
            return onError(NetworkError);
        }
        catch (JsonException)
        {
            return onError("সার্ভার উত্তর পড়া যায়নি।");
        }
    }

    public Task<AgentStatusDto> GetStatusAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/agent/status", accessToken, null, e => new AgentStatusDto { Reason = e }, ct);

    public Task<AgentSpeakResult> SpeakAsync(string accessToken, AgentSpeakRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/agent/speak", accessToken, request, e => new AgentSpeakResult { UseBrowser = true, Error = "net", SpeechText = request.Text }, ct, TimeSpan.FromSeconds(60));

    public Task<AgentTranscribeResult> TranscribeAsync(string accessToken, AgentTranscribeRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/agent/transcribe", accessToken, request, e => new AgentTranscribeResult { Error = "net" }, ct, TimeSpan.FromSeconds(60));

    public Task<AgentChatResponse> ChatAsync(string accessToken, AgentChatRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/agent/chat", accessToken, request, e => new AgentChatResponse { Error = "net", Reply = e }, ct);

    /// <summary>Big routine photos are read in parts on the server and may take several minutes.</summary>
    public Task<AgentChatResponse> OcrAsync(string accessToken, AgentOcrRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/agent/ocr", accessToken, request, e => new AgentChatResponse { Error = "net", Reply = e }, ct, TimeSpan.FromMinutes(10));

    public Task<AgentOcrProgressDto> OcrProgressAsync(string accessToken, string progressId, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/agent/ocr/progress/" + Uri.EscapeDataString(progressId), accessToken, null, _ => new AgentOcrProgressDto(), ct, TimeSpan.FromSeconds(15));

    public Task<AgentActionResult> ProposeAsync(string accessToken, AgentProposeRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/agent/propose", accessToken, request, e => new AgentActionResult { Error = "net", Message = e }, ct);

    public Task<AgentActionResult> ConfirmAsync(string accessToken, AgentConfirmRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/agent/confirm", accessToken, request, e => new AgentActionResult { Error = "net", Message = e }, ct);

    public Task<AgentActionResult> CancelAsync(string accessToken, AgentCancelRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/agent/cancel", accessToken, request, e => new AgentActionResult { Error = "net", Message = e }, ct);

    public Task<AgentVisualPlanResult> VisualPlanAsync(string accessToken, AgentVisualRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/agent/visual/plan", accessToken, request, e => new AgentVisualPlanResult { Error = "net", Message = e }, ct);

    public Task<AgentActionResult> VisualCommitAsync(string accessToken, AgentVisualRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/agent/visual/commit", accessToken, request, e => new AgentActionResult { Error = "net", Message = e }, ct);

    public Task<AgentActionResult> VisualFinishAsync(string accessToken, AgentVisualFinishRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/agent/visual/finish", accessToken, request, e => new AgentActionResult { Error = "net", Message = e }, ct);

    public Task<AgentChatResponse> ChargeTurnAsync(string accessToken, AgentChargeTurnRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/agent/charge-turn", accessToken, request, e => new AgentChatResponse { Error = "net", Reply = e }, ct);

    public Task<AgentActionResult> StepCommitAsync(string accessToken, AgentVisualRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/agent/step/commit", accessToken, request, e => new AgentActionResult { Error = "net", Message = e }, ct);

    public Task<AiMeterDto> GetMeterAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/sync/ai/meter", accessToken, null, _ => new AiMeterDto { Ready = false }, ct);

    public Task<AiBillingPageDto> GetBillingAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/sync/ai/billing", accessToken, null, e => new AiBillingPageDto { Meter = new AiMeterDto { Ready = false }, LoadError = e }, ct);

    public Task<AiBuyResult> BuyPackAsync(string accessToken, AiBuyRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/sync/ai/buy", accessToken, request, e => new AiBuyResult { Error = "net", Message = e }, ct);

    public Task<AiResult> SelectModelAsync(string accessToken, AiSelectModelRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/sync/ai/model", accessToken, request, e => new AiResult { Error = "net", Message = e }, ct);

    public Task<AiResult> MarkNotificationsReadAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/sync/ai/notifications/read", accessToken, new { }, e => new AiResult { Error = "net", Message = e }, ct);

    public Task<AiAuthorityPageDto> GetAuthorityAiAsync(string accessToken, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/sync/authority/ai", accessToken, null, _ => new AiAuthorityPageDto { Ready = false }, ct);

    public Task<AiResult> SaveAuthorityAiSettingsAsync(string accessToken, AiBillingSettingsDto request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/sync/authority/ai/settings", accessToken, request, e => new AiResult { Error = "net", Message = e }, ct);

    public Task<AiResult> SaveAuthorityAiPackAsync(string accessToken, AiSavePackRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/sync/authority/ai/packs", accessToken, request, e => new AiResult { Error = "net", Message = e }, ct);

    public Task<AiResult> DeleteAuthorityAiPackAsync(string accessToken, int packId, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Delete, $"api/sync/authority/ai/packs/{packId}", accessToken, null, e => new AiResult { Error = "net", Message = e }, ct);

    public Task<AiResult> SaveAuthorityAiModelAsync(string accessToken, AiSaveModelRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/sync/authority/ai/models", accessToken, request, e => new AiResult { Error = "net", Message = e }, ct);

    public Task<List<AiInstitutionRowDto>> GetAuthorityAiInstitutionsAsync(string accessToken, string? query, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "api/sync/authority/ai/institutions?q=" + Uri.EscapeDataString(query ?? ""), accessToken, null, _ => new List<AiInstitutionRowDto>(), ct);

    public Task<AiResult> UpdateAuthorityAiInstitutionAsync(string accessToken, AiInstitutionUpdateRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/sync/authority/ai/institutions", accessToken, request, e => new AiResult { Error = "net", Message = e }, ct);

    public Task<AiResult> TopUpAuthorityAiAsync(string accessToken, AiTopUpRequest request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/sync/authority/ai/topup", accessToken, request, e => new AiResult { Error = "net", Message = e }, ct);

    public Task<AiReportDto> GetAuthorityAiReportAsync(string accessToken, int months, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, $"api/sync/authority/ai/report?months={months}", accessToken, null, _ => new AiReportDto(), ct);
}