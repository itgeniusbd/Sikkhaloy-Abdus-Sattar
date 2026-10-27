using System.Net;
using System.Net.Http.Headers;
using System.Security;
using System.Text;
using System.Text.Json;

namespace Sikkhaloy.SyncApi.Services.Face.Voice;

/// <summary>A provider call failed. <see cref="Error"/> is a face.voice.* key the pages can show; the message never carries a key or a response body.</summary>
public sealed class FaceVoiceException(string error, int status = 0) : Exception(error)
{
    public string Error { get; } = error;
    public int Status { get; } = status;

    internal static FaceVoiceException FromStatus(HttpStatusCode code) => (int)code switch
    {
        401 or 403 => new("face.voice.keyBad", (int)code),
        402 => new("face.voice.billing", (int)code),
        429 => new("face.voice.rate", (int)code),
        400 or 404 or 422 => new("face.voice.badVoice", (int)code),
        _ => new("face.voice.upstream", (int)code)
    };
}

/// <summary>One text-to-speech service. Returns MP3 bytes.</summary>
internal interface IFaceTtsProvider
{
    Task<byte[]> SynthesizeAsync(HttpClient http, FaceVoiceOptions o, string text, string lang, string voiceId, CancellationToken ct);
}

internal static class FaceTtsHttp
{
    public static async Task<byte[]> SendForAudioAsync(HttpClient http, HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw FaceVoiceException.FromStatus(response.StatusCode);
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
        return FaceTtsHttp.SendForAudioAsync(http, request, ct);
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
        return FaceTtsHttp.SendForAudioAsync(http, request, ct);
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