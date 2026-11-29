using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Sms;
using Sikkhaloy.Shared.Students;
using Sikkhaloy.SyncApi.Services.Agent.Llm;

namespace Sikkhaloy.SyncApi.Services.Agent;

public static class AgentToolNames
{
    public const string ListClasses = "list_classes";
    public const string ListSmsGroups = "list_sms_groups";
    public const string ListTeachers = "list_teachers";
    public const string GetSmsBalance = "get_sms_balance";
    public const string DraftNotice = "draft_notice";
    public const string DraftHomework = "draft_homework";
    public const string DraftSms = "draft_sms";
    public const string MarksOptions = "marks_options";
    public const string DraftMarks = "draft_marks";
    public const string AttendanceToday = "attendance_today";
    public const string DuesSummary = "dues_summary";
    public const string ResultsSummary = "results_summary";
    public const string FindPage = "find_page";
    public const string DraftAbsentSms = "draft_absent_sms";
    public const string DraftDueSms = "draft_due_sms";
    public const string FeeDues = "fee_dues";
    public const string DraftFeeCollect = "draft_fee_collect";
    public const string RoutineOptions = "routine_options";
    public const string DraftClassRoutine = "draft_class_routine";
    public const string ExamRoutineOptions = "exam_routine_options";
    public const string DraftExamRoutine = "draft_exam_routine";
    /// <summary>শিক্ষার্থীর রিপোর্ট (Student_Fault) for one / some students or a whole class. Tier 2.</summary>
    public const string DraftStudentReport = "draft_student_report";
    /// <summary>Typed corrections to an open photo-routine card (no new photo read; the same card is updated).</summary>
    public const string EditPhotoRoutine = "edit_photo_routine";
    public const string OpenPage = "open_page";
    public const string PageSteps = "page_steps";
    public const string WorkflowGuide = "workflow_guide";

    public static readonly string[] All =
    [
        ListClasses, ListSmsGroups, ListTeachers, GetSmsBalance, MarksOptions,
        AttendanceToday, DuesSummary, ResultsSummary, FindPage, WorkflowGuide, FeeDues, RoutineOptions, ExamRoutineOptions,
        DraftNotice, DraftHomework, DraftSms, DraftMarks, DraftAbsentSms, DraftDueSms, DraftFeeCollect, DraftClassRoutine, DraftExamRoutine,
        DraftStudentReport, EditPhotoRoutine, OpenPage, PageSteps
    ];

    /// <summary>Tools carried out by the app itself (open a page / act on the open page); nothing runs on the server.</summary>
    public static bool IsClientAction(string name) => name is OpenPage or PageSteps;

    public static bool IsDraft(string name) => name is DraftNotice or DraftHomework or DraftSms or DraftMarks or DraftAbsentSms or DraftDueSms
        or DraftFeeCollect or DraftClassRoutine or DraftExamRoutine or DraftStudentReport;

    /// <summary>Read helpers used while preparing a draft (calling them does not make a turn billable on its own).</summary>
    public static bool IsDraftHelper(string name) => name is ListClasses or ListSmsGroups or ListTeachers or GetSmsBalance or MarksOptions
        or FeeDues or RoutineOptions or ExamRoutineOptions;

    public static string KindOf(string name) => name switch
    {
        DraftNotice => "notice",
        DraftHomework => "homework",
        DraftSms or DraftAbsentSms or DraftDueSms => "sms",
        DraftMarks => "marks",
        DraftFeeCollect => "fee",
        DraftClassRoutine => "routine",
        DraftExamRoutine => "examroutine",
        DraftStudentReport => "studentreport",
        _ => ""
    };

    public static string TaskKeyOf(string name) => name switch
    {
        DraftNotice => AiTaskKeys.Notice,
        DraftHomework => AiTaskKeys.Homework,
        DraftSms or DraftAbsentSms or DraftDueSms => AiTaskKeys.Sms,
        DraftMarks => AiTaskKeys.Marks,
        DraftFeeCollect => AiTaskKeys.Fee,
        DraftClassRoutine => AiTaskKeys.Routine,
        DraftExamRoutine => AiTaskKeys.ExamRoutine,
        DraftStudentReport => AiTaskKeys.StudentReport,
        _ => AiTaskKeys.Answer
    };
}

/// <summary>Validated notice / homework payload stored in AI_Agent_Action.PayloadJson.</summary>
public sealed class NoticePayload
{
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public bool IsHomework { get; set; }
    public List<int> ClassIds { get; set; } = [];
    public List<string> ClassNames { get; set; } = [];
}

/// <summary>Validated SMS payload. Holds server-resolved recipient ids only, never phone numbers.</summary>
public sealed class SmsPayload
{
    public string Text { get; set; } = "";
    /// <summary>students / teachers / contacts</summary>
    public string Audience { get; set; } = "students";
    public List<int> ClassIds { get; set; } = [];
    public List<string> ClassNames { get; set; } = [];
    public List<int> GroupIds { get; set; } = [];
    public List<int> TeacherIds { get; set; } = [];
    /// <summary>StudentIDs / EmployeeIDs / SMS_NumberIDs (by audience).</summary>
    public List<int> RecipientIds { get; set; } = [];
    public int ValidPhones { get; set; }
    public int InvalidPhones { get; set; }
    public int Parts { get; set; }
}

public sealed class DraftOutcome
{
    public bool Ok { get; set; }
    /// <summary>Bengali message for the user / LLM when the draft cannot be prepared.</summary>
    public string? Error { get; set; }
    public string PayloadJson { get; set; } = "{}";
    /// <summary>Normalised arguments (for "Edit" in the panel). No phone numbers.</summary>
    public string ArgsJson { get; set; } = "{}";
    public AgentConfirmCard Card { get; set; } = new();
    /// <summary>Overrides <see cref="AgentToolNames.TaskKeyOf"/> for pricing (e.g. ocr_marks for a photo-based marks card).</summary>
    public string? TaskKey { get; set; }
    public int RecipientCount { get; set; }
    public int SmsTotal { get; set; }
}

public sealed class ExecOutcome
{
    public bool Ok { get; set; }
    public bool Partial { get; set; }
    public string? Error { get; set; }
    public string Message { get; set; } = "";
    public int Sent { get; set; }
    public int Failed { get; set; }
    public string ResultJson { get; set; } = "{}";
    /// <summary>Links shown under the result (e.g. the money receipt). Only routes the user may open.</summary>
    public List<AgentLinkDto> Links { get; set; } = [];
}

/// <summary>
/// The agent's tools. Read tools return small JSON for the LLM (no phone numbers). Draft tools only validate and
/// build a confirm card; nothing is saved or sent until <see cref="ExecuteAsync"/> runs after the user confirms.
/// Every query is scoped to the JWT school / education year.
/// </summary>
public sealed partial class AgentTools
{
    public const int MaxTitle = 200;
    public const int MaxNoticeBody = 6000;
    public const int MaxSmsText = 700;
    private const int MaxListRows = 300;

    private readonly EduConnectionFactory _connections;
    private readonly MasterDataService _masters;
    private readonly SmsOfficeService _sms;
    private readonly StudentManagementService _studentMgmt;
    private readonly AgentPermissionGuard _guard;
    private readonly ExamService _exams;
    private readonly TeacherPortalService _teacher;
    private readonly ReportsService _reports;
    private readonly PaymentSmsService _paymentSms;
    private readonly AccountsService _accounts;
    private readonly RoutineService _routines;
    private readonly ClassStructureService _structure;
    private readonly StudentInfoService _studentInfo;

    public AgentTools(
        EduConnectionFactory connections, MasterDataService masters, SmsOfficeService sms,
        StudentManagementService studentMgmt, AgentPermissionGuard guard, ExamService exams, TeacherPortalService teacher,
        ReportsService reports, PaymentSmsService paymentSms, AccountsService accounts, RoutineService routines,
        ClassStructureService structure, StudentInfoService studentInfo)
    {
        _studentInfo = studentInfo;
        _accounts = accounts;
        _routines = routines;
        _structure = structure;
        _reports = reports;
        _paymentSms = paymentSms;
        _connections = connections;
        _masters = masters;
        _sms = sms;
        _studentMgmt = studentMgmt;
        _guard = guard;
        _exams = exams;
        _teacher = teacher;
    }

    // ------------------------------------------------------------------ definitions

    public async Task<List<LlmToolDef>> DefinitionsAsync(SessionSnapshot s, CancellationToken ct)
    {
        var list = new List<LlmToolDef>();
        foreach (var name in AgentToolNames.All)
        {
            if (await _guard.CanUseToolAsync(s, name, null, ct))
                list.Add(Definition(name));
        }
        return list;
    }

    private static LlmToolDef Definition(string name) => name switch
    {
        AgentToolNames.ListClasses => Def(name, "এই প্রতিষ্ঠানের সব শ্রেণির তালিকা (id, name)। শ্রেণির id কখনো অনুমান করবে না, এটি থেকে নেবে।", Obj()),
        AgentToolNames.ListSmsGroups => Def(name, "SMS কন্টাক্ট গ্রুপের তালিকা (id, name, contacts সংখ্যা)। ফোন নম্বর দেয় না।", Obj()),
        AgentToolNames.ListTeachers => Def(name, "সক্রিয় শিক্ষক/কর্মচারীর তালিকা (id, name, designation)। ফোন নম্বর দেয় না।", Obj()),
        AgentToolNames.GetSmsBalance => Def(name, "প্রতিষ্ঠানের বর্তমান SMS ব্যালেন্স।", Obj()),
        AgentToolNames.DraftNotice => Def(name,
            "শিক্ষার্থীদের জন্য নোটিশের খসড়া ও নিশ্চিতকরণ কার্ড তৈরি করে। কিছু সংরক্ষণ হয় না; ব্যবহারকারী কার্ডে 'নিশ্চিত করুন' চাপলে তবেই সংরক্ষণ হবে।",
            Obj(("title", Str("নোটিশের শিরোনাম (সংক্ষিপ্ত)")), ("body", Str("নোটিশের পূর্ণ লেখা")),
                ("class_ids", IntArr("যে শ্রেণিগুলোর জন্য (list_classes থেকে id)"))),
            "title", "body", "class_ids"),
        AgentToolNames.DraftHomework => Def(name,
            "হোমওয়ার্কের (বাড়ির কাজ) খসড়া ও নিশ্চিতকরণ কার্ড তৈরি করে। ব্যবহারকারী নিশ্চিত না করা পর্যন্ত কিছু সংরক্ষণ হয় না।",
            Obj(("title", Str("হোমওয়ার্কের শিরোনাম, যেমন বিষয় ও তারিখ")), ("body", Str("হোমওয়ার্কের বিস্তারিত")),
                ("class_ids", IntArr("যে শ্রেণিগুলোর জন্য (list_classes থেকে id)"))),
            "title", "body", "class_ids"),
        AgentToolNames.DraftSms => Def(name,
            "SMS এর খসড়া ও নিশ্চিতকরণ কার্ড তৈরি করে (প্রাপক সংখ্যা, SMS খরচ, ব্যালেন্স দেখায়)। ব্যবহারকারী নিশ্চিত না করা পর্যন্ত SMS যায় না। সরাসরি ফোন নম্বরে পাঠানো সমর্থিত নয়।",
            Obj(("text", Str("SMS এর লেখা (বাংলায় প্রতি ৭০ অক্ষরে ১টি SMS, ইংরেজিতে ১৬০)")),
                ("audience", Enum("কাদের কাছে: students = শ্রেণির শিক্ষার্থী/অভিভাবক, teachers = শিক্ষক, contacts = কন্টাক্ট গ্রুপ", "students", "teachers", "contacts")),
                ("class_ids", IntArr("audience=students হলে শ্রেণির id")),
                ("teacher_ids", IntArr("audience=teachers হলে নির্দিষ্ট শিক্ষকের id; খালি রাখলে সব সক্রিয় শিক্ষক")),
                ("group_ids", IntArr("audience=contacts হলে কন্টাক্ট গ্রুপের id"))),
            "text", "audience"),
        AgentToolNames.MarksOptions => Def(name,
            "নম্বর ইনপুটের জন্য পরীক্ষা, শ্রেণি, বিষয়, sub-exam, শাখা/গ্রুপ/শিফটের তালিকা (id, name)। ধাপে ধাপে ডাকো: আগে কিছু না দিয়ে (পরীক্ষা), তারপর exam_id (শ্রেণি), তারপর exam_id+class_id (বিষয়), তারপর subject_id সহ (sub-exam)। "
            + "নাম জানলে exam_name / class_name / subject_name দিলে সার্ভার বানান ভুলসহ মিলিয়ে matched এ id দেয় (যেমন 'GENARAL KNOWDEGE' = General Knowledge, 'চতুর্থ' = Four)।",
            Obj(("exam_id", Int("পরীক্ষার id (ঐচ্ছিক)")), ("class_id", Int("শ্রেণির id (ঐচ্ছিক)")), ("subject_id", Int("বিষয়ের id (ঐচ্ছিক)")),
                ("exam_name", Str("পরীক্ষার নাম যেভাবে লেখা (ঐচ্ছিক)")), ("class_name", Str("শ্রেণির নাম যেভাবে লেখা (ঐচ্ছিক)")), ("subject_name", Str("বিষয়ের নাম যেভাবে লেখা (ঐচ্ছিক)")))),
        AgentToolNames.DraftMarks => Def(name,
            "পরীক্ষার নম্বর ইনপুটের প্রিভিউ টেবিল ও নিশ্চিতকরণ কার্ড তৈরি করে (রোল মিলিয়ে, প্রতিটি sub-exam এর পূর্ণমান/অনুপস্থিত/লক যাচাই করে)। নিশ্চিত না করা পর্যন্ত কিছু সংরক্ষণ হয় না। "
            + "বিষয়ের sub-exam (যেমন সাবজেক্টিভ/অবজেক্টিভ/প্র্যাক্টিক্যাল) থাকলে সব কলাম একই কার্ডে: sub_exam_ids কলামের ক্রমে, entries প্রতি লাইনে 'রোল:নম্বর1/নম্বর2/...'।",
            Obj(("exam_id", Int("পরীক্ষার id (marks_options থেকে)")), ("class_id", Int("শ্রেণির id")), ("subject_id", Int("বিষয়ের id")),
                ("sub_exam_ids", IntArr("বিষয়ের sub-exam থাকলে বাধ্যতামূলক: entries এর নম্বর-কলামগুলোর sub-exam id, বাম থেকে ক্রমানুসারে (একটি কলাম হলে একটিই id)")),
                ("sub_exam_id", Int("পুরনো একক sub-exam id (sub_exam_ids না দিলে)")),
                ("columns", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "sub_exam_ids না জানলে কলামগুলোর শিরোনাম ক্রমানুসারে (যেমন [\"সাবজেক্টিভ\",\"অবজেক্টিভ\"]); সার্ভার sub-exam এর সাথে মিলাবে" }),
                ("section_id", Int("শাখার id (ঐচ্ছিক)")), ("group_id", Int("গ্রুপের id (ঐচ্ছিক)")), ("shift_id", Int("শিফটের id (ঐচ্ছিক)")),
                ("entries", Str("ব্যবহারকারীর দেওয়া রোল ও নম্বরের তালিকা হুবহু। sub-exam নেই/একটি: \"1:45, 2:38, 3:ab\"। একাধিক sub-exam: প্রতি লাইনে (বা ; দিয়ে আলাদা) একজন \"1:46/25; 2:70/30; 4:ab\" (কলাম sub_exam_ids এর ক্রমে; ফাঁকা ঘর _ ; ab = অনুপস্থিত, শুধু ab দিলে সব কলামে অনুপস্থিত); বাংলা অঙ্কও চলবে")),
                ("source", Enum("নম্বর কোথা থেকে: text = টাইপ/পেস্ট (ডিফল্ট), ocr = আগে পাঠানো মার্কশিটের ছবি থেকে পড়া", "text", "ocr")),
                ("low_rolls", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "ছবি থেকে পড়ার সময় অনিশ্চিত রোলগুলো (শুধু source=ocr হলে); একটি ঘর হলে \"রোল#কলাম\" যেমন \"3#2\"" })),
            "exam_id", "class_id", "subject_id", "entries"),
        AgentToolNames.OpenPage or AgentToolNames.PageSteps => PageDefinition(name),
        AgentToolNames.WorkflowGuide => WorkflowDefinition(name),
        AgentToolNames.EditPhotoRoutine => PhotoEditDefinition(name),
        AgentToolNames.DraftStudentReport => StudentReportDefinition(name),
        _ => InsightDefinition(name)
    };

    private static LlmToolDef Def(string name, string description, JsonObject parameters, params string[] required)
    {
        if (required.Length > 0)
            parameters["required"] = new JsonArray(required.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray());
        return new LlmToolDef { Name = name, Description = description, Parameters = parameters };
    }

    private static JsonObject Obj(params (string Name, JsonObject Schema)[] props)
    {
        var p = new JsonObject();
        foreach (var (n, schema) in props)
            p[n] = schema;
        return new JsonObject { ["type"] = "object", ["properties"] = p };
    }

    private static JsonObject Str(string d) => new() { ["type"] = "string", ["description"] = d };
    private static JsonObject Int(string d) => new() { ["type"] = "integer", ["description"] = d };
    private static JsonObject IntArr(string d) => new() { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "integer" }, ["description"] = d };
    private static JsonObject Enum(string d, params string[] values) => new()
    {
        ["type"] = "string",
        ["description"] = d,
        ["enum"] = new JsonArray(values.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray())
    };

    // ------------------------------------------------------------------ read tools

    public async Task<string> RunReadAsync(SessionSnapshot s, string name, string? argsJson, CancellationToken ct)
    {
        JsonObject args;
        try
        {
            args = JsonNode.Parse(string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            args = new JsonObject();
        }
        switch (name)
        {
            case AgentToolNames.MarksOptions:
                return await MarksOptionsAsync(s, args, ct);
            case AgentToolNames.AttendanceToday:
                return await AttendanceTodayAsync(s, args, ct);
            case AgentToolNames.DuesSummary:
                return await DuesSummaryAsync(s, args, ct);
            case AgentToolNames.ResultsSummary:
                return await ResultsSummaryAsync(s, args, ct);
            case AgentToolNames.FindPage:
                return await FindPageAsync(s, args, ct);
            case AgentToolNames.WorkflowGuide:
                return await WorkflowGuideAsync(s, args, null, ct);
            case AgentToolNames.FeeDues:
                return await FeeDuesAsync(s, args, ct);
            case AgentToolNames.RoutineOptions:
                return await RoutineOptionsAsync(s, args, ct);
            case AgentToolNames.ExamRoutineOptions:
                return await ExamRoutineOptionsAsync(s, args, ct);
            case AgentToolNames.ListClasses:
            {
                var classes = await AllowedClassesAsync(s, ct);
                return JsonSerializer.Serialize(new
                {
                    classes = classes.OrderBy(c => c.SortOrder).Take(MaxListRows).Select(c => new { id = c.ClassID, name = c.Name })
                }, AgentStore.Json);
            }
            case AgentToolNames.GetSmsBalance:
            {
                var b = await _sms.GetBalanceAsync(s, ct);
                return JsonSerializer.Serialize(new { smsBalance = b.Balance, testMode = b.LocalMode }, AgentStore.Json);
            }
            case AgentToolNames.ListTeachers:
            {
                var teachers = await _sms.GetTeachersAsync(s, ct);
                return JsonSerializer.Serialize(new
                {
                    total = teachers.Count,
                    teachers = teachers.Take(MaxListRows).Select(t => new { id = t.EmployeeID, name = t.Name, designation = t.Designation })
                }, AgentStore.Json);
            }
            case AgentToolNames.ListSmsGroups:
            {
                var groups = await _sms.GetGroupsAsync(s, ct);
                var counts = await GroupCountsAsync(s.SchoolID, ct);
                return JsonSerializer.Serialize(new
                {
                    groups = groups.Take(MaxListRows).Select(g => new
                    {
                        id = g.SMS_GroupID,
                        name = g.GroupName,
                        contacts = counts.TryGetValue(g.SMS_GroupID, out var n) ? n : 0
                    })
                }, AgentStore.Json);
            }
            default:
                return Error("unknown tool");
        }
    }

    internal static string Error(string message) => JsonSerializer.Serialize(new { error = message }, AgentStore.Json);

    // ------------------------------------------------------------------ drafts

    /// <param name="rawUserText">The current chat message before phone masking (server-side only; used to restore
    /// pasted marks lists that the mask hid). Null for panel re-proposals.</param>
    public async Task<DraftOutcome> PrepareDraftAsync(SessionSnapshot s, string name, string? argsJson, AiSettings settings, string? rawUserText, CancellationToken ct)
    {
        JsonObject args;
        try
        {
            args = JsonNode.Parse(string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            return Fail("আর্গুমেন্ট পড়া যায়নি।");
        }

        return name switch
        {
            AgentToolNames.DraftNotice => await DraftNoticeAsync(s, args, homework: false, ct),
            AgentToolNames.DraftHomework => await DraftNoticeAsync(s, args, homework: true, ct),
            AgentToolNames.DraftSms => await DraftSmsAsync(s, args, settings, ct),
            AgentToolNames.DraftMarks => await DraftMarksAsync(s, args, rawUserText, ct),
            AgentToolNames.DraftAbsentSms => await DraftAbsentSmsAsync(s, args, settings, ct),
            AgentToolNames.DraftDueSms => await DraftDueSmsAsync(s, args, settings, ct),
            AgentToolNames.DraftFeeCollect => await DraftFeeCollectAsync(s, args, ct),
            AgentToolNames.DraftClassRoutine => await DraftClassRoutineAsync(s, args, ct),
            AgentToolNames.DraftExamRoutine => await DraftExamRoutineAsync(s, args, ct),
            AgentToolNames.DraftStudentReport => await DraftStudentReportAsync(s, args, ct),
            _ => Fail("অজানা টুল।")
        };
    }

    private async Task<DraftOutcome> DraftNoticeAsync(SessionSnapshot s, JsonObject args, bool homework, CancellationToken ct)
    {
        var title = Clean(GetString(args, "title"));
        var body = Clean(GetString(args, "body"), keepNewLines: true);
        if (title.Length == 0)
            return Fail("শিরোনাম দরকার।");
        if (title.Length > MaxTitle)
            return Fail($"শিরোনাম সর্বোচ্চ {MaxTitle} অক্ষর হতে পারে।");
        if (body.Length > MaxNoticeBody)
            return Fail($"লেখা সর্বোচ্চ {MaxNoticeBody} অক্ষর হতে পারে।");
        if (BanglaText.ContainsPhone(title) || BanglaText.ContainsPhone(body))
            return Fail("নোটিশে ফোন নম্বর দেওয়া যাবে না।");

        var (classIds, classNames, error) = await ResolveClassesAsync(s, GetInts(args, "class_ids"), ct);
        if (error is not null)
            return Fail(error);

        var payload = new NoticePayload { Title = title, Body = body, IsHomework = homework, ClassIds = classIds, ClassNames = classNames };
        var tool = homework ? AgentToolNames.DraftHomework : AgentToolNames.DraftNotice;
        return new DraftOutcome
        {
            Ok = true,
            PayloadJson = JsonSerializer.Serialize(payload, AgentStore.Json),
            ArgsJson = JsonSerializer.Serialize(new { title, body, class_ids = classIds }, AgentStore.Json),
            Card = new AgentConfirmCard
            {
                ToolName = tool,
                Kind = AgentToolNames.KindOf(tool),
                Title = title,
                Text = body,
                ClassIds = classIds,
                ClassNames = classNames
            }
        };
    }

    private async Task<DraftOutcome> DraftSmsAsync(SessionSnapshot s, JsonObject args, AiSettings settings, CancellationToken ct)
    {
        var text = Clean(GetString(args, "text"), keepNewLines: true);
        var audience = Clean(GetString(args, "audience")).ToLowerInvariant();
        if (audience.Length == 0)
            audience = "students";
        if (text.Length == 0)
            return Fail("SMS এর লেখা দরকার।");
        if (text.Length > MaxSmsText)
            return Fail($"SMS সর্বোচ্চ {MaxSmsText} অক্ষর হতে পারে।");
        if (audience is not ("students" or "teachers" or "contacts"))
            return Fail("প্রাপক হতে পারে শুধু students, teachers অথবা contacts।");
        if (!await _guard.CanUseToolAsync(s, AgentToolNames.DraftSms, audience, ct))
            return Fail("এই প্রাপকদের কাছে SMS পাঠানোর অনুমতি আপনার নেই।");

        var payload = new SmsPayload { Text = text, Audience = audience, Parts = SmsOfficeService.SmsCount(text) };
        var names = new List<(int Id, string Name, string? Phone)>();
        await using var con = _connections.Create();
        await con.OpenAsync(ct);

        if (audience == "students")
        {
            var (classIds, classNames, error) = await ResolveClassesAsync(s, GetInts(args, "class_ids"), ct);
            if (error is not null)
                return Fail(error);
            payload.ClassIds = classIds;
            payload.ClassNames = classNames;
            await using var cmd = new SqlCommand($"""
SELECT DISTINCT Student.StudentID, Student.StudentsName, Student.SMSPhoneNo
FROM dbo.StudentsClass
INNER JOIN dbo.Student ON Student.StudentID = StudentsClass.StudentID
WHERE Student.Status = N'Active' AND StudentsClass.SchoolID = @SchoolID AND Student.SchoolID = @SchoolID
  AND StudentsClass.EducationYearID = @YearID
  AND StudentsClass.ClassID IN ({string.Join(",", classIds.Select((_, i) => "@C" + i))})
""", con);
            cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
            cmd.Parameters.AddWithValue("@YearID", s.EducationYearID);
            for (var i = 0; i < classIds.Count; i++)
                cmd.Parameters.AddWithValue("@C" + i, classIds[i]);
            await ReadPeopleAsync(cmd, names, "StudentID", "StudentsName", "SMSPhoneNo", ct);
        }
        else if (audience == "teachers")
        {
            var wanted = GetInts(args, "teacher_ids").Distinct().ToHashSet();
            foreach (var t in await _sms.GetTeachersAsync(s, ct))
            {
                if (wanted.Count == 0 || wanted.Contains(t.EmployeeID))
                    names.Add((t.EmployeeID, t.Name, t.Phone));
            }
            if (wanted.Count > 0 && names.Count < wanted.Count)
                return Fail("কিছু শিক্ষকের id এই প্রতিষ্ঠানে পাওয়া যায়নি। list_teachers থেকে id নিন।");
            payload.TeacherIds = wanted.Order().ToList();
        }
        else
        {
            var groupIds = GetInts(args, "group_ids").Where(x => x > 0).Distinct().ToList();
            if (groupIds.Count == 0)
                return Fail("কোন কন্টাক্ট গ্রুপে পাঠাবেন তা বলুন (list_sms_groups)।");
            await using var cmd = new SqlCommand($"""
SELECT SMS_NumberID, Name, MobileNo FROM dbo.SMS_Group_Phone_Number
WHERE SchoolID = @SchoolID AND SMS_GroupID IN ({string.Join(",", groupIds.Select((_, i) => "@G" + i))})
""", con);
            cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
            for (var i = 0; i < groupIds.Count; i++)
                cmd.Parameters.AddWithValue("@G" + i, groupIds[i]);
            await ReadPeopleAsync(cmd, names, "SMS_NumberID", "Name", "MobileNo", ct);
            payload.GroupIds = groupIds;
        }

        if (names.Count == 0)
            return Fail("কোনো প্রাপক পাওয়া যায়নি।");
        var cap = Math.Max(1, settings.MaxRecipientsPerAction);
        if (names.Count > cap)
            return Fail($"একবারে সর্বোচ্চ {cap} জনকে পাঠানো যায়; এখানে {names.Count} জন। শ্রেণি/গ্রুপ ভাগ করে আলাদা খসড়া করুন।");

        payload.RecipientIds = names.Select(n => n.Id).Distinct().ToList();
        payload.ValidPhones = names.Count(n => SmsOfficeService.IsValidBdMobile(n.Phone ?? ""));
        payload.InvalidPhones = names.Count - payload.ValidPhones;
        if (payload.ValidPhones == 0)
            return Fail("প্রাপকদের কারও সঠিক মোবাইল নম্বর নেই।");

        var balance = await _sms.GetBalanceAsync(s, ct);
        var total = payload.ValidPhones * payload.Parts;
        var card = new AgentConfirmCard
        {
            ToolName = AgentToolNames.DraftSms,
            Kind = "sms",
            Title = "SMS",
            Text = text,
            ClassIds = payload.ClassIds,
            ClassNames = payload.ClassNames,
            Audience = audience,
            RecipientCount = payload.ValidPhones,
            SampleNames = names.Where(n => !string.IsNullOrWhiteSpace(n.Name)).Take(5).Select(n => n.Name.Trim()).ToList(),
            InvalidPhones = payload.InvalidPhones,
            SmsParts = payload.Parts,
            SmsTotal = total,
            SmsBalance = balance.Balance,
            SmsBalanceAfter = balance.Balance - total,
            SmsLow = balance.Balance < total,
            SmsLocalMode = balance.LocalMode
        };
        if (card.SmsLow)
            card.Warnings.Add($"SMS ব্যালেন্স যথেষ্ট নয় (দরকার {total}, আছে {balance.Balance})। আগে SMS রিচার্জ করুন।");
        if (payload.InvalidPhones > 0)
            card.Warnings.Add($"{payload.InvalidPhones} জনের সঠিক মোবাইল নম্বর নেই, তাদের কাছে যাবে না।");
        if (balance.LocalMode)
            card.Warnings.Add("লোকাল/টেস্ট মোড: আসল মোবাইলে SMS যাবে না।");

        return new DraftOutcome
        {
            Ok = true,
            PayloadJson = JsonSerializer.Serialize(payload, AgentStore.Json),
            ArgsJson = JsonSerializer.Serialize(new
            {
                text,
                audience,
                class_ids = payload.ClassIds,
                teacher_ids = payload.TeacherIds,
                group_ids = payload.GroupIds
            }, AgentStore.Json),
            Card = card,
            RecipientCount = payload.ValidPhones,
            SmsTotal = total
        };
    }

    private static async Task ReadPeopleAsync(
        SqlCommand cmd, List<(int Id, string Name, string? Phone)> into, string idCol, string nameCol, string phoneCol, CancellationToken ct)
    {
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            into.Add((Convert.ToInt32(r[idCol]), r[nameCol]?.ToString() ?? "", r[phoneCol]?.ToString()));
    }

    private async Task<(List<int> Ids, List<string> Names, string? Error)> ResolveClassesAsync(
        SessionSnapshot s, IEnumerable<int> requested, CancellationToken ct)
    {
        var want = requested.Where(x => x > 0).Distinct().ToList();
        if (want.Count == 0)
            return ([], [], "কোন শ্রেণির জন্য তা বলুন (list_classes থেকে id)।");
        var classes = await AllowedClassesAsync(s, ct);
        var byId = classes.Where(c => c.ClassID > 0).GroupBy(c => c.ClassID).ToDictionary(g => g.Key, g => g.First());
        var missing = want.Where(id => !byId.ContainsKey(id)).ToList();
        if (missing.Count > 0)
            return ([], [], AgentPermissionGuard.IsTeacherUser(s)
                ? "আপনি শুধু নিজের পড়ানো শ্রেণিগুলোর জন্য এটি করতে পারেন। list_classes থেকে সঠিক id নিন।"
                : "কিছু শ্রেণির id এই প্রতিষ্ঠানে নেই। list_classes থেকে সঠিক id নিন।");
        var ordered = want.Select(id => byId[id]).OrderBy(c => c.SortOrder).ToList();
        return (ordered.Select(c => c.ClassID).ToList(), ordered.Select(c => c.Name).ToList(), null);
    }

    /// <summary>
    /// Classes this user may target: office users get every class of the school; a teacher gets only the classes
    /// they teach (dbo.TecherSubject, same scoping as the teacher portal marks / subjects pages).
    /// </summary>
    internal async Task<List<SchoolClassDto>> AllowedClassesAsync(SessionSnapshot s, CancellationToken ct)
    {
        var classes = (await _masters.GetClassesAsync(s, ct)).ToList();
        if (!AgentPermissionGuard.IsTeacherUser(s))
            return AgentPermissionGuard.IsOfficeUser(s) ? classes : [];
        var own = await TeacherClassIdsAsync(s, ct);
        return classes.Where(c => own.Contains(c.ClassID)).ToList();
    }

    internal async Task<HashSet<int>> TeacherClassIdsAsync(SessionSnapshot s, CancellationToken ct)
    {
        var set = new HashSet<int>();
        if (!AgentPermissionGuard.IsTeacherUser(s))
            return set;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand(
            "SELECT DISTINCT ClassID FROM dbo.TecherSubject WHERE SchoolID = @SchoolID AND TeacherID = @TeacherID AND ClassID IS NOT NULL", con);
        cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
        cmd.Parameters.AddWithValue("@TeacherID", s.TeacherID);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            set.Add(Convert.ToInt32(r["ClassID"]));
        return set;
    }

    private async Task<Dictionary<int, int>> GroupCountsAsync(int schoolId, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand(
            "SELECT SMS_GroupID, COUNT(1) AS N FROM dbo.SMS_Group_Phone_Number WHERE SchoolID = @SchoolID GROUP BY SMS_GroupID", con);
        cmd.Parameters.AddWithValue("@SchoolID", schoolId);
        var map = new Dictionary<int, int>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            if (r["SMS_GroupID"] is not DBNull)
                map[Convert.ToInt32(r["SMS_GroupID"])] = Convert.ToInt32(r["N"]);
        }
        return map;
    }

    // ------------------------------------------------------------------ execute (after confirm)

    public async Task<ExecOutcome> ExecuteAsync(SessionSnapshot s, string toolName, string payloadJson, CancellationToken ct)
    {
        switch (toolName)
        {
            case AgentToolNames.DraftNotice:
            case AgentToolNames.DraftHomework:
            {
                var p = JsonSerializer.Deserialize<NoticePayload>(payloadJson, AgentStore.Json) ?? new NoticePayload();
                var (ids, _, error) = await ResolveClassesAsync(s, p.ClassIds, ct);
                if (error is not null)
                    return new ExecOutcome { Error = error };
                var res = await _studentMgmt.SaveNoticeAsync(s, new SaveNoticeRequest
                {
                    NoticeTitle = p.Title,
                    Notice = p.Body,
                    IsHomeWork = p.IsHomework,
                    ClassIDs = ids
                }, ct);
                return res.Succeeded
                    ? new ExecOutcome
                    {
                        Ok = true,
                        Message = p.IsHomework ? "হোমওয়ার্ক সংরক্ষণ হয়েছে।" : "নোটিশ সংরক্ষণ হয়েছে।",
                        ResultJson = JsonSerializer.Serialize(new { saved = true, classes = ids.Count }, AgentStore.Json)
                    }
                    : new ExecOutcome { Error = res.Error ?? "save failed" };
            }
            case AgentToolNames.DraftSms:
            {
                var p = JsonSerializer.Deserialize<SmsPayload>(payloadJson, AgentStore.Json) ?? new SmsPayload();
                var request = new SendOfficeSmsRequest { Text = p.Text };
                switch (p.Audience)
                {
                    case "teachers":
                        request.Mode = "teachers";
                        request.TeacherIds = p.RecipientIds;
                        break;
                    case "contacts":
                        request.Mode = "contacts";
                        request.ContactIds = p.RecipientIds;
                        break;
                    default:
                        request.Mode = "selected";
                        request.StudentIds = p.RecipientIds;
                        break;
                }
                var res = await _sms.SendAsync(s, request, ct);
                var result = JsonSerializer.Serialize(new { sent = res.Sent, failed = res.Failed, smsBalance = res.Balance, testMode = res.LocalMode }, AgentStore.Json);
                if (!res.Succeeded)
                {
                    return new ExecOutcome
                    {
                        Error = res.Error == "sms.low" ? "SMS ব্যালেন্স যথেষ্ট নয়। আগে SMS রিচার্জ করুন।" : (res.Error ?? "sms.fail"),
                        Failed = res.Failed,
                        ResultJson = result
                    };
                }
                return new ExecOutcome
                {
                    Ok = true,
                    Partial = res.Failed > 0,
                    Sent = res.Sent,
                    Failed = res.Failed,
                    Message = res.LocalMode
                        ? $"টেস্ট মোড: {res.Sent}টি SMS রেকর্ড হয়েছে (মোবাইলে যায়নি)।"
                        : res.Failed > 0 ? $"{res.Sent} জনকে SMS গেছে, {res.Failed} জনের কাছে যায়নি।" : $"{res.Sent} জনকে SMS পাঠানো হয়েছে।",
                    ResultJson = result
                };
            }
            case AgentToolNames.DraftMarks:
                return await ExecuteMarksAsync(s, payloadJson, ct);
            case AgentToolNames.DraftAbsentSms:
                return await ExecuteAbsentSmsAsync(s, payloadJson, ct);
            case AgentToolNames.DraftDueSms:
                return await ExecuteDueSmsAsync(s, payloadJson, ct);
            case AgentToolNames.DraftFeeCollect:
                return await ExecuteFeeCollectAsync(s, payloadJson, ct);
            case AgentToolNames.DraftClassRoutine:
                return await ExecuteClassRoutineAsync(s, payloadJson, ct);
            case AgentToolNames.DraftExamRoutine:
                return await ExecuteExamRoutineAsync(s, payloadJson, ct);
            case AgentToolNames.DraftStudentReport:
                return await ExecuteStudentReportAsync(s, payloadJson, ct);
            default:
                return new ExecOutcome { Error = "unknown tool" };
        }
    }

    // ------------------------------------------------------------------ arg helpers

    private static DraftOutcome Fail(string message) => new() { Ok = false, Error = message };

    private static string GetString(JsonObject o, string name) =>
        o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : o[name]?.ToString() ?? "";

    internal static List<int> GetInts(JsonObject o, string name)
    {
        var list = new List<int>();
        void Add(JsonNode? n)
        {
            if (n is not JsonValue v)
                return;
            if (v.TryGetValue<int>(out var i))
                list.Add(i);
            else if (v.TryGetValue<long>(out var l) && l is > 0 and <= int.MaxValue)
                list.Add((int)l);
            else if (v.TryGetValue<double>(out var d) && d is > 0 and <= int.MaxValue && Math.Abs(d % 1) < 1e-9)
                list.Add((int)d);
            else if (v.TryGetValue<string>(out var s) && int.TryParse(BanglaText.NormalizeDigits(s).Trim(), out var p))
                list.Add(p);
        }
        if (o[name] is JsonArray arr)
        {
            foreach (var n in arr.Take(200))
                Add(n);
        }
        else
        {
            Add(o[name]);
        }
        return list;
    }

    private static string Clean(string? text, bool keepNewLines = false)
    {
        var t = (text ?? "").Replace("\r\n", "\n").Trim();
        if (!keepNewLines)
            t = t.Replace('\n', ' ');
        return new string(t.Where(ch => ch == '\n' || !char.IsControl(ch)).ToArray());
    }
}