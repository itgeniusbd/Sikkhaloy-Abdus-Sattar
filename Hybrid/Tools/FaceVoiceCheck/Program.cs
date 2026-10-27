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

    // ---------------------------------------------------------------- database: the migration script and the settings store (rolled back)
    var conn = "Data Source=.; Initial Catalog=EduHybrid; Integrated Security=True; Encrypt=false; TrustServerCertificate=true; Connection Timeout=5;";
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
Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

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