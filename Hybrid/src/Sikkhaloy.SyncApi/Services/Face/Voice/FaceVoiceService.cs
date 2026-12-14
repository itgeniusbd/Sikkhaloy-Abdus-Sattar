using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Sikkhaloy.Shared.Face;

namespace Sikkhaloy.SyncApi.Services.Face.Voice;

/// <summary>One generated (or cached) line. <see cref="Audio"/> is null when the caller only wanted it warmed.</summary>
/// <see cref="Fallback"/> = the school asked for ElevenLabs but has no credits left, so this is the normal voice (the tablet must not keep it under the ElevenLabs voice).
/// <see cref="Detail"/> = the provider's short answer ("HTTP 404 voice_not_found"), safe to show: no key, no body.
public sealed record FaceVoiceAudio(bool Ok, string? Error = null, byte[]? Audio = null, bool Cached = false, string ContentType = "audio/mpeg", bool Fallback = false, string? Detail = null);

/// <summary>
/// The natural voice of the gate tablet: turns a sentence into an MP3 with the school's provider and keeps every line on disk, so a name costs characters ONCE and plays
/// instantly afterwards (the same sentence for the same school + provider + voice + language is a file read).
///   {CacheRoot}\{school}\{xx}\{sha256(provider|voice|model|lang|text)}.mp3     (never under wwwroot; only served through the device-authenticated endpoint)
/// Protection of the provider account: a device token is needed, a sentence is at most MaxChars, a school may generate DailyCharsPerSchool NEW characters a day, at most
/// MaxConcurrent provider calls run at the same time, and two requests for the same line share one provider call.
/// The API keys live only in <see cref="FaceVoiceOptions"/> (config); this class never logs a key, a request body or a response body.
/// </summary>
public sealed class FaceVoiceService
{
    private readonly IConfiguration? _config;
    private readonly IHttpClientFactory _http;
    private readonly string _contentRoot;
    private readonly ILogger? _log;
    private readonly IFaceVoiceCredits? _credits;
    private readonly SemaphoreSlim _gate;
    private readonly ConcurrentDictionary<string, Lazy<Task<byte[]>>> _inflight = new();
    private readonly ConcurrentDictionary<int, (DateOnly Day, int Chars)> _spent = new();
    private readonly object _spentLock = new();

    private static readonly Dictionary<string, IFaceTtsProvider> Providers = new()
    {
        [FaceVoiceProviders.Azure] = new AzureTtsProvider(),
        [FaceVoiceProviders.ElevenLabs] = new ElevenLabsTtsProvider(),
        [FaceVoiceProviders.VoiceStudio] = new VoiceStudioTtsProvider()
    };

    public const string HttpClientName = "face-voice";

    /// <param name="credits">Pays for ElevenLabs lines with the school's AI credits. Null = ElevenLabs is not metered (tests, tools).</param>
    public FaceVoiceService(IConfiguration? config, IHttpClientFactory http, string contentRoot, ILogger? log = null, IFaceVoiceCredits? credits = null)
    {
        _credits = credits;
        _config = config;
        _http = http;
        _contentRoot = contentRoot;
        _log = log;
        _gate = new SemaphoreSlim(Options.MaxConcurrent);       // provider calls at the same time (read once at start-up)
    }

    public FaceVoiceOptions Options => FaceVoiceOptions.From(_config, _contentRoot);

    /// <summary>Short tag of provider + voice (8 hex): the tablet keeps its saved audio under it.</summary>
    public static string Tag(string provider, string voiceId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(provider + "|" + voiceId))).ToLowerInvariant()[..8];

    /// <summary>The sentence as it is sent and hashed: control characters out, white space collapsed, trimmed. Null when empty or longer than the limit.</summary>
    public static string? NormalizeText(string? text, int maxChars)
    {
        var sb = new StringBuilder();
        var space = false;
        foreach (var c in text ?? "")
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c))
            {
                space = sb.Length > 0;
                continue;
            }
            if (space)
                sb.Append(' ');
            space = false;
            sb.Append(c);
        }
        var result = sb.ToString();
        return result.Length == 0 || result.Length > maxChars ? null : result;
    }

    internal static string Key(string provider, string voiceId, string model, string lang, string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', provider, voiceId, model, lang, text)))).ToLowerInvariant();

    internal string PathOf(FaceVoiceOptions o, int schoolId, string key, string ext = ".mp3") =>
        Path.Combine(o.CacheRoot, schoolId.ToString(CultureInfo.InvariantCulture), key[..2], key + ext);

    /// <summary>
    /// The line for this school's voice. <paramref name="provider"/> / <paramref name="voiceId"/> are what the school stored (the server default is applied here).
    /// <paramref name="wantAudio"/> false = only make sure it is cached (warm-up): no bytes come back.
    /// </summary>
    /// <param name="source">Who asked (kiosk | push | test): written to the credit ledger of an ElevenLabs line.</param>
    public async Task<FaceVoiceAudio> SpeakAsync(int schoolId, string? provider, string? voiceId, string? text, string? lang, bool wantAudio, CancellationToken ct, string source = "kiosk")
    {
        var o = Options;
        if (provider is null || !Providers.ContainsKey(provider) || !o.IsReady(provider))
        {
            _log?.LogWarning("Face voice: school {SchoolID} asked for provider {Provider}, but it is not ready on this server (FaceVoice config).", schoolId, provider ?? "(none)");
            return new(false, "face.voice.off");
        }
        lang = lang == "en" ? "en" : "bn";
        var line = NormalizeText(text, o.MaxChars);
        if (line is null)
            return new(false, "face.voice.badText");
        var effective = o.EffectiveVoiceId(provider, voiceId, lang);
        if (effective.Length == 0)
            return new(false, "face.voice.needId");
        var model = provider switch { FaceVoiceProviders.ElevenLabs => o.ElevenModel, FaceVoiceProviders.VoiceStudio => o.StudioModel, _ => "" };
        var key = Key(provider, effective, model, lang, line);

        // 1) the cache
        foreach (var ext in new[] { ".mp3", ".wav" })
        {
            var cached = PathOf(o, schoolId, key, ext);
            if (File.Exists(cached))
            {
                try
                {
                    return new(true, null, wantAudio ? await File.ReadAllBytesAsync(cached, ct) : null, true, ext == ".wav" ? "audio/wav" : "audio/mpeg");
                }
                catch (IOException)
                {
                    break;       // being replaced right now: generate it again below
                }
            }
        }

        // 1b) ElevenLabs is paid with the school's AI credits: no credit = no provider call, the normal voice answers instead (nothing is charged, nothing is lost)
        if (_credits is not null && provider == FaceVoiceProviders.ElevenLabs && await PerThousandAsync(o, ct) is var per && per > 0 && !await CanAffordAsync(schoolId, line.Length, per, ct))
            return await FallbackAsync(o, schoolId, line, lang, wantAudio, source, ct);

        // 2) the school's daily allowance of NEW characters
        if (!TryCharge(schoolId, line.Length, o.DailyCharsPerSchool))
        {
            _log?.LogWarning("Face voice: school {SchoolID} reached its daily limit of {Limit} new characters (spent today {Spent}).", schoolId, o.DailyCharsPerSchool, SpentToday(schoolId));
            return new(false, "face.voice.quota");
        }

        // 3) one provider call per line, however many tablets ask at once
        try
        {
            var lazy = _inflight.GetOrAdd(key, _ => new Lazy<Task<byte[]>>(() => GenerateAsync(o, schoolId, provider, effective, line, lang, key, source)));
            var bytes = await lazy.Value.WaitAsync(ct);
            return new(true, null, wantAudio ? bytes : null, false, IsWav(bytes) ? "audio/wav" : "audio/mpeg");
        }
        catch (FaceVoiceException ex)
        {
            Refund(schoolId, line.Length);
            _log?.LogWarning("Face voice {Provider} failed for school {SchoolID}: {Error} (HTTP {Status}, provider code '{Reason}', voice {Voice}, model {Model}) {Detail}",
                provider, schoolId, ex.Error, ex.Status, ex.Reason, effective, model, ex.Detail);
            return new(false, ex.Error, Detail: ex.Short.Length > 0 ? ex.Short : null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Refund(schoolId, line.Length);
            return new(false, "face.voice.timeout");
        }
        catch (HttpRequestException ex)
        {
            Refund(schoolId, line.Length);
            _log?.LogWarning("Face voice {Provider} unreachable: {Kind}.", provider, ex.GetType().Name);
            return new(false, "face.voice.upstream");
        }
    }

    private static bool IsWav(byte[] bytes) => bytes.Length > 12 && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F';

    /// <summary>The school can pay for <paramref name="chars"/> new ElevenLabs characters (or nothing is metered).</summary>
    private async Task<bool> CanAffordAsync(int schoolId, int chars, decimal perThousand, CancellationToken ct)
    {
        var state = await _credits!.StateAsync(schoolId, ct);
        return state.Ready && FaceVoiceCreditMath.CanAfford(state.Balance, state.CarryMilli, FaceVoiceCreditMath.MilliCredits(chars, perThousand));
    }

    /// <summary>Credits per 1000 characters in force: the Authority page setting (database), else the server file, else the default (see <see cref="IFaceVoiceCredits.RateAsync"/>).</summary>
    private async Task<decimal> PerThousandAsync(FaceVoiceOptions o, CancellationToken ct) =>
        _credits is null ? o.ElevenCreditsPer1000 : (await _credits.RateAsync(o.ElevenCreditsPer1000, o.ElevenLowCredits, ct)).PerThousand;

    /// <summary>
    /// For a text of <paramref name="chars"/> characters: false when the school chose a metered provider (ElevenLabs) and its AI credits do not cover it. Free providers,
    /// a free rate and a server without the credit service always say true. Used by the push voice to pick ONE voice for all parts of a text.
    /// </summary>
    public async Task<bool> HasCreditAsync(int schoolId, string? provider, int chars, CancellationToken ct)
    {
        var o = Options;
        if (_credits is null || provider != FaceVoiceProviders.ElevenLabs)
            return true;
        var per = await PerThousandAsync(o, ct);
        return per <= 0 || await CanAffordAsync(schoolId, chars, per, ct);
    }

    /// <summary>The school's credits are finished: the server's normal voice (Azure bn-BD-PradeepNeural when Azure is set up, else VoiceStudio / Piper) speaks the line, else the caller gets face.voice.nocredit (push: text, kiosk: the tablet's own voice).</summary>
    private async Task<FaceVoiceAudio> FallbackAsync(FaceVoiceOptions o, int schoolId, string line, string lang, bool wantAudio, string source, CancellationToken ct)
    {
        _log?.LogInformation("Face voice: school {SchoolID} has no ElevenLabs credit for {Chars} characters ({Source}); the normal voice speaks.", schoolId, line.Length, source);
        var (normalProvider, normalVoice) = o.NormalVoice();
        if (normalProvider is null)
            return new(false, "face.voice.nocredit");
        if (!wantAudio)
            return new(true, null, null, false, "audio/mpeg", true);     // warm-up: nothing is prepared under the ElevenLabs voice without credit
        var fallback = await SpeakAsync(schoolId, normalProvider, normalVoice, line, lang, true, ct, source);
        if (!fallback.Ok && normalProvider == FaceVoiceProviders.Azure && o.IsReady(FaceVoiceProviders.VoiceStudio))
        {
            _log?.LogInformation("Face voice: the normal Azure voice failed for school {SchoolID} ({Error}); VoiceStudio / Piper speaks instead.", schoolId, fallback.Error ?? "unknown");
            fallback = await SpeakAsync(schoolId, FaceVoiceProviders.VoiceStudio, "", line, lang, true, ct, source);
        }
        if (!fallback.Ok)
            _log?.LogWarning("Face voice: the normal voice could not stand in for ElevenLabs for school {SchoolID}: {Error}.", schoolId, fallback.Error ?? "unknown");
        return fallback.Ok ? fallback with { Fallback = true } : new(false, "face.voice.nocredit");
    }

    /// <summary>Deducts the school's AI credits for a line ElevenLabs really made. A failure here is logged and never loses the audio.</summary>
    private async Task ChargeAsync(FaceVoiceOptions o, int schoolId, string provider, string text, string source, string key)
    {
        if (_credits is null || provider != FaceVoiceProviders.ElevenLabs)
            return;
        try
        {
            var per = await PerThousandAsync(o, CancellationToken.None);
            if (per <= 0)
                return;
            var result = await _credits.ChargeAsync(schoolId, text.Length, per, source, key, Guid.NewGuid().ToString("N"), CancellationToken.None);
            if (result.Code is not ("ok" or "duplicate"))
                _log?.LogWarning("Face voice credits: school {SchoolID} charge of {Chars} characters ended as {Code} (took {Credits}, balance {Balance}).", schoolId, text.Length, result.Code, result.Credits, result.BalanceAfter);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log?.LogWarning(ex, "Face voice credits: school {SchoolID} could not be charged (the line is still played).", schoolId);
        }
    }

    private async Task<byte[]> GenerateAsync(FaceVoiceOptions o, int schoolId, string provider, string voice, string text, string lang, string key, string source)
    {
        await _gate.WaitAsync();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(o.TimeoutSeconds));
            var http = _http.CreateClient(HttpClientName);
            var bytes = await Providers[provider].SynthesizeAsync(http, o, text, lang, voice, timeout.Token);
            await ChargeAsync(o, schoolId, provider, text, source, key);       // only reached when the provider answered with audio
            var path = PathOf(o, schoolId, key, IsWav(bytes) ? ".wav" : ".mp3");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
                await File.WriteAllBytesAsync(temp, bytes, CancellationToken.None);
                File.Move(temp, path, overwrite: true);
            }
            catch (IOException ex)
            {
                _log?.LogWarning(ex, "Face voice cache could not be written (the line is still played).");
            }
            catch (UnauthorizedAccessException ex)
            {
                _log?.LogWarning(ex, "Face voice cache folder is not writable (the line is still played).");
            }
            return bytes;
        }
        finally
        {
            _gate.Release();
            _inflight.TryRemove(key, out _);
        }
    }

    private bool TryCharge(int schoolId, int chars, int dailyLimit)
    {
        if (dailyLimit <= 0)
            return true;
        var today = DateOnly.FromDateTime(DateTime.Now);
        lock (_spentLock)
        {
            var (day, spent) = _spent.TryGetValue(schoolId, out var s) && s.Day == today ? s : (today, 0);
            if (spent + chars > dailyLimit)
                return false;
            _spent[schoolId] = (day, spent + chars);
            return true;
        }
    }

    private void Refund(int schoolId, int chars)
    {
        lock (_spentLock)
        {
            if (_spent.TryGetValue(schoolId, out var s))
                _spent[schoolId] = (s.Day, Math.Max(0, s.Chars - chars));
        }
    }

    /// <summary>New characters this school has had generated today (for the settings page / the check).</summary>
    public int SpentToday(int schoolId)
    {
        lock (_spentLock)
            return _spent.TryGetValue(schoolId, out var s) && s.Day == DateOnly.FromDateTime(DateTime.Now) ? s.Chars : 0;
    }
}