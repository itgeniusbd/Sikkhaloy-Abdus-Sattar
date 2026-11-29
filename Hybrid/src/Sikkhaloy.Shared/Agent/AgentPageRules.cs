using System.Text.RegularExpressions;
using Sikkhaloy.Shared.Text;

namespace Sikkhaloy.Shared.Agent;

/// <summary>
/// Safety classes of page buttons for the generic page driver, by their visible label (English / Bengali / Banglish).
/// Used by the app before pressing a button and by the SyncApi when it validates the assistant's steps.
/// Danger (delete / remove / reset / block ...) needs an explicit red confirm; Write (save / submit / send / pay ...)
/// asks "সাবমিট করবো?"; Read (search / show / print / tabs ...) runs at once. Unknown buttons are treated as Write.
/// </summary>
public static partial class AgentPageRules
{
    [GeneratedRegex(@"\b(delete|remove|reset|erase|clear\s*all|block|deactivate|de-activate|reject|cancel\s*(receipt|payment|invoice)|drop|truncate)\b|মুছ|ডিলিট|রিমুভ|বাতিল|ব্লক|নিষ্ক্রিয়|নিষ্ক্রিয়|রিসেট|বাদ\s*দিন|muche|delet", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DangerRx();

    [GeneratedRegex(@"\b(save|submit|update|send|pay|payment|collect|confirm|publish|post|add|create|insert|assign|approve|activate|generate|upload|import|recharge|buy|purchase|sell|sale|transfer|promote|admit|signup|sign\s*up|register|apply|change|edit|set|lock|unlock|process|issue|deposit|withdraw|restore|sync|mark)\b|সংরক্ষণ|সেভ|সাবমিট|জমা|পাঠান|পাঠাও|পাঠিয়ে|পেমেন্ট|পরিশোধ|আদায়|আদায়|আপডেট|প্রকাশ|যোগ|তৈরি|নিশ্চিত|অনুমোদন|রিচার্জ|কিনুন|বিক্রি|ভর্তি|পরিবর্তন|বদল|লক|ইস্যু|কালেক্ট", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WriteRx();

    [GeneratedRegex(@"\b(print|preview|pdf)\b|প্রিন্ট|ছাপ|প্রিভিউ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PrintRx();

    [GeneratedRegex(@"\b(search|find|show|view|load|filter|go|next|previous|prev|back|refresh|reload|open|close|details?|report|expand|collapse|more|less|all|today|month|year|tab|select\s*all|clear|export|excel|csv|download|copy|sort)\b|খুঁজ|খুজ|দেখ|লোড|ফিল্টার|পরের|আগের|রিফ্রেশ|বিস্তারিত|রিপোর্ট|সব|আজ|মাস|বছর|এক্সেল|ডাউনলোড|বন্ধ|খুলুন", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReadRx();

    [GeneratedRegex(@"^\s*(submit|go|ok|apply|load|show|search|find|সাবমিট|ঠিক\s*আছে|দেখুন|দেখাও|খুঁজুন|খুজুন|লোড)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FilterLoadRx();

    public static bool IsDanger(string? label) => !string.IsNullOrWhiteSpace(label) && DangerRx().IsMatch(label);
    public static bool IsPrint(string? label) => !string.IsNullOrWhiteSpace(label) && PrintRx().IsMatch(label) && !IsDanger(label);

    /// <summary>Saves / sends / pays (or unknown): ask before pressing. Danger counts as write too.</summary>
    public static bool IsWrite(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
            return true; // icon-only / unknown button: ask
        if (IsDanger(label) || WriteRx().IsMatch(label))
            return true;
        return !(IsPrint(label) || ReadRx().IsMatch(label));
    }

    /// <summary>Fills the safety flags of a scanned control (buttons and tabs only; inputs never submit by themselves).</summary>
    public static void Classify(AgentPageControl c)
    {
        if (c.Kind is not ("button" or "tab"))
        {
            c.Write = c.Danger = c.Print = false;
            return;
        }
        if (c.Kind == "tab")
        {
            c.Danger = IsDanger(c.Label);
            c.Write = c.Danger;
            c.Print = false;
            return;
        }
        c.Danger = IsDanger(c.Label);
        c.Print = IsPrint(c.Label);
        // report pages: "Submit" / "Go" in the filter bar only loads the report
        c.Write = IsWrite(c.Label) && !(c.Filter && !c.Danger && FilterLoadRx().IsMatch(c.Label ?? ""));
    }

    /// <summary>Best option text for a wanted value (exact, then contains, then fuzzy). -1 when nothing is close.</summary>
    public static int MatchOption(IReadOnlyList<string> options, string? wanted)
    {
        var w = FuzzyText.Fold(wanted).Trim();
        if (w.Length == 0 || options.Count == 0)
            return -1;
        for (var i = 0; i < options.Count; i++)
        {
            if (FuzzyText.Fold(options[i]).Trim() == w)
                return i;
        }
        var wt = FuzzyText.Tokens(w);
        var best = -1;
        double bestScore = 0, second = 0;
        for (var i = 0; i < options.Count; i++)
        {
            var o = FuzzyText.Fold(options[i]).Trim();
            if (o.Length == 0)
                continue;
            double sc;
            if (o.Contains(w, StringComparison.Ordinal) || (w.Length >= 3 && w.Contains(o, StringComparison.Ordinal)))
                sc = 0.9 - Math.Abs(o.Length - w.Length) / (double)Math.Max(o.Length, w.Length) * 0.2;
            else
                sc = FuzzyText.PhraseScore(wt, FuzzyText.Tokens(o));
            if (sc > bestScore)
            {
                second = bestScore;
                bestScore = sc;
                best = i;
            }
            else if (sc > second)
            {
                second = sc;
            }
        }
        return bestScore >= 0.62 && bestScore - second >= 0.04 ? best : -1;
    }
}
