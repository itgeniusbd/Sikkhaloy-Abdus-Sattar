using System.Globalization;
using System.Text.RegularExpressions;
using Sikkhaloy.Shared.Face;

namespace Sikkhaloy.SyncApi.Services.Face.Voice;

/// <summary>
/// Server-side settings of the natural kiosk voice (config section FaceVoice; keys only from appsettings.Secrets.json / environment variables, never from the database
/// or the browser). Read fresh from <see cref="IConfiguration"/> on every use, so a changed secrets file (reloadOnChange) is picked up without a restart.
/// A value that still looks like a placeholder ("YOUR_...", "REPLACE_...", "&lt;...&gt;") counts as NOT set, so the example file can never switch a provider on.
/// </summary>
public sealed record FaceVoiceOptions
{
    public bool Enabled { get; init; } = true;
    /// <summary>Where the generated MP3 files live: {CacheRoot}\{school}\{xx}\{hash}.mp3 (default App_Data\face-voice).</summary>
    public string CacheRoot { get; init; } = "";
    /// <summary>Longest sentence the server will speak (a name plus the line is far below this).</summary>
    public int MaxChars { get; init; } = 300;
    /// <summary>New (not cached) characters one school may have generated per day; cached lines are free. 0 = no limit.</summary>
    public int DailyCharsPerSchool { get; init; } = 40000;
    /// <summary>Provider calls at the same time (all schools).</summary>
    public int MaxConcurrent { get; init; } = 3;
    public int TimeoutSeconds { get; init; } = 20;

    public string AzureKey { get; init; } = "";
    public string AzureRegion { get; init; } = "";
    /// <summary>Full endpoint override (tests, sovereign clouds). Empty = https://{region}.tts.speech.microsoft.com/cognitiveservices/v1.</summary>
    public string AzureEndpoint { get; init; } = "";
    /// <summary>Bangla voice used when the school did not pick one: bn-BD-NabanitaNeural (female) / bn-BD-PradeepNeural (male) / bn-IN-TanishaaNeural / bn-IN-BashkarNeural.</summary>
    public string AzureBanglaVoice { get; init; } = "bn-BD-NabanitaNeural";
    public string AzureEnglishVoice { get; init; } = "en-IN-NeerjaNeural";
    /// <summary>The Azure Bangla voice of the server's FREE / normal voice (FaceVoice:Azure:FreeVoice). Used when a school did not choose a voice and when ElevenLabs credits are finished.</summary>
    public string AzureFreeVoice { get; init; } = "bn-BD-PradeepNeural";

    public string ElevenKey { get; init; } = "";
    public string ElevenBaseUrl { get; init; } = "https://api.elevenlabs.io";
    /// <summary>eleven_v3 is the model that speaks Bangla (eleven_multilingual_v2 / flash do not).</summary>
    public string ElevenModel { get; init; } = "eleven_v3";
    /// <summary>Voice id used when a school has none of its own (empty = the school must set one).</summary>
    public string ElevenDefaultVoice { get; init; } = "";
    /// <summary>
    /// AI credits a school pays for 1000 characters of NEW ElevenLabs text (a line that is already cached costs nothing). 0 = ElevenLabs is free for the school.
    /// Default 75 = about twice the cost: 1 AI credit = 1 BDT (AI_Billing_Settings.PricePerCredit), Eleven v3 bills 1 character = 1 ElevenLabs credit and the overage of a
    /// paid plan is up to about 0.30 USD per 1000 characters = about 37 BDT (at 123.2 BDT per USD); 2 x 37 = 75 (the owner's decision).
    /// </summary>
    public decimal ElevenCreditsPer1000 { get; init; } = 75m;
    /// <summary>The settings pages call the balance "low" below this many credits (100 credits = about 1,300 characters at the default rate).</summary>
    public int ElevenLowCredits { get; init; } = 100;

    /// <summary>VoiceStudio (open source, self hosted) or any OpenAI compatible /v1/audio/speech server, e.g. http://127.0.0.1:3900/v1.</summary>
    public string StudioBaseUrl { get; init; } = "";
    public string StudioKey { get; init; } = "";
    public string StudioModel { get; init; } = "omnivoice";
    /// <summary>Voice profile / speaker used when a school has none of its own, and for the ElevenLabs fallback when the school's credits are finished.</summary>
    public string StudioDefaultVoice { get; init; } = "default";

    private static readonly Regex PlaceholderPattern = new(@"^\s*(YOUR[_\- ]|REPLACE|CHANGE[_\- ]ME|<|xxx|TODO)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>True when the value is set and is not an example placeholder.</summary>
    public static bool IsSet(string? value) => !string.IsNullOrWhiteSpace(value) && !PlaceholderPattern.IsMatch(value);

    public static FaceVoiceOptions From(IConfiguration? config, string contentRoot)
    {
        var d = new FaceVoiceOptions();
        if (config is null)
            return d with { CacheRoot = Path.Combine(contentRoot, "App_Data", "face-voice") };
        string S(string key, string fallback = "") { var v = config[key]; return string.IsNullOrWhiteSpace(v) ? fallback : v.Trim(); }
        string Clean(string key, string fallback = "") { var v = S(key); return IsSet(v) ? v : fallback; }
        int N(string key, int fallback, int min, int max) =>
            int.TryParse(config[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, min, max) : fallback;
        decimal Dec(string key, decimal fallback, decimal min, decimal max) =>
            decimal.TryParse(config[key], NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, min, max) : fallback;
        var cache = S("FaceVoice:CacheDir");
        return d with
        {
            Enabled = !bool.TryParse(config["FaceVoice:Enabled"], out var on) || on,
            CacheRoot = cache.Length > 0 ? (Path.IsPathRooted(cache) ? cache : Path.Combine(contentRoot, cache)) : Path.Combine(contentRoot, "App_Data", "face-voice"),
            MaxChars = N("FaceVoice:MaxChars", d.MaxChars, 20, 1000),
            DailyCharsPerSchool = N("FaceVoice:DailyCharsPerSchool", d.DailyCharsPerSchool, 0, 5_000_000),
            MaxConcurrent = N("FaceVoice:MaxConcurrent", d.MaxConcurrent, 1, 16),
            TimeoutSeconds = N("FaceVoice:TimeoutSeconds", d.TimeoutSeconds, 3, 120),
            AzureKey = Clean("FaceVoice:Azure:Key"),
            AzureRegion = Clean("FaceVoice:Azure:Region"),
            AzureEndpoint = Clean("FaceVoice:Azure:Endpoint"),
            AzureBanglaVoice = Clean("FaceVoice:Azure:BanglaVoice", d.AzureBanglaVoice),
            AzureEnglishVoice = Clean("FaceVoice:Azure:EnglishVoice", d.AzureEnglishVoice),
            AzureFreeVoice = Clean("FaceVoice:Azure:FreeVoice", d.AzureFreeVoice),
            ElevenKey = Clean("FaceVoice:ElevenLabs:ApiKey"),
            ElevenBaseUrl = Clean("FaceVoice:ElevenLabs:BaseUrl", d.ElevenBaseUrl).TrimEnd('/'),
            ElevenModel = Clean("FaceVoice:ElevenLabs:ModelId", d.ElevenModel),
            ElevenDefaultVoice = Clean("FaceVoice:ElevenLabs:DefaultVoiceId"),
            ElevenCreditsPer1000 = Dec("FaceVoice:ElevenLabs:CreditsPer1000Chars", d.ElevenCreditsPer1000, 0m, 1_000_000m),
            ElevenLowCredits = N("FaceVoice:ElevenLabs:LowCredits", d.ElevenLowCredits, 0, 1_000_000),
            StudioBaseUrl = Clean("FaceVoice:VoiceStudio:BaseUrl").TrimEnd('/'),
            StudioKey = Clean("FaceVoice:VoiceStudio:ApiKey", "local"),
            StudioModel = Clean("FaceVoice:VoiceStudio:Model", d.StudioModel),
            StudioDefaultVoice = Clean("FaceVoice:VoiceStudio:DefaultVoiceId", d.StudioDefaultVoice)
        };
    }

    /// <summary>The server has what it needs to call this provider (a key / an address). Says nothing about the school's choice.</summary>
    public bool IsReady(string? provider) => Enabled && provider switch
    {
        FaceVoiceProviders.Azure => IsSet(AzureKey) && (IsSet(AzureRegion) || IsSet(AzureEndpoint)),
        FaceVoiceProviders.ElevenLabs => IsSet(ElevenKey),
        FaceVoiceProviders.VoiceStudio => IsSet(StudioBaseUrl),
        _ => false
    };

    /// <summary>
    /// The server's FREE / normal voice, in order: Azure with <see cref="AzureFreeVoice"/> (bn-BD-PradeepNeural) when Azure is set up, else VoiceStudio / Piper.
    /// Provider null = neither is set up on this server.
    /// </summary>
    public (string? Provider, string VoiceId) NormalVoice() =>
        IsReady(FaceVoiceProviders.Azure) ? (FaceVoiceProviders.Azure, AzureFreeVoice)
        : IsReady(FaceVoiceProviders.VoiceStudio) ? (FaceVoiceProviders.VoiceStudio, "")
        : (null, "");

    /// <summary>The provider is paid for with the school's AI credits (ElevenLabs, when a rate is set).</summary>
    public bool IsMetered(string? provider) => provider == FaceVoiceProviders.ElevenLabs && ElevenCreditsPer1000 > 0;

    public List<string> ReadyProviders() => FaceVoiceProviders.All.Where(IsReady).ToList();

    // ---- what a school may store as its voice id, per provider (empty is allowed where there is a default)
    private static readonly Regex AzureVoicePattern = new(@"^[a-z]{2,3}-[A-Z]{2}-[A-Za-z0-9]{2,40}Neural$", RegexOptions.Compiled);
    private static readonly Regex ElevenVoicePattern = new(@"^[A-Za-z0-9]{12,40}$", RegexOptions.Compiled);
    private static readonly Regex StudioVoicePattern = new(@"^[A-Za-z0-9][A-Za-z0-9_.:\-]{0,79}$", RegexOptions.Compiled);

    /// <summary>The error key when <paramref name="voiceId"/> is not acceptable for <paramref name="provider"/>, else null.</summary>
    public string? ValidateVoiceId(string? provider, string? voiceId)
    {
        var id = (voiceId ?? "").Trim();
        switch (provider)
        {
            case FaceVoiceProviders.Browser:
                return null;
            case FaceVoiceProviders.Azure:
                return id.Length == 0 || AzureVoicePattern.IsMatch(id) ? null : "face.voice.badVoice";
            case FaceVoiceProviders.ElevenLabs:
                if (id.Length == 0)
                    return IsSet(ElevenDefaultVoice) ? null : "face.voice.needId";
                return ElevenVoicePattern.IsMatch(id) ? null : "face.voice.badVoice";
            case FaceVoiceProviders.VoiceStudio:
                return id.Length == 0 || StudioVoicePattern.IsMatch(id) ? null : "face.voice.badVoice";
            default:
                return "face.voice.badProvider";
        }
    }

    /// <summary>A custom (cloned) voice needs the speaker's consent: elevenlabs / voicestudio with a voice id of its own.</summary>
    public static bool NeedsConsent(string? provider, string? voiceId) =>
        provider is FaceVoiceProviders.ElevenLabs or FaceVoiceProviders.VoiceStudio && !string.IsNullOrWhiteSpace(voiceId);

    /// <summary>The voice id the provider is really called with (the school's, or the server default).</summary>
    public string EffectiveVoiceId(string provider, string? voiceId, string lang)
    {
        var id = (voiceId ?? "").Trim();
        return provider switch
        {
            FaceVoiceProviders.Azure => lang == "en" ? AzureEnglishVoice : id.Length > 0 ? id : AzureBanglaVoice,
            FaceVoiceProviders.ElevenLabs => id.Length > 0 ? id : ElevenDefaultVoice,
            FaceVoiceProviders.VoiceStudio => id.Length > 0 ? id : StudioDefaultVoice,
            _ => id
        };
    }
}