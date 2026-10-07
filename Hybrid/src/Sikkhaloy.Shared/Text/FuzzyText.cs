using System.Globalization;
using System.Text;

namespace Sikkhaloy.Shared.Text;

/// <summary>
/// Small, dependency-free helpers for tolerant matching of Bengali / English / "Banglish" text (page names, option
/// texts): folding (case, Bengali digits, NFC), word tokens, edit distance, and a rough Bengali-to-Latin
/// transliteration plus a consonant "skeleton" so that "ইনকাম এক্সপেন্স নেট", "income expense net" and "incom expens"
/// compare as close. Shared by the SyncApi agent (NameMatch) and the app's page catalog / page driver.
/// </summary>
public static class FuzzyText
{
    /// <summary>Lower case, ASCII digits, NFC.</summary>
    public static string Fold(string? s)
    {
        if (string.IsNullOrEmpty(s))
            return "";
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
            sb.Append(ch is >= '\u09E6' and <= '\u09EF' ? (char)('0' + (ch - '\u09E6')) : ch);
        return sb.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
    }

    public static bool IsWordChar(char ch)
    {
        if (char.IsLetterOrDigit(ch))
            return true;
        var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
        return cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
    }

    /// <summary>Folded word tokens (letters, digits and Bengali vowel signs; everything else separates).</summary>
    public static List<string> Tokens(string? s)
    {
        var t = Fold(s);
        var list = new List<string>();
        var sb = new StringBuilder();
        foreach (var ch in t)
        {
            if (IsWordChar(ch))
            {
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

    /// <summary>1 = identical, 0 = nothing in common (edit distance relative to the longer string).</summary>
    public static double Similarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0)
            return 0;
        return 1.0 - (double)Distance(a, b) / Math.Max(a.Length, b.Length);
    }

    public static bool HasBengali(string? s) => !string.IsNullOrEmpty(s) && s.Any(ch => ch is >= '\u0980' and <= '\u09FF');

    private static readonly Dictionary<char, string> Consonants = new()
    {
        ['ক'] = "k", ['খ'] = "kh", ['গ'] = "g", ['ঘ'] = "gh", ['ঙ'] = "ng", ['চ'] = "ch", ['ছ'] = "chh", ['জ'] = "j",
        ['ঝ'] = "jh", ['ঞ'] = "n", ['ট'] = "t", ['ঠ'] = "th", ['ড'] = "d", ['ঢ'] = "dh", ['ণ'] = "n", ['ত'] = "t",
        ['থ'] = "th", ['দ'] = "d", ['ধ'] = "dh", ['ন'] = "n", ['প'] = "p", ['ফ'] = "f", ['ব'] = "b", ['ভ'] = "bh",
        ['ম'] = "m", ['য'] = "j", ['র'] = "r", ['ল'] = "l", ['শ'] = "sh", ['ষ'] = "sh", ['স'] = "s", ['হ'] = "h",
        ['\u09CE'] = "t", ['\u0982'] = "ng", ['\u0983'] = "h" // ড় ঢ় য় are decomposed (NFD) and read via the nukta
    };

    private static readonly Dictionary<char, string> Vowels = new()
    {
        ['অ'] = "o", ['আ'] = "a", ['ই'] = "i", ['ঈ'] = "i", ['উ'] = "u", ['ঊ'] = "u", ['ঋ'] = "ri", ['এ'] = "e",
        ['ঐ'] = "oi", ['ও'] = "o", ['ঔ'] = "ou",
        ['া'] = "a", ['ি'] = "i", ['ী'] = "i", ['ু'] = "u", ['ূ'] = "u", ['ৃ'] = "ri", ['ে'] = "e", ['ৈ'] = "oi",
        ['ো'] = "o", ['ৌ'] = "ou"
    };

    /// <summary>Rough Bengali -> Latin (no inherent vowel), e.g. "ইনকাম" -> "inkam", "এক্সপেন্স" -> "ekspens".</summary>
    public static string ToLatin(string? s)
    {
        var t = Fold(s).Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(t.Length + 8);
        for (var i = 0; i < t.Length; i++)
        {
            var ch = t[i];
            var nukta = i + 1 < t.Length && t[i + 1] == '\u09BC';
            if (nukta)
            {
                sb.Append(ch switch { 'য' => "y", 'ড' => "r", 'ঢ' => "rh", _ => Consonants.GetValueOrDefault(ch, "") });
                i++;
                continue;
            }
            if (ch == 'য' && i > 0 && t[i - 1] == '\u09CD') { sb.Append('y'); continue; } // ya-phala (ব্যয়): not a "j"
            if (Consonants.TryGetValue(ch, out var c)) { sb.Append(c); continue; }
            if (Vowels.TryGetValue(ch, out var v)) { sb.Append(v); continue; }
            if (ch is '\u09CD' or '\u0981' or '\u09BC') continue; // virama, chandrabindu, stray nukta
            if (ch < 128) sb.Append(ch);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Consonant skeleton of a (transliterated) word: c/q -> k, x -> ks, z -> j, v/w -> b, ph -> f, vowels dropped after
    /// the first letter, doubled letters collapsed. "income" / "ইনকাম" -> "inkm", "expense" / "এক্সপেন্স" -> "ekspns".
    /// </summary>
    public static string Skeleton(string? token)
    {
        var w = HasBengali(token) ? ToLatin(token) : Fold(token);
        var sb = new StringBuilder(w.Length);
        for (var i = 0; i < w.Length; i++)
        {
            var ch = w[i];
            if (!char.IsAsciiLetterOrDigit(ch))
                continue;
            string piece = ch switch
            {
                'c' when i + 1 < w.Length && w[i + 1] == 'h' => "ch",
                'c' or 'q' => "k",
                'x' => "ks",
                'z' => "j",
                'v' or 'w' => "b",
                'p' when i + 1 < w.Length && w[i + 1] == 'h' => "f",
                _ => ch.ToString()
            };
            if (piece == "ch" || (piece == "f" && ch == 'p'))
                i++;
            foreach (var p in piece)
            {
                var vowel = p is 'a' or 'e' or 'i' or 'o' or 'u' or 'y';
                if (vowel && sb.Length > 0)
                    continue;
                if (p == 'h' && sb.Length > 0 && "kgtdbjsc".Contains(sb[^1]))
                    continue; // aspiration: kh=k, th=t, bh=b ...
                if (sb.Length > 0 && sb[^1] == p)
                    continue;
                sb.Append(p);
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// How well one query word matches one name word (0..1): same word 1, same skeleton 0.9, prefix 0.85, else a close
    /// spelling (folded or skeleton edit distance).
    /// </summary>
    public static double WordScore(string q, string n)
    {
        if (q.Length == 0 || n.Length == 0)
            return 0;
        if (q == n)
            return 1;
        var qs = Skeleton(q);
        var ns = Skeleton(n);
        var qDigits = q.All(char.IsAsciiDigit);
        var nDigits = n.All(char.IsAsciiDigit);
        if (qDigits || nDigits)
            return 0; // numbers must agree exactly
        if (qs.Length >= 2 && qs == ns)
            return 0.9;
        if (q.Length >= 3 && n.StartsWith(q, StringComparison.Ordinal))
            return 0.85;
        if (n.Length >= 3 && q.Length - n.Length <= 3 && q.StartsWith(n, StringComparison.Ordinal))
            return 0.85; // suffixes: "রিপোর্টে" / "reports" ~ "রিপোর্ট" / "report"
        if (qs.Length >= 3 && ns.StartsWith(qs, StringComparison.Ordinal))
            return 0.8;
        var best = Math.Max(Similarity(q, n), Similarity(qs, ns) * 0.95);
        var min = Math.Max(q.Length, n.Length) <= 4 ? 0.8 : 0.7;
        return best >= min ? best * 0.85 : 0;
    }

    /// <summary>
    /// Score of a query (already tokenised, noise removed) against a name: mostly how much of the query is covered,
    /// a little how much of the name is covered (so "income report" prefers "Income Report" over "Income Expense Net").
    /// </summary>
    public static double PhraseScore(IReadOnlyList<string> query, IReadOnlyList<string> name)
    {
        if (query.Count == 0 || name.Count == 0)
            return 0;
        var used = new bool[name.Count];
        double sum = 0;
        foreach (var q in query)
        {
            double best = 0;
            var at = -1;
            for (var j = 0; j < name.Count; j++)
            {
                var sc = WordScore(q, name[j]);
                if (used[j]) sc *= 0.6;
                if (sc > best) { best = sc; at = j; }
            }
            if (at >= 0 && best > 0)
                used[at] = true;
            sum += best;
        }
        var queryCover = sum / query.Count;
        var nameCover = (double)used.Count(x => x) / name.Count;
        // joined spelling ("incomeexpense" / "আয়ব্যয়")
        var joined = Similarity(string.Concat(query.Select(Skeleton)), string.Concat(name.Select(Skeleton)));
        var score = 0.72 * queryCover + 0.28 * nameCover;
        return Math.Max(score, joined >= 0.85 ? joined * 0.95 : 0);
    }
}
