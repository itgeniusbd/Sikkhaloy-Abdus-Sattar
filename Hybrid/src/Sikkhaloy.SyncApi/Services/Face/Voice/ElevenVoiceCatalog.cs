using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sikkhaloy.Shared.Face;

namespace Sikkhaloy.SyncApi.Services.Face.Voice;

/// <summary>
/// The voices of the server's ElevenLabs account (GET {base}/v1/voices, header xi-api-key) for the Voice ID drop-down of the Face settings page.
/// One account key serves every school, so the answer is the same for all: it is kept in memory for <see cref="Ttl"/>; a failed call is remembered for
/// <see cref="FailTtl"/> only (the page then lets the admin type the Voice ID), and concurrent requests share one provider call.
/// The key never leaves the server: only name, voice_id, language / gender label, category and the https preview_url are returned; no body or key is logged.
/// </summary>
public sealed class ElevenVoiceCatalog
{
    public static readonly TimeSpan Ttl = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan FailTtl = TimeSpan.FromSeconds(30);
    private const int MaxVoices = 500;

    private static readonly Regex IdPattern = new("^[A-Za-z0-9_-]{1,100}$", RegexOptions.Compiled);

    private readonly Func<FaceVoiceOptions> _options;
    private readonly IHttpClientFactory _http;
    private readonly ILogger? _log;
    private readonly Func<DateTime> _now;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private (DateTime Until, string KeyHash, FaceVoiceListDto Dto)? _cache;

    public ElevenVoiceCatalog(Func<FaceVoiceOptions> options, IHttpClientFactory http, ILogger? log = null, Func<DateTime>? now = null)
    {
        _options = options;
        _http = http;
        _log = log;
        _now = now ?? (() => DateTime.UtcNow);
    }

    public async Task<FaceVoiceListDto> ListAsync(CancellationToken ct)
    {
        var o = _options();
        if (!o.IsReady(FaceVoiceProviders.ElevenLabs))
            return new FaceVoiceListDto { Configured = false };
        var keyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(o.ElevenKey)));
        if (Cached(keyHash) is { } hit)
            return hit;
        await _lock.WaitAsync(ct);
        try
        {
            if (Cached(keyHash) is { } again)
                return again;
            var dto = await FetchAsync(o, ct);
            _cache = (_now() + (dto.Failed ? FailTtl : Ttl), keyHash, dto);
            return dto;
        }
        finally
        {
            _lock.Release();
        }
    }

    private FaceVoiceListDto? Cached(string keyHash) =>
        _cache is { } c && c.KeyHash == keyHash && c.Until > _now() ? c.Dto : null;

    private async Task<FaceVoiceListDto> FetchAsync(FaceVoiceOptions o, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var http = _http.CreateClient(FaceVoiceService.HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, o.ElevenBaseUrl + "/v1/voices");
            request.Headers.TryAddWithoutValidation("xi-api-key", o.ElevenKey);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await http.SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                var (reason, detail) = await FaceVoiceException.ReadReasonAsync(response, o.ElevenKey, timeout.Token);
                var why = FaceVoiceException.FromStatus(response.StatusCode, reason, detail);
                _log?.LogWarning("Face voice: the ElevenLabs voice list ({Url}) was refused: {Error} (HTTP {Status}, provider code '{Reason}') {Detail}", o.ElevenBaseUrl + "/v1/voices", why.Error, why.Status, why.Reason, why.Detail);
                return Failed(why.Short);
            }
            var voices = Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            if (voices is null)
            {
                _log?.LogWarning("Face voice: the ElevenLabs voice list ({Url}) answered, but not with a list of voices.", o.ElevenBaseUrl + "/v1/voices");
                return Failed("badReply");
            }
            return new FaceVoiceListDto { Configured = true, Voices = voices };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            _log?.LogWarning("Face voice: the ElevenLabs voice list ({Url}) is not reachable ({Type}).", o.ElevenBaseUrl + "/v1/voices", ex.GetType().Name);
            return Failed("unreachable");
        }
    }

    private static FaceVoiceListDto Failed(string reason) => new() { Configured = true, Failed = true, Reason = reason };

    /// <summary>Reads the ElevenLabs answer ({ "voices": [ { voice_id, name, category, labels { language, gender }, preview_url } ] }). Null = not that shape.</summary>
    public static List<FaceVoiceItemDto>? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("voices", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return null;
            var list = new List<FaceVoiceItemDto>();
            foreach (var v in arr.EnumerateArray())
            {
                if (v.ValueKind != JsonValueKind.Object)
                    continue;
                var id = Str(v, "voice_id", 100);
                if (!IdPattern.IsMatch(id))
                    continue;
                var labels = v.TryGetProperty("labels", out var l) && l.ValueKind == JsonValueKind.Object ? l : default;
                var language = labels.ValueKind == JsonValueKind.Object ? Str(labels, "language", 40) : "";
                if (language.Length == 0 && v.TryGetProperty("verified_languages", out var vl) && vl.ValueKind == JsonValueKind.Array)
                    foreach (var item in vl.EnumerateArray())
                        if (item.ValueKind == JsonValueKind.Object && Str(item, "language", 40) is { Length: > 0 } first)
                        {
                            language = first;
                            break;
                        }
                var preview = Str(v, "preview_url", 500);
                list.Add(new FaceVoiceItemDto
                {
                    VoiceId = id,
                    Name = Str(v, "name", 80) is { Length: > 0 } n ? n : id,
                    Language = language,
                    Gender = labels.ValueKind == JsonValueKind.Object ? Str(labels, "gender", 20) : "",
                    Category = Str(v, "category", 30),
                    PreviewUrl = Uri.TryCreate(preview, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps ? u.AbsoluteUri : ""
                });
                if (list.Count >= MaxVoices)
                    break;
            }
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            return list;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Str(JsonElement e, string name, int max)
    {
        if (!e.TryGetProperty(name, out var p) || p.ValueKind != JsonValueKind.String)
            return "";
        var s = new string((p.GetString() ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return s.Length > max ? s[..max] : s;
    }
}
