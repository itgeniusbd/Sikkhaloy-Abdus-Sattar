namespace Sikkhaloy.Shared.Hifz;

/// <summary>
/// Quran line math: 30 para × 20 pages × 20 lines = 12,000 lines.
/// <see cref="FormatParaPageLine"/> omits zero parts (590 → "১ পারা ৯ পৃষ্ঠা ১০ লাইন", 380 → "১৯ পৃষ্ঠা").
/// </summary>
public static class HifzFormat
{
    public const int LinesPerPage = 20;
    public const int PagesPerPara = 20;
    public const int LinesPerPara = 400;
    public const int TotalParas = 30;
    public const int TotalLines = 12_000;

    public static int ToAbsolute(int para, int page, int line) =>
        (Math.Clamp(para, 1, TotalParas) - 1) * LinesPerPara
        + (Math.Clamp(page, 1, PagesPerPara) - 1) * LinesPerPage
        + Math.Clamp(line, 1, LinesPerPage);

    public static int SabakLines(int startPara, int startPage, int startLine, int endPara, int endPage, int endLine)
    {
        var lines = ToAbsolute(endPara, endPage, endLine) - ToAbsolute(startPara, startPage, startLine) + 1;
        return lines < 0 ? 0 : lines;
    }

    public static (int Para, int Page, int Line) FromAbsolute(int totalLines)
    {
        var n = Math.Max(0, totalLines);
        var para = Math.DivRem(n, LinesPerPara, out var rest);
        var page = Math.DivRem(rest, LinesPerPage, out var line);
        return (para, page, line);
    }

    /// <summary>Position of the last covered line: 5752 → (15, 8, 12).</summary>
    public static (int Para, int Page, int Line) CurrentCursor(int coveredLines)
    {
        if (coveredLines <= 0)
            return (0, 0, 0);
        if (coveredLines >= TotalLines)
            return (TotalParas, PagesPerPara, LinesPerPage);
        var (p, pg, ln) = FromAbsolute(coveredLines);
        if (ln > 0)
            return (p + 1, pg + 1, ln);
        if (pg > 0)
            return (p + 1, pg, LinesPerPage);
        return (p, PagesPerPara, LinesPerPage);
    }

    /// <summary>Where the next sabak should start (the line after the last covered line).</summary>
    public static (int Para, int Page, int Line) NextStart(int coveredLines)
    {
        if (coveredLines <= 0)
            return (1, 1, 1);
        if (coveredLines >= TotalLines)
            return (TotalParas, PagesPerPara, LinesPerPage);
        return CurrentCursor(coveredLines + 1);
    }

    public static (int Para, int Page, int Line) After(int para, int page, int line) =>
        NextStart(ToAbsolute(para, page, line));

    public static string ToBn(int n)
    {
        var s = Math.Abs(n).ToString();
        Span<char> buf = stackalloc char[s.Length + (n < 0 ? 1 : 0)];
        var i = 0;
        if (n < 0)
            buf[i++] = '-';
        foreach (var c in s)
            buf[i++] = (char)('\u09E6' + (c - '0'));
        return new string(buf);
    }

    public static string FormatLinesCount(int n, bool bangla = true)
    {
        if (!bangla)
            return n >= 1000 ? n.ToString("N0") : n.ToString();
        if (n < 1000)
            return ToBn(n);
        var rest = (n % 1000).ToString("D3");
        var bnRest = string.Create(3, rest, static (span, s) =>
        {
            for (var i = 0; i < 3; i++)
                span[i] = (char)('\u09E6' + (s[i] - '0'));
        });
        return ToBn(n / 1000) + "," + bnRest;
    }

    public static string FormatParaPageLine(int totalLines, bool bangla = true, string? zero = null)
    {
        zero ??= bangla ? "০ লাইন" : "0 lines";
        if (totalLines <= 0)
            return zero;
        var (para, page, line) = FromAbsolute(totalLines);
        var parts = new List<string>(3);
        if (para > 0)
            parts.Add(bangla ? $"{ToBn(para)} পারা" : $"{para} para");
        if (page > 0)
            parts.Add(bangla ? $"{ToBn(page)} পৃষ্ঠা" : $"{page} page");
        if (line > 0)
            parts.Add(bangla ? $"{ToBn(line)} লাইন" : $"{line} line");
        return parts.Count == 0 ? zero : string.Join(" ", parts);
    }

    public static string QualityLabel(string? quality, bool bangla = true) => quality switch
    {
        "Uttam" => bangla ? "উত্তম" : "Excellent",
        "Madhyam" => bangla ? "মধ্যম" : "Average",
        "Punorabritti" => bangla ? "পুনরাবৃত্তি" : "Repeat",
        _ => quality ?? ""
    };

    public static bool IsQuality(string? quality) =>
        quality is "Uttam" or "Madhyam" or "Punorabritti";
    public static readonly string[] NoSabakReasons = ["Deyni", "Nai", "ParaChole"];

    public static bool IsNoSabakReason(string? value) =>
        value is "Deyni" or "Nai" or "ParaChole";

    public static string NoSabakLabel(string? value, bool bangla) => value switch
    {
        "Deyni" => bangla ? "দেয়নি" : "Not given",
        "Nai" => bangla ? "নাই" : "None",
        "ParaChole" => bangla ? "ছবকের পারা চলে" : "The sabak para has moved",
        _ => bangla ? "সবক হয়নি" : "No sabak"
    };

}
