using System.Text;
using System.Text.RegularExpressions;

namespace Sikkhaloy.Shared.Agent;

/// <summary>What a spoken answer to a pending confirm card means.</summary>
public enum AgentVoiceAnswer { Unclear, Yes, No }

/// <summary>
/// Conversation mode helpers (pure, no I/O): yes/no for a pending confirm card, the wake name, and the reply text as it should be spoken.
/// A spoken "yes" only ever maps to the SAME confirm action as the card's button; anything unclear never confirms.
/// </summary>
public static class AgentVoiceIntent
{
    public const string DefaultName = "সহকারী";
    public const string Greeting = "জি স্যার, বলুন, আমি কীভাবে সাহায্য করতে পারি?";

    // Spoken prompts are always Bangla (the speech is Bangla), whatever the UI language.
    public const string SayAskConfirm = "নিশ্চিত করবো? হ্যাঁ বা কনফার্ম বললে করবো, না বললে বাতিল।";
    public const string SayCancelled = "ঠিক আছে স্যার, বাতিল করা হলো।";
    public const string SayUnclear = "দুঃখিত, বুঝতে পারিনি। নিশ্চিত করতে হ্যাঁ বা কনফার্ম, বাতিল করতে না বলুন।";
    public const string SayUnclearCancelled = "বুঝতে পারিনি, তাই বাতিল করা হলো। আবার বলুন।";
    public const string SayCannot = "এটি এখন নিশ্চিত করা যাচ্ছে না। কার্ডটি দেখুন।";
    public const string SayDone = "কাজটি সম্পন্ন হয়েছে।";

    private static readonly string[] YesWords =
    [
        "হ্যাঁ", "হ্যা", "হা", "হাঁ", "হ্যাঁ্", "হুম", "জি", "জী", "জ্বি", "জ্বী", "ঠিক আছে", "ঠিকাছে", "ঠিক", "করো", "করুন", "কর", "করেন", "করে দাও", "করে দিন", "দাও", "দিন",
        "কনফার্ম", "কনফার্ম করো", "কনফার্ম করুন", "নিশ্চিত", "নিশ্চিত করো", "নিশ্চিত করুন", "সম্পন্ন করো", "সম্পন্ন করুন", "পেমেন্ট করো", "পেমেন্ট করুন",
        "জমা করো", "জমা দাও", "ওকে", "ওকেই", "অবশ্যই", "yes", "yeah", "ok", "okay", "confirm", "confirmed", "sure", "do it", "done"
    ];
    private static readonly string[] NoWords =
    [
        "না", "নাহ", "নাহ্", "নো", "বাতিল", "দরকার নেই", "লাগবে না", "থাক", "থামো", "থামুন", "রাখো", "পরে", "no", "cancel", "stop", "don't", "dont", "not"
    ];
    /// <summary>A question is a new request, never a yes ("ঠিক আছে, বেতন কত?").</summary>
    private static readonly string[] QuestionWords = ["কত", "কি", "কী", "কেন", "কোন", "কোথায়", "কবে", "কিভাবে", "কীভাবে", "what", "how", "why"];

    private static readonly Regex Punct = new(@"[\p{P}\p{S}]+", RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    /// <summary>Lower case, Bangla nukta letters in one form, zero-width joiners and punctuation out, single spaces.</summary>
    public static string Norm(string? text)
    {
        var t = (text ?? "").ToLowerInvariant()
            .Replace("\u09DF", "\u09AF\u09BC").Replace("\u09DC", "\u09A1\u09BC").Replace("\u09DD", "\u09A2\u09BC")
            .Replace("\u200c", "").Replace("\u200d", "").Replace("\u00a0", " ").Replace("\u09F7", " ");
        var hadQuestion = t.Contains('?');
        t = Spaces.Replace(Punct.Replace(t, " "), " ").Trim();
        return hadQuestion ? t + " ?" : t;
    }

    /// <summary>
    /// Yes = a short answer (up to 8 words) that contains a yes word/phrase and no negation and is not a question.
    /// Any negation wins ("না, করো না", "হ্যাঁ না থাক", "cancel"). Long sentences / questions are Unclear (a new request).
    /// </summary>
    public static AgentVoiceAnswer Classify(string? text)
    {
        var n = Norm(text);
        if (n.Length == 0)
            return AgentVoiceAnswer.Unclear;
        var words = n.Split(' ');
        foreach (var no in NoWords.Select(Norm))
            if (ContainsPhrase(n, no))
                return AgentVoiceAnswer.No;
        if (words.Length > 8 || n.EndsWith(" ?", StringComparison.Ordinal) || n == "?" || QuestionWords.Select(Norm).Any(q => ContainsPhrase(n, q)))
            return AgentVoiceAnswer.Unclear;
        return YesWords.Select(Norm).Any(y => ContainsPhrase(n, y)) ? AgentVoiceAnswer.Yes : AgentVoiceAnswer.Unclear;
    }

    private static bool ContainsPhrase(string n, string phrase) => phrase.Length > 0 && (" " + n + " ").Contains(" " + phrase + " ", StringComparison.Ordinal);

    /// <summary>How the speech engine may write common assistant names in Latin letters (Chrome sometimes does).</summary>
    private static readonly (string Bn, string[] Latin)[] Aliases =
    [
        ("সহকারী", ["sohokari", "shohokari", "sahakari", "assistant", "sohokary"]),
        ("শিক্ষালয়", ["shikkhaloy", "sikkhaloy", "shikkhalay", "sikkhalay", "shikhaloy", "sikhaloy", "shikkhalo"]),
    ];

    /// <summary>Plain-letter key for fuzzy compare: vowel signs / hasanta / nukta / chandrabindu out, so "শিক্ষালয়" ~ "শিক্ষালয" ~ "শিখালয়".</summary>
    private static string Key(string w)
    {
        var sb = new StringBuilder(w.Length);
        foreach (var c in w)
        {
            if (c is >= '\u09BC' and <= '\u09D7' || c is '\u0981' or '\u0982' or '\u0983')
                continue;                       // signs: nukta, vowel signs, hasanta, anusvara...
            sb.Append(c switch { 'ষ' or 'স' => 'শ', 'ণ' => 'ন', 'ঈ' => 'ই', 'ঊ' => 'উ', 'য' => 'জ', 'ঢ' => 'ড', 'খ' => 'ক', _ => c });
        }
        return sb.ToString();
    }

    internal static int Distance(string a, string b)
    {
        var d = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) d[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            var prev = d[0]; d[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var tmp = d[j];
                d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1));
                prev = tmp;
            }
        }
        return d[b.Length];
    }

    /// <summary>One heard word is (close to) one name word: same plain-letter key within a small edit distance, or a known Latin spelling.</summary>
    internal static bool WordMatches(string heard, string nameWord)
    {
        if (heard.Length == 0 || nameWord.Length == 0)
            return false;
        if (heard == nameWord)
            return true;
        foreach (var (bn, latin) in Aliases)
            if (Norm(bn) == nameWord && latin.Any(l => heard.StartsWith(l, StringComparison.Ordinal) || Distance(heard, l) <= 2))
                return true;
        var a = Key(heard);
        var b = Key(nameWord);
        if (b.Length < 2)
            return a == b;
        // both the plain letters and the full spelling must be close ("সহকারি" ~ "সহকারী", but not "সহকর্মী")
        var limit = b.Length >= 5 ? 2 : 1;
        return Distance(a, b) <= limit && Distance(heard, nameWord) <= limit + 1;
    }

    /// <summary>
    /// Wake-name mode: null when the name is not in the text; otherwise what was said after the name ("" = only the name was called).
    /// Fuzzy: any distinctive word of the name (3+ letters) heard close enough counts, so "শিক্ষালয় সহকারী" also wakes on "সহকারী" or "shikkhaloy".
    /// </summary>
    public static string? AfterWakeName(string? text, string? name)
    {
        var nameWords = Norm(string.IsNullOrWhiteSpace(name) ? DefaultName : name).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w != "?").ToList();
        var distinctive = nameWords.Where(w => w.Length >= 3).ToList();
        if (distinctive.Count == 0)
            distinctive = nameWords;
        var raw = (text ?? "").Trim();
        if (distinctive.Count == 0 || raw.Length == 0)
            return null;
        var heard = Norm(raw).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w != "?").ToList();
        var last = -1;
        for (var i = 0; i < heard.Count && i < 8; i++)        // the name is said at the start ("এই সহকারী ...")
            if (nameWords.Any(nw => WordMatches(heard[i], nw)) && (last >= 0 || distinctive.Any(dw => WordMatches(heard[i], dw))))
                last = i;
            else if (last >= 0)
                break;
        if (last < 0)
            return null;
        // the rest in the original spelling when the word count is the same
        var rawWords = Spaces.Split(raw).Where(w => Punct.Replace(w, "").Length > 0).ToList();
        var rest = rawWords.Count == heard.Count ? rawWords.Skip(last + 1) : heard.Skip(last + 1);
        return string.Join(' ', rest).Trim(' ', ',', '।', '!', '.', '?');
    }

    private static readonly Regex MdLink = new(@"\[([^\]]+)\]\([^)]+\)", RegexOptions.Compiled);
    private static readonly Regex MdMarks = new(@"(\*\*|__|`+|^#+\s*|^\s*[-*•]\s+|^\s*\d+[.)]\s+)", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex TableRule = new(@"^\s*\|?[\s:\-|]+\|?\s*$", RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>
    /// The reply as it should be spoken before the server's Bangla number reading (BanglaSpeech): markdown, links, table rules out;
    /// list items and lines become short sentences; at most <paramref name="maxChars"/> characters, cut at a sentence end.
    /// </summary>
    public static string SpeechText(string? reply, int maxChars = 700)
    {
        if (string.IsNullOrWhiteSpace(reply))
            return "";
        var t = MdLink.Replace(reply, "$1");
        t = TableRule.Replace(t, " ");
        t = MdMarks.Replace(t, "");
        t = t.Replace("|", ", ");
        var sb = new StringBuilder();
        foreach (var line in t.Split('\n'))
        {
            var l = line.Trim();
            if (l.Length == 0)
                continue;
            sb.Append(l);
            if (!"।.!?:".Contains(l[^1]))
                sb.Append('।');
            sb.Append(' ');
        }
        var s = Spaces.Replace(sb.ToString(), " ").Trim();
        if (s.Length <= maxChars)
            return s;
        var cut = s.LastIndexOfAny(['।', '.', '!', '?'], maxChars - 1);
        return (cut > maxChars / 3 ? s[..(cut + 1)] : s[..maxChars]).Trim() + " বাকিটা লেখায় দেখুন।";
    }
}
