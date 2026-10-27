using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Sikkhaloy.Shared.Face;

namespace Sikkhaloy.SyncApi.Services.Face.Voice;

/// <summary>One generated (or cached) line. <see cref="Audio"/> is null when the caller only wanted it warmed.</summary>
public sealed record FaceVoiceAudio(bool Ok, string? Error = null, byte[]? Audio = null, bool Cached = false, string ContentType = "audio/mpeg");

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

    public FaceVoiceService(IConfiguration? config, IHttpClientFactory http, string contentRoot, ILogger? log = null)
    {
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
    public async Task<FaceVoiceAudio> SpeakAsync(int schoolId, string? provider, string? voiceId, string? text, string? lang, bool wantAudio, CancellationToken ct)
    {
        var o = Options;
        if (provider is null || !Providers.ContainsKey(provider) || !o.IsReady(provider))
            return new(false, "face.voice.off");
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

        // 2) the school's daily allowance of NEW characters
        if (!TryCharge(schoolId, line.Length, o.DailyCharsPerSchool))
            return new(false, "face.voice.quota");

        // 3) one provider call per line, however many tablets ask at once
        try
        {
            var lazy = _inflight.GetOrAdd(key, _ => new Lazy<Task<byte[]>>(() => GenerateAsync(o, schoolId, provider, effective, line, lang, key)));
            var bytes = await lazy.Value.WaitAsync(ct);
            return new(true, null, wantAudio ? bytes : null, false, IsWav(bytes) ? "audio/wav" : "audio/mpeg");
        }
        catch (FaceVoiceException ex)
        {
            Refund(schoolId, line.Length);
            _log?.LogWarning("Face voice {Provider} failed: {Error} (HTTP {Status}).", provider, ex.Error, ex.Status);
            return new(false, ex.Error);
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

    private async Task<byte[]> GenerateAsync(FaceVoiceOptions o, int schoolId, string provider, string voice, string text, string lang, string key)
    {
        await _gate.WaitAsync();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(o.TimeoutSeconds));
            var http = _http.CreateClient(HttpClientName);
            var bytes = await Providers[provider].SynthesizeAsync(http, o, text, lang, voice, timeout.Token);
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