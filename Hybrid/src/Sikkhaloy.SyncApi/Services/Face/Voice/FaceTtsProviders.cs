using System.Net;
using System.Net.Http.Headers;
using System.Security;
using System.Text;
using System.Text.Json;

namespace Sikkhaloy.SyncApi.Services.Face.Voice;

/// <summary>A provider call failed. <see cref="Error"/> is a face.voice.* key the pages can show; the message never carries a key or a response body.</summary>
public sealed class FaceVoiceException(string error, int status = 0, string reason = "", string detail = "") : Exception(error)
{
    public string Error { get; } = error;
    public int Status { get; } = status;
    /// <summary>The provider's own short error code (ElevenLabs detail.status, for example voice_not_found, missing_permissions, quota_exceeded); empty when it sent none.</summary>
    public string Reason { get; } = reason;
    /// <summary>The provider's short message (key removed, 160 characters at most): for the server log only.</summary>
    public string Detail { get; } = detail;

    /// <summary>"HTTP 401 missing_permissions": safe for the log and for the admin's screen.</summary>
    public string Short => Status > 0 ? ("HTTP " + Status + (Reason.Length > 0 ? " " + Reason : "")) : Reason;

    /// <summary>Maps the provider's answer to a face.voice.* error. The HTTP status decides first; the provider's own code tells an unknown voice from a missing permission, a quota or a model problem.</summary>
    internal static FaceVoiceException FromStatus(HttpStatusCode code, string reason = "", string detail = "")
    {
        var status = (int)code;
        var r = reason.ToLowerInvariant();
        var error = status switch
        {
            401 or 403 when r.Contains("quota") || r.Contains("unusual_activity") || r.Contains("paid_plan") || r.Contains("limit") => "face.voice.billing",
            401 or 403 when r.Contains("permission") => "face.voice.noPerm",
            401 or 403 => "face.voice.keyBad",
            402 => "face.voice.billing",
            429 => "face.voice.rate",
            400 or 404 or 422 when r.Length == 0 || r.Contains("voice") => "face.voice.badVoice",
            400 or 404 or 422 when r.Contains("model") => "face.voice.badModel",
            400 or 404 or 422 => "face.voice.badRequest",
            _ => "face.voice.upstream"
        };
        return new(error, status, reason, detail);
    }

    /// <summary>Reads an error answer: ElevenLabs sends { "detail": { "status": "...", "message": "..." } }, { "detail": "text" } or a validation list { "detail": [ { "type", "msg" } ] }.
    /// <paramref name="secret"/> (the API key) is cut out of anything returned.</summary>
    internal static async Task<(string Reason, string Detail)> ReadReasonAsync(HttpResponseMessage response, string? secret, CancellationToken ct)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            if (text.Length > 8192)
                text = text[..8192];
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("detail", out var d))
                return ("", "");
            string reason = "", message = "";
            switch (d.ValueKind)
            {
                case JsonValueKind.Object:
                    reason = Field(d, "status") is { Length: > 0 } s ? s : Field(d, "code");
                    message = Field(d, "message");
                    break;
                case JsonValueKind.String:
                    message = d.GetString() ?? "";
                    break;
                case JsonValueKind.Array when d.GetArrayLength() > 0 && d[0].ValueKind == JsonValueKind.Object:
                    reason = Field(d[0], "type");
                    message = Field(d[0], "msg");
                    break;
            }
            // free text is kept only next to a structured provider code (the key is cut out of it); a bare text answer is not logged at all
            return (Slug(reason), reason.Length > 0 ? Clean(message, secret) : "");
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or IOException or InvalidOperationException)
        {
            return ("", "");
        }
    }

    private static string Field(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

    private static string Slug(string s)
    {
        var t = new string(s.Where(c => c < 128 && (char.IsLetterOrDigit(c) || c is '_' or '-' or '.')).ToArray());
        return t.Length > 60 ? t[..60] : t;
    }

    private static string Clean(string s, string? secret)
    {
        if (!string.IsNullOrEmpty(secret))
            s = s.Replace(secret, "***", StringComparison.Ordinal);
        s = new string(s.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return s.Length > 160 ? s[..160] : s;
    }
}

/// <summary>One text-to-speech service. Returns MP3 bytes.</summary>
internal interface IFaceTtsProvider
{
    Task<byte[]> SynthesizeAsync(HttpClient http, FaceVoiceOptions o, string text, string lang, string voiceId, CancellationToken ct);
}

internal static class FaceTtsHttp
{
    public static async Task<byte[]> SendForAudioAsync(HttpClient http, HttpRequestMessage request, CancellationToken ct, string? secret = null)
    {
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            var (reason, detail) = await FaceVoiceException.ReadReasonAsync(response, secret, ct);
            throw FaceVoiceException.FromStatus(response.StatusCode, reason, detail);
        }
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        // a real MP3 is more than a few hundred bytes; a JSON error answered with 200 must not be cached as audio
        if (bytes.Length < 200 || bytes[0] == (byte)'{' || bytes[0] == (byte)'<')
            throw new FaceVoiceException("face.voice.empty");
        return bytes;
    }
}

/// <summary>
/// Azure AI Speech neural voices (bn-BD-NabanitaNeural / PradeepNeural, bn-IN-Tanishaa / Bashkar). REST: POST https://{region}.tts.speech.microsoft.com/cognitiveservices/v1,
/// header Ocp-Apim-Subscription-Key, SSML body, X-Microsoft-OutputFormat. 500,000 characters a month are free (F0), then about 16 USD per million.
/// </summary>
internal sealed class AzureTtsProvider : IFaceTtsProvider
{
    public Task<byte[]> SynthesizeAsync(HttpClient http, FaceVoiceOptions o, string text, string lang, string voiceId, CancellationToken ct)
    {
        var endpoint = FaceVoiceOptions.IsSet(o.AzureEndpoint) ? o.AzureEndpoint : $"https://{o.AzureRegion.Trim()}.tts.speech.microsoft.com/cognitiveservices/v1";
        var parts = voiceId.Split('-');
        var locale = parts.Length >= 2 ? parts[0] + "-" + parts[1] : lang == "en" ? "en-US" : "bn-BD";
        var ssml = $"<speak version='1.0' xml:lang='{locale}' xmlns='http://www.w3.org/2001/10/synthesis'><voice name='{SecurityElement.Escape(voiceId)}'>{SecurityElement.Escape(text)}</voice></speak>";
        var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new StringContent(ssml, Encoding.UTF8, "application/ssml+xml") };
        request.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Key", o.AzureKey);
        request.Headers.TryAddWithoutValidation("X-Microsoft-OutputFormat", "audio-24khz-48kbitrate-mono-mp3");
        request.Headers.UserAgent.ParseAdd("SikkhaloyFaceKiosk");
        return FaceTtsHttp.SendForAudioAsync(http, request, ct, o.AzureKey);
    }
}

/// <summary>
/// ElevenLabs. POST {base}/v1/text-to-speech/{voice_id}?output_format=mp3_44100_64, header xi-api-key, JSON { text, model_id }. Eleven v3 speaks Bangla; a voice made with
/// Instant Voice Cloning (Starter plan and up) is used by its voice id like any other voice. Billed per character of NEW text only (the server caches every line).
/// </summary>
internal sealed class ElevenLabsTtsProvider : IFaceTtsProvider
{
    public Task<byte[]> SynthesizeAsync(HttpClient http, FaceVoiceOptions o, string text, string lang, string voiceId, CancellationToken ct)
    {
        var url = $"{o.ElevenBaseUrl}/v1/text-to-speech/{Uri.EscapeDataString(voiceId)}?output_format=mp3_44100_64";
        var body = JsonSerializer.Serialize(new { text, model_id = o.ElevenModel });
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("xi-api-key", o.ElevenKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("audio/mpeg"));
        return FaceTtsHttp.SendForAudioAsync(http, request, ct, o.ElevenKey);
    }
}

/// <summary>
/// VoiceStudio (open source, fully local ElevenLabs alternative: zero-shot voice cloning from 5-15 seconds of speech, 600+ languages incl. Bangla) or any other OpenAI compatible
/// speech server. POST {base}/audio/speech with { model, input, voice, response_format = "mp3", language }; the voice is a VoiceStudio voice profile id (the cloned voice).
/// </summary>
internal sealed class VoiceStudioTtsProvider : IFaceTtsProvider
{
    public Task<byte[]> SynthesizeAsync(HttpClient http, FaceVoiceOptions o, string text, string lang, string voiceId, CancellationToken ct)
    {
        var baseUrl = o.StudioBaseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? o.StudioBaseUrl : o.StudioBaseUrl + "/v1";
        var body = JsonSerializer.Serialize(new { model = o.StudioModel, input = text, voice = voiceId, response_format = "mp3", language = lang == "en" ? "en" : "bn" });
        var request = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/audio/speech") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", o.StudioKey);
        return FaceTtsHttp.SendForAudioAsync(http, request, ct);
    }
}