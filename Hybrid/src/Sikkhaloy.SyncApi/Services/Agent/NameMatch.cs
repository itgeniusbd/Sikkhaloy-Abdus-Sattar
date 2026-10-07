using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Sikkhaloy.Shared.Exam;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>
/// Tolerant name matching for exam / class / subject / section names typed by users or read from photos:
/// case, spacing and punctuation are ignored, Bengali and English digits and ordinals are unified ("চতুর্থ" = "Four" =
/// "4th" = "4"), common Bengali subject words map to English ("সাধারণ জ্ঞান" = "General Knowledge") and small spelling
/// mistakes are accepted ("GENARAL KNOWDEGE"). A match is only returned when it is unambiguous.
/// </summary>
internal static partial class NameMatch
{
    private static readonly Dictionary<string, string> Ordinals = Build(new()
    {
        ["1"] = ["first", "one", "প্রথম", "এক"],
        ["2"] = ["second", "two", "দ্বিতীয়", "দ্বিতীয়", "দুই"],
        ["3"] = ["third", "three", "তৃতীয়", "তৃতীয়", "তিন"],
        ["4"] = ["fourth", "four", "চতুর্থ", "চার"],
        ["5"] = ["fifth", "five", "পঞ্চম", "পাঁচ"],
        ["6"] = ["sixth", "six", "ষষ্ঠ", "ছয়", "ছয়"],
        ["7"] = ["seventh", "seven", "সপ্তম", "সাত"],
        ["8"] = ["eighth", "eight", "অষ্টম", "আট"],
        ["9"] = ["ninth", "nine", "নবম", "নয়", "নয়"],
        ["10"] = ["tenth", "ten", "দশম", "দশ"],
        ["11"] = ["eleventh", "eleven", "একাদশ"],
        ["12"] = ["twelfth", "twelve", "দ্বাদশ"]
    });

    /// <summary>Bengali (and English variant) words -> one English spelling, so both scripts compare equal.</summary>
    private static readonly Dictionary<string, string> Words = Build(new()
    {
        ["bangla"] = ["bangla", "bengali", "bangali", "বাংলা"],
        ["english"] = ["english", "eng", "ইংরেজি", "ইংরেজী", "ইংলিশ"],
        ["math"] = ["math", "maths", "mathematics", "mathematic", "গণিত", "গনিত", "অংক", "অঙ্ক"],
        ["general"] = ["general", "সাধারণ", "সাধারন"],
        ["knowledge"] = ["knowledge", "জ্ঞান"],
        ["generalknowledge"] = ["gk", "সাধারণজ্ঞান", "সাধারনজ্ঞান"],
        ["science"] = ["science", "বিজ্ঞান"],
        ["religion"] = ["religion", "religious", "ধর্ম"],
        ["islam"] = ["islam", "islamic", "ইসলাম", "ইসলামী", "ইসলামি"],
        ["education"] = ["education", "studies", "study", "শিক্ষা"],
        ["moral"] = ["moral", "নৈতিক"],
        ["hindu"] = ["hindu", "হিন্দু", "হিন্দুধর্ম"],
        ["christian"] = ["christian", "খ্রিস্ট", "খ্রিষ্ট", "খ্রিস্টধর্ম"],
        ["buddhist"] = ["buddhist", "buddha", "বৌদ্ধ", "বৌদ্ধধর্ম"],
        ["paper"] = ["paper", "পত্র"],
        ["arabic"] = ["arabic", "arbi", "আরবি", "আরবী"],
        ["quran"] = ["quran", "koran", "kuran", "কুরআন", "কোরআন", "কুরআনমজিদ"],
        ["hadith"] = ["hadith", "hadis", "হাদিস", "হাদীস"],
        ["fiqh"] = ["fiqh", "fiqah", "ফিকহ", "ফিকাহ"],
        ["aqaid"] = ["aqaid", "akaid", "আকাইদ"],
        ["tajweed"] = ["tajweed", "tajbid", "তাজবীদ", "তাজবিদ"],
        ["urdu"] = ["urdu", "উর্দু"],
        ["bangladesh"] = ["bangladesh", "বাংলাদেশ"],
        ["global"] = ["global", "বিশ্বপরিচয়", "বিশ্বপরিচয়"],
        ["information"] = ["information", "তথ্য"],
        ["communication"] = ["communication", "যোগাযোগ"],
        ["technology"] = ["technology", "প্রযুক্তি"],
        ["ict"] = ["ict"],
        ["physics"] = ["physics", "পদার্থ", "পদার্থবিজ্ঞান"],
        ["chemistry"] = ["chemistry", "রসায়ন", "রসায়ন"],
        ["biology"] = ["biology", "জীববিজ্ঞান"],
        ["higher"] = ["higher", "উচ্চতর"],
        ["accounting"] = ["accounting", "accounts", "হিসাববিজ্ঞান"],
        ["business"] = ["business", "ব্যবসায়", "ব্যবসায়"],
        ["agriculture"] = ["agriculture", "কৃষি"],
        ["physical"] = ["physical", "শারীরিক"],
        ["health"] = ["health", "স্বাস্থ্য"],
        ["arts"] = ["arts", "art", "চারু"],
        ["crafts"] = ["crafts", "craft", "কারুকলা", "কারু"],
        ["geography"] = ["geography", "ভূগোল"],
        ["history"] = ["history", "ইতিহাস"],
        ["economics"] = ["economics", "অর্থনীতি"],
        ["civics"] = ["civics", "পৌরনীতি"],
        ["environment"] = ["environment", "পরিবেশ"],
        ["drawing"] = ["drawing", "ড্রয়িং", "ড্রয়িং", "অঙ্কন"],
        ["semester"] = ["semester", "সেমিস্টার"],
        ["term"] = ["term", "টার্ম"],
        ["halfyearly"] = ["halfyearly", "অর্ধবার্ষিক"],
        ["yearly"] = ["yearly", "annual", "বার্ষিক"],
        ["final"] = ["final", "ফাইনাল"],
        ["test"] = ["test", "টেস্ট"],
        ["model"] = ["model", "মডেল"]
    });

    private static readonly HashSet<string> Noise = new(new[]
    {
        "class", "subject", "exam", "examination", "section", "and", "of", "the", "marks", "mark",
        "শ্রেণি", "শ্রেণী", "বিষয়", "বিষয়", "পরীক্ষা", "শাখা", "ও", "এবং", "নম্বর"
    }.Select(Fold), StringComparer.Ordinal);

    [GeneratedRegex(@"^(\d{1,2})(st|nd|rd|th|ম|য়|য়|র্থ|ষ্ঠ|তম)$")]
    private static partial Regex OrdinalSuffix();

    private static Dictionary<string, string> Build(Dictionary<string, string[]> groups)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (canon, aliases) in groups)
        {
            foreach (var a in aliases)
                map.TryAdd(Fold(a), canon);
        }
        return map;
    }

    /// <summary>Lower case, ASCII digits, NFC (so "য়" typed either way compares equal).</summary>
    internal static string Fold(string? s) =>
        BanglaText.NormalizeDigits(s ?? "").Normalize(NormalizationForm.FormC).ToLowerInvariant();

    private static bool IsWordChar(char ch)
    {
        if (char.IsLetterOrDigit(ch))
            return true;
        var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
        return cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
    }

    internal static List<string> Tokens(string? s)
    {
        var t = Fold(s);
        var list = new List<string>();
        var sb = new StringBuilder();
        foreach (var ch in t)
        {
            if (IsWordChar(ch))
            {
                // split "4th" style runs from Bengali text and letters from digits only where a script changes
                sb.Append(ch);
                continue;
            }
            if (sb.Length > 0)
            {
                list.Add(sb.ToString());
                sb.Clear();
            }
        }
        if (sb.Length > 0)
            list.Add(sb.ToString());
        return list;
    }

    private static string MapToken(string token)
    {
        var m = OrdinalSuffix().Match(token);
        if (m.Success)
            return m.Groups[1].Value.TrimStart('0') is { Length: > 0 } d ? d : "0";
        if (token.All(char.IsAsciiDigit))
            return token.TrimStart('0') is { Length: > 0 } n ? n : "0";
        if (Ordinals.TryGetValue(token, out var o))
            return o;
        if (Words.TryGetValue(token, out var w))
            return w;
        return token;
    }

    /// <summary>Comparable key: mapped tokens without noise words, joined without spaces.</summary>
    public static string Key(string? s)
    {
        var sb = new StringBuilder();
        foreach (var token in Tokens(s))
        {
            if (Noise.Contains(token))
                continue;
            sb.Append(MapToken(token));
        }
        return sb.ToString();
    }

    private static string Digits(string s) => new(s.Where(char.IsAsciiDigit).ToArray());

    public static int Distance(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
            prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    /// <summary>1 = identical, 0 = nothing in common (edit distance relative to the longer key).</summary>
    public static double Similarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0)
            return 0;
        return 1.0 - (double)Distance(a, b) / Math.Max(a.Length, b.Length);
    }

    /// <summary>
    /// The single option that matches <paramref name="text"/>: exact key, then containment, then same digits, then a
    /// close spelling. <paramref name="digitsMustAgree"/> (subjects) keeps "Bangla 1st Paper" from matching "2nd Paper".
    /// </summary>
    public static ExamOptionDto? Find(string? text, IReadOnlyList<ExamOptionDto> options, bool digitsMustAgree = false)
    {
        var n = Key(text);
        if (n.Length == 0 || options.Count == 0)
            return null;
        var keyed = options.Select(o => (Option: o, Key: Key(o.Name))).Where(x => x.Key.Length > 0).ToList();
        var nd = Digits(n);
        if (digitsMustAgree && nd.Length > 0)
            keyed = keyed.Where(x => Digits(x.Key) is var od && (od.Length == 0 || od == nd)).ToList();

        var exact = keyed.Where(x => x.Key == n).ToList();
        if (exact.Count == 1)
            return exact[0].Option;
        if (exact.Count > 1)
            return null;
        var contains = keyed.Where(x => x.Key.Contains(n, StringComparison.Ordinal) || n.Contains(x.Key, StringComparison.Ordinal)).ToList();
        if (contains.Count == 1)
            return contains[0].Option;
        if (contains.Count > 1)
        {
            // "1st semester 2025" contains both "1st semester" and "semester": take the clearly longest overlap
            var best = contains.OrderByDescending(x => Math.Min(x.Key.Length, n.Length)).ToList();
            if (Math.Min(best[0].Key.Length, n.Length) > Math.Min(best[1].Key.Length, n.Length))
                return best[0].Option;
        }
        if (!digitsMustAgree && nd.Length > 0)
        {
            var byDigits = keyed.Where(x => Digits(x.Key) == nd).ToList();
            if (byDigits.Count == 1)
                return byDigits[0].Option;
        }
        var scored = keyed.Select(x => (x.Option, Score: Similarity(n, x.Key))).OrderByDescending(x => x.Score).ToList();
        if (scored.Count == 0)
            return null;
        var min = Math.Max(n.Length, scored[0].Option.Name.Length) <= 5 ? 0.8 : 0.72;
        if (scored[0].Score >= min && (scored.Count == 1 || scored[0].Score - scored[1].Score >= 0.1))
            return scored[0].Option;
        return null;
    }

    /// <summary>Closest options (for a specific question when nothing matched).</summary>
    public static List<ExamOptionDto> Suggest(string? text, IReadOnlyList<ExamOptionDto> options, int take = 6)
    {
        if (options.Count <= take)
            return options.ToList();
        var n = Key(text);
        if (n.Length == 0)
            return options.Take(take).ToList();
        return options.OrderByDescending(o => Similarity(n, Key(o.Name))).Take(take).ToList();
    }
}

/// <summary>
/// Maps marks-column headers (typed, or read from a photo of the "Marks Collect Paper", which prints sub-exams in
/// Bengali such as "নম্বর (সাবজেক্টিভ)") to the subject's sub-exams in the DB, generically for any number of sub-exams
/// (Subjective / Objective / Practical / CQ / MCQ / Oral / CT ...).
/// </summary>
internal static class SubExamMatcher
{
    private static readonly (string Group, string[] Aliases)[] Groups =
    [
        ("subjective", ["sub", "subj", "subjective", "সাবজেক্টিভ", "সাবজেকটিভ", "সাবজেক্টীভ", "সাবজেকটিভ", "cq", "সৃজনশীল", "srijonshil", "creative",
            "written", "writing", "লিখিত", "রচনামূলক", "theory", "theoretical", "তত্ত্বীয়", "তাত্ত্বিক", "descriptive"]),
        ("objective", ["obj", "objective", "অবজেক্টিভ", "অবজেকটিভ", "অবজেক্টীভ", "mcq", "এমসিকিউ", "বহুনির্বাচনী", "নৈর্ব্যক্তিক", "multiplechoice"]),
        ("practical", ["prac", "pract", "practical", "practicals", "প্র্যাক্টিক্যাল", "প্রাকটিক্যাল", "প্রাক্টিক্যাল", "প্র্যাকটিক্যাল", "প্রাকটিকাল",
            "প্রেকটিক্যাল", "প্রাক্টিকাল", "ব্যবহারিক", "lab", "practicum"]),
        ("oral", ["oral", "viva", "vivavoce", "মৌখিক", "ভাইভা"]),
        ("classtest", ["ct", "classtest", "ক্লাসটেস্ট", "শ্রেণিপরীক্ষা", "শ্রেণীপরীক্ষা"]),
        ("assignment", ["assignment", "এসাইনমেন্ট", "অ্যাসাইনমেন্ট", "এ্যাসাইনমেন্ট"]),
        ("attendance", ["attendance", "উপস্থিতি"])
    ];

    private static readonly HashSet<string> HeaderNoise = new(new[]
    {
        "marks", "mark", "number", "no", "obtained", "নম্বর", "নং", "প্রাপ্ত", "মার্কস", "মার্ক"
    }.Select(NameMatch.Fold), StringComparer.Ordinal);

    private static readonly string[] IgnoredHeaders =
    [
        "total", "grandtotal", "মোট", "সর্বমোট", "grade", "গ্রেড", "gpa", "point", "পয়েন্ট", "signature", "স্বাক্ষর", "code", "কোড",
        "roll", "রোল", "id", "আইডি", "name", "নাম", "father", "পিতা", "remarks", "মন্তব্য"
    ];

    private static readonly (string Group, string Key)[] AliasKeys =
        Groups.SelectMany(g => g.Aliases.Select(a => (g.Group, Key: Key(a)))).Where(x => x.Key.Length > 0).Distinct().ToArray();

    public static string Key(string? header)
    {
        var sb = new StringBuilder();
        foreach (var t in NameMatch.Tokens(header))
        {
            if (!HeaderNoise.Contains(t))
                sb.Append(t);
        }
        return sb.ToString();
    }

    /// <summary>Columns such as Total, Grade, Signature, Roll that never hold sub-exam marks.</summary>
    public static bool IsIgnored(string? header)
    {
        var k = Key(header);
        if (k.Length == 0)
            return false;
        return IgnoredHeaders.Any(i => k == NameMatch.Fold(i) || k.StartsWith(NameMatch.Fold(i), StringComparison.Ordinal) && GroupOf(header) is null);
    }

    /// <summary>Alias group of a header / sub-exam name (subjective, objective, practical, ...), or null.</summary>
    public static string? GroupOf(string? text)
    {
        var k = Key(text);
        if (k.Length == 0)
            return null;
        var tokens = NameMatch.Tokens(text).Where(t => !HeaderNoise.Contains(t)).ToHashSet(StringComparer.Ordinal);
        string? best = null;
        double bestScore = 0;
        var bestLen = 0;
        foreach (var (group, a) in AliasKeys)
        {
            double score = 0;
            if (k == a)
                score = 1.0;
            else if (tokens.Contains(a))
                score = 0.95; // "Sub (CQ)", "Practical marks"
            else if (a.Length >= 4 && k.Contains(a, StringComparison.Ordinal))
                score = 0.9;
            else if (a.Length >= 5 && NameMatch.Similarity(k, a) is var sim && sim >= 0.8)
                score = 0.9 * sim;
            if (score > bestScore || (score == bestScore && score > 0 && a.Length > bestLen))
            {
                best = group;
                bestScore = score;
                bestLen = a.Length;
            }
        }
        return bestScore >= 0.7 ? best : null;
    }

    private static double Score(string header, string? hint, string subName)
    {
        var hk = Key(header);
        var nk = Key(subName);
        if (nk.Length == 0)
            return 0;
        if (hk.Length > 0 && hk == nk)
            return 1.0;
        var gn = GroupOf(subName);
        var gh = GroupOf(header);
        if (gh is not null && gh == gn)
            return 0.9;
        if (!string.IsNullOrWhiteSpace(hint) && Key(hint) == nk)
            return 0.85;
        if (hk.Length >= 3 && nk.Length >= 3 && (hk.Contains(nk, StringComparison.Ordinal) || nk.Contains(hk, StringComparison.Ordinal)))
            return 0.8;
        if (hk.Length >= 3 && NameMatch.Similarity(hk, nk) >= 0.8)
            return 0.75;
        if (gh is null && !string.IsNullOrWhiteSpace(hint) && GroupOf(hint) is { } ghint && ghint == gn)
            return 0.7;
        return 0;
    }

    public sealed class Mapping
    {
        /// <summary>(column index, sub-exam) in column order.</summary>
        public List<(int Col, ExamOptionDto Sub, bool Guessed)> Assigned { get; } = [];
        public List<int> Unmapped { get; } = [];
        public List<ExamOptionDto> Unused { get; } = [];
    }

    /// <summary>
    /// Assigns each column to at most one sub-exam (best score first, ties left unassigned as ambiguous). A single
    /// leftover column with a single leftover sub-exam is assigned by elimination (Guessed = true).
    /// </summary>
    public static Mapping Map(IReadOnlyList<(int Col, string Header, string? Hint)> columns, IReadOnlyList<ExamOptionDto> subs)
    {
        var result = new Mapping();
        subs = subs.GroupBy(x => x.Id).Select(g => g.First()).ToList();
        var pairs = new List<(int Col, ExamOptionDto Sub, double Score)>();
        foreach (var c in columns)
        {
            foreach (var s in subs)
            {
                var score = Score(c.Header, c.Hint, s.Name);
                if (score > 0)
                    pairs.Add((c.Col, s, score));
            }
        }
        var usedCols = new HashSet<int>();
        var usedSubs = new HashSet<int>();
        var blocked = new HashSet<int>();
        foreach (var p in pairs.OrderByDescending(x => x.Score))
        {
            if (usedCols.Contains(p.Col) || usedSubs.Contains(p.Sub.Id) || blocked.Contains(p.Col))
                continue;
            var tie = pairs.Any(q => q.Score == p.Score && q.Sub.Id != p.Sub.Id && q.Col == p.Col && !usedSubs.Contains(q.Sub.Id))
                      || pairs.Any(q => q.Score == p.Score && q.Col != p.Col && q.Sub.Id == p.Sub.Id && !usedCols.Contains(q.Col) && !blocked.Contains(q.Col));
            if (tie)
            {
                blocked.Add(p.Col);
                continue;
            }
            usedCols.Add(p.Col);
            usedSubs.Add(p.Sub.Id);
            result.Assigned.Add((p.Col, p.Sub, false));
        }
        result.Unmapped.AddRange(columns.Select(c => c.Col).Where(c => !usedCols.Contains(c)));
        result.Unused.AddRange(subs.Where(s => !usedSubs.Contains(s.Id)));
        if (result.Unmapped.Count == 1 && result.Unused.Count == 1 && (result.Assigned.Count > 0 || subs.Count == 1))
        {
            result.Assigned.Add((result.Unmapped[0], result.Unused[0], true));
            result.Unmapped.Clear();
            result.Unused.Clear();
        }
        result.Assigned.Sort((a, b) => a.Col.CompareTo(b.Col));
        return result;
    }
}
