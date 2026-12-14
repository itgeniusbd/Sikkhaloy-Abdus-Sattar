using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Face;
using Sikkhaloy.Shared.Push;
using Sikkhaloy.SyncApi.Services.Face.Voice;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>
/// AI assistant conversation mode: speaks a reply with the school's own voice choice (Face settings: ElevenLabs is billed in AI credits by
/// <see cref="FaceVoiceService"/> exactly like the kiosk / push; Piper / VoiceStudio free), and the optional server speech-to-text fallback.
/// When no server voice is usable the result says so and the browser speaks the text itself (free).
/// </summary>
public sealed class AgentVoiceService
{
    private const int MaxParts = 3;
    private readonly FaceVoiceService _voice;
    private readonly EduConnectionFactory _connections;
    private readonly IAgentSpeechToText _stt;
    private readonly ILogger<AgentVoiceService> _log;

    public AgentVoiceService(FaceVoiceService voice, EduConnectionFactory connections, IAgentSpeechToText stt, ILogger<AgentVoiceService> log)
    {
        _voice = voice;
        _connections = connections;
        _stt = stt;
        _log = log;
    }

    public async Task<AgentSpeakResult> SpeakAsync(SessionSnapshot s, AgentSpeakRequest? request, CancellationToken ct)
    {
        var text = AgentVoiceIntent.SpeechText(request?.Text);
        if (text.Length == 0)
            return new AgentSpeakResult { Error = "ai.voice.badText" };
        var spoken = BanglaSpeech.Prepare(text);
        var result = new AgentSpeakResult { SpeechText = spoken.Length > 0 ? spoken : text };
        var options = _voice.Options;
        if (!options.Enabled || s.SchoolID <= 0)
            return Browser(result, "off");
        var (provider, voiceId, normal) = await ChooseAsync(s.SchoolID, options, ct);
        if (provider is null)
            return Browser(result, "off");
        var parts = BanglaSpeech.Split(result.SpeechText, Math.Max(20, options.MaxChars));
        if (parts.Count == 0)
            return Browser(result, "empty");
        if (parts.Count > MaxParts)
            parts = parts.Take(MaxParts).ToList();
        if (!await _voice.HasCreditAsync(s.SchoolID, provider, parts.Sum(p => p.Length), ct))
        {
            var (normalProvider, normalVoice) = options.NormalVoice();
            if (normalProvider is null)
                return Browser(result, "nocredit");
            provider = normalProvider;
            voiceId = normalVoice;
            normal = true;
            result.Fallback = true;
        }
        var clips = new List<(byte[] Audio, string ContentType, bool Fallback)>();
        var failure = "";
        foreach (var part in parts)
        {
            var audio = await _voice.SpeakAsync(s.SchoolID, provider, voiceId, part, "bn", true, ct, "agent");
            if (!audio.Ok || audio.Audio is not { Length: > 0 })
            {
                failure = audio.Error ?? "failed";
                clips.Clear();
                break;
            }
            clips.Add((audio.Audio, audio.ContentType, audio.Fallback));
        }
        // The free Azure voice failed (quota / 429, key, timeout, ...): the whole reply is made again with VoiceStudio / Piper, so it never mixes two voices.
        if (failure.Length > 0 && normal && provider == FaceVoiceProviders.Azure && options.IsReady(FaceVoiceProviders.VoiceStudio))
        {
            _log.LogInformation("AI voice reply: the free Azure voice failed ({Error}); VoiceStudio / Piper speaks instead.", failure);
            failure = "";
            foreach (var part in parts)
            {
                var audio = await _voice.SpeakAsync(s.SchoolID, FaceVoiceProviders.VoiceStudio, "", part, "bn", true, ct, "agent");
                if (!audio.Ok || audio.Audio is not { Length: > 0 })
                {
                    failure = audio.Error ?? "failed";
                    break;
                }
                clips.Add((audio.Audio, audio.ContentType, audio.Fallback));
            }
            provider = FaceVoiceProviders.VoiceStudio;
        }
        if (failure.Length > 0)
        {
            _log.LogInformation("AI voice reply: provider {Provider} failed ({Error}); the browser speaks instead.", provider, failure);
            return Browser(result, failure);
        }
        foreach (var clip in clips)
        {
            result.Parts.Add(Convert.ToBase64String(clip.Audio));
            result.ContentType = clip.ContentType;
            result.Fallback |= clip.Fallback;
        }
        result.Succeeded = true;
        result.Provider = provider;
        return result;
    }

    private static AgentSpeakResult Browser(AgentSpeakResult r, string why)
    {
        r.Succeeded = false;
        r.UseBrowser = true;
        r.Error = "ai.voice." + why;
        r.Parts.Clear();
        return r;
    }

    /// <summary>Normal = the server's free voice was picked (not the school's own choice): Azure bn-BD-PradeepNeural when Azure is set up, else VoiceStudio / Piper.</summary>
    private async Task<(string? Provider, string VoiceId, bool Normal)> ChooseAsync(int schoolId, FaceVoiceOptions options, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            var choice = await FaceVoiceStore.LoadAsync(con, null, schoolId, ct);
            if (choice.Columns && choice.Provider != FaceVoiceProviders.Browser && options.IsReady(choice.Provider)
                && (!FaceVoiceOptions.NeedsConsent(choice.Provider, choice.VoiceId) || choice.Consent))
                return (choice.Provider, choice.VoiceId, false);
            if (choice.Columns && choice.Provider == FaceVoiceProviders.Browser)
                return (null, "", false);
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "AI voice reply: the school's voice choice could not be read.");
        }
        var (normalProvider, normalVoice) = options.NormalVoice();
        return (normalProvider, normalVoice, normalProvider is not null);
    }

    public Task<AgentTranscribeResult> TranscribeAsync(SessionSnapshot s, AgentTranscribeRequest? request, CancellationToken ct) =>
        _stt.TranscribeAsync(s, request, ct);

    public bool SttAvailable => _stt.IsEnabled;
}

/// <summary>Server speech-to-text fallback for browsers without Web Speech (Firefox, some WebViews). Disabled unless configured.</summary>
public interface IAgentSpeechToText
{
    bool IsEnabled { get; }
    Task<AgentTranscribeResult> TranscribeAsync(SessionSnapshot s, AgentTranscribeRequest? request, CancellationToken ct);
}

/// <summary>
/// ElevenLabs Scribe (POST {ElevenBaseUrl}/v1/speech-to-text, model scribe_v1, language ben) with the server's FaceVoice ElevenLabs key.
/// Off unless AgentVoice:Stt:Enabled = true. Billed per audio minute in AI credits (AgentVoice:Stt:CreditsPerMinute, default 10)
/// through the same wallet / ledger as the ElevenLabs voice. Nothing is stored.
/// </summary>
public sealed class ElevenScribeSpeechToText : IAgentSpeechToText
{
    private const int MaxBytes = 4_000_000;
    private readonly IConfiguration _config;
    private readonly FaceVoiceService _voice;
    private readonly IHttpClientFactory _http;
    private readonly IFaceVoiceCredits _credits;
    private readonly ILogger<ElevenScribeSpeechToText> _log;

    public ElevenScribeSpeechToText(IConfiguration config, FaceVoiceService voice, IHttpClientFactory http, IFaceVoiceCredits credits, ILogger<ElevenScribeSpeechToText> log)
    {
        _config = config;
        _voice = voice;
        _http = http;
        _credits = credits;
        _log = log;
    }

    public bool IsEnabled => _config.GetValue("AgentVoice:Stt:Enabled", false) && FaceVoiceOptions.IsSet(_voice.Options.ElevenKey);
    private decimal CreditsPerMinute => _config.GetValue("AgentVoice:Stt:CreditsPerMinute", 10m);

    public async Task<AgentTranscribeResult> TranscribeAsync(SessionSnapshot s, AgentTranscribeRequest? request, CancellationToken ct)
    {
        if (!IsEnabled)
            return new AgentTranscribeResult { Error = "ai.stt.off" };
        byte[] audio;
        try { audio = Convert.FromBase64String(request?.AudioBase64 ?? ""); }
        catch (FormatException) { return new AgentTranscribeResult { Error = "ai.stt.bad" }; }
        if (audio.Length < 1000 || audio.Length > MaxBytes)
            return new AgentTranscribeResult { Error = "ai.stt.bad" };
        var seconds = Math.Clamp((request?.DurationMs ?? 0) / 1000, 1, 120);
        // credits: seconds as "characters" at CreditsPerMinute * 1000 / 60 per 1000 => CreditsPerMinute per 60 s
        var per1000 = CreditsPerMinute * 1000m / 60m;
        var state = await _credits.StateAsync(s.SchoolID, ct);
        if (per1000 > 0 && (!state.Ready || !FaceVoiceCreditMath.CanAfford(state.Balance, state.CarryMilli, FaceVoiceCreditMath.MilliCredits(seconds, per1000))))
            return new AgentTranscribeResult { Error = "ai.stt.nocredit" };
        var o = _voice.Options;
        try
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent("scribe_v1"), "model_id");
            form.Add(new StringContent("ben"), "language_code");
            var file = new ByteArrayContent(audio);
            file.Headers.ContentType = new MediaTypeHeaderValue(string.IsNullOrWhiteSpace(request?.Mime) ? "audio/webm" : request!.Mime!.Split(';')[0]);
            form.Add(file, "file", "speech.webm");
            using var msg = new HttpRequestMessage(HttpMethod.Post, o.ElevenBaseUrl.TrimEnd('/') + "/v1/speech-to-text") { Content = form };
            msg.Headers.Add("xi-api-key", o.ElevenKey);
            using var res = await _http.CreateClient(FaceVoiceService.HttpClientName).SendAsync(msg, ct);
            if (!res.IsSuccessStatusCode)
            {
                _log.LogWarning("AI speech-to-text: HTTP {Status}.", (int)res.StatusCode);
                return new AgentTranscribeResult { Error = "ai.stt.upstream" };
            }
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var text = doc.RootElement.TryGetProperty("text", out var t) ? (t.GetString() ?? "").Trim() : "";
            if (per1000 > 0)
                await _credits.ChargeAsync(s.SchoolID, seconds, per1000, "agent-stt", "stt", Guid.NewGuid().ToString("N"), ct);
            return new AgentTranscribeResult { Succeeded = text.Length > 0, Text = text, Error = text.Length > 0 ? null : "ai.stt.empty" };
        }
        catch (HttpRequestException)
        {
            return new AgentTranscribeResult { Error = "ai.stt.upstream" };
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return new AgentTranscribeResult { Error = "ai.stt.upstream" };
        }
    }
}
