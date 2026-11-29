namespace Sikkhaloy.Shared.Agent;

/// <summary>One AI action category and its credit tier (total credits for a turn that performs it, model x1).</summary>
public sealed record AgentActionTier(string Key, int DefaultCredits, string LabelBn, string LabelEn);

/// <summary>
/// AI credit tiers (plan section 4): every submitted turn costs 1 credit; a turn whose action executes successfully
/// costs the action's tier in total (1 at submit + the rest on success, refunded if the action fails).
///   1 = question / guide / roadmap / open page
///   2 = small single action (notice / homework, exam name, single fee collection, receipt print, a setting change)
///   3 = bulk / multi-record (SMS send, marks distribution, admit card, seat plan, marks collect paper, result card print)
///   4 = marks entry from a list, class / exam routine generation, class / exam routine from a photo
///   5 = marks entry from a photo (OCR), result publish
/// The live values are stored in AI_Billing_Settings.ToolWeightsJson (Authority panel, AI_Agent_Update_Credits.sql);
/// these defaults only apply to a key missing there. A model's own TaskWeightsJson still wins for that model.
/// </summary>
public static class AgentActionTiers
{
    public const string Answer = "answer";
    public const string Notice = "notice";
    public const string Homework = "homework";
    public const string Fee = "fee";
    public const string ExamName = "exam_name";
    public const string ReceiptPrint = "receipt_print";
    public const string Setting = "setting";
    public const string PageAction = "page_action";
    /// <summary>শিক্ষার্থীর রিপোর্ট (Student_Fault) for one / some students or a class: one small save. Tier 2.</summary>
    public const string StudentReport = "student_report";
    public const string Sms = "sms";
    public const string MarksDistribution = "marks_distribution";
    public const string AdmitCard = "admit_card";
    public const string SeatPlan = "seat_plan";
    public const string CollectPaper = "collect_paper";
    public const string ResultCard = "result_card";
    public const string Marks = "marks";
    public const string Routine = "routine";
    public const string ExamRoutine = "exam_routine";
    /// <summary>Class routine read from a photo (AI panel camera / files) and saved after confirm.</summary>
    public const string RoutinePhoto = "routine_photo";
    /// <summary>Exam routine read from a photo (AI panel camera / files) and saved after confirm.</summary>
    public const string ExamRoutinePhoto = "exam_routine_photo";
    public const string OcrMarks = "ocr_marks";
    public const string ResultPublish = "result_publish";

    /// <summary>Unknown action: tier 2.</summary>
    public const int UnknownActionCredits = 2;
    public const int MinCredits = 1;
    public const int MaxCredits = 50;

    public static readonly AgentActionTier[] All =
    [
        new(Answer, 1, "প্রশ্ন / গাইড / রোডম্যাপ / পেজ খোলা (প্রতি বার্তা)", "Question / guide / roadmap / open page (per message)"),
        new(Notice, 2, "নোটিশ তৈরি", "Notice"),
        new(Homework, 2, "হোমওয়ার্ক তৈরি", "Homework"),
        new(Fee, 2, "একজনের ফি আদায়", "Single fee collection"),
        new(ExamName, 2, "পরীক্ষার নাম তৈরি", "Exam name create"),
        new(ReceiptPrint, 2, "রসিদ প্রিন্ট", "Receipt print"),
        new(Setting, 2, "একটি সেটিং পরিবর্তন", "Single setting change"),
        new(PageAction, 2, "পেজে অন্য একক কাজ (সংরক্ষণ/প্রিন্ট)", "Other single page action (save / print)"),
        new(StudentReport, 2, "শিক্ষার্থীর রিপোর্ট যোগ", "Student report"),
        new(Sms, 3, "SMS পাঠানো (SMS ব্যালেন্স আলাদা)", "SMS send (SMS balance charged separately)"),
        new(MarksDistribution, 3, "মার্ক বণ্টন", "Marks distribution"),
        new(AdmitCard, 3, "অ্যাডমিট কার্ড", "Admit card"),
        new(SeatPlan, 3, "সিট প্ল্যান", "Seat plan"),
        new(CollectPaper, 3, "মার্ক কালেক্ট পেপার প্রিন্ট", "Marks collect paper print"),
        new(ResultCard, 3, "রেজাল্ট কার্ড / মেধা তালিকা প্রিন্ট", "Result card / merit list print"),
        new(Marks, 4, "তালিকা থেকে নম্বর ইনপুট", "Marks entry from a list"),
        new(Routine, 4, "ক্লাস রুটিন তৈরি", "Class routine generation"),
        new(ExamRoutine, 4, "পরীক্ষার রুটিন তৈরি", "Exam routine generation"),
        new(RoutinePhoto, 4, "ছবি থেকে ক্লাস রুটিন", "Class routine from a photo"),
        new(ExamRoutinePhoto, 4, "ছবি থেকে পরীক্ষার রুটিন", "Exam routine from a photo"),
        new(OcrMarks, 5, "ছবি থেকে নম্বর ইনপুট (OCR)", "Marks entry from a photo (OCR)"),
        new(ResultPublish, 5, "রেজাল্ট পাবলিশ", "Result publish"),
    ];

    public static int DefaultOf(string key) =>
        All.FirstOrDefault(t => string.Equals(t.Key, key, StringComparison.OrdinalIgnoreCase))?.DefaultCredits ?? UnknownActionCredits;

    /// <summary>JSON object with every default tier, e.g. {"answer":1,"notice":2,...} (seed / code fallback).</summary>
    public static string DefaultJson() =>
        "{" + string.Join(",", All.Select(t => $"\"{t.Key}\":{t.DefaultCredits}")) + "}";

    /// <summary>
    /// Action category of a save / print pressed on a page by the assistant (page_steps). Unknown pages: page_action (tier 2).
    /// </summary>
    public static string KeyForRoute(string? route)
    {
        var r = (route ?? "").Trim().TrimEnd('/').ToLowerInvariant();
        var q = r.IndexOfAny(['?', '#']);
        if (q >= 0) r = r[..q];
        if (r.StartsWith(AgentPageIndex.MoneyReceiptRoute.TrimEnd('/'), StringComparison.Ordinal) || r == "/accounts/receipt-check")
            return ReceiptPrint;
        return r switch
        {
            "/exam/names" => ExamName,
            "/exam/distribution" => MarksDistribution,
            "/exam/admit-card" => AdmitCard,
            "/exam/seat-plan" => SeatPlan,
            "/exam/collect-paper" => CollectPaper,
            "/exam/input" or "/teacher/marks" => Marks,
            "/exam/publish" or "/exam/cumulative-publish" => ResultPublish,
            "/exam/result-card" or "/exam/result-card-bn" or "/exam/merit" or "/exam/merit-subject" or "/exam/merit-madrasa"
                or "/exam/merit-top" or "/exam/cumulative-result" or "/exam/cumulative-result-card" or "/exam/cumulative-merit" => ResultCard,
            "/accounts/collect" or "/accounts/collect-by-date" => Fee,
            "/sms/send" or "/sms/contacts" => Sms,
            "/student-mgmt/notice" or "/teacher/notice" => Notice,
            "/students/reports" => StudentReport,
            _ when r.StartsWith("/basic-settings/", StringComparison.Ordinal)
                   || r is "/attendance/settings" or "/exam/setting" or "/exam/control" or "/exam/pass-marks" or "/exam/grading"
                        or "/exam/sub-exams" or "/sms/templates" => Setting,
            _ => PageAction
        };
    }
}
