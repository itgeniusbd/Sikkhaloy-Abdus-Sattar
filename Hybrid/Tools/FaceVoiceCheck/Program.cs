using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Sikkhaloy.Shared.Face;
using Sikkhaloy.SyncApi.Services.Face;
using Sikkhaloy.SyncApi.Services.Face.Voice;

var passed = 0; var failed = 0;
void Check(string name, bool ok, string detail = "")
{
    if (ok) passed++; else failed++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(ok || detail == "" ? "" : "   -> " + detail)}");
}

// ---------------------------------------------------------------- mocked provider (what the three documented APIs would answer)
byte[] FakeMp3(string seed) => [.. Encoding.ASCII.GetBytes("ID3\u0003\0\0\0\0\0\0"), .. Enumerable.Range(0, 400).Select(i => (byte)((i * 7 + seed.Length) % 251))];
var captured = new List<(string Method, string Url, Dictionary<string, string> Headers, string Body)>();
Func<HttpRequestMessage, HttpResponseMessage> respond = r => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(FakeMp3("x")) };
var calls = 0;
var handler = new FakeHandler(async r =>
{
    Interlocked.Increment(ref calls);
    var headers = r.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value));
    if (r.Content is not null)
        foreach (var h in r.Content.Headers)
            headers[h.Key] = string.Join(",", h.Value);
    var sent = r.Content is null ? "" : await r.Content.ReadAsStringAsync();
    lock (captured)
        captured.Add((r.Method.Method, r.RequestUri!.ToString(), headers, sent));
    await Task.Delay(30);
    return respond(r);
});
var root = Path.Combine(Path.GetTempPath(), "facevoice-check-" + Guid.NewGuid().ToString("N")[..8]);
const string AzureKey = "az-test-KEY-0123456789abcdef";
const string ElevenKey = "el-test-KEY-0123456789abcdef";
IConfiguration Cfg(Dictionary<string, string?> extra)
{
    var d = new Dictionary<string, string?>
    {
        ["FaceVoice:CacheDir"] = root,
        ["FaceVoice:Azure:Key"] = AzureKey, ["FaceVoice:Azure:Region"] = "southeastasia",
        ["FaceVoice:ElevenLabs:ApiKey"] = ElevenKey,
        ["FaceVoice:VoiceStudio:BaseUrl"] = "http://127.0.0.1:3900/v1"
    };
    foreach (var (k, v) in extra)
        d[k] = v;
    return new ConfigurationBuilder().AddInMemoryCollection(d).Build();
}
var log = new CaptureLogger();
FaceVoiceService Svc(Dictionary<string, string?>? extra = null) => new(Cfg(extra ?? []), new FakeFactory(handler), Path.GetTempPath(), log);
var ct = CancellationToken.None;
const string Name = "রহিম";
const string Line = "ধন্যবাদ, রহিম। আপনার হাজিরা নেওয়া হয়েছে।";
const string Eleven = "21m00Tcm4TlvDq8ikWAM";

try
{
    var o = FaceVoiceOptions.From(Cfg([]), Path.GetTempPath());
    // ---------------------------------------------------------------- options
    Check("options: keys set -> azure / elevenlabs / voicestudio are ready, browser never is",
        o.IsReady("azure") && o.IsReady("elevenlabs") && o.IsReady("voicestudio") && !o.IsReady("browser") && o.ReadyProviders().Count == 3);
    var ph = FaceVoiceOptions.From(Cfg(new() { ["FaceVoice:Azure:Key"] = "YOUR_AZURE_SPEECH_KEY", ["FaceVoice:ElevenLabs:ApiKey"] = "<elevenlabs-api-key>", ["FaceVoice:VoiceStudio:BaseUrl"] = "" }), Path.GetTempPath());
    Check("options: the placeholders of the example file never switch a provider on", !ph.IsReady("azure") && !ph.IsReady("elevenlabs") && !ph.IsReady("voicestudio"));
    Check("options: FaceVoice:Enabled=false switches everything off", !FaceVoiceOptions.From(Cfg(new() { ["FaceVoice:Enabled"] = "false" }), Path.GetTempPath()).IsReady("azure"));
    Check("voice id: azure empty ok / real name ok / garbage refused",
        o.ValidateVoiceId("azure", "") is null && o.ValidateVoiceId("azure", "bn-BD-PradeepNeural") is null && o.ValidateVoiceId("azure", "x'; DROP") == "face.voice.badVoice");
    Check("voice id: elevenlabs needs one (no server default), the id shape is checked",
        o.ValidateVoiceId("elevenlabs", "") == "face.voice.needId" && o.ValidateVoiceId("elevenlabs", Eleven) is null && o.ValidateVoiceId("elevenlabs", "a/b") == "face.voice.badVoice"
        && FaceVoiceOptions.From(Cfg(new() { ["FaceVoice:ElevenLabs:DefaultVoiceId"] = Eleven }), Path.GetTempPath()).ValidateVoiceId("elevenlabs", "") is null);
    Check("consent: a custom elevenlabs / voicestudio voice needs it, azure stock voices and the browser do not",
        FaceVoiceOptions.NeedsConsent("elevenlabs", Eleven) && FaceVoiceOptions.NeedsConsent("voicestudio", "my-clone") && !FaceVoiceOptions.NeedsConsent("voicestudio", "") && !FaceVoiceOptions.NeedsConsent("azure", "bn-BD-PradeepNeural") && !FaceVoiceOptions.NeedsConsent("browser", ""));
    var save = (string provider, string id, bool consent) => FaceAttendanceService.ValidateVoice(o, new FaceSettingsDto { VoiceProvider = provider, VoiceId = id, VoiceConsent = consent });
    Check("save rules: cloned voice without consent refused, with consent ok, unknown provider refused, older client (null provider) skipped",
        save("elevenlabs", Eleven, false) == "face.voice.consent" && save("elevenlabs", Eleven, true) is null && save("skype", "", true) == "face.voice.badProvider"
        && FaceAttendanceService.ValidateVoice(o, new FaceSettingsDto { VoiceProvider = null }) is null && save("browser", "", false) is null && save("azure", "", false) is null);
    Check("text: white space collapsed, control characters out, empty / too long refused",
        FaceVoiceService.NormalizeText("  ধন্যবাদ,\n\t রহিম  ", 300) == "ধন্যবাদ, রহিম" && FaceVoiceService.NormalizeText("  ", 300) is null && FaceVoiceService.NormalizeText(new string('a', 301), 300) is null);

    // ---------------------------------------------------------------- Azure
    var svc = Svc();
    var a = await svc.SpeakAsync(1012, "azure", null, Line, "bn", true, ct);
    var az = captured.LastOrDefault();
    Check("azure: POST to the region endpoint, key only in the Ocp-Apim-Subscription-Key header, MP3 format asked, answer returned",
        a.Ok && !a.Cached && a.Audio is { Length: > 200 } && az.Method == "POST" && az.Url == "https://southeastasia.tts.speech.microsoft.com/cognitiveservices/v1"
        && az.Headers.GetValueOrDefault("Ocp-Apim-Subscription-Key") == AzureKey && az.Headers.GetValueOrDefault("X-Microsoft-OutputFormat") == "audio-24khz-48kbitrate-mono-mp3"
        && az.Headers.GetValueOrDefault("Content-Type", "").StartsWith("application/ssml+xml") && !az.Url.Contains(AzureKey) && !az.Body.Contains(AzureKey), $"{az.Url} {string.Join(";", az.Headers.Keys)}");
    Check("azure: SSML holds the Bangla sentence and the default Bangla neural voice bn-BD-NabanitaNeural with xml:lang bn-BD",
        az.Body.Contains("<voice name='bn-BD-NabanitaNeural'>" + Line + "</voice>") && az.Body.Contains("xml:lang='bn-BD'"), az.Body);
    var before = calls;
    var a2 = await svc.SpeakAsync(1012, "azure", null, Line, "bn", true, ct);
    Check("cache: the same line for the same school + voice is read from disk - no second provider call, same bytes, flagged cached",
        a2.Ok && a2.Cached && calls == before && a2.Audio!.SequenceEqual(a.Audio!));
    var files = Directory.GetFiles(Path.Combine(root, "1012"), "*.mp3", SearchOption.AllDirectories);
    Check("cache: one MP3 under {root}\\{school}\\{xx}\\{sha256}.mp3, the name does not contain the text, the voice or a key",
        files.Length == 1 && Path.GetFileName(files[0]).Length == 68 && !files[0].Contains("Nabanita") && !files[0].Contains(AzureKey) && Path.GetFileName(Path.GetDirectoryName(files[0])!) == Path.GetFileName(files[0])[..2]);
    await svc.SpeakAsync(1012, "azure", "bn-BD-PradeepNeural", Line, "bn", true, ct);
    Check("cache: another voice of the same school is a different line (new provider call, Pradeep in the SSML)", calls == before + 1 && captured.Last().Body.Contains("bn-BD-PradeepNeural"));
    await svc.SpeakAsync(2000, "azure", null, Line, "bn", true, ct);
    Check("cache: another school never reads this school's file (new provider call, its own folder)", calls == before + 2 && Directory.Exists(Path.Combine(root, "2000")));
    await svc.SpeakAsync(1012, "azure", null, "Thank you, Rahim. Your attendance is marked.", "en", true, ct);
    Check("azure: English line uses the English voice (en-IN-NeerjaNeural, xml:lang en-IN)", captured.Last().Body.Contains("<voice name='en-IN-NeerjaNeural'>") && captured.Last().Body.Contains("xml:lang='en-IN'"));
    await svc.SpeakAsync(1012, "azure", null, "A & B <c>", "bn", true, ct);
    Check("azure: SSML is escaped (& < >)", captured.Last().Body.Contains("A &amp; B &lt;c&gt;"), captured.Last().Body);

    // ---------------------------------------------------------------- ElevenLabs (cloned voice id)
    var e = await svc.SpeakAsync(1012, "elevenlabs", Eleven, Line, "bn", true, ct);
    var el = captured.Last();
    var elBody = JsonDocument.Parse(el.Body).RootElement;
    Check("elevenlabs: POST /v1/text-to-speech/{voice_id}?output_format=mp3_44100_64, key in xi-api-key only, JSON { text, model_id = eleven_v3 } (the model that speaks Bangla)",
        e.Ok && el.Method == "POST" && el.Url == $"https://api.elevenlabs.io/v1/text-to-speech/{Eleven}?output_format=mp3_44100_64" && el.Headers.GetValueOrDefault("xi-api-key") == ElevenKey
        && elBody.GetProperty("text").GetString() == Line && elBody.GetProperty("model_id").GetString() == "eleven_v3" && !el.Body.Contains(ElevenKey), $"{el.Url} {el.Body}");
    Check("elevenlabs: a school without its own voice id and no server default cannot speak", (await svc.SpeakAsync(1012, "elevenlabs", "", Line, "bn", true, ct)) is { Ok: false, Error: "face.voice.needId" });

    // ---------------------------------------------------------------- VoiceStudio (open source, self hosted, OpenAI compatible)
    var v = await svc.SpeakAsync(1012, "voicestudio", "my-clone", Line, "bn", true, ct);
    var vs = captured.Last();
    var vsBody = JsonDocument.Parse(vs.Body).RootElement;
    Check("voicestudio: POST {base}/audio/speech with model, input, voice = the cloned profile id, response_format mp3, language bn, bearer token",
        v.Ok && vs.Url == "http://127.0.0.1:3900/v1/audio/speech" && vsBody.GetProperty("voice").GetString() == "my-clone" && vsBody.GetProperty("input").GetString() == Line
        && vsBody.GetProperty("response_format").GetString() == "mp3" && vsBody.GetProperty("language").GetString() == "bn" && vs.Headers.GetValueOrDefault("Authorization", "").StartsWith("Bearer "), vs.Body);
    await svc.SpeakAsync(1012, "voicestudio", "", "ঠিক আছে", "bn", true, ct);
    Check("voicestudio: no profile id = the \"default\" voice", JsonDocument.Parse(captured.Last().Body).RootElement.GetProperty("voice").GetString() == "default");
    respond = r => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([.. Encoding.ASCII.GetBytes("RIFF\0\0\0\0WAVEfmt "), .. new byte[400]]) };
    var wav = await svc.SpeakAsync(1012, "voicestudio", "my-clone", "wav লাইন", "bn", true, ct);
    var wav2 = await svc.SpeakAsync(1012, "voicestudio", "my-clone", "wav লাইন", "bn", true, ct);
    Check("voicestudio: a server that falls back to WAV is stored and served as WAV (audio/wav), also from the cache", wav.ContentType == "audio/wav" && wav2.Cached && wav2.ContentType == "audio/wav");
    respond = r => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(FakeMp3("x")) };

    // ---------------------------------------------------------------- failures: mapped, never cached, never leak
    foreach (var (code, error) in new[] { (401, "face.voice.keyBad"), (403, "face.voice.keyBad"), (402, "face.voice.billing"), (429, "face.voice.rate"), (422, "face.voice.badVoice"), (500, "face.voice.upstream"), (503, "face.voice.upstream") })
    {
        respond = r => new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent("{\"detail\":\"secret " + ElevenKey + " in the body\"}") };
        var f = await svc.SpeakAsync(1012, "azure", null, "fail " + code, "bn", true, ct);
        Check($"failure: provider HTTP {code} -> {error}, nothing cached", f is { Ok: false } && f.Error == error && f.Audio is null && !File.Exists(Path.Combine(root, "x")), f.Error ?? "");
    }
    respond = r => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"error\":\"quota\"}") };
    Check("failure: a JSON error answered with HTTP 200 is not cached as audio", (await svc.SpeakAsync(1012, "azure", null, "json 200", "bn", true, ct)) is { Ok: false, Error: "face.voice.empty" });
    respond = r => throw new HttpRequestException("connection refused to " + AzureKey);
    Check("failure: provider unreachable -> face.voice.upstream", (await svc.SpeakAsync(1012, "azure", null, "offline", "bn", true, ct)) is { Ok: false, Error: "face.voice.upstream" });
    // ElevenLabs sends its own error code in { "detail": { "status": ... } }: it tells a missing permission, an unknown voice, a quota and a model problem apart
    foreach (var (code, body, error, shortText) in new[]
    {
        (401, "{\"detail\":{\"status\":\"missing_permissions\",\"message\":\"The API key is missing the permission text_to_speech. key=" + ElevenKey + "\"}}", "face.voice.noPerm", "HTTP 401 missing_permissions"),
        (401, "{\"detail\":{\"status\":\"invalid_api_key\",\"message\":\"Invalid API key\"}}", "face.voice.keyBad", "HTTP 401 invalid_api_key"),
        (401, "{\"detail\":{\"status\":\"quota_exceeded\",\"message\":\"You have 0 credits remaining\"}}", "face.voice.billing", "HTTP 401 quota_exceeded"),
        (404, "{\"detail\":{\"status\":\"voice_not_found\",\"message\":\"A voice with the voice_id x was not found.\"}}", "face.voice.badVoice", "HTTP 404 voice_not_found"),
        (400, "{\"detail\":{\"status\":\"model_can_not_do_text_to_speech\",\"message\":\"This model cannot do text to speech\"}}", "face.voice.badModel", "HTTP 400 model_can_not_do_text_to_speech"),
        (422, "{\"detail\":[{\"type\":\"string_too_short\",\"loc\":[\"body\",\"text\"],\"msg\":\"String should have at least 1 character\"}]}", "face.voice.badRequest", "HTTP 422 string_too_short"),
        (404, "not json at all", "face.voice.badVoice", "HTTP 404")
    })
    {
        respond = r => new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent(body) };
        var linesBefore = log.Lines.Count;
        var ef = await svc.SpeakAsync(1012, "elevenlabs", Eleven, "eleven fail " + shortText, "bn", true, ct);
        string[] logged; lock (log.Lines) logged = [.. log.Lines.Skip(linesBefore)];
        Check($"elevenlabs error '{shortText}' -> {error}, the screen gets '{shortText}', the log has the status + code but no key",
            ef is { Ok: false } && ef.Error == error && ef.Detail == shortText && logged.Any(l => l.Contains($"HTTP {code}", StringComparison.Ordinal) && l.Contains(Eleven)) && !logged.Any(l => l.Contains(ElevenKey)) && !JsonSerializer.Serialize(ef).Contains(ElevenKey),
            $"{ef.Error} / {ef.Detail} / {string.Join(" | ", logged)}");
    }
    respond = r => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(FakeMp3("x")) };

    respond = r => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(FakeMp3("x")) };
    var again = await svc.SpeakAsync(1012, "azure", null, "fail 500", "bn", true, ct);
    Check("failure: after the provider recovers the same line works (the failure was not remembered)", again.Ok && !again.Cached);
    Check("key hygiene: no log line contains a key, a request or a response body", log.Lines.Count > 0 && !log.Lines.Any(l => l.Contains(AzureKey) || l.Contains(ElevenKey) || l.Contains("secret") || l.Contains("ধন্যবাদ")), string.Join(" | ", log.Lines.Take(3)));
    Check("off: browser / unknown provider / no key -> face.voice.off, no call",
        (await svc.SpeakAsync(1012, "browser", null, Line, "bn", true, ct)).Error == "face.voice.off" && (await svc.SpeakAsync(1012, null, null, Line, "bn", true, ct)).Error == "face.voice.off"
        && (await Svc(new() { ["FaceVoice:Azure:Key"] = "" }).SpeakAsync(1012, "azure", null, Line, "bn", true, ct)).Error == "face.voice.off");
    Check("text: empty or over the limit -> face.voice.badText", (await svc.SpeakAsync(1012, "azure", null, "   ", "bn", true, ct)).Error == "face.voice.badText" && (await svc.SpeakAsync(1012, "azure", null, new string('অ', 301), "bn", true, ct)).Error == "face.voice.badText");

    // ---------------------------------------------------------------- allowance, warm-up, parallel requests
    var small = Svc(new() { ["FaceVoice:DailyCharsPerSchool"] = "40", ["FaceVoice:CacheDir"] = Path.Combine(root, "q") });
    var q1 = await small.SpeakAsync(7, "azure", null, "আজকের প্রথম লাইন (২৫ অক্ষর)", "bn", true, ct);
    var q2 = await small.SpeakAsync(7, "azure", null, "আরেকটি নতুন লাইন, যা সীমা ছাড়িয়ে যায়", "bn", true, ct);
    var q3 = await small.SpeakAsync(7, "azure", null, "আজকের প্রথম লাইন (২৫ অক্ষর)", "bn", true, ct);
    var q4 = await small.SpeakAsync(8, "azure", null, "আরেকটি নতুন লাইন, যা সীমা ছাড়িয়ে যায়", "bn", true, ct);
    Check("allowance: new characters per school per day are limited (face.voice.quota); a cached line is free; another school has its own allowance",
        q1.Ok && q2.Error == "face.voice.quota" && q3.Ok && q3.Cached && q4.Ok && small.SpentToday(7) == "আজকের প্রথম লাইন (২৫ অক্ষর)".Length, $"{q1.Error}/{q2.Error}/{q3.Error}/{q4.Error} spent {small.SpentToday(7)}");
    respond = r => new HttpResponseMessage(HttpStatusCode.InternalServerError);
    await small.SpeakAsync(9, "azure", null, "ব্যর্থ", "bn", true, ct);
    Check("allowance: a failed generation gives its characters back", small.SpentToday(9) == 0);
    respond = r => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(FakeMp3("x")) };
    var w = await svc.SpeakAsync(3000, "azure", null, "warm line", "bn", false, ct);
    var w2 = await svc.SpeakAsync(3000, "azure", null, "warm line", "bn", true, ct);
    Check("warm-up: generates and caches but returns no audio; the next real request is a cache hit", w.Ok && w.Audio is null && w2.Ok && w2.Cached && w2.Audio is { Length: > 200 });
    var c0 = calls;
    var par = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => svc.SpeakAsync(4000, "azure", null, "parallel line", "bn", true, ct)));
    Check("parallel: 8 tablets asking the same new line at once cause ONE provider call, all get the audio", par.All(p => p.Ok && p.Audio is { Length: > 200 }) && calls == c0 + 1, $"calls {calls - c0}");

    // ---------------------------------------------------------------- default rate: 75 credits per 1000 characters
    {
        Check("default rate 75: 1000 characters = 75 credits; 20 characters = 1.5 credits (1500 milli): 1 due, 500 carried",
            FaceVoiceCreditMath.MilliCredits(1000, 75m) == 75_000 && FaceVoiceCreditMath.MilliCredits(20, 75m) == 1500 && FaceVoiceCreditMath.WholeCredits(0, 1500) == 1 && FaceVoiceCreditMath.NewCarry(0, 1500) == 500);
        var dw = new FakeCredits { Balance = 100 };
        var ds = new FaceVoiceService(Cfg(new() { ["FaceVoice:CacheDir"] = Path.Combine(root, "dr") }), new FakeFactory(handler), Path.GetTempPath(), log, dw);
        var l250a = new string('a', 250);
        var l250b = new string('b', 250);
        await ds.SpeakAsync(1012, "elevenlabs", Eleven, l250a, "bn", true, ct, "kiosk");
        var afterFirst = (dw.Balance, dw.Carry);
        await ds.SpeakAsync(1012, "elevenlabs", Eleven, l250b, "bn", true, ct, "kiosk");
        Check("default rate: two new 250-character lines cost 18.75 + 18.75 = 37.5 credits: 18 + 19 deducted, 0.5 carried; a cached repeat costs nothing",
            afterFirst == (82, 750) && dw.Balance == 63 && dw.Carry == 500 && dw.Ledger.Count == 2 && dw.Ledger[0].Taken == 18 && dw.Ledger[1].Taken == 19 && (await ds.SpeakAsync(1012, "elevenlabs", Eleven, l250a, "bn", true, ct)).Cached && dw.Balance == 63,
            $"{afterFirst} -> {dw.Balance}/{dw.Carry}");
        Check("default rate: with 0 credits a line cannot be made with ElevenLabs (falls back); with enough it can", !FaceVoiceCreditMath.CanAfford(0, 0, 1500) && FaceVoiceCreditMath.CanAfford(2, 0, 1500) && !FaceVoiceCreditMath.CanAfford(1, 0, 2000));
    }

    // ---------------------------------------------------------------- ElevenLabs is paid with the school's AI credits (in-memory wallet with the same rules as the SQL: carry, cap at the balance, idempotent reqId)
    {
        var milli1 = FaceVoiceCreditMath.MilliCredits(25, 40m);
        Check("credit math: 25 characters at 40 credits per 1000 = exactly 1 credit (1000 milli); 20 characters = 0.8 credit; nothing for 0 characters or a free rate",
            milli1 == 1000 && FaceVoiceCreditMath.MilliCredits(20, 40m) == 800 && FaceVoiceCreditMath.MilliCredits(0, 40m) == 0 && FaceVoiceCreditMath.MilliCredits(100, 0m) == 0);
        Check("credit math: the 0.8 credit that is not due yet is carried and added to the next line (800 + 800 = 1 credit due, 600 carried), never rounded up each time",
            FaceVoiceCreditMath.WholeCredits(0, 800) == 0 && FaceVoiceCreditMath.NewCarry(0, 800) == 800 && FaceVoiceCreditMath.WholeCredits(800, 800) == 1 && FaceVoiceCreditMath.NewCarry(800, 800) == 600);
        Check("credit math: a school with 0 credits can never afford a line, enough credits can; the deduction is capped at the balance (never below zero)",
            !FaceVoiceCreditMath.CanAfford(0, 0, 1) && FaceVoiceCreditMath.CanAfford(1, 0, 1000) && !FaceVoiceCreditMath.CanAfford(1, 0, 2000) && FaceVoiceCreditMath.Take(3, 0, 10_000) == 3 && FaceVoiceCreditMath.Take(-5, 0, 10_000) == 0);
        Check("credit math: 10 credits at 40 per 1000 buy about 250 characters", FaceVoiceCreditMath.CharsLeft(10, 0, 40m) == 250 && FaceVoiceCreditMath.CharsLeft(0, 0, 40m) == 0);
        var po = FaceVoiceOptions.From(Cfg(new() { ["FaceVoice:ElevenLabs:CreditsPer1000Chars"] = "12.5", ["FaceVoice:ElevenLabs:LowCredits"] = "7" }), Path.GetTempPath());
        Check("options: rate default 75 per 1000 characters (about 2x the ElevenLabs cost), configurable (FaceVoice:ElevenLabs:CreditsPer1000Chars, a decimal); only ElevenLabs is metered; 0 = free",
            o.ElevenCreditsPer1000 == 75m && o.ElevenLowCredits == 100 && po.ElevenCreditsPer1000 == 12.5m && po.ElevenLowCredits == 7 && o.IsMetered("elevenlabs") && !o.IsMetered("azure") && !o.IsMetered("voicestudio")
            && !FaceVoiceOptions.From(Cfg(new() { ["FaceVoice:ElevenLabs:CreditsPer1000Chars"] = "0" }), Path.GetTempPath()).IsMetered("elevenlabs"));

        FaceVoiceService CSvc(FakeCredits credits, string dir, Dictionary<string, string?>? extra = null)
        {
            var d = new Dictionary<string, string?> { ["FaceVoice:CacheDir"] = Path.Combine(root, dir), ["FaceVoice:ElevenLabs:CreditsPer1000Chars"] = "40" };
            foreach (var (k, v) in extra ?? [])
                d[k] = v;
            return new FaceVoiceService(Cfg(d), new FakeFactory(handler), Path.GetTempPath(), log, credits);
        }
        var expected = (int)Math.Ceiling(Line.Length * 40m / 1000m);

        // charge only on success, once, never for a cache hit
        var wallet = new FakeCredits { Balance = 100 };
        var cs = CSvc(wallet, "cr1");
        var callsBefore = calls;
        var r1 = await cs.SpeakAsync(1012, "elevenlabs", Eleven, Line, "bn", true, ct, "kiosk");
        var spent = 100 - wallet.Balance;
        Check("credits: a new ElevenLabs line is made and the school pays its characters (rounded with the carried part), logged with chars, school-wide source 'kiosk'",
            r1.Ok && !r1.Fallback && calls == callsBefore + 1 && wallet.Ledger.Count == 1 && wallet.Ledger[0].Chars == Line.Length && wallet.Ledger[0].Source == "kiosk" && (spent == expected || spent == expected - 1), $"spent {spent} expected ~{expected}");
        var r2 = await cs.SpeakAsync(1012, "elevenlabs", Eleven, Line, "bn", true, ct, "kiosk");
        Check("credits: the same line again is a cache hit - no provider call and NO credit deducted", r2.Ok && r2.Cached && calls == callsBefore + 1 && wallet.Ledger.Count == 1 && 100 - wallet.Balance == spent);
        await cs.SpeakAsync(1012, "elevenlabs", Eleven, Line + " push", "bn", true, ct, "push");
        Check("credits: the source (push) is written to the ledger", wallet.Ledger.Count == 2 && wallet.Ledger[1].Source == "push");

        // a failed provider call is never charged and gives the daily characters back
        var wf = new FakeCredits { Balance = 50 };
        var fs = CSvc(wf, "cr2");
        respond = r => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        var rf = await fs.SpeakAsync(1012, "elevenlabs", Eleven, "failing line to speak", "bn", true, ct);
        respond = r => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(FakeMp3("x")) };
        Check("credits: ElevenLabs fails (HTTP 500) -> nothing is charged, the balance and the ledger are unchanged", !rf.Ok && wf.Balance == 50 && wf.Ledger.Count == 0 && fs.SpentToday(1012) == 0);

        // no credit: no ElevenLabs call, the normal voice (VoiceStudio / Piper) answers
        var w0 = new FakeCredits { Balance = 0 };
        var ns = CSvc(w0, "cr3", new() { ["FaceVoice:VoiceStudio:DefaultVoiceId"] = "piper-8" });
        var c1 = calls;
        var rn = await ns.SpeakAsync(1012, "elevenlabs", Eleven, Line, "bn", true, ct, "kiosk");
        var lastCall = captured.Last();
        Check("no credit: ElevenLabs is NOT called; the normal voice is Azure bn-BD-PradeepNeural (Azure is set up), flagged as fallback, nothing charged, balance stays 0",
            rn.Ok && rn.Fallback && calls == c1 + 1 && lastCall.Url.Contains("tts.speech.microsoft.com") && lastCall.Body.Contains("bn-BD-PradeepNeural") && w0.Ledger.Count == 0 && w0.Balance == 0);
        var rn2 = await ns.SpeakAsync(1012, "elevenlabs", Eleven, Line, "bn", true, ct, "kiosk");
        Check("no credit: the fallback line is cached under the NORMAL voice, so the second request is a cache hit (no call)", rn2.Ok && rn2.Fallback && rn2.Cached && calls == c1 + 1);
        var rw = await ns.SpeakAsync(1012, "elevenlabs", Eleven, "warm without credit", "bn", false, ct);
        Check("no credit: a warm-up (prepare names in advance) does nothing and costs nothing - no provider call", rw is { Ok: true, Audio: null, Fallback: true } && calls == c1 + 1 && w0.Ledger.Count == 0);
        var nsP = CSvc(new FakeCredits { Balance = 0 }, "cr3p", new() { ["FaceVoice:VoiceStudio:DefaultVoiceId"] = "piper-8", ["FaceVoice:Azure:Key"] = "" });
        var cP = calls;
        var rnP = await nsP.SpeakAsync(1012, "elevenlabs", Eleven, Line, "bn", true, ct, "kiosk");
        Check("no credit, Azure not set up: the normal voice stays VoiceStudio / Piper with the server's default voice",
            rnP.Ok && rnP.Fallback && calls == cP + 1 && captured.Last().Url == "http://127.0.0.1:3900/v1/audio/speech" && JsonDocument.Parse(captured.Last().Body).RootElement.GetProperty("voice").GetString() == "piper-8");
        var nsF = CSvc(new FakeCredits { Balance = 0 }, "cr3f");
        respond = r => r.RequestUri!.Host.Contains("tts.speech.microsoft.com") ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(FakeMp3("x")) };
        var cF = calls;
        var rnF = await nsF.SpeakAsync(1012, "elevenlabs", Eleven, Line, "bn", true, ct, "kiosk");
        respond = r => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(FakeMp3("x")) };
        Check("no credit, the normal Azure voice answers HTTP 429: VoiceStudio / Piper speaks instead, flagged as fallback",
            rnF.Ok && rnF.Fallback && calls == cF + 2 && captured.Last().Url == "http://127.0.0.1:3900/v1/audio/speech", $"ok {rnF.Ok} calls {calls - cF} {captured.Last().Url}");
        Check("options: the free Azure voice defaults to bn-BD-PradeepNeural and can be changed with FaceVoice:Azure:FreeVoice",
            FaceVoiceOptions.From(Cfg([]), Path.GetTempPath()).AzureFreeVoice == "bn-BD-PradeepNeural" && FaceVoiceOptions.From(Cfg(new() { ["FaceVoice:Azure:FreeVoice"] = "bn-BD-NabanitaNeural" }), Path.GetTempPath()).NormalVoice() == ("azure", "bn-BD-NabanitaNeural"));
        var nv = CSvc(new FakeCredits { Balance = 0 }, "cr4", new() { ["FaceVoice:VoiceStudio:BaseUrl"] = "", ["FaceVoice:Azure:Key"] = "" });
        var c2 = calls;
        var rnv = await nv.SpeakAsync(1012, "elevenlabs", Eleven, Line, "bn", true, ct, "push");
        Check("no credit and no normal voice on the server: face.voice.nocredit (push becomes text with status novoice:nocredit, the kiosk uses its own voice), no call", rnv is { Ok: false, Error: "face.voice.nocredit" } && calls == c2);
        Check("push: HasCredit says no for an empty school and yes for one with credit; free providers and a free rate always say yes",
            !await ns.HasCreditAsync(1012, "elevenlabs", 30, ct) && await cs.HasCreditAsync(1012, "elevenlabs", 30, ct) && await ns.HasCreditAsync(1012, "azure", 30, ct) && await ns.HasCreditAsync(1012, "voicestudio", 30, ct)
            && await CSvc(new FakeCredits { Balance = 0 }, "cr5", new() { ["FaceVoice:ElevenLabs:CreditsPer1000Chars"] = "0" }).HasCreditAsync(1012, "elevenlabs", 30, ct));

        // credit system not installed (migration not run) / unreadable: ElevenLabs is never used for free
        var nr = new FakeCredits { Balance = 500, Ready = false };
        var rr = await CSvc(nr, "cr6").SpeakAsync(1012, "elevenlabs", Eleven, Line, "bn", true, ct);
        Check("not ready (AI_Voice_Credits_Migration.sql not run): ElevenLabs is not used, the normal voice speaks, nothing is charged", rr is { Ok: true, Fallback: true } && nr.Ledger.Count == 0 && captured.Last().Url.Contains("tts.speech.microsoft.com") && captured.Last().Body.Contains("bn-BD-PradeepNeural"));

        // free rate: no check, no charge
        var wfree = new FakeCredits { Balance = 0 };
        var rfree = await CSvc(wfree, "cr7", new() { ["FaceVoice:ElevenLabs:CreditsPer1000Chars"] = "0" }).SpeakAsync(1012, "elevenlabs", Eleven, Line, "bn", true, ct);
        Check("rate 0: ElevenLabs is free for the school - spoken with 0 credits, nothing charged", rfree is { Ok: true, Fallback: false } && wfree.Ledger.Count == 0 && captured.Last().Url.Contains("elevenlabs.io"));

        // other providers are never metered
        var wa = new FakeCredits { Balance = 0 };
        var ra = await CSvc(wa, "cr8").SpeakAsync(1012, "azure", null, Line, "bn", true, ct);
        Check("azure / voicestudio are not metered: spoken with 0 credits, nothing charged", ra.Ok && !ra.Fallback && wa.Ledger.Count == 0);

        // a failure of the credit database after the audio was made never loses the audio
        var wt = new FakeCredits { Balance = 100, Throw = true };
        var rt = await CSvc(wt, "cr9").SpeakAsync(1012, "elevenlabs", Eleven, Line, "bn", true, ct);
        Check("charge failure: the line is still played (logged, not lost)", rt.Ok && rt.Audio is { Length: > 200 });

        // race: 8 different lines at once with only 2 credits -> never below zero, one provider call per line
        var wr = new FakeCredits { Balance = 2 };
        var rs = CSvc(wr, "cr10");
        var rrs = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => rs.SpeakAsync(1012, "elevenlabs", Eleven, "twenty-five characters ok " + i, "bn", true, ct, "push")));
        Check("race: 8 lines of 25+ characters asked at once with 2 credits -> the balance never goes below zero and every request got audio", wr.Balance == 0 && rrs.All(x => x.Ok && x.Audio is { Length: > 200 }) && wr.Ledger.All(l => l.Taken >= 0), $"balance {wr.Balance}");
        var reqId = "same-request";
        var wi = new FakeCredits { Balance = 10 };
        await wi.ChargeAsync(1, 250, 40m, "kiosk", "abcd1234", reqId, ct);
        var dup = await wi.ChargeAsync(1, 250, 40m, "kiosk", "abcd1234", reqId, ct);
        Check("idempotent: the same request id is charged ONCE (a retry reports 'duplicate' and deducts nothing)", wi.Balance == 0 && dup is { Charged: false, Code: "duplicate" } && wi.Ledger.Count == 1);
    }

    // ---------------------------------------------------------------- database: the migration script and the settings store (rolled back)
    var conn = "Data Source=.; Initial Catalog=EduHybrid; Integrated Security=True; Encrypt=false; TrustServerCertificate=true; Connection Timeout=5;";
    if (Environment.GetEnvironmentVariable("FACEVOICECHECK_SKIPDB") == "1")
        Console.WriteLine("SKIP  database part (FACEVOICECHECK_SKIPDB=1: the check writes nothing to any database)");
    else
    try
    {
        await using var con = new SqlConnection(conn);
        await con.OpenAsync();
        await using var tx = (SqlTransaction)await con.BeginTransactionAsync();
        async Task<object?> Scalar(string sql) { await using var c = new SqlCommand(sql, con, tx); var r = await c.ExecuteScalarAsync(); return r is DBNull ? null : r; }
        async Task Exec(string sql) { await using var c = new SqlCommand(sql, con, tx) { CommandTimeout = 60 }; await c.ExecuteNonQueryAsync(); }
        var already = Convert.ToInt32(await Scalar("SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Face_Setting') AND name LIKE N'Voice%'"));
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Database", "Face_Voice_Migration.sql"));
        if (already == 0)
        {
            Check("store: without the migration the school has no voice columns and keeps the browser voice", (await FaceVoiceStore.LoadAsync(con, tx, 987654, ct)) == FaceVoiceChoice.None && !await FaceVoiceStore.HasColumnsAsync(con, tx, ct));
            await Exec(script);       // preview (@Apply = 0): changes nothing
            Check("migration: the preview run adds nothing", Convert.ToInt32(await Scalar("SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Face_Setting') AND name LIKE N'Voice%'")) == 0);
            var apply = script.Replace("DECLARE @Apply bit = 0;", "DECLARE @Apply bit = 1;");
            await Exec(apply);
            await Exec(apply);        // second run: no-op
            Check("migration: applied twice -> exactly the 6 columns, no error (idempotent)", Convert.ToInt32(await Scalar("SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Face_Setting') AND name LIKE N'Voice%'")) == 6);
            await Exec("INSERT INTO dbo.Hybrid_Face_Setting (SchoolID) VALUES (987654)");
            var fresh = await FaceVoiceStore.LoadAsync(con, tx, 987654, ct);
            Check("store: an existing school reads as browser / no voice id / no consent / no warm-up after the migration", fresh is { Columns: true, Provider: "browser", VoiceId: "", Consent: false, Warm: false });
            await FaceVoiceStore.SaveAsync(con, tx, 987654, "elevenlabs", Eleven, true, true, "tester", ct);
            var s1 = await FaceVoiceStore.LoadAsync(con, tx, 987654, ct);
            Check("store: provider, voice id, consent (who + when) and warm-up are saved", s1 is { Provider: "elevenlabs", Consent: true, Warm: true, ConsentBy: "tester" } && s1.VoiceId == Eleven && s1.ConsentAt is not null);
            await Exec("UPDATE dbo.Hybrid_Face_Setting SET VoiceConsentBy = N'first-admin', VoiceConsentAt = '2020-01-01' WHERE SchoolID = 987654");
            await FaceVoiceStore.SaveAsync(con, tx, 987654, "elevenlabs", Eleven, true, false, "second-admin", ct);
            var s2 = await FaceVoiceStore.LoadAsync(con, tx, 987654, ct);
            Check("store: saving again with the same voice keeps the ORIGINAL consent name and date", s2.ConsentBy == "first-admin" && s2.ConsentAt?.Year == 2020 && !s2.Warm);
            await FaceVoiceStore.SaveAsync(con, tx, 987654, "elevenlabs", "Other0Voice0Id00", true, false, "second-admin", ct);
            var s3 = await FaceVoiceStore.LoadAsync(con, tx, 987654, ct);
            Check("store: a different voice id needs fresh consent - the name and date are renewed", s3.ConsentBy == "second-admin" && s3.ConsentAt?.Year != 2020);
            await FaceVoiceStore.SaveAsync(con, tx, 987654, "browser", "", false, false, "second-admin", ct);
            var s4 = await FaceVoiceStore.LoadAsync(con, tx, 987654, ct);
            Check("store: back to the browser voice clears id and consent", s4 is { Provider: "browser", VoiceId: "", Consent: false, ConsentBy: null, ConsentAt: null });
        }
        else
            Console.WriteLine("SKIP  database part: the Voice columns already exist on this database (the check only runs on one that has not had the migration)");
        await tx.RollbackAsync();
    }
    catch (SqlException ex)
    {
        Console.WriteLine("SKIP  database part (no local EduHybrid answered): " + ex.Message.Split('\n')[0]);
    }
}
finally
{
    try { Directory.Delete(root, true); } catch { /* temp */ }
}
// ---------------------------------------------------------------- the voice drop-down: the voices of the server's ElevenLabs account
{
    const string VoicesJson = """
    { "voices": [
      { "voice_id": "VID_ZED_0000000000001", "name": "Zed", "category": "cloned", "labels": { "language": "bn", "gender": "male" }, "preview_url": "https://storage.googleapis.com/x/zed.mp3" },
      { "voice_id": "VID_ADAM_000000000002", "name": "adam", "category": "premade", "labels": { "gender": "male", "accent": "american" }, "verified_languages": [ { "language": "en" } ], "preview_url": "http://insecure.example/a.mp3" },
      { "voice_id": "bad id with spaces", "name": "Broken" },
      { "voice_id": "VID_NONAME_00000000003", "labels": { "language": "hi" } }
    ] }
    """;
    var parsed = ElevenVoiceCatalog.Parse(VoicesJson);
    Check("voice list: parsed, sorted by name, bad voice id skipped, name defaults to the id",
        parsed is { Count: 3 } && parsed[0].Name == "adam" && parsed[1].Name == "VID_NONAME_00000000003" && parsed[2].Name == "Zed", string.Join("|", parsed?.Select(v => v.Name) ?? []));
    Check("voice list: language + gender labels (language falls back to verified_languages), category, only an https preview_url is kept",
        parsed![2] is { Language: "bn", Gender: "male", Category: "cloned", PreviewUrl: "https://storage.googleapis.com/x/zed.mp3" }
        && parsed[0] is { Language: "en", Gender: "male", PreviewUrl: "" } && parsed[1].Language == "hi");
    Check("voice list: not the expected shape -> null", ElevenVoiceCatalog.Parse("[]") is null && ElevenVoiceCatalog.Parse("not json") is null && ElevenVoiceCatalog.Parse("{\"detail\":\"x\"}") is null);

    var vCalls = new List<(string Method, string Url, string Key)>();
    var vStatus = HttpStatusCode.OK;
    var vHandler = new FakeHandler(r =>
    {
        lock (vCalls)
            vCalls.Add((r.Method.Method, r.RequestUri!.ToString(), r.Headers.TryGetValues("xi-api-key", out var k) ? string.Join(",", k) : ""));
        return Task.FromResult(new HttpResponseMessage(vStatus) { Content = new StringContent(vStatus == HttpStatusCode.OK ? VoicesJson : "{\"detail\":\"" + ElevenKey + " is bad\"}", Encoding.UTF8, "application/json") });
    });
    var clock = DateTime.UtcNow;
    var vLog = new CaptureLogger();
    ElevenVoiceCatalog Cat(Dictionary<string, string?>? extra = null) => new(() => FaceVoiceOptions.From(Cfg(extra ?? []), Path.GetTempPath()), new FakeFactory(vHandler), vLog, () => clock);

    var cat = Cat();
    var first = await cat.ListAsync(ct);
    Check("voice list: one GET {base}/v1/voices with the xi-api-key header", vCalls.Count == 1 && vCalls[0] is ("GET", "https://api.elevenlabs.io/v1/voices", ElevenKey) && first is { Configured: true, Failed: false, Voices.Count: 3 });
    Check("voice list: the answer never contains the API key", !JsonSerializer.Serialize(first).Contains(ElevenKey));
    await cat.ListAsync(ct);
    clock = clock.AddMinutes(9);
    await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => cat.ListAsync(ct)));
    Check("voice list: cached for 10 minutes (no second provider call)", vCalls.Count == 1);
    clock = clock.AddMinutes(2);
    await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => cat.ListAsync(ct)));
    Check("voice list: after 10 minutes it is fetched again, and 5 parallel requests share one call", vCalls.Count == 2, vCalls.Count.ToString());

    vStatus = HttpStatusCode.Unauthorized;
    clock = clock.AddMinutes(11);
    var bad = await cat.ListAsync(ct);
    Check("voice list: provider failure (HTTP 401) -> empty list + Failed flag, nothing about the key or the provider body in the answer or the log",
        bad is { Configured: true, Failed: true, Voices.Count: 0, Reason: "HTTP 401" } && !JsonSerializer.Serialize(bad).Contains(ElevenKey) && !string.Join("\n", vLog.Lines).Contains(ElevenKey));
    vStatus = HttpStatusCode.OK;
    var callsAfterFail = vCalls.Count;
    await cat.ListAsync(ct);
    Check("voice list: a failure is remembered only briefly (no hammering within 30 s)", vCalls.Count == callsAfterFail);
    clock = clock.AddSeconds(31);
    var healed = await cat.ListAsync(ct);
    Check("voice list: after 30 s it tries again and recovers", healed is { Failed: false, Voices.Count: 3 } && vCalls.Count == callsAfterFail + 1);

    var down = new FakeHandler(_ => throw new HttpRequestException("connection refused"));
    var downCat = new ElevenVoiceCatalog(() => FaceVoiceOptions.From(Cfg([]), Path.GetTempPath()), new FakeFactory(down), vLog, () => clock);
    Check("voice list: provider unreachable -> empty list + Failed flag", await downCat.ListAsync(ct) is { Configured: true, Failed: true, Voices.Count: 0 });

    var before = vCalls.Count;
    var noKey = await Cat(new() { ["FaceVoice:ElevenLabs:ApiKey"] = "" }).ListAsync(ct);
    Check("voice list: no ElevenLabs key on the server -> Configured=false, no call", noKey is { Configured: false, Failed: false, Voices.Count: 0 } && vCalls.Count == before);
}

// ---------------------------------------------------------------- the rate set on the Authority page (database) wins over the server file
{
    var rw = new FakeCredits { Balance = 1000, DbRate = new FaceVoiceRate(100m, 50) };
    var rs = new FaceVoiceService(Cfg(new() { ["FaceVoice:CacheDir"] = Path.Combine(root, "rate") }), new FakeFactory(handler), Path.GetTempPath(), log, rw);
    respond = r => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(FakeMp3("x")) };
    await rs.SpeakAsync(1012, "elevenlabs", Eleven, new string('r', 200), "bn", true, ct, "kiosk");
    Check("authority rate: 200 characters at the database rate 100 per 1000 = 20 credits (the server file says 75 = 15)", rw.Balance == 980 && rw.Ledger.Count == 1 && rw.Ledger[0].Taken == 20, $"{rw.Balance}");
    rw.DbRate = new FaceVoiceRate(200m, 50);
    await rs.SpeakAsync(1012, "elevenlabs", Eleven, new string('s', 100), "bn", true, ct, "kiosk");
    Check("authority rate: a change applies to the next new line (100 characters at 200 per 1000 = 20 credits)", rw.Balance == 960 && rw.Ledger[1].Taken == 20, $"{rw.Balance}");
    rw.Balance = 10; rw.Carry = 0;
    var poor = await rs.SpeakAsync(1012, "elevenlabs", Eleven, new string('t', 100), "bn", true, ct, "kiosk");
    Check("authority rate: 10 credits do not cover 100 characters at 200 per 1000 (20 credits): not charged, the normal voice / no-credit answer",
        (poor.Fallback || poor.Error == "face.voice.nocredit") && rw.Balance == 10, $"{poor.Error} {poor.Fallback} {rw.Balance}");
    Check("authority rate: HasCreditAsync uses it too", !await rs.HasCreditAsync(1012, "elevenlabs", 100, ct) && await rs.HasCreditAsync(1012, "elevenlabs", 20, ct));
    rw.DbRate = null;
    rw.Balance = 1000; rw.Carry = 0;
    await rs.SpeakAsync(1012, "elevenlabs", Eleven, new string('u', 200), "bn", true, ct, "kiosk");
    Check("authority rate: the setting missing (old database) -> the server file / default 75 (200 characters = 15 credits)", rw.Balance == 985, $"{rw.Balance}");
    var freeFile = new FaceVoiceService(Cfg(new() { ["FaceVoice:CacheDir"] = Path.Combine(root, "rate2"), ["FaceVoice:ElevenLabs:CreditsPer1000Chars"] = "0" }), new FakeFactory(handler), Path.GetTempPath(), log, new FakeCredits { Balance = 0 });
    Check("authority rate: no database setting and the server file says 0 = free for the school", (await freeFile.SpeakAsync(1012, "elevenlabs", Eleven, new string('v', 200), "bn", true, ct)) is { Ok: true, Fallback: false });
}

// ---------------------------------------------------------------- string resources: Bengali must never be saved as '?' (a shell with the wrong encoding) or as U+FFFD
{
    string? svc = null;
    for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null && svc is null; d = d.Parent)
    {
        var p = Path.Combine(d.FullName, "src", "Sikkhaloy.App", "Services");
        if (Directory.Exists(p)) svc = p;
    }
    var entry = new System.Text.RegularExpressions.Regex(@"^\s*\[""(?<k>[^""]+)""\]\s*=\s*""(?<v>(?:[^""\\]|\\.)*)""");
    if (svc is null)
        Check("strings: AppStrings*.cs found (skipped when run outside the repository)", true);
    else
        foreach (var file in Directory.GetFiles(svc, "AppStrings*.cs").OrderBy(x => x))
        {
            var broken = new List<string>(); var n = 0;
            foreach (var line in File.ReadLines(file, Encoding.UTF8))
            {
                var m = entry.Match(line);
                if (!m.Success) continue;
                n++;
                var v = m.Groups["v"].Value;
                if (v.Contains("??") || v.Contains('\uFFFD')) broken.Add(m.Groups["k"].Value);
            }
            Check($"strings: {Path.GetFileName(file)} ({n} entries) has no '??' or U+FFFD in any value", broken.Count == 0, string.Join(", ", broken.Take(8)));
        }
}

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

/// <summary>In-memory wallet with the same rules as FaceVoiceCredits (carry, cap at the balance, one charge per request id).</summary>
sealed class FakeCredits : IFaceVoiceCredits
{
    public int Balance;
    public int Carry;
    public bool Ready = true;
    public bool Throw;
    /// <summary>The rate of the Authority page (database); null = the setting is missing, the server file / default is used.</summary>
    public FaceVoiceRate? DbRate;
    public Task<FaceVoiceRate> RateAsync(decimal fallbackPer1000, int fallbackLow, CancellationToken ct) => Task.FromResult(DbRate ?? new FaceVoiceRate(fallbackPer1000, fallbackLow));
    public readonly List<(int Chars, int Taken, string Source, string Key)> Ledger = [];
    private readonly HashSet<string> _ids = [];
    private readonly object _lock = new();

    public Task<FaceVoiceCreditState> StateAsync(int schoolId, CancellationToken ct)
    {
        lock (_lock)
            return Task.FromResult(Ready ? new FaceVoiceCreditState(true, Balance, Carry) : FaceVoiceCreditState.NotReady);
    }

    public Task<FaceVoiceChargeResult> ChargeAsync(int schoolId, int chars, decimal creditsPer1000, string source, string cacheKey, string requestId, CancellationToken ct)
    {
        lock (_lock)
        {
            if (Throw)
                throw new InvalidOperationException("credit database is down");
            if (!_ids.Add(requestId))
                return Task.FromResult(new FaceVoiceChargeResult(false, 0, Balance, "duplicate"));
            var milli = FaceVoiceCreditMath.MilliCredits(chars, creditsPer1000);
            var take = FaceVoiceCreditMath.Take(Balance, Carry, milli);
            var isShort = FaceVoiceCreditMath.WholeCredits(Carry, milli) > Balance;
            Carry = FaceVoiceCreditMath.NewCarry(Carry, milli);
            Balance -= take;
            Ledger.Add((chars, take, source, cacheKey));
            return Task.FromResult(new FaceVoiceChargeResult(true, take, Balance, isShort ? "short" : "ok"));
        }
    }
}

sealed class FakeHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> next) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => next(request);
}

sealed class FakeFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}

sealed class CaptureLogger : ILogger
{
    public List<string> Lines { get; } = [];
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (Lines)
            Lines.Add(formatter(state, exception) + (exception is null ? "" : " " + exception));
    }
}