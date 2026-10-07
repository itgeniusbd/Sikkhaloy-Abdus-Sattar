using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Accounts;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Attendance;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Exam;
using Sikkhaloy.Shared.Menu;
using Sikkhaloy.SyncApi.Services.Agent.Llm;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>Validated absent-guardian SMS payload (server-resolved student ids only, never phone numbers).</summary>
public sealed class AbsentSmsPayload
{
    public DateTime Date { get; set; }
    public List<int> ClassIds { get; set; } = [];
    public List<string> ClassNames { get; set; } = [];
    public List<int> StudentIds { get; set; } = [];
    /// <summary>Optional custom text (sent as the attendance "reason" text, school name appended by the SMS flow).</summary>
    public string? Text { get; set; }
}

/// <summary>Validated due-reminder SMS payload (student codes for PaymentSmsService.SendDueSmsAsync).</summary>
public sealed class DueSmsPayload
{
    public List<int> ClassIds { get; set; } = [];
    public List<string> ClassNames { get; set; } = [];
    public decimal MinDue { get; set; }
    public List<string> StudentCodes { get; set; } = [];
}

/// <summary>
/// Phase 3 read-only Q&amp;A tools (attendance today, dues, results, page lookup) and the absent / due SMS drafts.
/// Every query is scoped to the JWT school + education year; phone numbers are read server-side only and are never
/// part of any tool result returned to the LLM.
/// </summary>
public sealed partial class AgentTools
{
    private const int MaxNamesInResult = 100;

    private static LlmToolDef InsightDefinition(string name) => name switch
    {
        AgentToolNames.AttendanceToday => Def(name,
            "আজকের শিক্ষার্থী উপস্থিতির সারাংশ (শ্রেণিভিত্তিক উপস্থিত/অনুপস্থিত/দেরি/ছুটি) ও অনুপস্থিতদের নাম-রোল। ফোন নম্বর দেয় না।",
            Obj(("class_id", Int("নির্দিষ্ট শ্রেণির id (ঐচ্ছিক; না দিলে সব শ্রেণি)")))),
        AgentToolNames.DuesSummary => Def(name,
            "বর্তমান বকেয়ার সারাংশ: প্রতিষ্ঠানের মোট বকেয়া, শ্রেণিভিত্তিক বকেয়া; class_id দিলে সেই শ্রেণির বেশি বকেয়াদার শিক্ষার্থী। ফোন নম্বর দেয় না।",
            Obj(("class_id", Int("শ্রেণির id (ঐচ্ছিক)")))),
        AgentToolNames.ResultsSummary => Def(name,
            "প্রকাশিত পরীক্ষার ফলাফলের সারাংশ (পাস/ফেল, গ্রেড বণ্টন, শীর্ষ শিক্ষার্থী, বিষয়ভিত্তিক ফেল)। exam_id/class_id না দিলে পরীক্ষা/শ্রেণির তালিকা দেয়।",
            Obj(("exam_id", Int("পরীক্ষার id")), ("class_id", Int("শ্রেণির id")))),
        AgentToolNames.FindPage => Def(name,
            "সফটওয়্যারের কোন পেজে কোন কাজ/রিপোর্ট তা খুঁজে লিংক দেয় (শুধু যে পেজগুলোর অনুমতি ব্যবহারকারীর আছে)। লিংকগুলো উত্তরের নিচে বাটন হিসেবে দেখানো হয়।",
            Obj(("query", Str("কী খুঁজছেন, যেমন \"বকেয়া রিপোর্ট\", \"result card\", \"attendance\""))),
            "query"),
        AgentToolNames.DraftAbsentSms => Def(name,
            "আজ অনুপস্থিত শিক্ষার্থীদের অভিভাবকদের SMS এর নিশ্চিতকরণ কার্ড তৈরি করে (আজ যাদের আগে উপস্থিতি SMS গেছে তারা বাদ)। নিশ্চিত না করা পর্যন্ত SMS যায় না।",
            Obj(("class_ids", IntArr("শ্রেণির id (ঐচ্ছিক; না দিলে সব শ্রেণি)")),
                ("text", Str("ঐচ্ছিক নিজস্ব লেখা; না দিলে প্রতিটি শিক্ষার্থীর নাম/ID/তারিখসহ স্বয়ংক্রিয় বার্তা যাবে। প্রতিষ্ঠানের নাম শেষে যোগ হয়।")))),
        AgentToolNames.DraftDueSms => Def(name,
            "বকেয়া আছে এমন শিক্ষার্থীদের অভিভাবকদের বকেয়া-রিমাইন্ডার SMS এর নিশ্চিতকরণ কার্ড তৈরি করে (প্রতিষ্ঠানের Due SMS টেমপ্লেট অনুযায়ী, প্রত্যেকের নিজের বকেয়া)। নিশ্চিত না করা পর্যন্ত SMS যায় না।",
            Obj(("class_ids", IntArr("শ্রেণির id (list_classes থেকে)")),
                ("min_due", Int("ন্যূনতম বকেয়া টাকা (ঐচ্ছিক; ডিফল্ট ১)"))),
            "class_ids"),
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };

    // ------------------------------------------------------------------ helpers

    private static object Link(string title, string route) => new { title, route };

    private async Task<string?> FirstRouteAsync(SessionSnapshot s, CancellationToken ct, params string[] routes)
    {
        foreach (var r in routes)
        {
            if (await _guard.HasRouteAsync(s, r, ct))
                return r;
        }
        return null;
    }

    /// <summary>Classes the user may see in insight tools: office = all school classes; teacher = own TecherSubject classes.</summary>
    private async Task<Dictionary<int, string>> InsightClassesAsync(SessionSnapshot s, CancellationToken ct) =>
        (await AllowedClassesAsync(s, ct))
            .Where(c => c.ClassID > 0)
            .GroupBy(c => c.ClassID)
            .ToDictionary(g => g.Key, g => g.First().Name);

    private static string Money(decimal v) => v.ToString("#,##0.##", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ attendance_today

    private sealed record AttRow(int StudentId, int ClassId, string ClassName, string Code, string Name, string Roll, string Status, string? Phone);

    private async Task<List<AttRow>> TodayAttendanceAsync(SessionSnapshot s, DateTime date, IReadOnlyCollection<int> classIds, bool withPhones, CancellationToken ct)
    {
        var list = new List<AttRow>();
        if (classIds.Count == 0)
            return list;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand($"""
SELECT ar.StudentID, ar.ClassID, cc.Class, s.ID, s.StudentsName, sc.RollNo, ar.Attendance, {(withPhones ? "s.SMSPhoneNo" : "CAST(NULL AS nvarchar(50)) AS SMSPhoneNo")}
FROM dbo.Attendance_Record AS ar
INNER JOIN dbo.Student AS s ON s.StudentID = ar.StudentID AND s.SchoolID = @SchoolID
INNER JOIN dbo.StudentsClass AS sc ON sc.StudentClassID = ar.StudentClassID AND sc.SchoolID = @SchoolID AND sc.EducationYearID = @YearID
INNER JOIN dbo.CreateClass AS cc ON cc.ClassID = ar.ClassID
WHERE ar.SchoolID = @SchoolID AND ar.EducationYearID = @YearID
  AND CAST(ar.AttendanceDate AS DATE) = @Date AND s.Status = N'Active'
  AND ar.ClassID IN ({string.Join(",", classIds.Select((_, i) => "@C" + i))})
""", con);
        cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
        cmd.Parameters.AddWithValue("@YearID", s.EducationYearID);
        cmd.Parameters.AddWithValue("@Date", date.Date);
        var i = 0;
        foreach (var id in classIds)
            cmd.Parameters.AddWithValue("@C" + i++, id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new AttRow(
                Convert.ToInt32(r["StudentID"]), Convert.ToInt32(r["ClassID"]), r["Class"]?.ToString() ?? "",
                r["ID"]?.ToString() ?? "", r["StudentsName"]?.ToString() ?? "", r["RollNo"]?.ToString() ?? "",
                (r["Attendance"]?.ToString() ?? "").Trim(), r["SMSPhoneNo"] is DBNull ? null : r["SMSPhoneNo"]?.ToString()));
        }
        return list;
    }

    /// <summary>One status per student (a student with several schedules counts once; absent wins, then late, then present).</summary>
    private static List<AttRow> PerStudent(IEnumerable<AttRow> rows) =>
        rows.GroupBy(x => x.StudentId)
            .Select(g => g.OrderBy(x => x.Status switch { "Abs" => 0, "Late Abs" => 1, "Late" => 2, "Bunk" => 3, "Leave" => 4, _ => 5 }).First())
            .ToList();

    private async Task<Dictionary<int, int>> ActiveCountsAsync(SessionSnapshot s, IReadOnlyCollection<int> classIds, CancellationToken ct)
    {
        var map = new Dictionary<int, int>();
        if (classIds.Count == 0)
            return map;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand($"""
SELECT sc.ClassID, COUNT(DISTINCT sc.StudentID) AS N
FROM dbo.StudentsClass AS sc
INNER JOIN dbo.Student AS s ON s.StudentID = sc.StudentID
WHERE sc.SchoolID = @SchoolID AND sc.EducationYearID = @YearID AND s.Status = N'Active'
  AND sc.ClassID IN ({string.Join(",", classIds.Select((_, i) => "@C" + i))})
GROUP BY sc.ClassID
""", con);
        cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
        cmd.Parameters.AddWithValue("@YearID", s.EducationYearID);
        var i = 0;
        foreach (var id in classIds)
            cmd.Parameters.AddWithValue("@C" + i++, id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            map[Convert.ToInt32(r["ClassID"])] = Convert.ToInt32(r["N"]);
        return map;
    }

    private async Task<string> AttendanceTodayAsync(SessionSnapshot s, JsonObject args, CancellationToken ct)
    {
        var classes = await InsightClassesAsync(s, ct);
        var classId = FirstInt(args, "class_id");
        if (classId > 0 && !classes.ContainsKey(classId))
            return Error(AgentPermissionGuard.IsTeacherUser(s) ? "এই শ্রেণিটি আপনার নয়।" : "এই শ্রেণি পাওয়া যায়নি (list_classes দেখুন)।");
        var ids = classId > 0 ? [classId] : classes.Keys.ToList();
        var today = AiTime.DhakaToday;
        var rows = PerStudent(await TodayAttendanceAsync(s, today, ids, false, ct));
        var totals = await ActiveCountsAsync(s, ids, ct);
        var byClass = ids
            .Select(id => new
            {
                id,
                name = classes[id],
                students = totals.TryGetValue(id, out var n) ? n : 0,
                recorded = rows.Count(x => x.ClassId == id),
                present = rows.Count(x => x.ClassId == id && x.Status == "Pre"),
                late = rows.Count(x => x.ClassId == id && x.Status == "Late"),
                absent = rows.Count(x => x.ClassId == id && x.Status is "Abs" or "Late Abs"),
                leave = rows.Count(x => x.ClassId == id && x.Status == "Leave"),
                bunk = rows.Count(x => x.ClassId == id && x.Status == "Bunk")
            })
            .Where(x => x.students > 0 || x.recorded > 0)
            .ToList();
        var absentees = rows.Where(x => x.Status is "Abs" or "Late Abs")
            .OrderBy(x => x.ClassName).ThenBy(x => int.TryParse(x.Roll, out var n) ? n : int.MaxValue)
            .ToList();
        var route = AgentPermissionGuard.IsTeacherUser(s)
            ? "/teacher/student-attendance"
            : await FirstRouteAsync(s, ct, "/attendance/student/records", "/attendance/student/manual");
        return JsonSerializer.Serialize(new
        {
            date = today.ToString("yyyy-MM-dd"),
            note = rows.Count == 0 ? "আজ এখনো কোনো উপস্থিতি নেওয়া হয়নি (অথবা ডিভাইস/ম্যানুয়াল রেকর্ড নেই)।" : null,
            totals = new
            {
                students = byClass.Sum(x => x.students),
                recorded = rows.Count,
                present = rows.Count(x => x.Status == "Pre"),
                late = rows.Count(x => x.Status == "Late"),
                absent = absentees.Count,
                leave = rows.Count(x => x.Status == "Leave")
            },
            classes = byClass.Take(MaxListRows),
            absentees = absentees.Take(MaxNamesInResult).Select(x => new { @class = x.ClassName, roll = x.Roll, name = x.Name }),
            absentees_truncated = absentees.Count > MaxNamesInResult,
            links = route is null ? null : new[] { Link("উপস্থিতি রিপোর্ট", route) }
        }, AgentStore.Json);
    }

    // ------------------------------------------------------------------ dues_summary

    private async Task<string> DuesSummaryAsync(SessionSnapshot s, JsonObject args, CancellationToken ct)
    {
        var classes = await InsightClassesAsync(s, ct);
        var classId = FirstInt(args, "class_id");
        if (classId > 0 && !classes.ContainsKey(classId))
            return Error("এই শ্রেণি পাওয়া যায়নি (list_classes দেখুন)।");
        var links = new[] { Link("বর্তমান বকেয়া রিপোর্ট", AgentPermissionGuard.RouteCurrentDue) };
        if (classId > 0)
        {
            var dto = await _reports.GetCurrentDueAsync(s, classId, null, null, null, ct);
            var due = dto.Students.Where(x => x.Due > 0).OrderByDescending(x => x.Due).ToList();
            return JsonSerializer.Serialize(new
            {
                institution_due = Money(dto.InstitutionDue),
                @class = classes[classId],
                students_with_due = due.Count,
                class_due = Money(due.Sum(x => x.Due)),
                top = due.Take(15).Select(x => new { roll = x.RollNo, name = x.Name, due = Money(x.Due) }),
                links
            }, AgentStore.Json);
        }

        decimal institution = 0;
        var rows = new List<(string Name, int Count, decimal Due)>();
        foreach (var (id, name) in classes.Take(40))
        {
            var dto = await _reports.GetCurrentDueAsync(s, id, null, null, null, ct);
            institution = dto.InstitutionDue;
            var due = dto.Students.Where(x => x.Due > 0).ToList();
            if (due.Count > 0)
                rows.Add((name, due.Count, due.Sum(x => x.Due)));
        }
        if (classes.Count == 0)
            institution = (await _reports.GetCurrentDueAsync(s, 0, null, null, null, ct)).InstitutionDue;
        return JsonSerializer.Serialize(new
        {
            institution_due = Money(institution),
            classes = rows.OrderByDescending(x => x.Due).Select(x => new { name = x.Name, students_with_due = x.Count, due = Money(x.Due) }),
            note = "শুধু চলতি শিক্ষাবর্ষের সক্রিয় শিক্ষার্থীদের মেয়াদোত্তীর্ণ/চলতি বকেয়া।",
            links
        }, AgentStore.Json);
    }

    // ------------------------------------------------------------------ results_summary

    private async Task<string> ResultsSummaryAsync(SessionSnapshot s, JsonObject args, CancellationToken ct)
    {
        var examId = FirstInt(args, "exam_id");
        var classId = FirstInt(args, "class_id");
        var teacher = AgentPermissionGuard.IsTeacherUser(s);
        var f = await MarksFiltersAsync(s, examId, classId, 0, null, null, null, ct);
        if (examId <= 0 || classId <= 0)
        {
            return JsonSerializer.Serialize(new
            {
                exams = Opts(f.Exams),
                classes = examId > 0 ? Opts(f.Classes) : null,
                hint = "exam_id ও class_id দিয়ে আবার ডাকো।"
            }, AgentStore.Json);
        }
        var exam = f.Exams.FirstOrDefault(x => x.Id == examId);
        if (exam is null)
            return Error("এই পরীক্ষা পাওয়া যায়নি।");
        var allowed = await InsightClassesAsync(s, ct);
        if (!allowed.ContainsKey(classId))
            return Error(teacher ? "এই শ্রেণিটি আপনার নয়।" : "এই শ্রেণি পাওয়া যায়নি।");

        var merit = await _exams.GetMeritListAsync(s, classId, examId, null, null, null, null, ct);
        var rows = merit.Rows;
        string? route = teacher ? null : await FirstRouteAsync(s, ct, "/exam/merit", "/exam/result-card");
        if (rows.Count == 0)
        {
            return JsonSerializer.Serialize(new
            {
                exam = exam.Name,
                @class = allowed[classId],
                note = "এই পরীক্ষা/শ্রেণির ফলাফল এখনো প্রকাশ (Publish) করা হয়নি।",
                links = route is null ? null : new[] { Link("মেধা তালিকা / ফলাফল", route) }
            }, AgentStore.Json);
        }
        var pass = rows.Count(r => r.PassStatus.Equals("Pass", StringComparison.OrdinalIgnoreCase));
        var fail = rows.Count(r => r.PassStatus.Equals("Fail", StringComparison.OrdinalIgnoreCase));
        var subjectFails = rows.SelectMany(r => r.Marks)
            .Where(m => m.PassStatus.Equals("Fail", StringComparison.OrdinalIgnoreCase))
            .GroupBy(m => m.Name)
            .Select(g => new { subject = g.Key, failed = g.Count() })
            .OrderByDescending(x => x.failed)
            .Take(15);
        return JsonSerializer.Serialize(new
        {
            exam = exam.Name,
            @class = allowed[classId],
            students = rows.Count,
            pass,
            fail,
            pass_rate = rows.Count > 0 ? Math.Round(100.0 * pass / rows.Count, 1) : 0,
            average_total = Math.Round(rows.Average(r => r.Total), 1),
            grades = rows.Where(r => r.Grade.Length > 0).GroupBy(r => r.Grade).Select(g => new { grade = g.Key, count = g.Count() }).OrderBy(x => x.grade),
            top = rows.Where(r => r.PositionClass.Length > 0).Take(5).Select(r => new { position = r.PositionClass, roll = r.RollNo, name = r.Name, total = r.Total, grade = r.Grade }),
            subject_fails = subjectFails,
            links = route is null ? null : new[] { Link("মেধা তালিকা / ফলাফল", route) }
        }, AgentStore.Json);
    }

    // ------------------------------------------------------------------ find_page

    private static readonly (string Title, string Route, string Keys)[] TeacherPages =
    [
        ("ড্যাশবোর্ড", "/teacher", "dashboard home ড্যাশবোর্ড"),
        ("নম্বর ইনপুট", "/teacher/marks", "marks mark input exam result নম্বর মার্কস পরীক্ষা"),
        ("শিক্ষার্থী উপস্থিতি", "/teacher/student-attendance", "student attendance absent উপস্থিতি হাজিরা অনুপস্থিত"),
        ("নোটিশ / হোমওয়ার্ক", "/teacher/notice", "notice homework নোটিশ হোমওয়ার্ক বাড়ির কাজ"),
        ("আমার উপস্থিতি", "/teacher/attendance", "my attendance আমার উপস্থিতি"),
        ("ক্লাস রুটিন", "/teacher/routine", "routine রুটিন"),
        ("শ্রেণি ও বিষয়", "/teacher/subjects", "subjects class বিষয় শ্রেণি"),
        ("রিপোর্ট", "/teacher/report", "report রিপোর্ট"),
        ("প্রোফাইল", "/teacher/profile", "profile প্রোফাইল"),
        ("পাসওয়ার্ড", "/teacher/password", "password পাসওয়ার্ড")
    ];

    private async Task<string> FindPageAsync(SessionSnapshot s, JsonObject args, CancellationToken ct)
    {
        var query = Clean(GetString(args, "query")).ToLowerInvariant();
        var words = query.Split([' ', ',', '/', '-'], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 1).Distinct().ToList();
        if (words.Count == 0)
            return Error("কী খুঁজছেন তা লিখুন।");

        var candidates = new List<(string Title, string Route, string Haystack)>();
        if (AgentPermissionGuard.IsTeacherUser(s))
        {
            candidates.AddRange(TeacherPages.Select(p => (p.Title, p.Route, (p.Title + " " + p.Keys + " " + p.Route).ToLowerInvariant())));
        }
        else
        {
            var menu = await _guard.MenuAsync(s, ct);
            foreach (var cat in menu.Categories)
            {
                foreach (var link in cat.Links)
                    AddLink(cat.Name, null, link);
                foreach (var sub in cat.Subs)
                {
                    foreach (var link in sub.Links)
                        AddLink(cat.Name, sub.Name, link);
                }
            }
        }

        void AddLink(string cat, string? sub, MenuLinkDto link)
        {
            if (!link.Ready || string.IsNullOrWhiteSpace(link.Route) || link.Route.Contains('{'))
                return;
            var route = "/" + link.Route.Trim().TrimStart('/');
            candidates.Add((link.Title, route, $"{link.Title} {cat} {sub} {route.Replace('/', ' ').Replace('-', ' ')}".ToLowerInvariant()));
        }

        var hits = candidates
            .GroupBy(c => c.Route, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Select(c => (c.Title, c.Route, Score: words.Count(w => c.Haystack.Contains(w, StringComparison.Ordinal))))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score).ThenBy(x => x.Title.Length)
            .Take(6)
            .ToList();
        return JsonSerializer.Serialize(new
        {
            pages = hits.Select(h => new { title = h.Title, route = h.Route }),
            note = hits.Count == 0 ? "মিলে এমন কোনো পেজ পাওয়া যায়নি (অথবা সেই পেজের অনুমতি নেই)।" : "লিংকগুলো উত্তরের নিচে বাটন হিসেবে দেখানো হবে।",
            links = hits.Select(h => Link(h.Title, h.Route))
        }, AgentStore.Json);
    }

    // ------------------------------------------------------------------ draft_absent_sms

    private async Task<HashSet<int>> AttendanceSmsSentTodayAsync(SessionSnapshot s, DateTime date, IReadOnlyCollection<int> studentIds, CancellationToken ct)
    {
        var set = new HashSet<int>();
        if (studentIds.Count == 0)
            return set;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        foreach (var chunk in studentIds.Chunk(500))
        {
            await using var cmd = new SqlCommand($"""
SELECT DISTINCT oi.StudentID
FROM dbo.SMS_OtherInfo AS oi
INNER JOIN dbo.SMS_Send_Record AS sr ON sr.SMS_Send_ID = oi.SMS_Send_ID
WHERE oi.SchoolID = @SchoolID AND CAST(sr.Date AS DATE) = @Date
  AND (sr.PurposeOfSMS = N'Attendance' OR sr.PurposeOfSMS = N'Device Attendance')
  AND oi.StudentID IN ({string.Join(",", chunk.Select((_, i) => "@S" + i))})
""", con);
            cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
            cmd.Parameters.AddWithValue("@Date", date.Date);
            for (var i = 0; i < chunk.Length; i++)
                cmd.Parameters.AddWithValue("@S" + i, chunk[i]);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                if (r["StudentID"] is not DBNull)
                    set.Add(Convert.ToInt32(r["StudentID"]));
            }
        }
        return set;
    }

    private static string AbsentMessage(AttRow row, DateTime date, string? text, string? school)
    {
        var sch = (school ?? "").Trim();
        if (string.IsNullOrWhiteSpace(text))
            return $"{row.Name} (ID: {row.Code}) is marked Absent on {date:dd MMM yyyy}. {sch}".Trim();
        return string.IsNullOrWhiteSpace(sch) || text.Contains(sch, StringComparison.OrdinalIgnoreCase) ? text : $"{text} {sch}";
    }

    private async Task<(List<AttRow> Pending, int AlreadySent, List<int> ClassIds, List<string> ClassNames, string? Error)> AbsentTargetsAsync(
        SessionSnapshot s, DateTime date, List<int> requestedClassIds, CancellationToken ct)
    {
        var classes = await InsightClassesAsync(s, ct);
        var want = requestedClassIds.Where(x => x > 0).Distinct().ToList();
        if (want.Any(id => !classes.ContainsKey(id)))
            return ([], 0, [], [], "কিছু শ্রেণি পাওয়া যায়নি (list_classes দেখুন)।");
        var ids = want.Count > 0 ? want : classes.Keys.ToList();
        var absent = PerStudent(await TodayAttendanceAsync(s, date, ids, true, ct))
            .Where(x => x.Status == "Abs")
            .ToList();
        var sent = await AttendanceSmsSentTodayAsync(s, date, absent.Select(x => x.StudentId).ToList(), ct);
        var pending = absent.Where(x => !sent.Contains(x.StudentId))
            .OrderBy(x => x.ClassName).ThenBy(x => int.TryParse(x.Roll, out var n) ? n : int.MaxValue)
            .ToList();
        return (pending, absent.Count - pending.Count, want, want.Select(id => classes[id]).ToList(), null);
    }

    private async Task<DraftOutcome> DraftAbsentSmsAsync(SessionSnapshot s, JsonObject args, AiSettings settings, CancellationToken ct)
    {
        var text = Clean(GetString(args, "text"));
        if (text.Length > MaxSmsText)
            return Fail($"SMS সর্বোচ্চ {MaxSmsText} অক্ষর হতে পারে।");
        var date = AiTime.DhakaToday.Date;
        var (pending, alreadySent, classIds, classNames, error) = await AbsentTargetsAsync(s, date, GetInts(args, "class_ids"), ct);
        if (error is not null)
            return Fail(error);
        if (pending.Count == 0)
            return Fail(alreadySent > 0
                ? $"আজ অনুপস্থিত সবার ({alreadySent} জন) অভিভাবককে আগেই উপস্থিতি SMS পাঠানো হয়েছে।"
                : "আজ কোনো অনুপস্থিত শিক্ষার্থী পাওয়া যায়নি (উপস্থিতি নেওয়া হয়েছে কিনা দেখুন)।");
        var cap = Math.Max(1, settings.MaxRecipientsPerAction);
        if (pending.Count > cap)
            return Fail($"একবারে সর্বোচ্চ {cap} জনকে পাঠানো যায়; আজ অনুপস্থিত {pending.Count} জন। শ্রেণি ভাগ করে আলাদা খসড়া করুন।");

        var valid = pending.Where(x => SmsOfficeService.IsValidBdMobile((x.Phone ?? "").Trim())).ToList();
        if (valid.Count == 0)
            return Fail("অনুপস্থিতদের কারও সঠিক মোবাইল নম্বর নেই।");
        var messages = valid.Select(x => AbsentMessage(x, date, text.Length > 0 ? text : null, s.SchoolName)).ToList();
        var total = messages.Sum(SmsOfficeService.SmsCount);
        var balance = await _sms.GetBalanceAsync(s, ct);
        var payload = new AbsentSmsPayload
        {
            Date = date,
            ClassIds = classIds,
            ClassNames = classNames,
            StudentIds = valid.Select(x => x.StudentId).Distinct().ToList(),
            Text = text.Length > 0 ? text : null
        };
        var card = new AgentConfirmCard
        {
            ToolName = AgentToolNames.DraftAbsentSms,
            Kind = "sms",
            Title = "অনুপস্থিতির SMS (" + date.ToString("dd MMM yyyy", CultureInfo.InvariantCulture) + ")",
            Text = messages[0],
            ClassIds = classIds,
            ClassNames = classNames.Count > 0 ? classNames : valid.Select(x => x.ClassName).Distinct().Take(10).ToList(),
            Audience = "students",
            RecipientCount = valid.Count,
            SampleNames = valid.Take(5).Select(x => x.Name.Trim()).ToList(),
            InvalidPhones = pending.Count - valid.Count,
            SmsParts = SmsOfficeService.SmsCount(messages[0]),
            SmsTotal = total,
            SmsBalance = balance.Balance,
            SmsBalanceAfter = balance.Balance - total,
            SmsLow = balance.Balance < total,
            SmsLocalMode = balance.LocalMode
        };
        card.Warnings.Add(text.Length > 0
            ? "সবার কাছে একই লেখা যাবে (শেষে প্রতিষ্ঠানের নাম)।"
            : "প্রত্যেকের কাছে নিজের নাম/ID/তারিখসহ বার্তা যাবে; ওপরের লেখাটি একটি নমুনা।");
        if (alreadySent > 0)
            card.Warnings.Add($"{alreadySent} জনকে আজ আগেই উপস্থিতি SMS পাঠানো হয়েছে, তারা বাদ।");
        if (card.InvalidPhones > 0)
            card.Warnings.Add($"{card.InvalidPhones} জনের সঠিক মোবাইল নম্বর নেই, তাদের কাছে যাবে না।");
        if (card.SmsLow)
            card.Warnings.Add($"SMS ব্যালেন্স যথেষ্ট নয় (দরকার {total}, আছে {balance.Balance})। আগে SMS রিচার্জ করুন।");
        if (balance.LocalMode)
            card.Warnings.Add("লোকাল/টেস্ট মোড: আসল মোবাইলে SMS যাবে না।");
        return new DraftOutcome
        {
            Ok = true,
            PayloadJson = JsonSerializer.Serialize(payload, AgentStore.Json),
            ArgsJson = JsonSerializer.Serialize(new { text, class_ids = classIds }, AgentStore.Json),
            Card = card,
            RecipientCount = valid.Count,
            SmsTotal = total
        };
    }

    private async Task<ExecOutcome> ExecuteAbsentSmsAsync(SessionSnapshot s, string payloadJson, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<AbsentSmsPayload>(payloadJson, AgentStore.Json) ?? new AbsentSmsPayload();
        var date = AiTime.DhakaToday.Date;
        if (p.Date.Date != date)
            return new ExecOutcome { Error = "এই খসড়াটি অন্য দিনের। আজকের জন্য নতুন করে বলুন।" };
        var (pending, _, _, _, error) = await AbsentTargetsAsync(s, date, p.ClassIds, ct);
        if (error is not null)
            return new ExecOutcome { Error = error };
        var wanted = p.StudentIds.ToHashSet();
        var targets = pending.Where(x => wanted.Contains(x.StudentId) && SmsOfficeService.IsValidBdMobile((x.Phone ?? "").Trim())).ToList();
        if (targets.Count == 0)
            return new ExecOutcome { Error = "পাঠানোর মতো কেউ বাকি নেই (আগেই পাঠানো হয়েছে অথবা এখন আর অনুপস্থিত নয়)।" };
        var need = targets.Sum(x => SmsOfficeService.SmsCount(AbsentMessage(x, date, p.Text, s.SchoolName)));
        var balance = await _sms.GetBalanceAsync(s, ct);
        if (balance.Balance < need)
            return new ExecOutcome { Error = $"SMS ব্যালেন্স যথেষ্ট নয় (দরকার {need}, আছে {balance.Balance})। আগে SMS রিচার্জ করুন।" };

        await _paymentSms.TrySendManualAttendanceAsync(s, new SaveStudentManualRequest
        {
            AttendanceDate = date,
            Rows = targets.Select(x => new StudentManualSaveRow
            {
                StudentID = x.StudentId,
                Attendance = "Abs",
                SendSms = true,
                Reason = p.Text,
                ID = x.Code,
                Name = x.Name,
                Phone = x.Phone
            }).ToList()
        }, ct);

        var sentNow = await AttendanceSmsSentTodayAsync(s, date, targets.Select(x => x.StudentId).ToList(), ct);
        var sent = targets.Count(x => sentNow.Contains(x.StudentId));
        var failed = targets.Count - sent;
        var result = JsonSerializer.Serialize(new { sent, failed, testMode = balance.LocalMode }, AgentStore.Json);
        if (sent == 0)
            return new ExecOutcome { Error = "SMS পাঠানো যায়নি (গেটওয়ে সাড়া দেয়নি)। পরে আবার চেষ্টা করুন।", Failed = failed, ResultJson = result };
        return new ExecOutcome
        {
            Ok = true,
            Partial = failed > 0,
            Sent = sent,
            Failed = failed,
            Message = balance.LocalMode
                ? $"টেস্ট মোড: {sent}টি অনুপস্থিতির SMS রেকর্ড হয়েছে (মোবাইলে যায়নি)।"
                : failed > 0 ? $"{sent} জন অভিভাবককে SMS গেছে, {failed} জনের কাছে যায়নি।" : $"{sent} জন অভিভাবককে অনুপস্থিতির SMS পাঠানো হয়েছে।",
            ResultJson = result
        };
    }

    // ------------------------------------------------------------------ draft_due_sms

    private async Task<(List<CurrentDueRowDto> Rows, List<int> ClassIds, List<string> ClassNames, string? Error)> DueTargetsAsync(
        SessionSnapshot s, List<int> requestedClassIds, decimal minDue, CancellationToken ct)
    {
        var (ids, names, error) = await ResolveClassesAsync(s, requestedClassIds, ct);
        if (error is not null)
            return ([], [], [], error);
        var rows = new List<CurrentDueRowDto>();
        foreach (var id in ids)
        {
            var dto = await _reports.GetCurrentDueAsync(s, id, null, null, null, ct);
            rows.AddRange(dto.Students.Where(x => x.Due >= minDue && x.Due > 0 && !string.IsNullOrWhiteSpace(x.ID)));
        }
        rows = rows.GroupBy(x => x.ID.Trim(), StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        return (rows, ids, names, null);
    }

    private async Task<DraftOutcome> DraftDueSmsAsync(SessionSnapshot s, JsonObject args, AiSettings settings, CancellationToken ct)
    {
        var minDue = Math.Max(1, FirstInt(args, "min_due"));
        var classIds = GetInts(args, "class_ids");
        if (classIds.Count == 0)
            return Fail("কোন শ্রেণির বকেয়াদারদের SMS পাঠাবেন তা বলুন (list_classes)।");
        var (rows, ids, names, error) = await DueTargetsAsync(s, classIds, minDue, ct);
        if (error is not null)
            return Fail(error);
        if (rows.Count == 0)
            return Fail($"এই শ্রেণিতে {minDue} টাকা বা বেশি বকেয়া আছে এমন কেউ নেই।");
        var cap = Math.Max(1, settings.MaxRecipientsPerAction);
        if (rows.Count > cap)
            return Fail($"একবারে সর্বোচ্চ {cap} জনকে পাঠানো যায়; এখানে বকেয়াদার {rows.Count} জন। শ্রেণি ভাগ করে অথবা min_due বাড়িয়ে আলাদা খসড়া করুন।");

        var codes = rows.Select(x => x.ID.Trim()).ToList();
        var preview = await _paymentSms.PreviewDueSmsAsync(s, codes, null, ct);
        if (preview.ValidPhones == 0)
            return Fail("বকেয়াদারদের কারও সঠিক মোবাইল নম্বর নেই।");
        var payload = new DueSmsPayload { ClassIds = ids, ClassNames = names, MinDue = minDue, StudentCodes = codes };
        var card = new AgentConfirmCard
        {
            ToolName = AgentToolNames.DraftDueSms,
            Kind = "sms",
            Title = "বকেয়া রিমাইন্ডার SMS",
            Text = preview.Sample ?? "",
            ClassIds = ids,
            ClassNames = names,
            Audience = "students",
            RecipientCount = preview.ValidPhones,
            SampleNames = rows.Take(5).Select(x => x.Name.Trim()).ToList(),
            InvalidPhones = preview.InvalidPhones,
            SmsParts = preview.Sample is null ? 0 : SmsOfficeService.SmsCount(preview.Sample),
            SmsTotal = preview.TotalParts,
            SmsBalance = preview.Balance,
            SmsBalanceAfter = preview.Balance - preview.TotalParts,
            SmsLow = preview.Balance < preview.TotalParts,
            SmsLocalMode = (await _sms.GetBalanceAsync(s, ct)).LocalMode
        };
        card.Warnings.Add($"মোট বকেয়া {Money(rows.Sum(x => x.Due))} টাকা ({rows.Count} জন)। প্রত্যেকের কাছে নিজের বকেয়ার বার্তা যাবে; ওপরের লেখাটি একটি নমুনা" +
                          (preview.HasTemplate ? " (প্রতিষ্ঠানের Due SMS টেমপ্লেট)।" : "।") + " এই লেখা এখান থেকে বদলানো যায় না।");
        if (preview.InvalidPhones > 0)
            card.Warnings.Add($"{preview.InvalidPhones} জনের সঠিক মোবাইল নম্বর নেই, তাদের কাছে যাবে না।");
        if (card.SmsLow)
            card.Warnings.Add($"SMS ব্যালেন্স যথেষ্ট নয় (দরকার {preview.TotalParts}, আছে {preview.Balance})। আগে SMS রিচার্জ করুন।");
        if (card.SmsLocalMode)
            card.Warnings.Add("লোকাল/টেস্ট মোড: আসল মোবাইলে SMS যাবে না।");
        return new DraftOutcome
        {
            Ok = true,
            PayloadJson = JsonSerializer.Serialize(payload, AgentStore.Json),
            ArgsJson = JsonSerializer.Serialize(new { class_ids = ids, min_due = minDue }, AgentStore.Json),
            Card = card,
            RecipientCount = preview.ValidPhones,
            SmsTotal = preview.TotalParts
        };
    }

    private async Task<ExecOutcome> ExecuteDueSmsAsync(SessionSnapshot s, string payloadJson, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<DueSmsPayload>(payloadJson, AgentStore.Json) ?? new DueSmsPayload();
        var (rows, _, _, error) = await DueTargetsAsync(s, p.ClassIds, Math.Max(1, p.MinDue), ct);
        if (error is not null)
            return new ExecOutcome { Error = error };
        var wanted = p.StudentCodes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var codes = rows.Select(x => x.ID.Trim()).Where(wanted.Contains).ToList();
        if (codes.Count == 0)
            return new ExecOutcome { Error = "এখন আর কারও বকেয়া নেই, তাই SMS পাঠানো হয়নি।" };
        var res = await _paymentSms.SendDueSmsAsync(s, new DueSmsRequest { Ids = codes }, ct);
        var local = (await _sms.GetBalanceAsync(s, ct)).LocalMode;
        var result = JsonSerializer.Serialize(new { sent = res.Saved, failed = res.Failed, testMode = local }, AgentStore.Json);
        if (!res.Succeeded)
        {
            return new ExecOutcome
            {
                Error = res.Error switch
                {
                    "acc.smsLow" => "SMS ব্যালেন্স যথেষ্ট নয়। আগে SMS রিচার্জ করুন।",
                    "acc.smsNoPhone" => "বকেয়াদারদের কারও সঠিক মোবাইল নম্বর নেই।",
                    null => "SMS পাঠানো যায়নি (গেটওয়ে সাড়া দেয়নি)।",
                    _ => res.Error
                },
                Failed = res.Failed,
                ResultJson = result
            };
        }
        return new ExecOutcome
        {
            Ok = true,
            Partial = res.Failed > 0,
            Sent = res.Saved,
            Failed = res.Failed,
            Message = local
                ? $"টেস্ট মোড: {res.Saved}টি বকেয়া SMS রেকর্ড হয়েছে (মোবাইলে যায়নি)।"
                : res.Failed > 0 ? $"{res.Saved} জনকে বকেয়া SMS গেছে, {res.Failed} জনের কাছে যায়নি।" : $"{res.Saved} জন অভিভাবককে বকেয়া SMS পাঠানো হয়েছে।",
            ResultJson = result
        };
    }
}