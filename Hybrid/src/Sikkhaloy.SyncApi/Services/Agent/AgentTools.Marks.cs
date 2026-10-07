using System.Text.Json;
using System.Text.Json.Nodes;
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
    public int SubExamId { get; set; }
    public string? GroupId { get; set; }
    public string? SectionId { get; set; }
    public string? ShiftId { get; set; }
    /// <summary>text / ocr</summary>
    public string Source { get; set; } = "text";
    public double FullMark { get; set; }
    public List<MarksPayloadRow> Rows { get; set; } = [];
}

public sealed class MarksPayloadRow
{
    public int StudentID { get; set; }
    public int StudentClassID { get; set; }
    public string Roll { get; set; } = "";
    public double? Marks { get; set; }
    public bool Absent { get; set; }
}

/// <summary>
/// Marks entry through the agent (Phase 2). Office users go through ExamService (needs the /exam/input page);
/// teachers go through TeacherPortalService (own TecherSubject class + subject only). Both paths refuse an exam whose
/// Marks_Input_Locked is set, at draft time and again at confirm time.
/// </summary>
public sealed partial class AgentTools
{
    internal Task<ExamFilterDto> MarksFiltersAsync(SessionSnapshot s, int examId, int classId, int subjectId, string? groupId, string? sectionId, string? shiftId, CancellationToken ct) =>
        AgentPermissionGuard.IsTeacherUser(s)
            ? _teacher.GetMarksFiltersAsync(s, examId, classId, subjectId, groupId, sectionId, shiftId, ct)
            : _exams.GetFiltersAsync(s, "input", classId, examId, groupId, sectionId, shiftId, subjectId, ct);

    private Task<InputSheetDto> MarksSheetAsync(SessionSnapshot s, MarksPayload p, CancellationToken ct) =>
        AgentPermissionGuard.IsTeacherUser(s)
            ? _teacher.GetInputSheetAsync(s, p.ExamId, p.ClassId, p.SubjectId, p.SubExamId, p.GroupId, p.SectionId, p.ShiftId, ct)
            : _exams.GetInputSheetAsync(s, p.ExamId, p.ClassId, p.SubjectId, p.SubExamId, p.GroupId, p.SectionId, p.ShiftId, ct);

    private static int FirstInt(JsonObject args, string name) => GetInts(args, name).FirstOrDefault(x => x > 0);
    private static string? OptId(int id) => id > 0 ? id.ToString() : null;

    private static object Opts(IEnumerable<ExamOptionDto> list) => list.Take(MaxListRows).Select(o => new { id = o.Id, name = o.Name }).ToList();

    private async Task<string> MarksOptionsAsync(SessionSnapshot s, JsonObject args, CancellationToken ct)
    {
        var examId = FirstInt(args, "exam_id");
        var classId = FirstInt(args, "class_id");
        var subjectId = FirstInt(args, "subject_id");
        var f = await MarksFiltersAsync(s, examId, classId, subjectId, null, null, null, ct);
        return JsonSerializer.Serialize(new
        {
            exams = Opts(f.Exams),
            classes = examId > 0 ? Opts(f.Classes) : null,
            subjects = examId > 0 && classId > 0 ? Opts(f.Subjects) : null,
            sub_exams = examId > 0 && classId > 0 && subjectId > 0 ? Opts(f.SubExams) : null,
            sections = classId > 0 ? Opts(f.Sections) : null,
            groups = classId > 0 ? Opts(f.Groups) : null,
            shifts = classId > 0 ? Opts(f.Shifts) : null,
            hint = "exam_id দিলে শ্রেণি, exam_id+class_id দিলে বিষয়, সাথে subject_id দিলে sub_exams পাওয়া যাবে। sub_exams খালি না হলে draft_marks এ sub_exam_id দিতেই হবে। একই রোল একাধিক শাখায় থাকলে section_id দিন।"
        }, AgentStore.Json);
    }

    private async Task<DraftOutcome> DraftMarksAsync(SessionSnapshot s, JsonObject args, string? rawUserText, CancellationToken ct)
    {
        var teacher = AgentPermissionGuard.IsTeacherUser(s);
        var p = new MarksPayload
        {
            ExamId = FirstInt(args, "exam_id"),
            ClassId = FirstInt(args, "class_id"),
            SubjectId = FirstInt(args, "subject_id"),
            SubExamId = FirstInt(args, "sub_exam_id"),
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
        ExamOptionDto? sub = null;
        if (f.SubExams.Count > 0)
        {
            sub = f.SubExams.FirstOrDefault(x => x.Id == p.SubExamId);
            if (sub is null)
                return Fail("এই বিষয়ের sub-exam আছে (" + string.Join(", ", f.SubExams.Select(x => $"{x.Id}={x.Name}")) + ")। কোনটির নম্বর তা বলুন।");
        }
        else
        {
            p.SubExamId = 0;
        }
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
        var full = sheet.FullMark;
        if (full <= 0)
            return Fail("এই বিষয়ের পূর্ণমান সেট করা নেই। আগে পূর্ণমান সেট করুন।");
        p.FullMark = full;

        var entriesText = GetString(args, "entries");
        if (rawUserText is not null)
            entriesText = BanglaText.UnmaskFrom(entriesText, rawUserText);
        var entries = MarksEntryParser.Parse(entriesText);
        if (entries.Count == 0)
            return Fail("নম্বরের তালিকা বোঝা যায়নি। এভাবে দিন: রোল:নম্বর, যেমন 1:45, 2:38, 3:ab (ab = অনুপস্থিত)।");

        var low = new HashSet<string>(StringComparer.Ordinal);
        if (args["low_rolls"] is JsonArray lowArr)
        {
            foreach (var n in lowArr.Take(MarksEntryParser.MaxEntries))
                low.Add(MarksEntryParser.RollKey(n?.ToString()));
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
            SubExamName = sub?.Name ?? "",
            FilterName = string.Join(", ", filterNames),
            FullMark = full,
            PassMark = sheet.PassMark,
            SheetStudents = sheet.Students.Count,
            Source = p.Source
        };
        foreach (var e in entries)
        {
            var key = MarksEntryParser.RollKey(e.Roll);
            var row = new AgentMarksRow { Roll = e.Roll, Marks = e.Absent ? null : e.Marks, Absent = e.Absent, LowConfidence = low.Contains(key) };
            if (!seen.Add(key))
            {
                row.Error = "একই রোল একাধিকবার দেওয়া হয়েছে";
            }
            else if (!byKey.TryGetValue(key, out var matches))
            {
                row.Error = "এই রোলের শিক্ষার্থী তালিকায় নেই";
            }
            else if (matches.Count > 1)
            {
                row.Error = "এই রোল একাধিক শিক্ষার্থীর; শাখা/শিফট উল্লেখ করুন";
            }
            else
            {
                var st = matches[0];
                row.Name = st.Name;
                row.Roll = string.IsNullOrWhiteSpace(st.RollNo) ? e.Roll : st.RollNo.Trim();
                row.OldMarks = st.MarksObtained;
                row.OldAbsent = st.Absent;
                row.HasOld = st.Absent || st.MarksObtained is not null;
                if (!e.Absent && e.Marks is < 0)
                    row.Error = "নম্বর ঋণাত্মক হতে পারে না";
                else if (!e.Absent && e.Marks > full)
                    row.Error = $"পূর্ণমান {MarksEntryParser.Num(full)} এর বেশি";
                if (row.Error is null)
                {
                    row.Below = !e.Absent && sheet.PassMark > 0 && e.Marks < sheet.PassMark;
                    if (row.HasOld && (row.OldAbsent != e.Absent || (!e.Absent && row.OldMarks != e.Marks)))
                        preview.Overwrites++;
                    p.Rows.Add(new MarksPayloadRow
                    {
                        StudentID = st.StudentID,
                        StudentClassID = st.StudentClassID,
                        Roll = row.Roll,
                        Marks = e.Absent ? null : e.Marks,
                        Absent = e.Absent
                    });
                }
            }
            preview.Rows.Add(row);
        }
        preview.ToSave = p.Rows.Count;
        preview.Absent = p.Rows.Count(r => r.Absent);
        preview.Errors = preview.Rows.Count(r => r.Error is not null);
        preview.LowConfidence = preview.Rows.Count(r => r.LowConfidence);
        if (p.Rows.Count == 0)
            return Fail("সংরক্ষণযোগ্য কোনো সঠিক নম্বর নেই: " + string.Join("; ", preview.Rows.Where(r => r.Error is not null).Take(5).Select(r => $"রোল {r.Roll}: {r.Error}")));

        var title = $"{exam.Name} · {cls.Name} · {subject.Name}" + (sub is null ? "" : " · " + sub.Name);
        var normalized = MarksEntryParser.Format(entries);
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
        if (preview.Errors > 0)
            card.Warnings.Add($"{preview.Errors}টি সারিতে ভুল আছে (লাল), সেগুলো সংরক্ষণ হবে না। ঠিক করতে 'সম্পাদনা' করুন।");
        if (preview.LowConfidence > 0)
            card.Warnings.Add($"ছবি থেকে {preview.LowConfidence}টি নম্বর নিশ্চিতভাবে পড়া যায়নি (হলুদ)। কাগজের সাথে মিলিয়ে নিন।");
        if (preview.Overwrites > 0)
            card.Warnings.Add($"{preview.Overwrites} জনের আগের নম্বর বদলে যাবে।");
        var missing = sheet.Students.Count - p.Rows.Count;
        if (missing > 0)
            card.Warnings.Add($"{missing} জনের নম্বর এই তালিকায় নেই; তাদের আগের মান অপরিবর্তিত থাকবে।");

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
                sub_exam_id = p.SubExamId,
                section_id = FirstInt(args, "section_id"),
                group_id = FirstInt(args, "group_id"),
                shift_id = FirstInt(args, "shift_id"),
                entries = normalized,
                source = p.Source,
                low_rolls = preview.Rows.Where(r => r.LowConfidence).Select(r => r.Roll).ToList()
            }, AgentStore.Json),
            Card = card
        };
    }

    private async Task<ExecOutcome> ExecuteMarksAsync(SessionSnapshot s, string payloadJson, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<MarksPayload>(payloadJson, AgentStore.Json) ?? new MarksPayload();
        if (p.Rows.Count == 0)
            return new ExecOutcome { Error = "সংরক্ষণের মতো কোনো নম্বর নেই।" };
        var sheet = await MarksSheetAsync(s, p, ct);
        if (sheet.Students.Count == 0)
            return new ExecOutcome { Error = "শিক্ষার্থী তালিকা পাওয়া যায়নি (অনুমতি বা সেশন বদলেছে)।" };
        if (sheet.MarksLocked)
            return new ExecOutcome { Error = "এই পরীক্ষার নম্বর ইনপুট লক করা হয়েছে; সংরক্ষণ হয়নি।" };
        var byId = sheet.Students.GroupBy(x => x.StudentID).ToDictionary(g => g.Key, g => g.First());
        var students = new List<InputStudentDto>();
        foreach (var r in p.Rows)
        {
            if (!byId.TryGetValue(r.StudentID, out var st))
                return new ExecOutcome { Error = $"রোল {r.Roll} এর শিক্ষার্থী আর তালিকায় নেই; আবার খসড়া করুন।" };
            if (!r.Absent && (r.Marks is null || r.Marks < 0 || r.Marks > sheet.FullMark))
                return new ExecOutcome { Error = $"রোল {r.Roll}: নম্বর পূর্ণমানের ({MarksEntryParser.Num(sheet.FullMark)}) মধ্যে নেই; আবার খসড়া করুন।" };
            students.Add(new InputStudentDto
            {
                StudentID = st.StudentID,
                StudentClassID = st.StudentClassID,
                ID = st.ID,
                Name = st.Name,
                RollNo = st.RollNo,
                MarksObtained = r.Absent ? null : r.Marks,
                Absent = r.Absent
            });
        }
        var request = new SaveInputMarksRequest
        {
            ClassID = p.ClassId,
            ExamID = p.ExamId,
            SubjectID = p.SubjectId,
            SubExamID = p.SubExamId,
            AllSubExams = false,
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
                    "exam.needMark" => "সংরক্ষণের মতো কোনো নম্বর নেই।",
                    _ => res.Error ?? "marks save failed"
                }
            };
        }
        return new ExecOutcome
        {
            Ok = true,
            Message = $"{students.Count} জনের নম্বর সংরক্ষণ হয়েছে।",
            ResultJson = JsonSerializer.Serialize(new { saved = students.Count, absent = students.Count(x => x.Absent) }, AgentStore.Json)
        };
    }
}