using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.SyncApi.Services.Agent;
using Sikkhaloy.SyncApi.Services.Face.Voice;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var passed = 0; var failed = 0;
void Check(string name, bool ok, string detail = "")
{
    if (ok) passed++; else failed++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(ok || detail == "" ? "" : "   -> " + detail)}");
}

// ---- yes / no for a read-out confirm card: only a clear yes confirms
foreach (var yes in new[] { "হ্যাঁ", "হ্যা", "জি হ্যাঁ", "জ্বি", "ঠিক আছে", "করো", "হ্যাঁ করো", "জি স্যার করে দিন", "ঠিক আছে স্যার।", "OK", "ওকে", "yes", "confirm",
    "কনফার্ম", "কনফার্ম করো", "কনফার্ম করুন", "ঠিক আছে কনফার্ম করো", "ঠিক আছে করো", "দাও", "সম্পন্ন করো", "পেমেন্ট করো", "হ্যাঁ ভাই পেমেন্ট করে দাও", "Okay confirm it" })
    Check($"yes: {yes}", AgentVoiceIntent.Classify(yes) == AgentVoiceAnswer.Yes, AgentVoiceIntent.Classify(yes).ToString());
foreach (var no in new[] { "না", "না না", "বাতিল করো", "করো না", "দরকার নেই", "হ্যাঁ না থাক", "cancel", "কনফার্ম করো না", "ঠিক আছে বাতিল", "থামো", "don't confirm", "এখন না পরে করো" })
    Check($"no: {no}", AgentVoiceIntent.Classify(no) == AgentVoiceAnswer.No, AgentVoiceIntent.Classify(no).ToString());
foreach (var other in new[] { "", "আচ্ছা অক্টোবরের বেতন কত", "১৫০০৭ আইডির বকেয়া কত জানাও তো ভাই একটু", "কালকে", "মাসিক বেতন", "ঠিক আছে, মোট কত টাকা?",
    "হ্যাঁ তবে আগে নভেম্বর মাসের বেতন আর পরীক্ষার ফি যোগ করে নতুন করে হিসাব দেখাও" })
    Check($"unclear (never confirms): '{other}'", AgentVoiceIntent.Classify(other) == AgentVoiceAnswer.Unclear, AgentVoiceIntent.Classify(other).ToString());

// ---- wake name
Check("wake: name only", AgentVoiceIntent.AfterWakeName("সহকারী", null) == "");
Check("wake: name + request", AgentVoiceIntent.AfterWakeName("সহকারী, 15007 আইডির বকেয়া জানাও", "সহকারী") == "15007 আইডির বকেয়া জানাও",
    AgentVoiceIntent.AfterWakeName("সহকারী, 15007 আইডির বকেয়া জানাও", "সহকারী") ?? "null");
Check("wake: hey + custom name", AgentVoiceIntent.AfterWakeName("এই রিয়া বেতন কত", "রিয়া") == "বেতন কত", AgentVoiceIntent.AfterWakeName("এই রিয়া বেতন কত", "রিয়া") ?? "null");
Check("wake: no name -> ignored", AgentVoiceIntent.AfterWakeName("আজ আবহাওয়া ভালো", "সহকারী") is null);
const string Two = "শিক্ষালয় সহকারী";
void Wake(string heard, string? expect)
{
    var got = AgentVoiceIntent.AfterWakeName(heard, Two);
    Check($"wake2: '{heard}' -> '{expect ?? "null"}'", got == expect, got ?? "null");
}
Wake("শিক্ষালয় সহকারী", "");
Wake("শিক্ষালয় সহকারী ১৫০০৭ আইডির বকেয়া জানাও", "১৫০০৭ আইডির বকেয়া জানাও");
Wake("শিক্ষাল\u09AF\u09BC সহকারী", "");                 // nukta written as two code points
Wake("শিক্ষালয সহকারি", "");                              // engine spelling without nukta / short i
Wake("শিক্ষা\u200cলয় সহকারী বলো", "বলো");                 // zero-width non-joiner inside
Wake("সহকারী", "");                                        // one distinctive word of the name
Wake("এই সহকারী, বেতন কত?", "বেতন কত");
Wake("shikkhaloy assistant", "");
Wake("শিখালয় সহকারী", "");
Wake("আজকের শিক্ষক মিটিং কখন", null);
Wake("সহকর্মী এসেছে", null);

// ---- spoken text: markdown out, sentences, limit
var spoken = AgentVoiceIntent.SpeechText("**রহিম** (ID 15007)\n- মাসিক বেতন: 1500 টাকা\n- [রসিদ](/accounts/receipt/12)\n| a | b |\n|---|---|");
Check("speech: no markdown", !spoken.Contains("**") && !spoken.Contains("](") && !spoken.Contains("---"), spoken);
Check("speech: lines become sentences", spoken.Contains("রহিম (ID 15007)।"), spoken);
var longText = string.Join(" ", Enumerable.Repeat("এটি একটি বাক্য।", 200));
Check("speech: capped", AgentVoiceIntent.SpeechText(longText, 300).Length < 340);
Check("greeting text", AgentVoiceIntent.Greeting.StartsWith("জি স্যার"));

// ---- server speech-to-text is off unless configured (never calls out)
var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["FaceVoice:ElevenLabs:ApiKey"] = "el-test-KEY-0123456789abcdef" }).Build();
var voice = new FaceVoiceService(cfg, new NoHttp(), Path.GetTempPath());
var stt = new ElevenScribeSpeechToText(cfg, voice, new NoHttp(), new NoCredits(), NullLogger<ElevenScribeSpeechToText>.Instance);
Check("stt: off by default", !stt.IsEnabled);
var r = await stt.TranscribeAsync(new SessionSnapshot(), new AgentTranscribeRequest { AudioBase64 = Convert.ToBase64String(new byte[5000]) }, CancellationToken.None);
Check("stt: off -> ai.stt.off", r.Error == "ai.stt.off", r.Error ?? "");

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

sealed class NoHttp : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => throw new InvalidOperationException("no network in checks");
}

sealed class NoCredits : IFaceVoiceCredits
{
    public Task<FaceVoiceCreditState> StateAsync(int schoolId, CancellationToken ct) => Task.FromResult(FaceVoiceCreditState.NotReady);
    public Task<FaceVoiceChargeResult> ChargeAsync(int schoolId, int chars, decimal creditsPer1000, string source, string cacheKey, string requestId, CancellationToken ct) =>
        throw new InvalidOperationException("must not charge");
}
