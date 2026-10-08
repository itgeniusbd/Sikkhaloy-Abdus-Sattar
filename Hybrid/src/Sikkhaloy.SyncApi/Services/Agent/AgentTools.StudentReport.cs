using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Students;
using Sikkhaloy.SyncApi.Services.Agent.Llm;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>Validated student report payload (dbo.Student_Fault rows written after confirm). No phone numbers.</summary>
public sealed class StudentReportPayload
{
    /// <summary>Student IDs (Student.ID) of the current session.</summary>
    public List<string> Codes { get; set; } = [];
    /// <summary>"Name (ID)" for the card (first few only).</summary>
    public List<string> Names { get; set; } = [];
    /// <summary>Whole class (visual mode picks the class and "select all").</summary>
    public bool WholeClass { get; set; }
    public int ClassId { get; set; }
    public List<string> ClassNames { get; set; } = [];
    public List<StudentReportLinePayload> Lines { get; set; } = [];
    /// <summary>yyyy-MM-dd</summary>
    public string Date { get; set; } = "";
}

public sealed class StudentReportLinePayload
{
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
}

/// <summary>
/// draft_student_report: "শিক্ষার্থীর রিপোর্ট" (Student_Fault) for one / some students or a whole class, same rows the
/// /students/reports page and the student details tab write. Tier 2 (small single action); saved only after confirm.
/// </summary>
public sealed partial class AgentTools
{
    private const int MaxReportCardNames = 8;

    private static LlmToolDef StudentReportDefinition(string name) => Def(name,
        "শিক্ষার্থীর রিপোর্ট (অভিভাবকরা স্টুডেন্ট পোর্টালের মাই রিপোর্টে দেখেন; যেমন সবক, পড়া, আচরণ) যোগ করার নিশ্চিতকরণ কার্ড তৈরি করে। "
        + "এক বা একাধিক শিক্ষার্থী (student_ids) অথবা পুরো শ্রেণি (class_id)। একটি রিপোর্ট হলে title + body, দৈনিক রিপোর্টের একাধিক সারি হলে items। "
        + "ব্যবহারকারী নিশ্চিত না করা পর্যন্ত কিছু সংরক্ষণ হয় না।",
        Obj(("student_ids", new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject { ["type"] = "string" },
                ["description"] = "শিক্ষার্থীর আইডি (Student ID) গুলো, ব্যবহারকারী যেভাবে দিয়েছেন; পুরো শ্রেণির জন্য খালি রেখে class_id দেবে"
            }),
            ("class_id", Int("পুরো শ্রেণির সব শিক্ষার্থীর জন্য হলে শ্রেণির id (list_classes থেকে)")),
            ("title", Str("রিপোর্টের শিরোনাম/ধরন, যেমন সবক, আচরণ (একটি রিপোর্ট হলে)")),
            ("body", Str("রিপোর্টের বিবরণ, ব্যবহারকারীর কথা থেকে (একটি রিপোর্ট হলে)")),
            ("items", new JsonObject
            {
                ["type"] = "array",
                ["description"] = "দৈনিক রিপোর্টের একাধিক সারি (প্রতিটিতে title ও body), যেমন সবক / সাত সবক / আমুখতা",
                ["items"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject { ["title"] = Str("সারির শিরোনাম"), ["body"] = Str("সারির বিবরণ") }
                }
            }),
            ("date", Str("রিপোর্টের তারিখ yyyy-MM-dd (না বললে আজ)"))));

    private async Task<DraftOutcome> DraftStudentReportAsync(SessionSnapshot s, JsonObject args, CancellationToken ct)
    {
        if (!AgentPermissionGuard.IsOfficeUser(s) || !await _guard.HasRouteAsync(s, AgentPermissionGuard.RouteStudentReports, ct))
            return Fail("শিক্ষার্থীর রিপোর্ট যোগ করার অনুমতি আপনার নেই।");

        // report lines: items[] (daily report) or one title + body
        var lines = new List<StudentReportLinePayload>();
        if (args["items"] is JsonArray arr)
        {
            foreach (var node in arr.Take(StudentInfoService.FaultMultiMaxLines + 1))
            {
                if (node is not JsonObject o)
                    continue;
                var t = Clean(GetString(o, "title"));
                var b = Clean(GetString(o, "body"), keepNewLines: true);
                if (t.Length == 0 && b.Length == 0)
                    continue;
                lines.Add(new StudentReportLinePayload { Title = t, Body = b });
            }
        }
        if (lines.Count == 0)
        {
            var t = Clean(GetString(args, "title"));
            var b = Clean(GetString(args, "body"), keepNewLines: true);
            if (t.Length > 0 || b.Length > 0)
                lines.Add(new StudentReportLinePayload { Title = t, Body = b });
        }
        if (lines.Count == 0)
            return Fail("রিপোর্টে কী লিখবেন (শিরোনাম ও বিবরণ) তা বলুন।");
        if (lines.Count > StudentInfoService.FaultMultiMaxLines)
            return Fail($"একবারে সর্বোচ্চ {StudentInfoService.FaultMultiMaxLines}টি রিপোর্টের সারি দেওয়া যায়।");
        if (lines.Any(x => x.Title.Length == 0))
            return Fail("প্রতিটি রিপোর্টের শিরোনাম দরকার (যেমন সবক, আচরণ)।");
        if (lines.Any(x => x.Body.Length == 0))
            return Fail("প্রতিটি রিপোর্টের বিবরণ দরকার।");
        if (lines.Any(x => x.Title.Length > MaxTitle))
            return Fail($"শিরোনাম সর্বোচ্চ {MaxTitle} অক্ষর হতে পারে।");
        if (lines.Any(x => x.Body.Length > MaxNoticeBody))
            return Fail($"বিবরণ সর্বোচ্চ {MaxNoticeBody} অক্ষর হতে পারে।");
        if (lines.Any(x => BanglaText.ContainsPhone(x.Title) || BanglaText.ContainsPhone(x.Body)))
            return Fail("রিপোর্টে ফোন নম্বর দেওয়া যাবে না।");

        // date
        var date = AiTime.DhakaToday;
        var dateText = BanglaText.NormalizeDigits(GetString(args, "date")).Trim();
        if (dateText.Length > 0)
        {
            if (!DateTime.TryParseExact(dateText, ["yyyy-MM-dd", "yyyy-M-d", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy"],
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                return Fail("তারিখ বোঝা যায়নি; yyyy-MM-dd আকারে দিন।");
            date = parsed.Date;
        }
        if (date > AiTime.DhakaToday.AddDays(31) || date < AiTime.DhakaToday.AddYears(-2))
            return Fail("রিপোর্টের তারিখ সঠিক নয়।");

        // students: IDs, or a whole class
        var payload = new StudentReportPayload { Lines = lines, Date = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };
        var codes = GetCodes(args, "student_ids");
        var classId = GetInts(args, "class_id").FirstOrDefault();
        List<StudentFaultStudentDto> students;
        if (codes.Count > 0)
        {
            if (codes.Count > StudentInfoService.FaultMultiMaxStudents)
                return Fail($"একবারে সর্বোচ্চ {StudentInfoService.FaultMultiMaxStudents} জন শিক্ষার্থী।");
            students = await ReportStudentsByCodeAsync(s, codes, ct);
            var found = students.Select(x => x.StudentCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var missing = codes.Where(c => !found.Contains(c)).ToList();
            if (missing.Count > 0)
                return Fail("এই সেশনে এই আইডির শিক্ষার্থী পাওয়া যায়নি: " + string.Join(", ", missing.Take(20)));
        }
        else if (classId > 0)
        {
            var (ids, names, error) = await ResolveClassesAsync(s, [classId], ct);
            if (error is not null)
                return Fail(error);
            students = await _studentInfo.ListFaultReportStudentsAsync(s, ids[0], 0, 0, 0, null, StudentInfoService.FaultMultiMaxStudents + 1, ct);
            if (students.Count == 0)
                return Fail("এই শ্রেণিতে কোনো সক্রিয় শিক্ষার্থী নেই।");
            if (students.Count > StudentInfoService.FaultMultiMaxStudents)
                return Fail($"একবারে সর্বোচ্চ {StudentInfoService.FaultMultiMaxStudents} জন শিক্ষার্থী।");
            payload.WholeClass = true;
            payload.ClassId = ids[0];
            payload.ClassNames = names;
        }
        else
        {
            return Fail("কোন শিক্ষার্থীর রিপোর্ট? শিক্ষার্থীর আইডি বা পুরো শ্রেণি বলুন।");
        }

        payload.Codes = students.Select(x => x.StudentCode).ToList();
        payload.Names = students.Take(MaxReportCardNames).Select(x => $"{x.Name} ({x.StudentCode})").ToList();
        if (!payload.WholeClass)
            payload.ClassNames = students.Select(x => x.ClassName ?? "").Where(x => x.Length > 0).Distinct().ToList();

        var tool = AgentToolNames.DraftStudentReport;
        return new DraftOutcome
        {
            Ok = true,
            PayloadJson = JsonSerializer.Serialize(payload, AgentStore.Json),
            ArgsJson = JsonSerializer.Serialize(new
            {
                student_ids = payload.WholeClass ? [] : payload.Codes,
                class_id = payload.WholeClass ? payload.ClassId : 0,
                items = lines.Select(x => new { title = x.Title, body = x.Body }),
                date = payload.Date
            }, AgentStore.Json),
            Card = new AgentConfirmCard
            {
                ToolName = tool,
                Kind = AgentToolNames.KindOf(tool),
                Title = lines.Count == 1 ? lines[0].Title : $"দৈনিক রিপোর্ট ({lines.Count}টি সারি)",
                Text = lines.Count == 1 ? lines[0].Body : string.Join("\n", lines.Select(x => $"{x.Title}: {x.Body}")),
                ClassIds = payload.WholeClass ? [payload.ClassId] : [],
                ClassNames = payload.ClassNames,
                RecipientCount = payload.Codes.Count,
                SampleNames = payload.Names,
                ReportDate = payload.Date
            }
        };
    }

    private async Task<ExecOutcome> ExecuteStudentReportAsync(SessionSnapshot s, string payloadJson, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<StudentReportPayload>(payloadJson, AgentStore.Json) ?? new StudentReportPayload();
        if (!await _guard.HasRouteAsync(s, AgentPermissionGuard.RouteStudentReports, ct))
            return new ExecOutcome { Error = "শিক্ষার্থীর রিপোর্ট যোগ করার অনুমতি আপনার নেই।" };
        DateTime? date = DateTime.TryParseExact(p.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        var res = await _studentInfo.SaveFaultReportsMultiAsync(s, new SaveStudentFaultReportsMultiRequest
        {
            StudentCodes = p.Codes,
            Date = date,
            Items = p.Lines.Select(x => new StudentFaultReportLineRequest { Title = x.Title, Body = x.Body }).ToList()
        }, ct);
        if (!res.Succeeded)
        {
            return new ExecOutcome
            {
                Error = res.Error switch
                {
                    "report.notFound" => "কিছু শিক্ষার্থী এই সেশনে পাওয়া যায়নি" + (string.IsNullOrWhiteSpace(res.Detail) ? "।" : ": " + res.Detail),
                    "report.faultNeedTitle" => "রিপোর্টের শিরোনাম নেই।",
                    "report.faultNeedBody" => "রিপোর্টের বিবরণ নেই।",
                    _ => "রিপোর্ট সংরক্ষণ করা যায়নি। আবার চেষ্টা করুন।"
                }
            };
        }
        return new ExecOutcome
        {
            Ok = true,
            Message = $"{p.Codes.Count} জন শিক্ষার্থীর জন্য {res.Count}টি রিপোর্ট সংরক্ষণ হয়েছে।",
            ResultJson = JsonSerializer.Serialize(new { saved = res.Count, students = p.Codes.Count }, AgentStore.Json),
            Links = [new AgentLinkDto { Title = "শিক্ষার্থীর রিপোর্ট", Route = AgentPermissionGuard.RouteStudentReports }]
        };
    }

    /// <summary>Visual mode on /students/reports: open the add form, pick the students, write the rows, then the page's own save.</summary>
    private async Task<string?> StudentReportPlanAsync(SessionSnapshot s, string json, AgentPagePlan plan, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<StudentReportPayload>(json, AgentStore.Json) ?? new StudentReportPayload();
        plan.Route = AgentPermissionGuard.RouteStudentReports;
        if (!await _guard.HasRouteAsync(s, plan.Route, ct))
            return "শিক্ষার্থীর রিপোর্ট পেজের অনুমতি আপনার নেই।";
        if (p.Codes.Count == 0 || p.Lines.Count == 0)
            return "কার্ডে শিক্ষার্থী বা রিপোর্ট নেই।";

        plan.Steps.Add(new AgentPageStep { Op = "new", Field = "add", Phase = "filter", Target = "sr-form" });
        if (p.WholeClass && p.ClassId > 0)
        {
            plan.Steps.Add(Select("class", p.ClassId, "sr-p-class"));
            plan.Steps.Add(new AgentPageStep
            {
                Op = "check", Field = "all", Flag = true, Id = p.Codes.Count,
                Value = p.Codes.Count.ToString(CultureInfo.InvariantCulture), Phase = "students", Target = "sr-p-all"
            });
        }
        else
        {
            var names = p.Names;
            for (var i = 0; i < p.Codes.Count; i++)
            {
                var code = p.Codes[i];
                var label = i < names.Count ? names[i] : code;
                plan.Steps.Add(new AgentPageStep { Op = "pick", Field = "student", Value = code, Value2 = label, Phase = "students", Target = "sr-picked" });
            }
        }
        plan.Steps.Add(new AgentPageStep { Op = "text", Field = "date", Value = p.Date, Phase = "text", Target = "sr-date" });
        plan.Steps.Add(new AgentPageStep { Op = "clear", Field = "rows", Phase = "text", Target = "sr-rows" });
        for (var i = 0; i < p.Lines.Count; i++)
        {
            plan.Steps.Add(new AgentPageStep
            {
                Op = "row", Field = "line", Id = i, Value = p.Lines[i].Title, Value2 = p.Lines[i].Body, Phase = "text", Target = $"sr-row-{i}"
            });
        }
        return null;
    }

    /// <summary>Students of the current session by Student.ID (no phone numbers).</summary>
    private async Task<List<StudentFaultStudentDto>> ReportStudentsByCodeAsync(SessionSnapshot s, List<string> codes, CancellationToken ct)
    {
        var list = new List<StudentFaultStudentDto>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        foreach (var chunk in codes.Chunk(500))
        {
            await using var cmd = new SqlCommand($"""
SELECT st.ID, st.StudentsName, sc.RollNo, cc.Class
FROM dbo.StudentsClass AS sc
INNER JOIN dbo.Student AS st ON st.StudentID = sc.StudentID
LEFT JOIN dbo.CreateClass AS cc ON cc.ClassID = sc.ClassID
WHERE sc.SchoolID = @SchoolID AND sc.EducationYearID = @YearID
  AND st.ID IN ({string.Join(",", chunk.Select((_, i) => "@S" + i))})
""", con);
            cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
            cmd.Parameters.AddWithValue("@YearID", s.EducationYearID);
            for (var i = 0; i < chunk.Length; i++)
                cmd.Parameters.Add("@S" + i, System.Data.SqlDbType.NVarChar, 100).Value = chunk[i];
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var code = r["ID"] is DBNull ? "" : Convert.ToString(r["ID"], CultureInfo.InvariantCulture)?.Trim() ?? "";
                if (code.Length == 0 || !seen.Add(code))
                    continue;
                list.Add(new StudentFaultStudentDto
                {
                    StudentCode = code,
                    Name = r["StudentsName"] is DBNull ? "" : Convert.ToString(r["StudentsName"], CultureInfo.InvariantCulture)?.Trim() ?? "",
                    RollNo = r["RollNo"] is DBNull ? null : Convert.ToString(r["RollNo"], CultureInfo.InvariantCulture)?.Trim(),
                    ClassName = r["Class"] is DBNull ? null : Convert.ToString(r["Class"], CultureInfo.InvariantCulture)?.Trim()
                });
            }
        }
        // keep the order the user gave
        var order = codes.Select((c, i) => (c, i)).GroupBy(x => x.c, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().i, StringComparer.OrdinalIgnoreCase);
        return list.OrderBy(x => order.GetValueOrDefault(x.StudentCode, int.MaxValue)).ToList();
    }

    /// <summary>Student IDs from an array (strings or numbers) or a comma / space separated string. Bangla digits allowed.</summary>
    private static List<string> GetCodes(JsonObject o, string name)
    {
        var raw = new List<string>();
        if (o[name] is JsonArray arr)
        {
            foreach (var n in arr.Take(StudentInfoService.FaultMultiMaxStudents + 1))
                if (n is JsonValue v)
                    raw.Add(v.TryGetValue<string>(out var str) ? str : v.ToString());
        }
        else if (o[name] is JsonValue one)
        {
            raw.AddRange((one.TryGetValue<string>(out var str) ? str : one.ToString())
                .Split([',', ';', ' ', '\n', '،'], StringSplitOptions.RemoveEmptyEntries));
        }
        return raw.Select(x => BanglaText.NormalizeDigits(x ?? "").Trim())
            .Where(x => x.Length is > 0 and <= 50)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
