using System.Text.RegularExpressions;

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
    public static readonly string[] NoSabakReasons =
        ["Deyni", "Nai", "SabinaChilo", "ParaChole", "Chhuti", "Anuposthit"];

    public static bool IsNoSabakReason(string? value) =>
        value is "Deyni" or "Nai" or "SabinaChilo" or "ParaChole" or "Chhuti" or "Anuposthit";

    public static bool NeedsSkipReasonScript(string? value) =>
        value is "Chhuti" or "Anuposthit";

    public static string NoSabakLabel(string? value, bool bangla) => value switch
    {
        "Deyni" => bangla ? "দেয়নি" : "Not given",
        "Nai" => bangla ? "নাই" : "None",
        "SabinaChilo" => bangla ? "সবিনা ছিলো" : "There was sabina",
        "ParaChole" => bangla ? "ছবকের পারা চলে" : "The sabak para has moved",
        "Chhuti" => bangla ? "ছুটিতে" : "On leave",
        "Anuposthit" => bangla ? "অনুপস্থিত" : "Absent",
        _ => bangla ? "দেওয়া হয়নি" : "Not given"
    };

    public static string FormatRevisionAmount(double paras, string? reason, bool bangla)
    {
        if (IsNoSabakReason(reason))
            return NoSabakLabel(reason, bangla);
        if (paras <= 0)
            return "—";
        if (paras % 1 == 0)
            return bangla ? ToBn((int)paras) : paras.ToString("0");
        return bangla ? ToBn((int)paras) + ".৫" : paras.ToString("0.0");
    }

    public static string FormatParaList(IEnumerable<int>? paras, bool bangla)
    {
        var list = paras?.Where(p => p is >= 1 and <= TotalParas).Distinct().OrderBy(p => p).ToList() ?? [];
        if (list.Count == 0)
            return "—";
        var parts = new List<string>();
        for (var i = 0; i < list.Count; )
        {
            var a = list[i];
            var j = i;
            while (j + 1 < list.Count && list[j + 1] == list[j] + 1)
                j++;
            var b = list[j];
            if (bangla)
                parts.Add(a == b ? ToBn(a) : $"{ToBn(a)}–{ToBn(b)}");
            else
                parts.Add(a == b ? a.ToString() : $"{a}–{b}");
            i = j + 1;
        }
        return (bangla ? "পারা " : "Para ") + string.Join(", ", parts);
    }

    private static readonly string[] MonthsBn =
    [
        "", "জানুয়ারি", "ফেব্রুয়ারি", "মার্চ", "এপ্রিল", "মে", "জুন",
        "জুলাই", "আগস্ট", "সেপ্টেম্বর", "অক্টোবর", "নভেম্বর", "ডিসেম্বর"
    ];

    public static string MonthName(int month, bool bangla) =>
        month is >= 1 and <= 12
            ? (bangla ? MonthsBn[month] : new DateTime(2000, month, 1).ToString("MMMM"))
            : "";

    public static string FormatDay(DateTime day, bool bangla)
    {
        day = day.Date;
        return bangla
            ? $"{ToBn(day.Day)} {MonthName(day.Month, true)} {ToBn(day.Year)}"
            : day.ToString("d MMM yyyy");
    }

    public static string FormatDayRange(DateTime from, DateTime to, bool bangla)
    {
        from = from.Date;
        to = to.Date;
        if (to < from)
            (from, to) = (to, from);
        if (from == to)
            return FormatDay(from, bangla);
        if (from.Year == to.Year && from.Month == to.Month)
            return bangla
                ? $"{ToBn(from.Day)}–{ToBn(to.Day)} {MonthName(from.Month, true)} {ToBn(from.Year)}"
                : $"{from:d}–{to:d MMM yyyy}";
        if (from.Year == to.Year)
            return bangla
                ? $"{ToBn(from.Day)} {MonthName(from.Month, true)} – {ToBn(to.Day)} {MonthName(to.Month, true)} {ToBn(from.Year)}"
                : $"{from:d MMM} – {to:d MMM yyyy}";
        return FormatDay(from, bangla) + " – " + FormatDay(to, bangla);
    }

    public const int MaxProgressDays = 366;

    public static (DateTime From, DateTime To) ClampProgressRange(DateTime from, DateTime to)
    {
        from = from.Date;
        to = to.Date;
        if (to < from)
            (from, to) = (to, from);
        if ((to - from).TotalDays > MaxProgressDays)
            to = from.AddDays(MaxProgressDays);
        return (from, to);
    }

    public const int LinesPerHalfPage = 10;

    public static bool IsPagePortion(string? portion) =>
        portion is "Full" or "FirstHalf" or "SecondHalf";

    public static int PortionLines(string? portion) => portion switch
    {
        "Full" => LinesPerPage,
        "FirstHalf" or "SecondHalf" => LinesPerHalfPage,
        _ => 0
    };

    public static string PagePortionLabel(string? portion, bool bangla) => portion switch
    {
        "Full" => bangla ? "পূর্ণ" : "Full",
        "FirstHalf" => bangla ? "১ম আধা" : "1st half",
        "SecondHalf" => bangla ? "২য় আধা" : "2nd half",
        _ => ""
    };

    public static int TotalPortionLines(IEnumerable<HifzSabakPageDto>? pages) =>
        pages is null ? 0 : pages.Sum(p => PortionLines(p.Portion));

    public static List<HifzSabakPageDto> NormalizePages(IEnumerable<HifzSabakPageDto>? pages) =>
        (pages ?? [])
            .Where(p => p.PageNo is >= 1 and <= PagesPerPara && IsPagePortion(p.Portion))
            .GroupBy(p => p.PageNo)
            .Select(g => new HifzSabakPageDto { PageNo = g.Key, Portion = g.Last().Portion })
            .OrderBy(p => p.PageNo)
            .ToList();

    public static string? PortionFromLines(int startLine, int endLine)
    {
        var sl = Math.Clamp(startLine, 1, LinesPerPage);
        var el = Math.Clamp(endLine, 1, LinesPerPage);
        if (el < sl)
            return null;
        if (sl <= 1 && el >= LinesPerPage)
            return "Full";
        if (sl <= 1 && el <= LinesPerHalfPage)
            return "FirstHalf";
        if (sl > LinesPerHalfPage && el >= LinesPerPage)
            return "SecondHalf";
        if (sl <= 1)
            return el <= LinesPerHalfPage ? "FirstHalf" : "Full";
        if (sl > LinesPerHalfPage)
            return "SecondHalf";
        if (el <= LinesPerHalfPage)
            return "FirstHalf";
        return "Full";
    }

    public static List<HifzSabakPageDto> PagesFromRange(
        int startPara, int startPage, int startLine, int endPara, int endPage, int endLine)
    {
        var list = new List<HifzSabakPageDto>();
        if (startPara is < 1 or > TotalParas || endPara is < 1 or > TotalParas)
            return list;
        // The daily UI is one para. Map every page of the start–end range that
        // belongs to startPara; a rare cross-para row still keeps its TotalLines.
        var lastPage = startPara == endPara ? endPage : PagesPerPara;
        for (var page = startPage; page <= lastPage && page <= PagesPerPara; page++)
        {
            var sl = page == startPage ? startLine : 1;
            var el = startPara == endPara && page == endPage ? endLine : LinesPerPage;
            var portion = PortionFromLines(sl, el);
            if (portion is null)
                continue;
            list.Add(new HifzSabakPageDto { PageNo = page, Portion = portion });
        }
        return list;
    }

    public static (int StartPage, int StartLine, int EndPage, int EndLine, int TotalLines) RangeFromPages(
        IEnumerable<HifzSabakPageDto>? pages)
    {
        var ordered = NormalizePages(pages);
        if (ordered.Count == 0)
            return (1, 1, 1, 1, 0);
        var first = ordered[0];
        var last = ordered[^1];
        return (
            first.PageNo,
            first.Portion == "SecondHalf" ? LinesPerHalfPage + 1 : 1,
            last.PageNo,
            last.Portion == "FirstHalf" ? LinesPerHalfPage : LinesPerPage,
            ordered.Sum(p => PortionLines(p.Portion)));
    }

    public static string FormatSabakPages(int para, IEnumerable<HifzSabakPageDto>? pages, bool bangla)
    {
        var list = NormalizePages(pages);
        if (para is < 1 or > TotalParas || list.Count == 0)
            return bangla ? "কোনো পৃষ্ঠা বাছা হয়নি" : "No pages selected";
        var head = bangla ? $"পারা {ToBn(para)}" : $"Para {para}";
        var groups = new List<string>();
        for (var i = 0; i < list.Count; )
        {
            var start = list[i];
            var j = i;
            while (j + 1 < list.Count
                   && list[j + 1].PageNo == list[j].PageNo + 1
                   && list[j + 1].Portion == start.Portion)
                j++;
            var a = start.PageNo;
            var b = list[j].PageNo;
            var pl = PagePortionLabel(start.Portion, bangla);
            if (bangla)
                groups.Add(a == b ? $"পৃষ্ঠা {ToBn(a)} {pl}" : $"পৃষ্ঠা {ToBn(a)}–{ToBn(b)} {pl}");
            else
                groups.Add(a == b ? $"page {a} {pl}" : $"pages {a}–{b} {pl}");
            i = j + 1;
        }
        return head + ", " + string.Join(", ", groups);
    }

    public static string FormatSabakPageTotal(IEnumerable<HifzSabakPageDto>? pages, bool bangla)
    {
        var lines = TotalPortionLines(pages);
        var full = lines / LinesPerPage;
        var rem = lines % LinesPerPage;
        if (lines <= 0)
            return bangla ? "মোট: ০ পৃষ্ঠা" : "Total: 0 pages";
        if (rem == 0)
            return bangla ? $"মোট: {ToBn(full)} পৃষ্ঠা" : $"Total: {full} page{(full == 1 ? "" : "s")}";
        if (full == 0)
            return bangla ? "মোট: ১ অর্ধেক পৃষ্ঠা" : "Total: 1 half page";
        return bangla ? $"মোট: {ToBn(full)} পৃষ্ঠা ও ১ অর্ধেক" : $"Total: {full} pages and 1 half";
    }

    public static (int Para, int Page, string? Portion) AfterPages(int para, IEnumerable<HifzSabakPageDto>? pages)
    {
        var list = NormalizePages(pages);
        if (para is < 1 or > TotalParas)
            return (1, 1, null);
        if (list.Count == 0)
            return (para, 1, null);
        var last = list[^1];
        if (last.Portion == "FirstHalf")
            return (para, last.PageNo, "SecondHalf");
        if (last.PageNo < PagesPerPara)
            return (para, last.PageNo + 1, null);
        if (para < TotalParas)
            return (para + 1, 1, null);
        return (TotalParas, PagesPerPara, null);
    }


    /// <summary>
    /// True when a class name is the Hifz class (Hifz / হিফজ and short variants).
    /// Nazera and other Quran classes do not match.
    /// </summary>
    public static bool IsHifzClassName(string? raw)
    {
        var text = Regex.Replace((raw ?? "").Trim(), @"\s+", " ");
        if (text.Length == 0)
            return false;
        text = text.Trim().Trim('.', '-', '_');
        if (text.Equals("Hifz", StringComparison.OrdinalIgnoreCase)
            || text.Equals("হিফজ", StringComparison.Ordinal)
            || text.Equals("Hifzh", StringComparison.OrdinalIgnoreCase))
            return true;

        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return false;
        var first = parts[0].Trim('.', '-', '_');
        if (!first.Equals("Hifz", StringComparison.OrdinalIgnoreCase)
            && !first.Equals("হিফজ", StringComparison.Ordinal)
            && !first.Equals("Hifzh", StringComparison.OrdinalIgnoreCase))
            return false;

        if (parts.Length == 1)
            return true;

        for (var i = 1; i < parts.Length; i++)
        {
            var w = parts[i].Trim().Trim('.', '-', '_');
            if (w.Length == 0)
                continue;
            if (w.Equals("Class", StringComparison.OrdinalIgnoreCase)
                || w.Equals("ক্লাস", StringComparison.Ordinal)
                || w.Equals("ক্লাশ", StringComparison.Ordinal)
                || w.Equals("শ্রেণি", StringComparison.Ordinal)
                || w.Equals("শ্রেণী", StringComparison.Ordinal)
                || w.Equals("Section", StringComparison.OrdinalIgnoreCase)
                || w.Equals("Sec", StringComparison.OrdinalIgnoreCase)
                || Regex.IsMatch(w, @"^[0-9০-৯]+[A-Za-z]?$"))
                continue;
            return false;
        }
        return true;
    }

}
