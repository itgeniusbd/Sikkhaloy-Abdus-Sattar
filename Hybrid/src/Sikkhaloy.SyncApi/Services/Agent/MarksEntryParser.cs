using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>
/// Parses typed / pasted marks lists such as "1:45, 2:38, 3:ab", "1-45\n2-38" or "১ ৪৫ ২ ৩৮ ৩ অনুপস্থিত"
/// (Bengali or English digits). Absent markers: ab, a, abs, absent, x, অনু, অনুপস্থিত, অ.
/// </summary>
public static partial class MarksEntryParser
{
    public sealed record Entry(string Roll, double? Marks, bool Absent);

    public const int MaxEntries = 500;

    // roll, then ':' '=' '-' '>' '|' or whitespace, then marks or an absent marker. A roll is never preceded by a
    // letter, digit, '.' or '/' (so "45/50" never yields roll 50) and a value is never followed by a letter/digit.
    [GeneratedRegex(@"(?<![\p{L}\p{M}\d./])(?<roll>\d{1,6})\s*(?:[:=\-\u2013\u2014>\u2192|]+|\s)\s*(?<val>\d{1,3}(?:\.\d{1,2})?|absent|abs|ab|a|x|\u0985\u09A8\u09C1\u09AA\u09B8\u09CD\u09A5\u09BF\u09A4|\u0985\u09A8\u09C1|\u0985)(?![\p{L}\p{M}\d])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EntryRegex();

    public static List<Entry> Parse(string? text)
    {
        var list = new List<Entry>();
        if (string.IsNullOrWhiteSpace(text))
            return list;
        var normalized = BanglaText.NormalizeDigits(text).Replace('\u0964', '\n'); // Bengali danda as a separator
        foreach (Match m in EntryRegex().Matches(normalized))
        {
            var roll = m.Groups["roll"].Value;
            var val = m.Groups["val"].Value;
            if (double.TryParse(val, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var marks))
                list.Add(new Entry(roll, marks, false));
            else
                list.Add(new Entry(roll, null, true));
            if (list.Count >= MaxEntries)
                break;
        }
        return list;
    }

    /// <summary>One "roll:marks" (or "roll:ab") per line, the canonical form shown in the card editor.</summary>
    public static string Format(IEnumerable<Entry> entries)
    {
        var sb = new StringBuilder();
        foreach (var e in entries)
        {
            if (sb.Length > 0)
                sb.Append('\n');
            sb.Append(e.Roll).Append(':').Append(e.Absent ? "ab" : Num(e.Marks));
        }
        return sb.ToString();
    }

    public static string Num(double? v) => v is null ? "" : v.Value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Comparable roll key: digits only without leading zeros ("$05" -> "5"); otherwise trimmed lower text.</summary>
    public static string RollKey(string? roll)
    {
        var t = BanglaText.NormalizeDigits(roll ?? "").Trim();
        var digits = new string(t.Where(char.IsAsciiDigit).ToArray()).TrimStart('0');
        if (digits.Length > 0)
            return digits;
        return t.Any(char.IsAsciiDigit) ? "0" : t.ToLowerInvariant();
    }
}