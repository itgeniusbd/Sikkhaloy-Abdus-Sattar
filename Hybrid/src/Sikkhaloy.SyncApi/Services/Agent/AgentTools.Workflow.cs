using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Exam;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.SyncApi.Services.Agent.Llm;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>
/// workflow_guide: read-only "how do I do X" roadmaps. Checks the school's current state (selected session) and returns
/// an ordered checklist (done / partial / todo / unknown) with links to pages the user may open and, where the
/// assistant can do the step, a prompt plus its total credit cost (action tier x model multiplier).
/// Nothing is written; no phone numbers or student names are returned.
/// </summary>
public sealed partial class AgentTools
{
    public const string StatusDone = "done";
    public const string StatusPartial = "partial";
    public const string StatusTodo = "todo";
    public const string StatusUnknown = "unknown";

    /// <summary>"page" = the assistant can open the page and press its controls (open_page / page_steps).</summary>
    private const string ViaPage = "page";

    private sealed class WfStep
    {
        public string Title = "";
        public string Route = "";
        public string? TeacherRoute;
        public string Status = StatusUnknown;
        public string Detail = "";
        public bool Optional;
        public string TierKey = AgentActionTiers.Answer;
        public string? Via;
        public string? Prompt;
    }

    public static readonly string[] Workflows = ["exam_result", "new_session", "admission", "fee", "attendance_device", "sms"];

    private static LlmToolDef WorkflowDefinition(string name) => Def(name,
        "কোনো কাজ ধাপে ধাপে কিভাবে করবে (যেমন 'রেজাল্ট কিভাবে তৈরি করবো', 'নতুন সেশন কিভাবে শুরু করবো', 'হাজিরা ডিভাইস কিভাবে চালু করবো') জানতে চাইলে এটি ডাকো। "
        + "প্রতিষ্ঠানের বর্তমান অবস্থা দেখে ক্রমানুসারে ধাপ, প্রতিটির অবস্থা (done/partial/todo/unknown), পেজ ও AI কোন ধাপ করে দিতে পারে (ক্রেডিটসহ) দেয়। অ্যাপ এটি চেকলিস্ট আকারে দেখায়। কিছু পরিবর্তন করে না।",
        Obj(("workflow", Enum("exam_result = পরীক্ষা থেকে রেজাল্ট/রেজাল্ট কার্ড, new_session = নতুন শিক্ষাবর্ষ শুরু, admission = ভর্তি, fee = ফি সেটআপ ও আদায়, attendance_device = হাজিরা ডিভাইস/RFID, sms = SMS পাঠানো",
                Workflows)),
            ("exam_name", Str("exam_result এর জন্য পরীক্ষার নাম যেভাবে বলা হয়েছে (ঐচ্ছিক; না দিলে সর্বশেষ পরীক্ষা)"))),
        "workflow");

    public async Task<string> WorkflowGuideAsync(SessionSnapshot s, JsonObject args, Func<string, int>? costOf, CancellationToken ct)
    {
        var workflow = Clean(GetString(args, "workflow")).ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
        if (!Workflows.Contains(workflow))
            return Error("workflow হবে: " + string.Join(", ", Workflows));
        costOf ??= AgentActionTiers.DefaultOf;
        var examName = Clean(GetString(args, "exam_name"));
        if (examName.Length > 80) examName = examName[..80];

        var teacher = AgentPermissionGuard.IsTeacherUser(s);
        var map = new AgentRoadmapDto { Key = workflow };
        List<WfStep> steps;
        try
        {
            steps = workflow switch
            {
                "exam_result" => await ExamRoadmapAsync(s, map, examName, teacher, ct),
                _ => await SchoolRoadmapAsync(s, map, workflow, ct)
            };
        }
        catch (SqlException)
        {
            return Error("প্রতিষ্ঠানের অবস্থা এখন দেখা যাচ্ছে না, একটু পরে আবার চেষ্টা করুন।");
        }

        var hidden = 0;
        foreach (var step in steps)
        {
            var route = teacher ? step.TeacherRoute : step.Route;
            if (string.IsNullOrEmpty(route) || SafeRoute(route) is not { } safe || !await CanOpenAsync(s, safe, ct))
            {
                hidden++;
                continue;
            }
            var doable = step.Via switch
            {
                null => false,
                ViaPage => true, // open_page / page_steps work on any page the user may open
                _ => await _guard.CanUseToolAsync(s, step.Via, null, ct)
            };
            map.Steps.Add(new AgentRoadmapStep
            {
                No = map.Steps.Count + 1,
                Title = step.Title,
                Status = step.Status,
                Detail = step.Detail,
                Optional = step.Optional,
                Route = safe,
                RouteTitle = PageTitle(safe, teacher),
                AgentPrompt = doable ? step.Prompt ?? "" : "",
                Credits = doable && !string.IsNullOrEmpty(step.Prompt) ? Math.Max(1, costOf(step.TierKey)) : 0
            });
        }
        if (map.Steps.Count == 0)
            return Error("এই কাজের পেজগুলো আপনার অনুমতিতে নেই। প্রতিষ্ঠানের অ্যাডমিনের সাথে যোগাযোগ করুন।");
        if (hidden > 0)
            map.Notes.Add($"আপনার অনুমতিতে নেই এমন {hidden}টি ধাপ দেখানো হয়নি।");
        map.Notes.Add($"প্রতিটি বার্তায় {costOf(AgentActionTiers.Answer)} ক্রেডিট; AI কোনো কাজ করে দিলে সেই কাজের মোট ক্রেডিট (তালিকায় দেখানো) কাটা হয়, ব্যর্থ হলে বাকিটা ফেরত।");

        return JsonSerializer.Serialize(new
        {
            roadmap = map,
            note = "অ্যাপ এই রোডম্যাপ চেকলিস্ট আকারে (অবস্থা, 'খুলুন' ও 'AI করে দিক' বাটনসহ) দেখাচ্ছে। উত্তরে পুরো তালিকা আবার লিখবে না; "
                   + "২-৪ লাইনে বলো কোন ধাপ বাকি/অসম্পূর্ণ এবং পরের ধাপ কী। unknown মানে সিস্টেম থেকে বোঝা যায় না।"
        }, AgentStore.Json);
    }

    private static string PageTitle(string route, bool teacher)
    {
        var pages = teacher ? AgentPageIndex.Teacher : AgentPageIndex.Office;
        return pages.FirstOrDefault(p => string.Equals(p.Route, route, StringComparison.OrdinalIgnoreCase))?.Title ?? route;
    }

    private static string Count(int done, int total) => $"{done}/{total}";

    private static string Bucket(long have, long need) => need <= 0 ? StatusUnknown : have <= 0 ? StatusTodo : have >= need ? StatusDone : StatusPartial;

    // ------------------------------------------------------------------ exam -> result

    private sealed record ClassProgress(int ClassID, string Name, int Students, int Subjects, int Entered);

    private async Task<List<WfStep>> ExamRoadmapAsync(SessionSnapshot s, AgentRoadmapDto map, string examName, bool teacher, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);

        var exams = new List<ExamOptionDto>();
        await using (var cmd = new SqlCommand("""
SELECT ExamID, ISNULL(ExamName, N'') FROM dbo.Exam_Name
WHERE SchoolID = @S AND EducationYearID = @Y
ORDER BY ISNULL(Period_StartDate, '19000101') DESC, ExamID DESC;
""", con))
        {
            cmd.CommandTimeout = 20;
            cmd.Parameters.AddWithValue("@S", s.SchoolID);
            cmd.Parameters.AddWithValue("@Y", s.EducationYearID);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                exams.Add(new ExamOptionDto { Id = r.GetInt32(0), Name = r.GetString(1).Trim() });
        }
        var exam = examName.Length > 0 ? NameMatch.Find(examName, exams) : exams.FirstOrDefault();
        var en = exam?.Name ?? (examName.Length > 0 ? examName : "");
        var quoted = en.Length > 0 ? $"'{en}' পরীক্ষার" : "পরীক্ষার";

        map.Title = en.Length > 0 ? $"রেজাল্ট তৈরির ধাপ: {en}" : "পরীক্ষা থেকে রেজাল্ট তৈরির ধাপ";
        map.Subtitle = "বর্তমান নির্বাচিত সেশনের অবস্থা";

        int subExams = 0, grades = 0, gradeClasses = 0, routines = 0, published = 0;
        var classes = new List<ClassProgress>();
        if (!teacher)
        {
            await using var cmd = new SqlCommand("""
SELECT
 (SELECT COUNT(*) FROM dbo.Exam_SubExam_Name WHERE SchoolID = @S AND EducationYearID = @Y),
 (SELECT COUNT(*) FROM dbo.Exam_Grading_System WHERE SchoolID = @S),
 (SELECT COUNT(DISTINCT ClassID) FROM dbo.Exam_Grading_Assign WHERE SchoolID = @S AND EducationYearID = @Y AND ExamID = @E),
 (SELECT COUNT(*) FROM dbo.Exam_Routine_SavedData WHERE SchoolID = @S AND EducationYearID = @Y AND ISNULL(IsActive, 1) = 1),
 (SELECT COUNT(DISTINCT ClassID) FROM dbo.Exam_Publish_Setting WHERE SchoolID = @S AND EducationYearID = @Y AND ExamID = @E AND IS_Published = 1);
WITH st AS (
    SELECT sc.ClassID, COUNT(*) AS Students
    FROM dbo.StudentsClass AS sc INNER JOIN dbo.Student AS s ON s.StudentID = sc.StudentID
    WHERE sc.SchoolID = @S AND sc.EducationYearID = @Y AND s.Status = N'Active'
    GROUP BY sc.ClassID),
fm AS (
    SELECT ClassID, COUNT(DISTINCT SubjectID) AS Subjects FROM dbo.Exam_Full_Marks
    WHERE SchoolID = @S AND EducationYearID = @Y AND ExamID = @E GROUP BY ClassID),
om AS (
    SELECT ClassID, COUNT(*) AS Entered
    FROM (SELECT DISTINCT ClassID, StudentClassID, SubjectID FROM dbo.Exam_Obtain_Marks
          WHERE SchoolID = @S AND EducationYearID = @Y AND ExamID = @E) AS x
    GROUP BY ClassID)
SELECT st.ClassID, ISNULL(c.Class, N''), st.Students, ISNULL(fm.Subjects, 0), ISNULL(om.Entered, 0)
FROM st
LEFT JOIN dbo.CreateClass AS c ON c.ClassID = st.ClassID
LEFT JOIN fm ON fm.ClassID = st.ClassID
LEFT JOIN om ON om.ClassID = st.ClassID
ORDER BY ISNULL(c.SN, 9999), c.Class;
""", con);
            cmd.CommandTimeout = 20;
            cmd.Parameters.AddWithValue("@S", s.SchoolID);
            cmd.Parameters.AddWithValue("@Y", s.EducationYearID);
            cmd.Parameters.AddWithValue("@E", exam?.Id ?? 0);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                subExams = r.GetInt32(0);
                grades = r.GetInt32(1);
                gradeClasses = r.GetInt32(2);
                routines = r.GetInt32(3);
                published = r.GetInt32(4);
            }
            if (await r.NextResultAsync(ct))
            {
                while (await r.ReadAsync(ct))
                    classes.Add(new ClassProgress(r.GetInt32(0), r.GetString(1).Trim(), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4)));
            }
        }

        var steps = new List<WfStep>();
        var noExam = exam is null ? " আগে পরীক্ষার নাম তৈরি/নির্বাচন করুন।" : "";

        // 1. exam name (+ sub-exam / grading only when missing)
        steps.Add(new WfStep
        {
            Title = "পরীক্ষার নাম তৈরি",
            Route = "/exam/names",
            Status = exam is not null ? StatusDone : StatusTodo,
            Detail = exam is not null
                ? $"'{exam.Name}' তৈরি আছে (এই সেশনে মোট {exams.Count}টি পরীক্ষা)।"
                : examName.Length > 0 ? $"'{examName}' নামে কোনো পরীক্ষা এই সেশনে নেই।" : "এই সেশনে কোনো পরীক্ষা নেই।",
            TierKey = AgentActionTiers.ExamName,
            Via = ViaPage,
            Prompt = exam is null ? (examName.Length > 0 ? $"Exam Name পেজ খুলে '{examName}' নামে পরীক্ষা যোগ করে দাও" : "Exam Name পেজ খুলে নতুন পরীক্ষা যোগ করতে সাহায্য করো") : null
        });
        if (!teacher && subExams == 0)
        {
            steps.Add(new WfStep
            {
                Title = "সাব-পরীক্ষা (যেমন সৃজনশীল/MCQ/ব্যবহারিক)",
                Route = "/exam/sub-exams",
                Status = StatusTodo,
                Optional = true,
                Detail = "এই সেশনে কোনো সাব-পরীক্ষা নেই; বিষয়ের নম্বর ভাগ করে নিতে হলে যোগ করুন।",
                TierKey = AgentActionTiers.Setting,
                Via = ViaPage,
                Prompt = "Sub-Exam পেজ খুলে সাব-পরীক্ষার নাম যোগ করতে সাহায্য করো"
            });
        }
        if (!teacher && (grades == 0 || (exam is not null && gradeClasses < classes.Count)))
        {
            steps.Add(new WfStep
            {
                Title = "গ্রেডিং সিস্টেম ও গ্রেড অ্যাসাইন",
                Route = "/exam/grading",
                Status = grades == 0 ? StatusTodo : Bucket(gradeClasses, classes.Count),
                Detail = grades == 0
                    ? "কোনো গ্রেডিং সিস্টেম তৈরি হয়নি।"
                    : $"{quoted} গ্রেড অ্যাসাইন: {Count(gradeClasses, classes.Count)} শ্রেণি।",
                TierKey = AgentActionTiers.Setting,
                Via = ViaPage,
                Prompt = "Grading পেজ খুলে গ্রেডিং সিস্টেম ঠিক করতে সাহায্য করো"
            });
        }

        steps.Add(new WfStep
        {
            Title = "অ্যাডমিট কার্ড প্রিন্ট",
            Route = "/exam/admit-card",
            Detail = "প্রিন্ট হয়েছে কিনা সিস্টেমে লেখা থাকে না।" + noExam,
            TierKey = AgentActionTiers.AdmitCard,
            Via = ViaPage,
            Prompt = $"Admit Card পেজ খুলে {quoted} অ্যাডমিট কার্ড প্রিন্ট করে দাও"
        });
        steps.Add(new WfStep
        {
            Title = "সিট প্ল্যান প্রিন্ট",
            Route = "/exam/seat-plan",
            Detail = "প্রিন্ট হয়েছে কিনা সিস্টেমে লেখা থাকে না।" + noExam,
            TierKey = AgentActionTiers.SeatPlan,
            Via = ViaPage,
            Prompt = $"Seat Plan পেজ খুলে {quoted} সিট প্ল্যান প্রিন্ট করে দাও"
        });
        steps.Add(new WfStep
        {
            Title = "পরীক্ষার রুটিন",
            Route = "/routine/exam",
            Optional = true,
            Status = routines > 0 ? StatusDone : StatusTodo,
            Detail = routines > 0 ? $"এই সেশনে {routines}টি পরীক্ষার রুটিন সংরক্ষিত আছে।" : "এই সেশনে কোনো পরীক্ষার রুটিন নেই (ঐচ্ছিক)।",
            TierKey = AgentActionTiers.ExamRoutine,
            Via = AgentToolNames.DraftExamRoutine,
            Prompt = $"{quoted} রুটিন তৈরি করে দাও"
        });
        steps.Add(new WfStep
        {
            Title = "মার্ক কালেক্ট পেপার প্রিন্ট",
            Route = "/exam/collect-paper",
            Detail = "শিক্ষকদের নম্বর লেখার কাগজ; প্রিন্ট হয়েছে কিনা সিস্টেমে লেখা থাকে না।" + noExam,
            TierKey = AgentActionTiers.CollectPaper,
            Via = ViaPage,
            Prompt = $"Mark Collect Paper পেজ খুলে {quoted} মার্ক কালেক্ট পেপার প্রিন্ট করে দাও"
        });

        var withStudents = classes.Count;
        var distributed = classes.Count(c => c.Subjects > 0);
        var missingDist = classes.Where(c => c.Subjects == 0).Select(c => c.Name).Take(5).ToList();
        steps.Add(new WfStep
        {
            Title = "পূর্ণমান বণ্টন (Marks Distribution)",
            Route = "/exam/distribution",
            Status = exam is null ? StatusTodo : Bucket(distributed, withStudents),
            Detail = exam is null ? noExam.Trim()
                : distributed == 0 ? "কোনো শ্রেণিতে এই পরীক্ষার পূর্ণমান বণ্টন হয়নি।"
                : $"{Count(distributed, withStudents)} শ্রেণিতে বণ্টন হয়েছে" + (missingDist.Count > 0 ? "; বাকি: " + string.Join(", ", missingDist) : "") + "।",
            TierKey = AgentActionTiers.MarksDistribution,
            Via = ViaPage,
            Prompt = $"Marks Distribution পেজ খুলে {quoted} পূর্ণমান বণ্টন করতে সাহায্য করো"
        });

        long expected = 0, entered = 0;
        var behind = new List<string>();
        foreach (var c in classes.Where(c => c.Subjects > 0))
        {
            var need = (long)c.Students * c.Subjects;
            expected += need;
            entered += Math.Min(need, c.Entered);
            if (c.Entered < need)
                behind.Add($"{c.Name} {Math.Min(99, c.Entered * 100 / Math.Max(1, need))}%");
        }
        var pct = expected > 0 ? (int)(entered * 100 / expected) : 0;
        steps.Add(new WfStep
        {
            Title = "নম্বর ইনপুট",
            Route = "/exam/input",
            TeacherRoute = "/teacher/marks",
            Status = teacher ? StatusUnknown : exam is null || expected == 0 ? StatusTodo : pct >= 98 ? StatusDone : entered > 0 ? StatusPartial : StatusTodo,
            Detail = teacher ? "আপনার বিষয়ের নম্বর ইনপুট করুন; তালিকা বা মার্কশিটের ছবি দিলে AI খসড়া করে দেবে।"
                : exam is null || expected == 0 ? "আগে পূর্ণমান বণ্টন করুন।"
                : $"আনুমানিক {pct}% নম্বর ইনপুট হয়েছে" + (behind.Count > 0 ? "; কম: " + string.Join(", ", behind.Take(5)) : "") + "। মার্কশিটের ছবি থেকেও ইনপুট করা যায়।",
            TierKey = AgentActionTiers.Marks,
            Via = AgentToolNames.DraftMarks,
            Prompt = $"{quoted} নম্বর ইনপুট করতে চাই"
        });
        steps.Add(new WfStep
        {
            Title = "ইনপুট করা নম্বর যাচাই",
            Route = "/exam/marks-check",
            Detail = "কোন বিষয়ে নম্বর বাকি/ভুল আছে মিলিয়ে দেখুন।" + noExam,
            TierKey = AgentActionTiers.Answer,
            Via = ViaPage,
            Prompt = $"Inputted Marks Check পেজ খুলে {quoted} নম্বর দেখাও"
        });
        steps.Add(new WfStep
        {
            Title = "রেজাল্ট পাবলিশ",
            Route = "/exam/publish",
            Status = exam is null ? StatusTodo : Bucket(published, withStudents),
            Detail = exam is null ? noExam.Trim()
                : published == 0 ? "এখনো কোনো শ্রেণির ফলাফল প্রকাশ হয়নি।"
                : $"{Count(published, withStudents)} শ্রেণির ফলাফল প্রকাশিত।",
            TierKey = AgentActionTiers.ResultPublish,
            Via = ViaPage,
            Prompt = $"Result Publish পেজ খুলে {quoted} ফলাফল প্রকাশ করে দাও"
        });
        steps.Add(new WfStep
        {
            Title = "রেজাল্ট কার্ড / টেবুলেশন / মেধা তালিকা",
            Route = "/exam/result-card",
            Status = published > 0 ? StatusUnknown : StatusTodo,
            Detail = published > 0 ? "ফলাফল প্রকাশিত; রেজাল্ট কার্ড ও মেধা তালিকা (Merit List) প্রিন্ট করুন।" : "আগে ফলাফল প্রকাশ করুন।",
            TierKey = AgentActionTiers.ResultCard,
            Via = ViaPage,
            Prompt = $"Result Card পেজ খুলে {quoted} রেজাল্ট কার্ড প্রিন্ট করে দাও"
        });
        return steps;
    }

    // ------------------------------------------------------------------ school-level roadmaps

    private async Task<Dictionary<string, decimal>> SchoolCountsAsync(SessionSnapshot s, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
DECLARE @Start DATE = (SELECT StartDate FROM dbo.Education_Year WHERE EducationYearID = @Y AND SchoolID = @S);
SELECT
 (SELECT COUNT(*) FROM dbo.Education_Year WHERE SchoolID = @S AND @Start IS NOT NULL AND StartDate > @Start) AS NextSessions,
 (SELECT COUNT(*) FROM dbo.CreateClass WHERE SchoolID = @S) AS Classes,
 (SELECT COUNT(*) FROM dbo.Subject WHERE SchoolID = @S) AS Subjects,
 (SELECT COUNT(*) FROM dbo.SubjectForGroup WHERE SchoolID = @S) AS ClassSubjects,
 (SELECT COUNT(*) FROM dbo.StudentsClass WHERE SchoolID = @S AND EducationYearID = @Y) AS Students,
 (SELECT COUNT(*) FROM dbo.StudentsClass WHERE SchoolID = @S AND EducationYearID = @Y AND Is_New = 1) AS NewAdmissions,
 (SELECT COUNT(*) FROM dbo.Income_Roles WHERE SchoolID = @S) AS Roles,
 (SELECT COUNT(*) FROM dbo.Income_Assign_Role WHERE SchoolID = @S AND EducationYearID = @Y) AS AssignedRoles,
 (SELECT COUNT(*) FROM dbo.Income_PayOrder WHERE SchoolID = @S AND EducationYearID = @Y) AS PayOrders,
 (SELECT COUNT(*) FROM dbo.Income_PayOrder WHERE SchoolID = @S AND EducationYearID = @Y AND ISNULL(PaidAmount, 0) > 0) AS PaidOrders,
 (SELECT COUNT(*) FROM dbo.Income_Discount_Record WHERE SchoolID = @S AND EducationYearID = @Y) AS Discounts,
 (SELECT COUNT(*) FROM dbo.RoutineForClass WHERE SchoolID = @S AND EducationYearID = @Y) AS RoutineCells,
 (SELECT COUNT(*) FROM dbo.Exam_Name WHERE SchoolID = @S AND EducationYearID = @Y) AS Exams,
 (SELECT COUNT(*) FROM dbo.Exam_Grading_System WHERE SchoolID = @S) AS Grades,
 (SELECT COUNT(*) FROM dbo.Student WHERE SchoolID = @S AND Status = N'Active') AS ActiveStudents,
 (SELECT COUNT(*) FROM dbo.Student WHERE SchoolID = @S AND Status = N'Active' AND ISNULL(RFID, N'') <> N'') AS StudentsRfid,
 (SELECT COUNT(*) FROM dbo.Employee_Info WHERE SchoolID = @S AND Job_Status = N'Active') AS ActiveEmployees,
 (SELECT COUNT(*) FROM dbo.Employee_Info WHERE SchoolID = @S AND Job_Status = N'Active' AND ISNULL(RFID, N'') <> N'') AS EmployeesRfid,
 (SELECT COUNT(*) FROM dbo.Attendance_Device_Setting WHERE SchoolID = @S) AS DeviceRows,
 (SELECT COUNT(*) FROM dbo.Attendance_Device_Setting WHERE SchoolID = @S AND ISNULL(Is_Device_Attendance_Enable, 0) = 1) AS DeviceOn,
 (SELECT COUNT(*) FROM dbo.Attendance_Schedule WHERE SchoolID = @S) AS Schedules,
 (SELECT COUNT(DISTINCT StudentID) FROM dbo.Attendance_Schedule_AssignStudent WHERE SchoolID = @S) AS ScheduledStudents,
 (SELECT COUNT(*) FROM dbo.Attendance_Record WHERE SchoolID = @S AND AttendanceDate >= DATEADD(DAY, -7, CAST(GETDATE() AS DATE)) AND ISNULL(IsFromDevice, 0) = 1) AS DevicePunches7d,
 ISNULL((SELECT TOP 1 SMS_Balance FROM dbo.SMS WHERE SchoolID = @S), 0) AS SmsBalance,
 (SELECT COUNT(*) FROM dbo.SMS_Template WHERE SchoolID = @S AND ISNULL(IsActive, 1) = 1) AS SmsTemplates,
 (SELECT COUNT(*) FROM dbo.SMS_Group_Name WHERE SchoolID = @S) AS SmsGroups,
 (SELECT COUNT(DISTINCT oi.SMS_Send_ID) FROM dbo.SMS_OtherInfo AS oi INNER JOIN dbo.SMS_Send_Record AS sr ON sr.SMS_Send_ID = oi.SMS_Send_ID
    WHERE oi.SchoolID = @S AND sr.Date >= DATEADD(DAY, -30, GETDATE())) AS SmsSent30d;
""", con);
        cmd.CommandTimeout = 20;
        cmd.Parameters.AddWithValue("@S", s.SchoolID);
        cmd.Parameters.AddWithValue("@Y", s.EducationYearID);
        var counts = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (await r.ReadAsync(ct))
        {
            for (var i = 0; i < r.FieldCount; i++)
                counts[r.GetName(i)] = r.IsDBNull(i) ? 0 : Convert.ToDecimal(r.GetValue(i));
        }
        return counts;
    }

    private async Task<List<WfStep>> SchoolRoadmapAsync(SessionSnapshot s, AgentRoadmapDto map, string workflow, CancellationToken ct)
    {
        var c = await SchoolCountsAsync(s, ct);
        long N(string key) => c.TryGetValue(key, out var v) ? (long)v : 0;
        WfStep Have(string title, string route, long have, string doneText, string todoText, string tier = AgentActionTiers.Setting, bool optional = false) => new()
        {
            Title = title,
            Route = route,
            Status = have > 0 ? StatusDone : StatusTodo,
            Detail = have > 0 ? doneText : todoText,
            Optional = optional,
            TierKey = tier
        };
        WfStep Rfid(string title, string route, long have, long total, string who) => new()
        {
            Title = title,
            Route = route,
            Status = Bucket(have, total),
            Detail = total == 0 ? $"কোনো সক্রিয় {who} নেই।" : $"{Count((int)have, (int)total)} জন {who}ের কার্ড (RFID) যুক্ত।",
            TierKey = AgentActionTiers.Setting
        };

        map.Subtitle = "বর্তমান নির্বাচিত সেশনের অবস্থা";
        var steps = new List<WfStep>();
        switch (workflow)
        {
            case "new_session":
                map.Title = "নতুন শিক্ষাবর্ষ (সেশন) শুরুর ধাপ";
                map.Notes.Add("নতুন সেশন তৈরির পর উপরে সেশন বদলে নিন; নিচের অবস্থা বর্তমান নির্বাচিত সেশনের।");
                steps.Add(Have("নতুন সেশন তৈরি", "/basic-settings/session", N("NextSessions"), "বর্তমান সেশনের পরের সেশন তৈরি আছে।", "বর্তমান সেশনের পরে কোনো সেশন নেই।"));
                steps.Add(Have("শ্রেণি, শাখা, গ্রুপ, শিফট", "/basic-settings/class-structure", N("Classes"), $"{N("Classes")}টি শ্রেণি আছে।", "কোনো শ্রেণি তৈরি হয়নি।"));
                steps.Add(Have("বিষয় তৈরি", "/basic-settings/subjects", N("Subjects"), $"{N("Subjects")}টি বিষয় আছে।", "কোনো বিষয় তৈরি হয়নি।"));
                steps.Add(Have("শ্রেণিতে বিষয় যুক্ত করা", "/basic-settings/assign-subjects", N("ClassSubjects"), "শ্রেণিতে বিষয় যুক্ত আছে।", "কোনো শ্রেণিতে বিষয় যুক্ত হয়নি।"));
                steps.Add(Have("শিক্ষার্থী পুনঃভর্তি / প্রমোশন", "/admission/multiple-re-admission", N("Students"), $"এই সেশনে {N("Students")} জন শিক্ষার্থী আছে।", "এই সেশনে কোনো শিক্ষার্থী নেই; আগের সেশন থেকে পুনঃভর্তি করুন।", AgentActionTiers.PageAction));
                steps.Add(Have("ফি এর খাত", "/accounts/roles", N("Roles"), $"{N("Roles")}টি খাত আছে।", "কোনো ফি এর খাত নেই।"));
                steps.Add(Have("শ্রেণিতে ফি নির্ধারণ", "/accounts/assign-roles", N("AssignedRoles"), "এই সেশনে ফি নির্ধারণ করা আছে।", "এই সেশনে কোনো শ্রেণিতে ফি নির্ধারণ হয়নি।"));
                steps.Add(Have("পে-অর্ডার তৈরি", "/accounts/pay-order", N("PayOrders"), $"এই সেশনে {N("PayOrders")}টি পে-অর্ডার আছে।", "এই সেশনে কোনো পে-অর্ডার নেই।", AgentActionTiers.PageAction));
                var routine = Have("ক্লাস রুটিন", "/routine/create", N("RoutineCells"), "এই সেশনের ক্লাস রুটিন আছে।", "এই সেশনের ক্লাস রুটিন নেই।", AgentActionTiers.Routine);
                routine.Via = AgentToolNames.DraftClassRoutine;
                routine.Prompt = "এই সেশনের ক্লাস রুটিন তৈরি করে দাও";
                steps.Add(routine);
                steps.Add(Have("পরীক্ষার নাম ও গ্রেডিং", "/exam/names", N("Exams") > 0 && N("Grades") > 0 ? 1 : 0, $"এই সেশনে {N("Exams")}টি পরীক্ষা আছে।",
                    N("Exams") == 0 ? "এই সেশনে কোনো পরীক্ষা তৈরি হয়নি।" : "গ্রেডিং সিস্টেম নেই।", AgentActionTiers.ExamName));
                break;

            case "admission":
                map.Title = "নতুন শিক্ষার্থী ভর্তির ধাপ";
                steps.Add(new WfStep
                {
                    Title = "শিক্ষার্থী ভর্তি (তথ্য সংরক্ষণ)",
                    Route = "/students/new",
                    Status = N("NewAdmissions") > 0 ? StatusDone : StatusTodo,
                    Detail = N("NewAdmissions") > 0 ? $"এই সেশনে নতুন ভর্তি {N("NewAdmissions")} জন।" : "এই সেশনে এখনো নতুন ভর্তি নেই।",
                    TierKey = AgentActionTiers.PageAction,
                    Via = ViaPage,
                    Prompt = "নতুন শিক্ষার্থী ভর্তির পেজ খুলে দাও"
                });
                steps.Add(new WfStep { Title = "ভর্তি ফরম প্রিন্ট", Route = "/admission/print-form", Optional = true, Detail = "প্রিন্ট হয়েছে কিনা সিস্টেমে লেখা থাকে না।", TierKey = AgentActionTiers.PageAction });
                steps.Add(new WfStep
                {
                    Title = "ভর্তি ফি আদায় ও রসিদ",
                    Route = "/accounts/collect",
                    Detail = "শিক্ষার্থীর আইডি/নাম বললে AI ফি আদায়ের খসড়া করে দেবে (নিশ্চিত করলে তবেই সংরক্ষণ)।",
                    TierKey = AgentActionTiers.Fee,
                    Via = AgentToolNames.DraftFeeCollect,
                    Prompt = "নতুন ভর্তি হওয়া শিক্ষার্থীর ফি আদায় করতে চাই"
                });
                steps.Add(new WfStep { Title = "আইডি কার্ড প্রিন্ট", Route = "/student-info/id-cards", Optional = true, Detail = "প্রিন্ট হয়েছে কিনা সিস্টেমে লেখা থাকে না।", TierKey = AgentActionTiers.PageAction });
                steps.Add(new WfStep { Title = "শিক্ষার্থী/অভিভাবক লগইন (Signup)", Route = "/student-info/signup", Optional = true, Detail = "অ্যাপে লগইনের জন্য অ্যাকাউন্ট তৈরি করুন।", TierKey = AgentActionTiers.PageAction });
                var srfid = Rfid("হাজিরা কার্ড (RFID) যুক্ত", "/attendance/student/rfid", N("StudentsRfid"), N("ActiveStudents"), "শিক্ষার্থী");
                srfid.Optional = true;
                steps.Add(srfid);
                break;

            case "fee":
                map.Title = "ফি সেটআপ ও আদায়ের ধাপ";
                steps.Add(Have("ফি এর খাত তৈরি", "/accounts/roles", N("Roles"), $"{N("Roles")}টি খাত আছে।", "কোনো ফি এর খাত নেই।"));
                steps.Add(Have("শ্রেণিতে ফি নির্ধারণ", "/accounts/assign-roles", N("AssignedRoles"), "এই সেশনে ফি নির্ধারণ করা আছে।", "এই সেশনে কোনো শ্রেণিতে ফি নির্ধারণ হয়নি।"));
                steps.Add(Have("পে-অর্ডার তৈরি", "/accounts/pay-order", N("PayOrders"), $"এই সেশনে {N("PayOrders")}টি পে-অর্ডার আছে।", "এই সেশনে কোনো পে-অর্ডার নেই।", AgentActionTiers.PageAction));
                steps.Add(Have("ছাড় (Concession)", "/accounts/concession", N("Discounts"), $"এই সেশনে {N("Discounts")}টি ছাড় দেওয়া আছে।", "কোনো ছাড় দেওয়া হয়নি (দরকার হলে)।", optional: true));
                steps.Add(new WfStep
                {
                    Title = "ফি আদায় ও রসিদ",
                    Route = "/accounts/collect",
                    Status = N("PayOrders") == 0 ? StatusTodo : N("PaidOrders") > 0 ? StatusPartial : StatusTodo,
                    Detail = N("PayOrders") == 0 ? "আগে পে-অর্ডার তৈরি করুন।" : $"{Count((int)N("PaidOrders"), (int)N("PayOrders"))} পে-অর্ডারে আদায় হয়েছে।",
                    TierKey = AgentActionTiers.Fee,
                    Via = AgentToolNames.DraftFeeCollect,
                    Prompt = "একজন শিক্ষার্থীর ফি আদায় করতে চাই"
                });
                steps.Add(new WfStep
                {
                    Title = "বকেয়া দেখা",
                    Route = "/accounts/reports/current-due",
                    Detail = "শ্রেণিভিত্তিক বর্তমান বকেয়া।",
                    TierKey = AgentActionTiers.Answer,
                    Via = AgentToolNames.DuesSummary,
                    Prompt = "বর্তমান বকেয়ার সারসংক্ষেপ দেখাও"
                });
                steps.Add(new WfStep
                {
                    Title = "বকেয়া SMS",
                    Route = "/accounts/reports/current-due",
                    Optional = true,
                    Detail = "অভিভাবকদের বকেয়ার SMS (SMS ব্যালেন্স আলাদাভাবে কাটে)।",
                    TierKey = AgentActionTiers.Sms,
                    Via = AgentToolNames.DraftDueSms,
                    Prompt = "বকেয়া আছে এমন শিক্ষার্থীদের অভিভাবকদের SMS পাঠাতে চাই"
                });
                break;

            case "attendance_device":
                map.Title = "হাজিরা ডিভাইস (RFID/ফিঙ্গার) চালুর ধাপ";
                steps.Add(new WfStep
                {
                    Title = "ডিভাইস হাজিরা সেটিং চালু",
                    Route = "/attendance/settings",
                    Status = N("DeviceOn") > 0 ? StatusDone : N("DeviceRows") > 0 ? StatusPartial : StatusTodo,
                    Detail = N("DeviceOn") > 0 ? "ডিভাইস হাজিরা চালু আছে।" : N("DeviceRows") > 0 ? "সেটিং আছে কিন্তু ডিভাইস হাজিরা বন্ধ।" : "হাজিরা সেটিং করা হয়নি।",
                    TierKey = AgentActionTiers.Setting,
                    Via = ViaPage,
                    Prompt = "Attendance Settings পেজ খুলে ডিভাইস হাজিরা চালু করতে সাহায্য করো"
                });
                steps.Add(new WfStep
                {
                    Title = "হাজিরার সময়সূচি ও শিক্ষার্থী যুক্ত",
                    Route = "/attendance/schedule",
                    Status = N("Schedules") == 0 ? StatusTodo : Bucket(N("ScheduledStudents"), N("ActiveStudents")),
                    Detail = N("Schedules") == 0 ? "কোনো সময়সূচি নেই।" : $"{N("Schedules")}টি সময়সূচি; {Count((int)N("ScheduledStudents"), (int)N("ActiveStudents"))} জন শিক্ষার্থী যুক্ত।",
                    TierKey = AgentActionTiers.Setting
                });
                steps.Add(Rfid("শিক্ষার্থীর কার্ড (RFID)", "/attendance/student/rfid", N("StudentsRfid"), N("ActiveStudents"), "শিক্ষার্থী"));
                steps.Add(Rfid("শিক্ষক/কর্মচারীর কার্ড (RFID)", "/attendance/employee/rfid", N("EmployeesRfid"), N("ActiveEmployees"), "কর্মচারী"));
                steps.Add(new WfStep { Title = "ডিভাইস সংযোগ নির্দেশিকা", Route = "/attendance/guideline", Detail = "ডিভাইস ইন্টারনেটে যুক্ত করে সার্ভারের সাথে সংযোগ দিন।", TierKey = AgentActionTiers.Answer });
                steps.Add(new WfStep { Title = "হাজিরা ডিসপ্লে", Route = "/attendance/display", Optional = true, Detail = "গেটে স্ক্রিনে লাইভ হাজিরা দেখাতে।", TierKey = AgentActionTiers.Answer });
                steps.Add(new WfStep
                {
                    Title = "ডিভাইস থেকে হাজিরা আসছে কিনা যাচাই",
                    Route = "/attendance/student/records",
                    Status = N("DevicePunches7d") > 0 ? StatusDone : StatusTodo,
                    Detail = N("DevicePunches7d") > 0 ? $"গত ৭ দিনে ডিভাইস থেকে {N("DevicePunches7d")}টি হাজিরা এসেছে।" : "গত ৭ দিনে ডিভাইস থেকে কোনো হাজিরা আসেনি।",
                    TierKey = AgentActionTiers.Answer,
                    Via = AgentToolNames.AttendanceToday,
                    Prompt = "আজকের উপস্থিতি দেখাও"
                });
                break;

            case "sms":
                map.Title = "SMS পাঠানোর ধাপ";
                var balance = c.TryGetValue("SmsBalance", out var b) ? b : 0;
                steps.Add(new WfStep
                {
                    Title = "SMS ব্যালেন্স রিচার্জ",
                    Route = "/sms/recharge",
                    Status = balance > 0 ? StatusDone : StatusTodo,
                    Detail = balance > 0 ? $"বর্তমান ব্যালেন্স {balance:0.##} SMS।" : "SMS ব্যালেন্স নেই; আগে রিচার্জ করুন।",
                    TierKey = AgentActionTiers.Answer
                });
                steps.Add(Have("SMS টেমপ্লেট", "/sms/templates", N("SmsTemplates"), $"{N("SmsTemplates")}টি টেমপ্লেট চালু আছে।", "কোনো টেমপ্লেট নেই (দরকার হলে)।", optional: true));
                steps.Add(Have("কন্টাক্ট গ্রুপ", "/sms/contacts", N("SmsGroups"), $"{N("SmsGroups")}টি গ্রুপ আছে।", "কোনো কন্টাক্ট গ্রুপ নেই (শিক্ষার্থী/শিক্ষক ছাড়া অন্যদের জন্য)।", optional: true));
                steps.Add(new WfStep
                {
                    Title = "SMS পাঠানো",
                    Route = "/sms/send",
                    Status = N("SmsSent30d") > 0 ? StatusDone : StatusTodo,
                    Detail = (N("SmsSent30d") > 0 ? $"গত ৩০ দিনে {N("SmsSent30d")} বার SMS পাঠানো হয়েছে।" : "গত ৩০ দিনে কোনো SMS পাঠানো হয়নি।")
                             + " SMS খরচ SMS ব্যালেন্স থেকে আলাদাভাবে কাটে।",
                    TierKey = AgentActionTiers.Sms,
                    Via = AgentToolNames.DraftSms,
                    Prompt = "শিক্ষার্থীদের অভিভাবকদের একটি SMS পাঠাতে চাই"
                });
                steps.Add(new WfStep { Title = "SMS রিপোর্ট", Route = "/sms/records", Detail = "কোন SMS গেছে/যায়নি দেখুন।", TierKey = AgentActionTiers.Answer });
                break;
        }
        return steps;
    }
}
