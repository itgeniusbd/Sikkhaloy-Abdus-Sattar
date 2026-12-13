using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>
/// Visual (on-page) execution plans. A plan only tells the real page which of its own controls to set (ids taken from
/// the already validated card payload) and when to press its own save button; the page's normal validation and save
/// path do the write. Phone numbers never appear in a plan. Routes are checked against the user's own menu (office)
/// or are the teacher portal pages (teachers), exactly like the background confirm.
/// </summary>
public sealed partial class AgentTools
{
    /// <summary>SMS page "find by ID" box takes at most this many student IDs (SmsOfficeService.SplitIds).</summary>
    private const int MaxVisualFindIds = 400;

    /// <summary>Tools whose card can be done on the page. Others (routine, absent / due SMS) keep the background confirm.</summary>
    public static bool SupportsVisual(string toolName) => toolName is AgentToolNames.DraftMarks or AgentToolNames.DraftSms
        or AgentToolNames.DraftFeeCollect or AgentToolNames.DraftNotice or AgentToolNames.DraftHomework
        or AgentToolNames.DraftExamRoutine or AgentToolNames.DraftClassRoutine or AgentToolNames.DraftStudentReport;

    internal async Task<(AgentPagePlan? Plan, string? Error)> BuildPagePlanAsync(
        SessionSnapshot s, string toolName, string payloadJson, CancellationToken ct)
    {
        if (!SupportsVisual(toolName))
            return (null, "এই কাজটি পেজে দেখিয়ে করা যায় না; সরাসরি নিশ্চিত করুন।");
        var plan = new AgentPagePlan { ToolName = toolName, Kind = AgentToolNames.KindOf(toolName) };
        string? error = toolName switch
        {
            AgentToolNames.DraftMarks => await MarksPlanAsync(s, payloadJson, plan, ct),
            AgentToolNames.DraftSms => await SmsPlanAsync(s, payloadJson, plan, ct),
            AgentToolNames.DraftFeeCollect => await FeePlanAsync(s, payloadJson, plan, ct),
            AgentToolNames.DraftExamRoutine => await ExamRoutinePlanAsync(s, payloadJson, plan, ct),
            AgentToolNames.DraftClassRoutine => await ClassRoutinePlanAsync(s, payloadJson, plan, ct),
            AgentToolNames.DraftStudentReport => await StudentReportPlanAsync(s, payloadJson, plan, ct),
            _ => await NoticePlanAsync(s, payloadJson, plan, ct)
        };
        if (error is not null)
            return (null, error);
        // routine plans carry their own submit steps (the class routine saves on two pages)
        if (plan.Steps.All(x => x.Op != "submit"))
            plan.Steps.Add(new AgentPageStep { Op = "submit", Field = "submit", Phase = "submit", Target = SubmitTarget(plan.Kind) });
        return (plan, null);
    }

    private static string SubmitTarget(string kind) => kind switch
    {
        "marks" => "m-save",
        "sms" => "sms-send",
        "fee" => "pc-pay",
        "studentreport" => "sr-save",
        _ => "nt-save"
    };

    private static AgentPageStep Select(string field, int id, string target) =>
        new() { Op = "select", Field = field, Id = id, Value = id.ToString(CultureInfo.InvariantCulture), Phase = "filter", Target = target };

    private static int ParseId(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : 0;

    // ------------------------------------------------------------------ marks (/exam/input or /teacher/marks)

    private async Task<string?> MarksPlanAsync(SessionSnapshot s, string json, AgentPagePlan plan, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<MarksPayload>(json, AgentStore.Json) ?? new MarksPayload();
        var teacher = AgentPermissionGuard.IsTeacherUser(s);
        plan.Route = teacher ? "/teacher/marks" : AgentPermissionGuard.RouteMarksInput;
        if (!teacher && !await _guard.HasRouteAsync(s, plan.Route, ct))
            return "নম্বর ইনপুট পেজের অনুমতি আপনার নেই।";
        if (p.ExamId <= 0 || p.ClassId <= 0 || p.SubjectId <= 0)
            return "কার্ডে পরীক্ষা/শ্রেণি/বিষয় নেই।";

        plan.Steps.Add(Select("exam", p.ExamId, "m-exam"));
        plan.Steps.Add(Select("class", p.ClassId, "m-class"));
        if (ParseId(p.SectionId) is > 0 and var section)
            plan.Steps.Add(Select("section", section, "m-section"));
        if (ParseId(p.GroupId) is > 0 and var group)
            plan.Steps.Add(Select("group", group, "m-group"));
        if (ParseId(p.ShiftId) is > 0 and var shift)
            plan.Steps.Add(Select("shift", shift, "m-shift"));
        plan.Steps.Add(Select("subject", p.SubjectId, "m-subject"));

        // New payloads: sub-exam columns -> the page's "all sub-exams" mode (sub-exam box left empty).
        // Legacy single-column payloads with a sub-exam pick that sub-exam on the page.
        var allSubs = p.Columns.Any(c => c.SubExamId > 0);
        var legacySub = p.Columns.Count == 0 && p.SubExamId > 0;
        if (legacySub)
            plan.Steps.Add(Select("subExam", p.SubExamId, "m-subexam"));

        foreach (var row in p.Rows)
        {
            var cells = row.Cells.Count > 0
                ? row.Cells.Select(c => new AgentPageCell { SubExamId = c.SubExamId, Marks = c.Marks, Absent = c.Absent }).ToList()
                : [new AgentPageCell { SubExamId = legacySub ? p.SubExamId : 0, Marks = row.Marks, Absent = row.Absent }];
            if (cells.Count == 0 || row.StudentClassID <= 0)
                continue;
            plan.Steps.Add(new AgentPageStep
            {
                Op = "row",
                Field = allSubs ? "subs" : "single",
                Id = row.StudentClassID,
                Value = row.Roll,
                Cells = cells,
                Phase = "marks",
                Target = $"m-{row.StudentClassID}-{(allSubs ? cells[0].SubExamId : 0)}"
            });
        }
        return plan.Steps.Any(x => x.Op == "row") ? null : "কার্ডে কোনো নম্বর নেই।";
    }

    // ------------------------------------------------------------------ SMS (/sms/send)

    private async Task<string?> SmsPlanAsync(SessionSnapshot s, string json, AgentPagePlan plan, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<SmsPayload>(json, AgentStore.Json) ?? new SmsPayload();
        if (p.Audience == "contacts")
            return "কন্টাক্ট গ্রুপের SMS পেজে দেখানো যায় না (SMS পেজে গ্রুপ বাছাই নেই); সরাসরি নিশ্চিত করুন।";
        plan.Route = AgentPermissionGuard.RouteSmsSend;
        if (!await _guard.HasRouteAsync(s, plan.Route, ct))
            return "SMS পাঠানোর পেজের অনুমতি আপনার নেই।";
        var ids = p.RecipientIds.Where(x => x > 0).Distinct().ToList();
        if (ids.Count == 0)
            return "কার্ডে কোনো প্রাপক নেই।";

        if (p.Audience == "teachers")
        {
            plan.Steps.Add(new AgentPageStep { Op = "select", Field = "mode", Value = "teachers", Phase = "filter", Target = "sms-mode-teachers" });
            foreach (var id in ids)
                plan.Steps.Add(new AgentPageStep { Op = "pick", Field = "teacher", Id = id, Phase = "recipients", Target = $"sms-t-{id}" });
        }
        else
        {
            plan.Steps.Add(new AgentPageStep { Op = "select", Field = "mode", Value = "selected", Phase = "filter", Target = "sms-mode-selected" });
            if (p.ClassIds.Count == 1)
            {
                plan.Steps.Add(Select("class", p.ClassIds[0], "sms-class"));
            }
            else
            {
                // several classes: the page's "find by student ID" box loads them together
                if (ids.Count > MaxVisualFindIds)
                    return $"একসাথে {ids.Count} জন; পেজে একবারে সর্বোচ্চ {MaxVisualFindIds} জনকে ID দিয়ে খোঁজা যায়। সরাসরি নিশ্চিত করুন।";
                var codes = await StudentCodesAsync(s, ids, ct);
                if (codes.Count == 0)
                    return "শিক্ষার্থীদের ID পাওয়া যায়নি।";
                plan.Steps.Add(new AgentPageStep { Op = "find", Field = "findIds", Value = string.Join(", ", codes), Phase = "filter", Target = "sms-find" });
            }
            foreach (var id in ids)
                plan.Steps.Add(new AgentPageStep { Op = "pick", Field = "student", Id = id, Phase = "recipients", Target = $"sms-s-{id}" });
        }
        plan.Steps.Add(new AgentPageStep { Op = "text", Field = "text", Value = p.Text, Phase = "text", Target = "sms-text" });
        return null;
    }

    /// <summary>Student codes (Student.ID) for internal StudentIDs, this school only. No phone numbers.</summary>
    private async Task<List<string>> StudentCodesAsync(SessionSnapshot s, List<int> studentIds, CancellationToken ct)
    {
        var codes = new List<string>();
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        foreach (var chunk in studentIds.Chunk(500))
        {
            await using var cmd = new SqlCommand($"""
SELECT ID FROM dbo.Student
WHERE SchoolID = @SchoolID AND StudentID IN ({string.Join(",", chunk.Select((_, i) => "@S" + i))})
""", con);
            cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
            for (var i = 0; i < chunk.Length; i++)
                cmd.Parameters.AddWithValue("@S" + i, chunk[i]);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var code = r.IsDBNull(0) ? "" : Convert.ToString(r.GetValue(0), CultureInfo.InvariantCulture)?.Trim() ?? "";
                if (code.Length > 0)
                    codes.Add(code);
            }
        }
        return codes.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ------------------------------------------------------------------ fee collection (/accounts/collect)

    private async Task<string?> FeePlanAsync(SessionSnapshot s, string json, AgentPagePlan plan, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<FeePayload>(json, AgentStore.Json) ?? new FeePayload();
        if (await _guard.HasRouteAsync(s, AgentPermissionGuard.RouteFeeCollect, ct))
            plan.Route = AgentPermissionGuard.RouteFeeCollect;
        else if (await _guard.HasRouteAsync(s, AgentPermissionGuard.RouteFeeCollectByDate, ct))
            plan.Route = AgentPermissionGuard.RouteFeeCollectByDate;
        else
            return "পেমেন্ট কালেকশন পেজের অনুমতি আপনার নেই।";
        if (string.IsNullOrWhiteSpace(p.StudentCode) || p.Rows.Count == 0)
            return "কার্ডে শিক্ষার্থী/বকেয়া নেই।";

        plan.Steps.Add(new AgentPageStep { Op = "find", Field = "student", Value = p.StudentCode, Id = p.StudentID, Phase = "filter", Target = "pc-find" });
        foreach (var r in p.Rows)
        {
            plan.Steps.Add(new AgentPageStep
            {
                Op = "due",
                Field = "due",
                Id = r.PayOrderID,
                Amount = r.Pay,
                Discount = r.OldDiscount + r.Discount, // the page's discount box holds the pay order's total concession
                Flag = r.Discount > 0,
                Phase = "fee",
                Target = $"pc-due-{r.PayOrderID}"
            });
        }
        if (p.TotalPay > 0)
        {
            plan.Steps.Add(new AgentPageStep { Op = "select", Field = "account", Id = p.AccountID, Value = p.AccountID.ToString(CultureInfo.InvariantCulture), Phase = "fee", Target = "pc-account" });
            // SMS option: set only when the user said so; otherwise just show the page's current choice.
            plan.Steps.Add(p.SmsExplicit
                ? new AgentPageStep { Op = "check", Field = "sms", Flag = p.SendSms, Phase = "fee", Target = "pc-sms" }
                : new AgentPageStep { Op = "show", Field = "sms", Phase = "fee", Target = "pc-sms" });
        }
        plan.PrintAfter = p.PrintReceipt && p.TotalPay > 0;
        return null;
    }

    // ------------------------------------------------------------------ notice / homework

    private async Task<string?> NoticePlanAsync(SessionSnapshot s, string json, AgentPagePlan plan, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<NoticePayload>(json, AgentStore.Json) ?? new NoticePayload();
        var teacher = AgentPermissionGuard.IsTeacherUser(s);
        // Notice posting is removed from the teacher portal; teacher homework is entered on /teacher/homework.
        if (teacher && !p.IsHomework)
            return "শিক্ষক পোর্টাল থেকে নোটিশ দেওয়া বন্ধ করা হয়েছে।";
        plan.Route = teacher ? "/teacher/homework" : AgentPermissionGuard.RouteNotice;
        if (!teacher && !await _guard.HasRouteAsync(s, plan.Route, ct))
            return "নোটিশ পেজের অনুমতি আপনার নেই।";
        if (p.ClassIds.Count == 0)
            return "কার্ডে কোনো শ্রেণি নেই।";

        plan.Steps.Add(new AgentPageStep { Op = "select", Field = "type", Flag = p.IsHomework, Phase = "filter", Target = "nt-type" });
        plan.Steps.Add(new AgentPageStep { Op = "clear", Field = "classes", Phase = "classes", Target = "nt-classes" });
        foreach (var id in p.ClassIds.Distinct())
            plan.Steps.Add(new AgentPageStep { Op = "pick", Field = "class", Id = id, Phase = "classes", Target = $"nt-c-{id}" });
        plan.Steps.Add(new AgentPageStep { Op = "text", Field = "title", Value = p.Title, Phase = "text", Target = "nt-title" });
        plan.Steps.Add(new AgentPageStep { Op = "text", Field = "body", Value = p.Body, Phase = "text", Target = "nt-body" });
        return null;
    }
}
