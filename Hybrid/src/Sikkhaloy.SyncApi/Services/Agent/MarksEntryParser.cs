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

    /// <summary>One marks cell of a multi-column (sub-exam) row: a number, absent, or blank (= leave unchanged).</summary>
    public readonly record struct Cell(double? Marks, bool Absent, bool Blank);

    /// <summary>A multi-column row: roll plus one cell per column, or a Bengali error when the line was not understood.</summary>
    public sealed record MultiEntry(string Roll, List<Cell> Cells, string? Error, string? Raw = null);

    private static readonly HashSet<string> AbsentWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "ab", "a", "abs", "absent", "x", "\u0985", "\u0985\u09A8\u09C1", "\u0985\u09A8\u09C1\u09AA\u09B8\u09CD\u09A5\u09BF\u09A4"
    };

    private static readonly HashSet<string> BlankWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "_", "?", "blank", "skip", "\u09AB\u09BE\u0981\u0995\u09BE" // ফাঁকা
    };

    [GeneratedRegex(@"^\d{1,6}$")]
    private static partial Regex RollToken();

    [GeneratedRegex(@"^\d{1,3}(?:\.\d{1,2})?$")]
    private static partial Regex MarkToken();

    [GeneratedRegex(@"[:=|/\\\t\u2192>\-\u2013\u2014]")]
    private static partial Regex CellSeparators();

    [GeneratedRegex(@"[\n;\u0964,]")]
    private static partial Regex RecordSeparators();

    /// <summary>
    /// Parses marks for several sub-exam columns at once, one student per line (or per ';' / ','):
    /// "roll:m1/m2/m3" (also "roll m1 m2 m3", "roll-m1-m2"). "_" or "?" = blank (keep the old value), ab / অনুপস্থিত =
    /// absent; a single "ab" marks every column absent. A first line without a roll (e.g. "রোল:Sub/Obj") is returned
    /// as <paramref name="header"/> names. Several rows typed on one line ("1 46 25 2 70 30") are split by the column count.
    /// </summary>
    public static List<MultiEntry> ParseMulti(string? text, int columns, out List<string> header)
    {
        header = [];
        var list = new List<MultiEntry>();
        if (string.IsNullOrWhiteSpace(text) || columns < 1)
            return list;
        var normalized = BanglaText.NormalizeDigits(text).Replace("\r", "").Replace("\\n", "\n");
        foreach (var rawRecord in RecordSeparators().Split(normalized))
        {
            var record = rawRecord.Trim();
            if (record.Length == 0)
                continue;
            var tokens = CellSeparators().Replace(record, " ").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (tokens.Count == 0)
                continue;
            if (!RollToken().IsMatch(tokens[0].TrimStart('$')))
            {
                if (list.Count == 0 && header.Count == 0)
                {
                    var colon = record.IndexOf(':');
                    var names = colon >= 0 ? record[(colon + 1)..] : record;
                    header = (names.IndexOfAny(['/', '|']) >= 0 ? names.Split('/', '|') : names.Split(' ', '\t'))
                        .Select(x => x.Trim()).Where(x => x.Length > 0).Take(12).ToList();
                }
                continue;
            }
            tokens[0] = tokens[0].TrimStart('$');
            if (tokens.Count > columns + 1 && tokens.Count % (columns + 1) == 0
                && Enumerable.Range(0, tokens.Count / (columns + 1)).All(i => RollToken().IsMatch(tokens[i * (columns + 1)])))
            {
                for (var i = 0; i < tokens.Count; i += columns + 1)
                    list.Add(Row(tokens.GetRange(i, columns + 1), columns, null));
            }
            else
            {
                list.Add(Row(tokens, columns, record));
            }
            if (list.Count >= MaxEntries)
                break;
        }
        return list;
    }

    private static MultiEntry Row(List<string> tokens, int columns, string? raw)
    {
        var roll = tokens[0];
        var cells = new List<Cell>();
        string? error = null;
        foreach (var t in tokens.Skip(1))
        {
            if (MarkToken().IsMatch(t) && double.TryParse(t, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v))
                cells.Add(new Cell(v, false, false));
            else if (AbsentWords.Contains(t))
                cells.Add(new Cell(null, true, false));
            else if (BlankWords.Contains(t))
                cells.Add(new Cell(null, false, true));
            else
            {
                error ??= $"'{t}' বোঝা যায়নি";
                cells.Add(new Cell(null, false, true));
            }
        }
        if (error is null && cells.Count == 1 && cells[0].Absent && columns > 1)
            cells = Enumerable.Repeat(new Cell(null, true, false), columns).ToList();
        if (error is null && cells.Count != columns)
            error = $"{columns}টি কলামের নম্বর দরকার, পাওয়া গেছে {cells.Count}টি";
        while (cells.Count < columns)
            cells.Add(new Cell(null, false, true));
        if (cells.Count > columns)
            cells = cells.Take(columns).ToList();
        return new MultiEntry(roll, cells, error, error is null ? null : raw);
    }

    /// <summary>Canonical multi-column text: a "রোল:Sub/Obj" header line, then "roll:m1/m2" per line (_ = blank).</summary>
    public static string FormatMulti(IEnumerable<string> columnNames, IEnumerable<MultiEntry> entries)
    {
        var sb = new StringBuilder("\u09B0\u09CB\u09B2:").Append(string.Join("/", columnNames.Select(n => n.Replace("/", " ").Replace(":", " "))));
        foreach (var e in entries)
        {
            sb.Append('\n');
            if (e.Error is not null && !string.IsNullOrWhiteSpace(e.Raw))
            {
                sb.Append(e.Raw.Trim()); // keep what the user typed so they can fix it in the editor
                continue;
            }
            sb.Append(e.Roll).Append(':');
            sb.Append(string.Join("/", e.Cells.Select(c => c.Blank ? "_" : c.Absent ? "ab" : Num(c.Marks))));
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