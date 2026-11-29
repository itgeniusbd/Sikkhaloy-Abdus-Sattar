using System.Globalization;
using Microsoft.JSInterop;
using Sikkhaloy.Shared.Exam;

namespace Sikkhaloy.App.Services;

/// <summary>One wrong marks cell on /exam/input or /teacher/marks. Key is the input's data-agent key.</summary>
public sealed record MarkCellIssue(string Key, InputStudentDto Student, int SubExamId, string Column, double? Marks, double FullMark, string Kind);

/// <summary>
/// Marks input pages (/exam/input and /teacher/marks): which cells break <see cref="MarksRules"/> (over full marks,
/// negative, or text the number box could not read), the red cell class, and the "fix these cells" popup text.
/// The pages run this before calling the server, so nothing is sent while a cell is wrong.
/// </summary>
public static class MarksSheetCheck
{
    /// <summary>Kind for a box whose typed text is not a number (the browser reports it as empty).</summary>
    public const string Unreadable = "bad";
    public const int ListMax = 10;

    public static string Key(InputStudentDto student, int subExamId) => $"m-{student.StudentClassID}-{subExamId}";

    public static string CellClass(double? marks, double fullMark, bool absent) =>
        MarksRules.Problem(marks, fullMark, absent) is null ? "tm-mark-in" : "tm-mark-in is-bad";

    public static string? AriaInvalid(double? marks, double fullMark, bool absent) =>
        MarksRules.Problem(marks, fullMark, absent) is null ? null : "true";

    /// <summary>The input's data-full attribute (read by the live check in print.js).</summary>
    public static string FullAttr(double fullMark) => fullMark.ToString(CultureInfo.InvariantCulture);

    public static string Num(double? v) => v?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";

    /// <summary>Wrong cells in the order they are shown on the page.</summary>
    public static List<MarkCellIssue> Find(IEnumerable<InputStudentDto> rows, InputSheetDto sheet, bool allSubs,
        Func<string, string> subExamName, string singleColumn, ICollection<string>? unreadable)
    {
        var list = new List<MarkCellIssue>();
        var notNumbers = unreadable is null || unreadable.Count == 0 ? null : new HashSet<string>(unreadable, StringComparer.Ordinal);
        foreach (var student in rows)
        {
            if (allSubs)
            {
                foreach (var sub in student.Subs)
                {
                    var key = Key(student, sub.SubExamID);
                    var kind = MarksRules.Problem(sub.MarksObtained, sub.FullMark, sub.Absent)
                        ?? (!sub.Absent && sub.MarksObtained is null && notNumbers?.Contains(key) == true ? Unreadable : null);
                    if (kind is not null)
                        list.Add(new MarkCellIssue(key, student, sub.SubExamID, subExamName(sub.SubExamName), sub.MarksObtained, sub.FullMark, kind));
                }
                continue;
            }
            var rowKey = Key(student, 0);
            var rowKind = MarksRules.Problem(student.MarksObtained, sheet.FullMark, student.Absent)
                ?? (!student.Absent && student.MarksObtained is null && notNumbers?.Contains(rowKey) == true ? Unreadable : null);
            if (rowKind is not null)
                list.Add(new MarkCellIssue(rowKey, student, 0, singleColumn, student.MarksObtained, sheet.FullMark, rowKind));
        }
        return list;
    }

    /// <summary>Popup heading (count + hint) and the short list of cells (max <see cref="ListMax"/>, then "+ N more").</summary>
    public static (string Text, List<string> Items) Message(AppLocale locale, IReadOnlyList<MarkCellIssue> issues, bool hideName)
    {
        var allOver = issues.All(x => x.Kind == MarksRules.Over);
        var text = locale.T(allOver ? "exam.badCellsOver" : "exam.badCells", issues.Count) + "\n" + locale.T("exam.badCellsHint");
        var items = issues.Take(ListMax).Select(x => Item(locale, x, hideName)).ToList();
        if (issues.Count > ListMax)
            items.Add(locale.T("exam.badMore", issues.Count - ListMax));
        return (text, items);
    }

    /// <summary>Short text for the assistant (visual mode) when the page refuses to save.</summary>
    public static string AgentText(string text, IReadOnlyList<string> items) =>
        text.Replace("\n", " ") + (items.Count == 0 ? "" : " " + string.Join("; ", items));

    private static string Item(AppLocale locale, MarkCellIssue x, bool hideName)
    {
        var who = hideName || string.IsNullOrWhiteSpace(x.Student.Name) ? x.Student.ID : x.Student.Name;
        return x.Kind switch
        {
            MarksRules.Over => locale.T("exam.badItemOver", x.Student.RollNo, who, x.Column, Num(x.Marks), Num(x.FullMark)),
            MarksRules.Negative => locale.T("exam.badItemNeg", x.Student.RollNo, who, x.Column, Num(x.Marks)),
            _ => locale.T("exam.badItemBad", x.Student.RollNo, who, x.Column)
        };
    }

    /// <summary>
    /// The server rejected the save with the cells it found wrong (InvalidCells). For a single-column subject the server
    /// checks against its own full mark, which can differ from the one this page loaded; adopt it so the page highlights
    /// exactly the cells the server refused.
    /// </summary>
    public static void AdoptServerFullMarks(InputSheetDto sheet, bool allSubs, IEnumerable<MarkCellIssueDto>? cells)
    {
        if (cells is null)
            return;
        foreach (var c in cells)
        {
            if (c.Kind != MarksRules.Over)
                continue;
            var student = sheet.Students.FirstOrDefault(x => x.StudentID == c.StudentID);
            if (student is null)
                continue;
            if (!allSubs)
            {
                sheet.FullMark = c.FullMark;
                continue;
            }
            var sub = student.Subs.FirstOrDefault(x => x.SubExamID == c.SubExamID);
            if (sub is not null)
                sub.FullMark = c.FullMark;
        }
    }

    /// <summary>Data-agent keys of number boxes holding text the browser could not read as a number.</summary>
    public static async Task<List<string>> UnreadableAsync(IJSRuntime js)
    {
        try { return (await js.InvokeAsync<string[]>("sikkhaloyMarkNav.unreadable"))?.ToList() ?? []; }
        catch { return []; }
    }

    /// <summary>Scrolls to the cell, focuses it and selects its value.</summary>
    public static async Task FocusAsync(IJSRuntime js, string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return;
        try { await js.InvokeVoidAsync("sikkhaloyMarkNav.focusKey", key); }
        catch { }
    }
}
