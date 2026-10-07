using System.Text.RegularExpressions;
using Sikkhaloy.Shared.Text;

namespace Sikkhaloy.Shared.Agent;

/// <summary>A page the user may open, with every name it can be called by (already tokenised).</summary>
public sealed class AgentPageItem
{
    public string Route { get; init; } = "";
    public string Title { get; init; } = "";
    public string TitleBn { get; init; } = "";
    public string Group { get; init; } = "";
    public string GroupBn { get; init; } = "";
    public List<List<string>> Names { get; } = [];
}

public sealed class AgentPageCandidate
{
    public AgentPageItem Page { get; init; } = new();
    public double Score { get; init; }
}

public sealed class AgentPageMatchResult
{
    /// <summary>Clear single winner: open it.</summary>
    public AgentPageItem? Best { get; set; }
    /// <summary>Several close pages: let the user pick.</summary>
    public List<AgentPageCandidate> Close { get; } = [];
    /// <summary>Nothing close: nearest pages to suggest.</summary>
    public List<AgentPageCandidate> Suggestions { get; } = [];
}

/// <summary>A locally recognised "open X page" command (no AI call needed).</summary>
public sealed class AgentOpenCommand
{
    public List<string> Query { get; init; } = [];
    public string? StudentId { get; init; }
    public string? ReceiptNo { get; init; }
    /// <summary>Explicit "open" verb or page word: when nothing matches, say so (free) instead of asking the AI.</summary>
    public bool Strict { get; init; }
}

/// <summary>
/// Tolerant page-name matching (English, Bengali, Banglish, typos, transliteration) and recognition of pure
/// "open X page" commands typed in the assistant, e.g. "income expense net page kholo", "আয়-ব্যয় পেজে যাও",
/// "open payment collection id 1161".
/// </summary>
public static partial class AgentPageMatcher
{
    private static readonly HashSet<string> OpenVerbs = Set(
        "open", "opn", "goto", "go", "navigate", "visit", "kholo", "khulo", "kholen", "khulun", "khol", "khule", "kholi",
        "ওপেন", "খোলো", "খুলো", "খোল", "খুলুন", "খোলেন", "খুলে", "খুলবে", "খুলতে", "খুলি", "চলো", "চল");
    /// <summary>"jao / নিয়ে যাও" only count as "open" together with a page word or a strong match.</summary>
    private static readonly HashSet<string> GoVerbs = Set("jao", "jan", "niye", "nie", "nia", "যাও", "যান", "যাই", "নিয়ে", "নিয়ে");
    /// <summary>"dekhao / show" are usually questions ("আজকের উপস্থিতি দেখাও"): an open command only with a page word.</summary>
    private static readonly HashSet<string> ShowVerbs = Set("dekhao", "dekhan", "দেখাও", "দেখান", "show");
    private static readonly HashSet<string> PageWords = Set(
        "page", "pages", "pej", "peij", "paje", "pez", "পেজ", "পেইজ", "পেজে", "পেজটা", "পেজটি", "পেজটাতে", "পেইজে", "পাতা", "পাতায়", "পাতায়",
        "screen", "স্ক্রিন", "menu", "মেনু", "option", "অপশন", "window", "উইন্ডো");
    private static readonly HashSet<string> Fillers = Set(
        "the", "to", "a", "an", "me", "my", "please", "plz", "pls", "ta", "ti", "te", "e", "er", "r", "ke", "koro", "kore", "kor",
        "korun", "dao", "din", "den", "diye", "amake", "amar", "ektu", "now", "ekhon", "in", "on", "into", "for", "of", "and", "this", "that",
        "একটু", "আমাকে", "আমার", "প্লিজ", "টা", "টি", "তে", "এ", "এর", "র", "কে", "করো", "কর", "করুন", "করে", "দাও", "দিন", "দেন", "দিয়ে", "দিয়ে",
        "এখন", "এই", "ওই", "ঐ", "সেই", "যে", "ও", "আর", "জন্য", "এটা", "ওটা", "the", "part", "section", "সেকশন");
    private static readonly HashSet<string> Connectors = Set("and", "then", "after", "তারপর", "এরপর", "এবং", "পরে", "তারপরে", "tarpor", "erpor", "abong");

    private static HashSet<string> Set(params string[] words) => new(words.Select(FuzzyText.Fold), StringComparer.Ordinal);

    [GeneratedRegex(@"(?:\bstudent\s*id\b|\bid\b|আইডি|আই\s*ডি)\s*(?:no\.?|নং|নম্বর|number|#)?\s*[:#\-]?\s*([0-9০-৯]{1,12})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IdRx();

    [GeneratedRegex(@"(?:money\s*receipt|\breceipt\b|\brosid\b|রসিদ|রশিদ|মানি\s*রিসিট|রিসিট)\s*(?:no\.?|নং|নম্বর|number|#)?\s*[:#\-]?\s*([0-9০-৯][0-9০-৯A-Za-z\-]{0,19})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReceiptRx();

    /// <summary>Tokens of a page name or query without fillers / page words / verbs.</summary>
    public static List<string> Clean(string? text) =>
        FuzzyText.Tokens(text).Where(t => !Fillers.Contains(t) && !PageWords.Contains(t) && !OpenVerbs.Contains(t) && !GoVerbs.Contains(t) && !ShowVerbs.Contains(t)).ToList();

    public static AgentPageItem Item(string route, string title, string titleBn, string group, string groupBn, string? aliases, IEnumerable<string>? moreTitles = null)
    {
        var item = new AgentPageItem { Route = route, Title = title, TitleBn = titleBn, Group = group, GroupBn = groupBn };
        void Add(string? name)
        {
            var toks = Clean(name);
            if (toks.Count > 0 && !item.Names.Any(n => n.SequenceEqual(toks)))
                item.Names.Add(toks);
        }
        Add(title);
        Add(titleBn);
        foreach (var t in moreTitles ?? [])
            Add(t);
        foreach (var a in (aliases ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            Add(a);
        // "<sub group> <title>" (e.g. "employee manual attendance", "session based paid report")
        var lastGroup = group.Split('›').Select(x => x.Trim()).LastOrDefault();
        if (!string.IsNullOrWhiteSpace(lastGroup))
            Add(lastGroup + " " + title);
        var lastGroupBn = groupBn.Split('›').Select(x => x.Trim()).LastOrDefault();
        if (!string.IsNullOrWhiteSpace(lastGroupBn) && titleBn.Length > 0)
            Add(lastGroupBn + " " + titleBn);
        Add(route.Replace('/', ' ').Replace('-', ' '));
        return item;
    }

    public static double Score(IReadOnlyList<string> query, AgentPageItem item)
    {
        double best = 0;
        foreach (var name in item.Names)
            best = Math.Max(best, FuzzyText.PhraseScore(query, name));
        return best;
    }

    public static AgentPageMatchResult Match(IReadOnlyList<string> query, IReadOnlyList<AgentPageItem> items)
    {
        var result = new AgentPageMatchResult();
        if (query.Count == 0 || items.Count == 0)
            return result;
        var scored = items.Select(i => new AgentPageCandidate { Page = i, Score = Score(query, i) })
            .OrderByDescending(c => c.Score).ThenBy(c => c.Page.Title.Length).ToList();
        var top = scored[0];
        var second = scored.Count > 1 ? scored[1].Score : 0;
        if ((top.Score >= 0.78 && top.Score - second >= 0.08) || (top.Score >= 0.97 && second < 0.97))
        {
            result.Best = top.Page;
            return result;
        }
        if (top.Score >= 0.55)
        {
            var floor = Math.Max(0.55, top.Score - 0.15);
            result.Close.AddRange(scored.Where(c => c.Score >= floor).Take(6));
            if (result.Close.Count == 1)
            {
                // a lone, fairly good hit: still let the user confirm by tapping it
                return result;
            }
            return result;
        }
        result.Suggestions.AddRange(scored.Where(c => c.Score > 0.2).Take(5));
        return result;
    }

    /// <summary>
    /// A pure "open X" command (verb or page word, a short page name, no follow-up such as "and select ..."), or null
    /// when the text needs the AI (questions, several steps, actions on a page).
    /// </summary>
    public static AgentOpenCommand? ParseOpen(string? text)
    {
        var raw = (text ?? "").Trim();
        if (raw.Length is 0 or > 160)
            return null;
        string? studentId = null, receipt = null;
        var rm = ReceiptRx().Match(raw);
        if (rm.Success)
        {
            receipt = FuzzyText.Fold(rm.Groups[1].Value).ToUpperInvariant();
            raw = raw.Remove(rm.Index, rm.Length) + " receipt";
        }
        var im = IdRx().Match(raw);
        if (im.Success)
        {
            studentId = FuzzyText.Fold(im.Groups[1].Value);
            raw = raw.Remove(im.Index, im.Length);
        }
        var all = FuzzyText.Tokens(raw);
        if (all.Count == 0)
            return null;
        if (all.Any(Connectors.Contains) || raw.Contains('?') || raw.Contains(',') || raw.Contains('।'))
            return null;
        var hasVerb = all.Any(OpenVerbs.Contains);
        var hasGo = all.Any(GoVerbs.Contains);
        var hasPage = all.Any(PageWords.Contains);
        var query = Clean(raw);
        if (query.Count is 0 or > 6)
            return null;
        var hasShow = all.Any(ShowVerbs.Contains);
        if (!(hasVerb || (hasPage && query.Count <= 5) || (hasGo && !hasShow && query.Count <= 4)))
            return null;
        // digits left in the name (dates, amounts, classes) mean a step on a page, not a page name
        if (query.Any(t => t.Any(char.IsAsciiDigit)))
            return null;
        return new AgentOpenCommand { Query = query, StudentId = studentId, ReceiptNo = receipt, Strict = hasVerb || hasPage };
    }
}
