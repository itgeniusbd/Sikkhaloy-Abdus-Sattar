using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Exam;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>Validated marks payload stored in AI_Agent_Action.PayloadJson (server-resolved student ids only).</summary>
public sealed class MarksPayload
{
    public int ExamId { get; set; }
    public int ClassId { get; set; }
    public int SubjectId { get; set; }
    /// <summary>Legacy single-column payloads (before sub-exam columns); new payloads use <see cref="Columns"/>.</summary>
    public int SubExamId { get; set; }
    public string? GroupId { get; set; }
    public string? SectionId { get; set; }
    public string? ShiftId { get; set; }
    /// <summary>text / ocr</summary>
    public string Source { get; set; } = "text";
    /// <summary>Legacy single-column full mark.</summary>
    public double FullMark { get; set; }
    /// <summary>One column per sub-exam (SubExamId 0 = subject without sub-exams).</summary>
    public List<MarksPayloadColumn> Columns { get; set; } = [];
    public List<MarksPayloadRow> Rows { get; set; } = [];
}

public sealed class MarksPayloadColumn
{
    public int SubExamId { get; set; }
    public string Name { get; set; } = "";
    public double FullMark { get; set; }
}

public sealed class MarksPayloadRow
{
    public int StudentID { get; set; }
    public int StudentClassID { get; set; }
    public string Roll { get; set; } = "";
    /// <summary>Legacy single-column value.</summary>
    public double? Marks { get; set; }
    /// <summary>Legacy single-column value.</summary>
    public bool Absent { get; set; }
    /// <summary>Validated cells to save (blank / invalid cells are left out, so the old value stays).</summary>
    public List<MarksPayloadCell> Cells { get; set; } = [];
}

public sealed class MarksPayloadCell
{
    public int SubExamId { get; set; }
    public double? Marks { get; set; }
    public bool Absent { get; set; }
}

/// <summary>
/// Marks entry through the agent (Phase 2). Office users go through ExamService (needs the /exam/input page);
/// teachers go through TeacherPortalService (own TecherSubject class + subject only). Both paths refuse an exam whose
/// Marks_Input_Locked is set, at draft time and again at confirm time. A subject with sub-exams (Subjective /
/// Objective / Practical ...) gets one column per sub-exam in a single card and is saved exactly like the
/// /exam/input page's "all sub-exams" mode (SaveInputMarksRequest.AllSubExams with per-sub-exam full marks).
/// </summary>
public sealed partial class AgentTools
{
    private sealed record MarksColumn(int SubExamId, string Name, double Full, double Pass, string Header, bool Guessed);

    internal Task<ExamFilterDto> MarksFiltersAsync(SessionSnapshot s, int examId, int classId, int subjectId, string? groupId, string? sectionId, string? shiftId, CancellationToken ct) =>
        AgentPermissionGuard.IsTeacherUser(s)
            ? _teacher.GetMarksFiltersAsync(s, examId, classId, subjectId, groupId, sectionId, shiftId, ct)
            : _exams.GetFiltersAsync(s, "input", classId, examId, groupId, sectionId, shiftId, subjectId, ct);

    /// <summary>The input sheet in "all sub-exams" mode (subExamId 0): per-student Subs with full/pass marks and old values.</summary>
    private Task<InputSheetDto> MarksSheetAsync(SessionSnapshot s, MarksPayload p, CancellationToken ct) =>
        AgentPermissionGuard.IsTeacherUser(s)
            ? _teacher.GetInputSheetAsync(s, p.ExamId, p.ClassId, p.SubjectId, 0, p.GroupId, p.SectionId, p.ShiftId, ct)
            : _exams.GetInputSheetAsync(s, p.ExamId, p.ClassId, p.SubjectId, 0, p.GroupId, p.SectionId, p.ShiftId, ct);

    /// <summary>School-wide sub-exam names (Exam_SubExam_Name), used as OCR hints. Names only.</summary>
    internal async Task<List<string>> SubExamNamesAsync(SessionSnapshot s, CancellationToken ct) =>
        (await _exams.ListSubExamsAsync(s, ct)).Select(x => x.SubExamName.Trim()).Where(x => x.Length > 0).Distinct().Take(30).ToList();

    private static int FirstInt(JsonObject args, string name) => GetInts(args, name).FirstOrDefault(x => x > 0);
    private static string? OptId(int id) => id > 0 ? id.ToString() : null;

    private static object Opts(IEnumerable<ExamOptionDto> list) => list.Take(MaxListRows).Select(o => new { id = o.Id, name = o.Name }).ToList();

    private async Task<string> MarksOptionsAsync(SessionSnapshot s, JsonObject args, CancellationToken ct)
    {
        var examId = FirstInt(args, "exam_id");
        var classId = FirstInt(args, "class_id");
        var subjectId = FirstInt(args, "subject_id");
        var f = await MarksFiltersAsync(s, examId, classId, subjectId, null, null, null, ct);
        // Optional names (typed or printed, possibly misspelled): resolved server-side with the tolerant matcher.
        var notes = new List<string>();
        var examName = GetString(args, "exam_name").Trim();
        var className = GetString(args, "class_name").Trim();
        var subjectName = GetString(args, "subject_name").Trim();
        if (examId <= 0 && examName.Length > 0)
        {
            if (NameMatch.Find(examName, f.Exams) is { } e)
            {
                examId = e.Id;
                f = await MarksFiltersAsync(s, examId, classId, subjectId, null, null, null, ct);
            }
            else
                notes.Add($"পরীক্ষা '{examName}' নিশ্চিতভাবে মেলেনি");
        }
        if (examId > 0 && classId <= 0 && className.Length > 0)
        {
            if (NameMatch.Find(className, f.Classes) is { } c)
            {
                classId = c.Id;
                f = await MarksFiltersAsync(s, examId, classId, subjectId, null, null, null, ct);
            }
            else
                notes.Add($"শ্রেণি '{className}' নিশ্চিতভাবে মেলেনি");
        }
        if (examId > 0 && classId > 0 && subjectId <= 0 && subjectName.Length > 0)
        {
            if (NameMatch.Find(subjectName, f.Subjects, digitsMustAgree: true) is { } sub)
            {
                subjectId = sub.Id;
                f = await MarksFiltersAsync(s, examId, classId, subjectId, null, null, null, ct);
            }
            else
                notes.Add($"বিষয় '{subjectName}' নিশ্চিতভাবে মেলেনি; কাছাকাছি: {string.Join(", ", NameMatch.Suggest(subjectName, f.Subjects).Select(x => x.Name))}");
        }
        return JsonSerializer.Serialize(new
        {
            matched = new { exam_id = examId, class_id = classId, subject_id = subjectId },
            exams = Opts(f.Exams),
            classes = examId > 0 ? Opts(f.Classes) : null,
            subjects = examId > 0 && classId > 0 ? Opts(f.Subjects) : null,
            sub_exams = examId > 0 && classId > 0 && subjectId > 0 ? Opts(f.SubExams) : null,
            sections = classId > 0 ? Opts(f.Sections) : null,
            groups = classId > 0 ? Opts(f.Groups) : null,
            shifts = classId > 0 ? Opts(f.Shifts) : null,
            notes = notes.Count > 0 ? notes : null,
            hint = "exam_id দিলে শ্রেণি, exam_id+class_id দিলে বিষয়, সাথে subject_id দিলে sub_exams পাওয়া যাবে (নাম জানলে exam_name/class_name/subject_name দিন, বানান ভুল হলেও মিলবে)। "
                   + "sub_exams খালি না হলে draft_marks এ sub_exam_ids দিন (entries এর কলামের ক্রমে, যেমন সাবজেক্টিভ/অবজেক্টিভ/প্র্যাক্টিক্যাল), entries প্রতি লাইনে 'রোল:নম্বর1/নম্বর2'। "
                   + "একই রোল একাধিক শাখায় থাকলে section_id দিন।"
        }, AgentStore.Json);
    }

    private static string SubExamList(IEnumerable<ExamOptionDto> subs, InputSheetDto sheet) =>
        string.Join(", ", subs.Select(x =>
        {
            var h = sheet.SubHeaders.FirstOrDefault(y => y.SubExamID == x.Id);
            return h is null || h.FullMark <= 0 ? $"{x.Id}={x.Name}" : $"{x.Id}={x.Name} (পূর্ণমান {MarksEntryParser.Num(h.FullMark)})";
        }));

    [GeneratedRegex(@"\d\s*/\s*(?:\d|ab|_|\?)", RegexOptions.IgnoreCase)]
    private static partial Regex MultiValueHint();

    private async Task<DraftOutcome> DraftMarksAsync(SessionSnapshot s, JsonObject args, string? rawUserText, CancellationToken ct)
    {
        var teacher = AgentPermissionGuard.IsTeacherUser(s);
        var p = new MarksPayload
        {
            ExamId = FirstInt(args, "exam_id"),
            ClassId = FirstInt(args, "class_id"),
            SubjectId = FirstInt(args, "subject_id"),
            SectionId = OptId(FirstInt(args, "section_id")),
            GroupId = OptId(FirstInt(args, "group_id")),
            ShiftId = OptId(FirstInt(args, "shift_id")),
            Source = string.Equals(GetString(args, "source"), "ocr", StringComparison.OrdinalIgnoreCase) ? "ocr" : "text"
        };
        if (p.ExamId <= 0 || p.ClassId <= 0 || p.SubjectId <= 0)
            return Fail("পরীক্ষা, শ্রেণি ও বিষয় দরকার (marks_options থেকে id নিন)।");

        var f = await MarksFiltersAsync(s, p.ExamId, p.ClassId, p.SubjectId, p.GroupId, p.SectionId, p.ShiftId, ct);
        var exam = f.Exams.FirstOrDefault(x => x.Id == p.ExamId);
        if (exam is null)
            return Fail("এই পরীক্ষা পাওয়া যায়নি। marks_options থেকে সঠিক exam_id নিন।");
        var cls = f.Classes.FirstOrDefault(x => x.Id == p.ClassId);
        var subject = f.Subjects.FirstOrDefault(x => x.Id == p.SubjectId);
        if (cls is null || subject is null)
            return Fail(teacher
                ? "এই শ্রেণি/বিষয়টি আপনার নয় অথবা এই পরীক্ষায় নেই। আপনি শুধু নিজের বিষয়ের নম্বর দিতে পারেন।"
                : "এই পরীক্ষায় শ্রেণি/বিষয়টি পাওয়া যায়নি। marks_options থেকে সঠিক id নিন।");
        var filterNames = new List<string>();
        if (p.SectionId is not null)
        {
            var sec = f.Sections.FirstOrDefault(x => x.Id.ToString() == p.SectionId);
            if (sec is null) return Fail("এই শাখা পাওয়া যায়নি।");
            filterNames.Add(sec.Name);
        }
        if (p.GroupId is not null)
        {
            var grp = f.Groups.FirstOrDefault(x => x.Id.ToString() == p.GroupId);
            if (grp is null) return Fail("এই গ্রুপ পাওয়া যায়নি।");
            filterNames.Add(grp.Name);
        }
        if (p.ShiftId is not null)
        {
            var sh = f.Shifts.FirstOrDefault(x => x.Id.ToString() == p.ShiftId);
            if (sh is null) return Fail("এই শিফট পাওয়া যায়নি।");
            filterNames.Add(sh.Name);
        }

        var sheet = await MarksSheetAsync(s, p, ct);
        if (sheet.Students.Count == 0)
            return Fail("এই পরীক্ষা/শ্রেণি/বিষয়ে কোনো শিক্ষার্থী পাওয়া যায়নি।");
        if (sheet.MarksLocked)
            return Fail("এই পরীক্ষার নম্বর ইনপুট লক করা আছে। অফিস আনলক না করা পর্যন্ত নম্বর দেওয়া/বদলানো যাবে না।");

        var entriesText = GetString(args, "entries");
        if (rawUserText is not null)
            entriesText = BanglaText.UnmaskFrom(entriesText, rawUserText);

        // ---- columns: none (subject without sub-exams) or one per sub-exam, in the order of the entries
        var columns = new List<MarksColumn>();
        var hasSubs = f.SubExams.Count > 0;
        if (!hasSubs)
        {
            if (sheet.FullMark <= 0)
                return Fail("এই বিষয়ের পূর্ণমান সেট করা নেই। আগে পূর্ণমান সেট করুন।");
            columns.Add(new MarksColumn(0, "", sheet.FullMark, sheet.PassMark, "", false));
        }
        else
        {
            var subIds = GetInts(args, "sub_exam_ids").Where(x => x > 0).Distinct().ToList();
            if (subIds.Count == 0 && FirstInt(args, "sub_exam_id") is > 0 and var one)
                subIds = [one];
            var headerNames = GetStrings(args, "columns").Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            var fromEntries = headerNames.Count == 0;
            if (fromEntries)
                MarksEntryParser.ParseMulti(entriesText, Math.Max(1, subIds.Count), out headerNames);
            var guessed = new HashSet<int>();
            var headerOf = new Dictionary<int, string>();
            var m = headerNames.Count > 0 ? SubExamMatcher.Map(headerNames.Select((h, i) => (i, h, (string?)null)).ToList(), f.SubExams) : null;
            if (m is not null && fromEntries && m.Assigned.Count(a => !a.Guessed) == 0)
                m = null; // a first text line that is not a sub-exam header (e.g. a remark) is ignored
            if (m is not null)
            {
                var mappedIds = m.Assigned.Select(a => a.Sub.Id).ToList();
                if (subIds.Count == 0)
                {
                    if (m.Unmapped.Count > 0)
                        return Fail($"কলাম '{headerNames[m.Unmapped[0]]}' কোন sub-exam এর তা নিশ্চিত নয়। এই বিষয়ের sub-exam: {SubExamList(f.SubExams, sheet)}। "
                                    + "ব্যবহারকারীকে জিজ্ঞেস করে sub_exam_ids (কলামের ক্রমে) দিন।");
                    subIds = mappedIds;
                }
                else if (m.Unmapped.Count == 0 && mappedIds.Count == subIds.Count && mappedIds.All(subIds.Contains))
                {
                    subIds = mappedIds; // the header line decides the order (e.g. edited in the card)
                }
                if (m.Unmapped.Count == 0 && mappedIds.SequenceEqual(subIds))
                {
                    foreach (var a in m.Assigned)
                    {
                        headerOf[a.Sub.Id] = headerNames[a.Col];
                        if (a.Guessed)
                            guessed.Add(a.Sub.Id);
                    }
                }
            }
            if (subIds.Count == 0 && f.SubExams.Count == 1)
                subIds = [f.SubExams[0].Id];
            if (subIds.Count == 0)
            {
                var names = string.Join("/", f.SubExams.Select(x => x.Name));
                return Fail($"এই বিষয়ের sub-exam আছে: {SubExamList(f.SubExams, sheet)}। sub_exam_ids এ entries এর কলামের ক্রমে id দিন এবং entries প্রতি লাইনে 'রোল:{names}' আকারে দিন "
                            + "(ফাঁকা ঘর _ , অনুপস্থিত ab)। কোন নম্বর কোন sub-exam এর তা নিশ্চিত না হলে ব্যবহারকারীকে নির্দিষ্টভাবে জিজ্ঞেস করুন।");
            }
            foreach (var id in subIds)
            {
                var opt = f.SubExams.FirstOrDefault(x => x.Id == id);
                if (opt is null)
                    return Fail($"sub-exam {id} এই বিষয়ের নয়। এই বিষয়ের sub-exam: {SubExamList(f.SubExams, sheet)}।");
                var h = sheet.SubHeaders.FirstOrDefault(x => x.SubExamID == id);
                if (h is null || h.FullMark <= 0)
                    return Fail($"{opt.Name} এর পূর্ণমান সেট করা নেই। আগে পূর্ণমান সেট করুন।");
                columns.Add(new MarksColumn(id, opt.Name, h.FullMark, h.PassMark, headerOf.GetValueOrDefault(id, ""), guessed.Contains(id)));
            }
            if (columns.Count > 12)
                return Fail("একসাথে সর্বোচ্চ ১২টি sub-exam কলাম দেওয়া যায়।");
        }
        var k = columns.Count;
        p.Columns = columns.Select(c => new MarksPayloadColumn { SubExamId = c.SubExamId, Name = c.Name, FullMark = c.Full }).ToList();

        // ---- parse entries
        List<MarksEntryParser.MultiEntry> entries;
        if (k == 1)
        {
            // "1:46/25" with a single sub-exam would silently drop the second column: ask for the column order instead
            if (f.SubExams.Count > 1 && MultiValueHint().IsMatch(BanglaText.NormalizeDigits(entriesText)))
                return Fail($"entries এ প্রতি রোলে একাধিক নম্বর আছে, কিন্তু একটিই sub-exam দেওয়া হয়েছে। এই বিষয়ের sub-exam: {SubExamList(f.SubExams, sheet)}। "
                            + "প্রতিটি কলামের sub-exam sub_exam_ids এ ক্রমানুসারে দিন।");
            entries = MarksEntryParser.Parse(entriesText)
                .Select(e => new MarksEntryParser.MultiEntry(e.Roll, [new MarksEntryParser.Cell(e.Absent ? null : e.Marks, e.Absent, false)], null))
                .ToList();
        }
        else
        {
            entries = MarksEntryParser.ParseMulti(entriesText, k, out _);
        }
        if (entries.Count == 0)
            return Fail(k == 1
                ? "নম্বরের তালিকা বোঝা যায়নি। এভাবে দিন: রোল:নম্বর, যেমন 1:45, 2:38, 3:ab (ab = অনুপস্থিত)।"
                : $"নম্বরের তালিকা বোঝা যায়নি। প্রতি লাইনে একজন: রোল:{string.Join("/", columns.Select(c => c.Name))}, যেমন 1:45/20 (ফাঁকা _ , অনুপস্থিত ab)।");

        var lowRows = new HashSet<string>(StringComparer.Ordinal);
        var lowCells = new HashSet<(string, int)>();
        if (args["low_rolls"] is JsonArray lowArr)
        {
            foreach (var n in lowArr.Take(MarksEntryParser.MaxEntries * 4))
            {
                var t = n?.ToString() ?? "";
                var hash = t.IndexOf('#');
                if (hash > 0 && int.TryParse(t[(hash + 1)..], out var col) && col >= 1)
                    lowCells.Add((MarksEntryParser.RollKey(t[..hash]), col - 1));
                else
                    lowRows.Add(MarksEntryParser.RollKey(t));
            }
        }

        var byKey = sheet.Students
            .GroupBy(st => MarksEntryParser.RollKey(st.RollNo))
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var preview = new AgentMarksPreview
        {
            ExamName = exam.Name,
            ClassName = cls.Name,
            SubjectName = subject.Name,
            SubExamName = string.Join(" + ", columns.Where(c => c.SubExamId > 0).Select(c => c.Name)),
            FilterName = string.Join(", ", filterNames),
            FullMark = k == 1 ? columns[0].Full : columns.Sum(c => c.Full),
            PassMark = k == 1 ? columns[0].Pass : 0,
            SheetStudents = sheet.Students.Count,
            Source = p.Source,
            Columns = hasSubs
                ? columns.Select(c => new AgentMarksColumn { SubExamId = c.SubExamId, Name = c.Name, FullMark = c.Full, PassMark = c.Pass, Header = c.Header, Guessed = c.Guessed }).ToList()
                : []
        };
        var cellErrors = new List<string>();
        foreach (var e in entries)
        {
            var key = MarksEntryParser.RollKey(e.Roll);
            var row = new AgentMarksRow { Roll = e.Roll, LowConfidence = lowRows.Contains(key) };
            if (!seen.Add(key))
                row.Error = "একই রোল একাধিকবার দেওয়া হয়েছে";
            else if (e.Error is not null)
                row.Error = e.Error;
            else if (!byKey.TryGetValue(key, out var matches))
                row.Error = "এই রোলের শিক্ষার্থী তালিকায় নেই";
            else if (matches.Count > 1)
                row.Error = "এই রোল একাধিক শিক্ষার্থীর; শাখা/শিফট উল্লেখ করুন";
            else
            {
                var st = matches[0];
                row.Name = st.Name;
                row.Roll = string.IsNullOrWhiteSpace(st.RollNo) ? e.Roll : st.RollNo.Trim();
                var saveRow = new MarksPayloadRow { StudentID = st.StudentID, StudentClassID = st.StudentClassID, Roll = row.Roll };
                for (var j = 0; j < k; j++)
                {
                    var col = columns[j];
                    var c = e.Cells[j];
                    var cell = new AgentMarksCell
                    {
                        Marks = c.Absent || c.Blank ? null : c.Marks,
                        Absent = c.Absent,
                        Blank = c.Blank,
                        LowConfidence = row.LowConfidence || lowCells.Contains((key, j))
                    };
                    if (col.SubExamId == 0)
                    {
                        cell.OldMarks = st.MarksObtained;
                        cell.OldAbsent = st.Absent;
                    }
                    else if (st.Subs.FirstOrDefault(x => x.SubExamID == col.SubExamId) is { } old)
                    {
                        cell.OldMarks = old.MarksObtained;
                        cell.OldAbsent = old.Absent;
                    }
                    cell.HasOld = cell.OldAbsent || cell.OldMarks is not null;
                    if (!c.Blank)
                    {
                        if (!c.Absent && c.Marks is < 0)
                            cell.Error = "নম্বর ঋণাত্মক হতে পারে না";
                        else if (!c.Absent && c.Marks > col.Full)
                            cell.Error = (k > 1 ? col.Name + ": " : "") + $"পূর্ণমান {MarksEntryParser.Num(col.Full)} এর বেশি";
                        if (cell.Error is null)
                        {
                            cell.Below = !c.Absent && col.Pass > 0 && c.Marks < col.Pass;
                            if (cell.HasOld && (cell.OldAbsent != c.Absent || (!c.Absent && cell.OldMarks != c.Marks)))
                                preview.Overwrites++;
                            saveRow.Cells.Add(new MarksPayloadCell { SubExamId = col.SubExamId, Marks = c.Absent ? null : c.Marks, Absent = c.Absent });
                        }
                        else if (k > 1)
                        {
                            cellErrors.Add($"রোল {row.Roll}: {col.Name} {MarksEntryParser.Num(c.Marks)} ({cell.Error})");
                        }
                    }
                    row.Cells.Add(cell);
                }
                if (k == 1)
                {
                    var only = row.Cells[0];
                    row.Marks = only.Marks;
                    row.Absent = only.Absent;
                    row.OldMarks = only.OldMarks;
                    row.OldAbsent = only.OldAbsent;
                    row.HasOld = only.HasOld;
                    row.Below = only.Below;
                    row.LowConfidence = only.LowConfidence;
                    row.Error = only.Error;
                }
                if (saveRow.Cells.Count > 0)
                    p.Rows.Add(saveRow);
                else if (row.Error is null && row.Cells.All(x => x.Blank))
                    row.Error = "কোনো নম্বর দেওয়া হয়নি";
            }
            if (!hasSubs)
                row.Cells.Clear();
            else if (row.Cells.Count == 0)
                row.Cells.AddRange(Enumerable.Range(0, k).Select(_ => new AgentMarksCell { Blank = true }));
            preview.Rows.Add(row);
        }
        preview.ToSave = p.Rows.Count;
        preview.Absent = p.Rows.Count(r => r.Cells.Count > 0 && r.Cells.All(c => c.Absent));
        preview.Errors = preview.Rows.Count(r => r.Error is not null || r.Cells.Any(c => c.Error is not null));
        preview.LowConfidence = preview.Rows.Count(r => r.LowConfidence || r.Cells.Any(c => c.LowConfidence));
        if (p.Rows.Count == 0)
        {
            var why = preview.Rows.Where(r => r.Error is not null).Take(5).Select(r => $"রোল {r.Roll}: {r.Error}").Concat(cellErrors.Take(5));
            return Fail("সংরক্ষণযোগ্য কোনো সঠিক নম্বর নেই: " + string.Join("; ", why));
        }

        var subNames = columns.Where(c => c.SubExamId > 0).Select(c => c.Name).ToList();
        var title = $"{exam.Name} · {cls.Name} · {subject.Name}" + (subNames.Count == 0 ? "" : " · " + string.Join(" + ", subNames));
        var normalized = k == 1
            ? MarksEntryParser.Format(entries.Select(e => new MarksEntryParser.Entry(e.Roll, e.Cells[0].Marks, e.Cells[0].Absent)))
            : MarksEntryParser.FormatMulti(columns.Select(c => c.Name), entries);
        var card = new AgentConfirmCard
        {
            ToolName = AgentToolNames.DraftMarks,
            Kind = "marks",
            Title = title,
            Text = normalized,
            ClassIds = [p.ClassId],
            ClassNames = [cls.Name],
            Marks = preview
        };
        if (cellErrors.Count > 0)
            card.Warnings.Add($"পূর্ণমানের বেশি/ভুল নম্বর (লাল ঘর, সংরক্ষণ হবে না): {string.Join("; ", cellErrors.Take(6))}{(cellErrors.Count > 6 ? " …" : "")}। ঠিক করতে 'সম্পাদনা' করুন।");
        var rowErrors = preview.Rows.Count(r => r.Error is not null);
        if (rowErrors > 0)
            card.Warnings.Add($"{rowErrors}টি সারিতে ভুল আছে (লাল), সেগুলো সংরক্ষণ হবে না। ঠিক করতে 'সম্পাদনা' করুন।");
        if (preview.LowConfidence > 0)
            card.Warnings.Add($"ছবি থেকে {preview.LowConfidence} জনের নম্বর নিশ্চিতভাবে পড়া যায়নি (হলুদ)। কাগজের সাথে মিলিয়ে নিন।");
        foreach (var g in preview.Columns.Where(c => c.Guessed))
            card.Warnings.Add($"কলাম '{g.Header}' কে {g.Name} ধরা হয়েছে (নাম মেলেনি, বাকি একটিই ছিল) — ঠিক কিনা দেখে নিন।");
        if (preview.Overwrites > 0)
            card.Warnings.Add($"{preview.Overwrites}টি আগের নম্বর বদলে যাবে।");
        var notGiven = hasSubs ? f.SubExams.Where(x => columns.All(c => c.SubExamId != x.Id)).Select(x => x.Name).ToList() : [];
        if (notGiven.Count > 0)
            card.Warnings.Add($"{string.Join(", ", notGiven)} এর নম্বর এই কার্ডে নেই; সেগুলোর আগের মান অপরিবর্তিত থাকবে।");
        var missing = sheet.Students.Count - p.Rows.Count;
        if (missing > 0)
            card.Warnings.Add($"{missing} জনের নম্বর এই তালিকায় নেই; তাদের আগের মান অপরিবর্তিত থাকবে।");
        card.Summary = $"নম্বরের কার্ড: {title}; কলাম: {(k == 1 && !hasSubs ? "নম্বর" : string.Join("/", columns.Select(c => $"{c.Name}(পূর্ণমান {MarksEntryParser.Num(c.Full)})")))}; "
                       + $"সংরক্ষণ হবে {p.Rows.Count} জন"
                       + (cellErrors.Count > 0 ? "; ভুল ঘর: " + string.Join("; ", cellErrors.Take(5)) : "")
                       + (rowErrors > 0 ? "; ভুল সারি: " + string.Join("; ", preview.Rows.Where(r => r.Error is not null).Take(5).Select(r => $"রোল {r.Roll}: {r.Error}")) : "");

        var lowOut = new List<string>();
        foreach (var r in preview.Rows)
        {
            if (r.LowConfidence && (k == 1 || r.Cells.All(c => c.LowConfidence)))
            {
                lowOut.Add(r.Roll);
                continue;
            }
            for (var j = 0; j < r.Cells.Count && k > 1; j++)
            {
                if (r.Cells[j].LowConfidence)
                    lowOut.Add($"{r.Roll}#{j + 1}");
            }
        }

        return new DraftOutcome
        {
            Ok = true,
            TaskKey = p.Source == "ocr" ? AiTaskKeys.OcrMarks : AiTaskKeys.Marks,
            PayloadJson = JsonSerializer.Serialize(p, AgentStore.Json),
            ArgsJson = JsonSerializer.Serialize(new
            {
                exam_id = p.ExamId,
                class_id = p.ClassId,
                subject_id = p.SubjectId,
                sub_exam_id = k == 1 ? columns[0].SubExamId : 0,
                sub_exam_ids = columns.Where(c => c.SubExamId > 0).Select(c => c.SubExamId).ToList(),
                section_id = FirstInt(args, "section_id"),
                group_id = FirstInt(args, "group_id"),
                shift_id = FirstInt(args, "shift_id"),
                entries = normalized,
                source = p.Source,
                low_rolls = lowOut
            }, AgentStore.Json),
            Card = card
        };
    }

    private async Task<ExecOutcome> ExecuteMarksAsync(SessionSnapshot s, string payloadJson, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<MarksPayload>(payloadJson, AgentStore.Json) ?? new MarksPayload();
        if (p.Columns.Count == 0)
        {
            // payload drafted before sub-exam columns existed: one column
            p.Columns = [new MarksPayloadColumn { SubExamId = p.SubExamId, FullMark = p.FullMark }];
            foreach (var r in p.Rows.Where(r => r.Cells.Count == 0))
                r.Cells.Add(new MarksPayloadCell { SubExamId = p.SubExamId, Marks = r.Marks, Absent = r.Absent });
        }
        if (p.Rows.Count == 0 || p.Rows.All(r => r.Cells.Count == 0))
            return new ExecOutcome { Error = "সংরক্ষণের মতো কোনো নম্বর নেই।" };
        var sheet = await MarksSheetAsync(s, p, ct);
        if (sheet.Students.Count == 0)
            return new ExecOutcome { Error = "শিক্ষার্থী তালিকা পাওয়া যায়নি (অনুমতি বা সেশন বদলেছে)।" };
        if (sheet.MarksLocked)
            return new ExecOutcome { Error = "এই পরীক্ষার নম্বর ইনপুট লক করা হয়েছে; সংরক্ষণ হয়নি।" };
        var byId = sheet.Students.GroupBy(x => x.StudentID).ToDictionary(g => g.Key, g => g.First());
        var bySub = p.Columns.Any(c => c.SubExamId > 0);
        if (bySub && !sheet.HasSubExams)
            return new ExecOutcome { Error = "এই বিষয়ের sub-exam বদলে গেছে; আবার খসড়া করুন।" };
        if (!bySub && sheet.HasSubExams)
            return new ExecOutcome { Error = "এই বিষয়ে এখন sub-exam আছে; আবার খসড়া করুন।" };

        var students = new List<InputStudentDto>();
        var cellsSaved = 0;
        foreach (var r in p.Rows.Where(r => r.Cells.Count > 0))
        {
            if (!byId.TryGetValue(r.StudentID, out var st))
                return new ExecOutcome { Error = $"রোল {r.Roll} এর শিক্ষার্থী আর তালিকায় নেই; আবার খসড়া করুন।" };
            var dto = new InputStudentDto
            {
                StudentID = st.StudentID,
                StudentClassID = st.StudentClassID,
                ID = st.ID,
                Name = st.Name,
                RollNo = st.RollNo
            };
            foreach (var c in r.Cells)
            {
                if (!bySub)
                {
                    if (!c.Absent && (c.Marks is null || c.Marks < 0 || c.Marks > sheet.FullMark))
                        return new ExecOutcome { Error = $"রোল {r.Roll}: নম্বর পূর্ণমানের ({MarksEntryParser.Num(sheet.FullMark)}) মধ্যে নেই; আবার খসড়া করুন।" };
                    dto.MarksObtained = c.Absent ? null : c.Marks;
                    dto.Absent = c.Absent;
                }
                else
                {
                    // full / pass marks always from the server sheet (same values the /exam/input page sends)
                    var h = sheet.SubHeaders.FirstOrDefault(x => x.SubExamID == c.SubExamId);
                    if (h is null || h.FullMark <= 0)
                        return new ExecOutcome { Error = "এই বিষয়ের sub-exam / পূর্ণমান বদলে গেছে; আবার খসড়া করুন।" };
                    if (!c.Absent && (c.Marks is null || c.Marks < 0 || c.Marks > h.FullMark))
                        return new ExecOutcome { Error = $"রোল {r.Roll}: {h.SubExamName} এর নম্বর পূর্ণমানের ({MarksEntryParser.Num(h.FullMark)}) মধ্যে নেই; আবার খসড়া করুন।" };
                    dto.Subs.Add(new InputSubMarkDto
                    {
                        SubExamID = h.SubExamID,
                        SubExamName = h.SubExamName,
                        FullMark = h.FullMark,
                        PassMark = h.PassMark,
                        PassPercentage = h.PassPercentage,
                        MarksObtained = c.Absent ? null : c.Marks,
                        Absent = c.Absent
                    });
                }
                cellsSaved++;
            }
            students.Add(dto);
        }
        var request = new SaveInputMarksRequest
        {
            ClassID = p.ClassId,
            ExamID = p.ExamId,
            SubjectID = p.SubjectId,
            SubExamID = 0,
            AllSubExams = bySub,
            Students = students
        };
        var res = AgentPermissionGuard.IsTeacherUser(s)
            ? await _teacher.SaveInputMarksAsync(s, request, ct)
            : await _exams.SaveInputMarksAsync(s, request, ct);
        if (!res.Succeeded)
        {
            return new ExecOutcome
            {
                Error = res.Error switch
                {
                    "tch.marksLocked" => "এই পরীক্ষার নম্বর ইনপুট লক করা; সংরক্ষণ হয়নি।",
                    "auth.forbidden" => "এই বিষয়ের নম্বর দেওয়ার অনুমতি নেই।",
                    "exam.overMark" => "কোনো নম্বর পূর্ণমানের বেশি; সংরক্ষণ হয়নি।",
                    "exam.negMark" => "কোনো নম্বর ঋণাত্মক; সংরক্ষণ হয়নি।",
                    "exam.needMark" => "সংরক্ষণের মতো কোনো নম্বর নেই।",
                    _ => res.Error ?? "marks save failed"
                }
            };
        }
        var subNames = p.Columns.Where(c => c.SubExamId > 0).Select(c => c.Name).Where(n => n.Length > 0).ToList();
        return new ExecOutcome
        {
            Ok = true,
            Message = $"{students.Count} জনের নম্বর সংরক্ষণ হয়েছে" + (subNames.Count > 0 ? $" ({string.Join(", ", subNames)})।" : "।"),
            ResultJson = JsonSerializer.Serialize(new
            {
                saved = students.Count,
                cells = cellsSaved,
                absent = students.Count(x => bySub ? x.Subs.Count > 0 && x.Subs.All(y => y.Absent) : x.Absent)
            }, AgentStore.Json)
        };
    }
}
