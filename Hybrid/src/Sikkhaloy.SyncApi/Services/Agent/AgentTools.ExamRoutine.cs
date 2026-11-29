using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Routine;
using Sikkhaloy.SyncApi.Services.Agent.Llm;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>Validated exam-routine draft: one column per class, one row per exam date + time slot.</summary>
public sealed class ExamRoutinePayload
{
    public string Name { get; set; } = "";
    public List<ExamRoutineClassPayload> Classes { get; set; } = [];
    public List<ExamRoutineRowPayload> Rows { get; set; } = [];
    /// <summary>Photo routines: red items that will not be saved (listed again in the result message).</summary>
    public List<string> NotSaved { get; set; } = [];
}

public sealed class ExamRoutineClassPayload
{
    public int ClassID { get; set; }
    public string Name { get; set; } = "";
}

public sealed class ExamRoutineRowPayload
{
    /// <summary>yyyy-MM-dd</summary>
    public string Date { get; set; } = "";
    /// <summary>"h:mm tt"</summary>
    public string Start { get; set; } = "";
    public string End { get; set; } = "";
    public int Minutes { get; set; }
    /// <summary>Subject per class column (same order as <see cref="ExamRoutinePayload.Classes"/>); 0 = no exam.</summary>
    public List<int> Subjects { get; set; } = [];
}

/// <summary>
/// Exam routine through the agent: the LLM only gathers inputs and edits (arguments); a deterministic C# generator
/// lays the subjects of each class (SubjectForGroup, same list as the Exam Routine page) on exam dates/time slots so a
/// class never has two exams in one slot, common subjects fall on the same slot across classes, off days / holidays /
/// rest days are skipped. Saved after confirm through <see cref="RoutineService.SaveExamAsync"/> (Exam_Routine_* tables,
/// one transaction) exactly like the Exam Routine page. Office users only.
/// </summary>
public sealed partial class AgentTools
{
    private const int MaxExamRoutineClasses = 30;
    private const int MaxExamRoutineRows = 80;
    private const int MaxExamRoutineNameLength = 80;

    private static LlmToolDef ExamRoutineDefinition(string name) => name switch
    {
        AgentToolNames.ExamRoutineOptions => Def(name,
            "পরীক্ষার রুটিন বানানোর তথ্য। class_ids ছাড়া: শ্রেণি, পরীক্ষার তালিকা ও আগের পরীক্ষার রুটিনের নাম। class_ids দিলে: প্রতিটি শ্রেণির পরীক্ষার বিষয় (id, name)।",
            Obj(("class_ids", IntArr("শ্রেণির id (ঐচ্ছিক)")))),
        AgentToolNames.DraftExamRoutine => Def(name,
            "পরীক্ষার রুটিনের খসড়া ও গ্রিড প্রিভিউ কার্ড তৈরি করে (সারি = তারিখ/সময়, কলাম = শ্রেণি)। সার্ভার নিশ্চিত করে কোনো শ্রেণির একই সময়ে দুটি পরীক্ষা নেই, সাপ্তাহিক ছুটি/সরকারি ছুটি/বিরতির দিন বাদ যায় এবং একই বিষয় সম্ভব হলে সব শ্রেণিতে একই দিনে হয়। পরিবর্তন চাইলে আগের আর্গুমেন্টসহ একই টুল আবার ডাকবে (fixed / subject_order / exclude / holidays / gap_days ইত্যাদি বদলে)। নিশ্চিত না করা পর্যন্ত কিছু সংরক্ষণ হয় না।",
            Obj(("name", Str("রুটিনের নাম, যেমন \"অর্ধবার্ষিক পরীক্ষা ২০২৬\" (exam_id দিলে ঐচ্ছিক)")),
                ("exam_id", Int("কোন পরীক্ষা (exam_routine_options থেকে, ঐচ্ছিক; নাম ঠিক করতে)")),
                ("class_ids", IntArr("যে শ্রেণিগুলোর রুটিন")),
                ("start_date", Str("প্রথম পরীক্ষার তারিখ yyyy-MM-dd")),
                ("off_days", StrArr("সাপ্তাহিক ছুটির দিন, যেমন [\"Fri\"]; না দিলে শুধু শুক্রবার")),
                ("holidays", StrArr("পরীক্ষা হবে না এমন তারিখ yyyy-MM-dd (ঐচ্ছিক)")),
                ("subjects_per_day", Int("দিনে একটি শ্রেণির কয়টি পরীক্ষা (ডিফল্ট ১, সর্বোচ্চ ৪)")),
                ("start_time", Str("প্রথম পরীক্ষা শুরুর সময়, যেমন \"10:00 AM\" (ডিফল্ট 10:00 AM)")),
                ("duration_minutes", Int("প্রতিটি পরীক্ষা কত মিনিট (ডিফল্ট ১৮০)")),
                ("session_gap_minutes", Int("দিনে একাধিক পরীক্ষা হলে মাঝের বিরতি মিনিট (ডিফল্ট ৩০)")),
                ("sessions", ObjArr("দিনের প্রতিটি পরীক্ষার আলাদা সময় (ঐচ্ছিক; দিলে subjects_per_day/start_time উপেক্ষা)",
                    ("start_time", Str("শুরুর সময়")), ("duration_minutes", Int("কত মিনিট")))),
                ("gap_days", Int("দুই পরীক্ষার দিনের মাঝে কয়টি কর্মদিবস বিরতি (ডিফল্ট ০)")),
                ("subject_order", IntArr("এই ক্রমে বিষয়গুলো আগে হবে (বিষয়ের id; বাকিগুলো স্বাভাবিক ক্রমে)")),
                ("exclude", ObjArr("রুটিনে রাখবে না এমন বিষয়",
                    ("subject_id", Int("বিষয়ের id")), ("class_id", Int("শুধু এই শ্রেণির জন্য (ঐচ্ছিক)")))),
                ("fixed", ObjArr("ব্যবহারকারীর নির্দিষ্ট করা পরীক্ষা, যেমন গণিত ২০ নভেম্বর",
                    ("subject_id", Int("বিষয়ের id")), ("date", Str("তারিখ yyyy-MM-dd")),
                    ("session", Int("দিনের কততম পরীক্ষা (১ থেকে, ডিফল্ট ১)")), ("class_id", Int("শুধু এই শ্রেণির জন্য (ঐচ্ছিক)")))),
                ("align", Bool("true (ডিফল্ট) = একই বিষয় সব শ্রেণিতে একই দিনে; false = যত কম দিনে সম্ভব"))),
            "class_ids", "start_date"),
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };

    // ------------------------------------------------------------------ helpers

    private static readonly string[] ExamDateFormats =
    [
        "yyyy-MM-dd", "yyyy-M-d", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "d-M-yyyy", "dd.MM.yyyy",
        "d MMMM yyyy", "d MMM yyyy", "MMMM d yyyy", "MMMM d, yyyy", "MMM d, yyyy", "d MMMM, yyyy"
    ];

    /// <summary>"2026-11-15", "15/11/2026", "15 November 2026", "১৫ই নভেম্বর" (year defaults to the coming date).</summary>
    internal static DateTime? ParseExamDay(string? text)
    {
        var t = BanglaText.NormalizeDigits(text ?? "").Trim();
        if (t.Length == 0)
            return null;
        if (DateTime.TryParseExact(t, ExamDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var exact))
            return exact.Date;
        var m = Regex.Match(t.ToLowerInvariant(), @"(\d{1,2})\s*(?:ই|লা|শে|এ|th|st|nd|rd|তারিখ)?\s*([\p{L}\p{M}]+)[,\s]*(\d{4})?");
        if (!m.Success)
            return null;
        var word = m.Groups[2].Value;
        var month = Array.FindIndex(Months, x => x.En == word || x.Abbr == word || x.Bn.Contains(word)
                                                 || (word.Length >= 3 && x.En.StartsWith(word, StringComparison.Ordinal)));
        if (month < 0)
            return null;
        var day = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var today = AiTime.DhakaToday;
        var year = m.Groups[3].Success ? int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) : today.Year;
        if (day < 1 || day > DateTime.DaysInMonth(year, month + 1))
            return null;
        var date = new DateTime(year, month + 1, day);
        if (!m.Groups[3].Success && date < today.AddDays(-60))
            date = date.AddYears(1);
        return date;
    }

    private static string Hours(int minutes)
    {
        var h = minutes / 60.0;
        return h.ToString("0.##", CultureInfo.InvariantCulture) + (Math.Abs(h - 1) < 0.001 ? " hour" : " hours");
    }

    private static string BnDate(DateTime d) =>
        new(d.ToString("dd/MM", CultureInfo.InvariantCulture).Select(ch => ch is >= '0' and <= '9' ? (char)('০' + (ch - '0')) : ch).ToArray());

    private async Task<HashSet<string>> ExamRoutineNamesAsync(SessionSnapshot s, CancellationToken ct) =>
        (await _routines.GetExamAsync(s, 0, ct)).Saved.Select(x => x.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static async Task<Dictionary<int, int>> SubjectSnAsync(SqlConnection con, IReadOnlyCollection<int> ids, CancellationToken ct)
    {
        var map = new Dictionary<int, int>();
        if (ids.Count == 0)
            return map;
        var list = ids.ToList();
        await using var cmd = new SqlCommand(
            $"SELECT SubjectID, ISNULL(SN, 9999) AS SN FROM dbo.Subject WHERE SubjectID IN ({string.Join(",", list.Select((_, i) => "@S" + i))})", con);
        for (var i = 0; i < list.Count; i++)
            cmd.Parameters.AddWithValue("@S" + i, list[i]);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            map[Convert.ToInt32(r["SubjectID"])] = Convert.ToInt32(r["SN"]);
        return map;
    }

    // ------------------------------------------------------------------ exam_routine_options (read)

    private async Task<string> ExamRoutineOptionsAsync(SessionSnapshot s, JsonObject args, CancellationToken ct)
    {
        var classes = (await AllowedClassesAsync(s, ct)).Where(c => c.ClassID > 0).OrderBy(c => c.SortOrder).ToList();
        var wanted = GetInts(args, "class_ids").Where(x => x > 0).Distinct().ToList();
        if (wanted.Count == 0)
        {
            var filters = await _exams.GetFiltersAsync(s, "input", 0, 0, null, null, null, 0, ct);
            var saved = (await _routines.GetExamAsync(s, 0, ct)).Saved;
            return JsonSerializer.Serialize(new
            {
                classes = classes.Take(MaxListRows).Select(c => new { id = c.ClassID, name = c.Name }),
                exams = Opts(filters.Exams),
                existing_exam_routines = saved.Take(30).Select(x => new { id = x.RoutineID, name = x.Name }),
                note = "বিষয় জানতে class_ids দিয়ে আবার ডাকুন।"
            }, AgentStore.Json);
        }
        var allowed = classes.ToDictionary(c => c.ClassID, c => c.Name);
        var ids = wanted.Where(allowed.ContainsKey).Take(MaxExamRoutineClasses).ToList();
        if (ids.Count == 0)
            return Error("এই শ্রেণিগুলো পাওয়া যায়নি। exam_routine_options থেকে id নিন।");
        var result = new List<object>();
        foreach (var id in ids)
        {
            var subjects = await _routines.GetExamSubjectsAsync(s, id, ct);
            result.Add(new { id, name = allowed[id], subjects = subjects.Select(x => new { id = x.Id, name = x.Name }) });
        }
        return JsonSerializer.Serialize(new { classes = result }, AgentStore.Json);
    }

    // ------------------------------------------------------------------ draft_exam_routine

    private async Task<DraftOutcome> DraftExamRoutineAsync(SessionSnapshot s, JsonObject args, CancellationToken ct)
    {
        if (IsPhotoSource(args))
            return await DraftExamRoutineFromPhotoAsync(s, args, ct);
        // ---- classes
        var allowedClasses = (await AllowedClassesAsync(s, ct)).Where(c => c.ClassID > 0).GroupBy(c => c.ClassID).ToDictionary(g => g.Key, g => g.First());
        var classIds = GetInts(args, "class_ids").Where(x => x > 0).Distinct().ToList();
        if (classIds.Count == 0)
            return Fail("কোন শ্রেণিগুলোর পরীক্ষার রুটিন হবে বলুন (exam_routine_options)।");
        if (classIds.Any(id => !allowedClasses.ContainsKey(id)))
            return Fail("কিছু শ্রেণির id এই প্রতিষ্ঠানে নেই। exam_routine_options থেকে সঠিক id নিন।");
        if (classIds.Count > MaxExamRoutineClasses)
            return Fail($"একবারে সর্বোচ্চ {MaxExamRoutineClasses}টি শ্রেণির রুটিন করা যায়।");
        var cls = classIds.Select(id => allowedClasses[id]).OrderBy(c => c.SortOrder).ToList();

        // ---- name
        var name = Clean(GetString(args, "name"));
        var examId = FirstInt(args, "exam_id");
        if (name.Length == 0 && examId > 0)
        {
            var filters = await _exams.GetFiltersAsync(s, "input", 0, 0, null, null, null, 0, ct);
            var exam = filters.Exams.FirstOrDefault(e => e.Id == examId);
            if (exam is null)
                return Fail("পরীক্ষাটি পাওয়া যায়নি। exam_routine_options থেকে id নিন।");
            name = Clean(exam.Name + " রুটিন");
        }
        if (name.Length == 0)
            return Fail("রুটিনের একটি নাম দিন বা কোন পরীক্ষার রুটিন তা বলুন।");
        if (name.Length > MaxExamRoutineNameLength)
            return Fail($"রুটিনের নাম সর্বোচ্চ {MaxExamRoutineNameLength} অক্ষর হতে পারে।");
        if ((await ExamRoutineNamesAsync(s, ct)).Contains(name))
            return Fail($"\"{name}\" নামে আগেই একটি পরীক্ষার রুটিন আছে। অন্য নাম দিন (বা পুরোনোটি Exam Routine পেজে সম্পাদনা করুন)।");

        // ---- calendar
        var start = ParseExamDay(GetString(args, "start_date"));
        if (start is null)
            return Fail("প্রথম পরীক্ষার তারিখ বলুন (যেমন 2026-11-15)।");
        var warnings = new List<string>();
        if (start.Value < AiTime.DhakaToday)
            warnings.Add("শুরুর তারিখটি আজকের আগের।");
        var off = new HashSet<DayOfWeek>();
        foreach (var d in GetStrings(args, "off_days").Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            var code = DayCode(d);
            if (code is null)
                return Fail($"\"{d}\" দিনটি বোঝা যায়নি। Sat/Sun/Mon/Tue/Wed/Thu/Fri বা বাংলায় দিন লিখুন।");
            off.Add(DayOfWeekOf(code));
        }
        if (args["off_days"] is null)
            off.Add(DayOfWeek.Friday);
        if (off.Count >= 7)
            return Fail("সপ্তাহে অন্তত একটি পরীক্ষার দিন থাকতে হবে।");
        var holidays = new HashSet<DateTime>();
        foreach (var h in GetStrings(args, "holidays").Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            var day = ParseExamDay(h);
            if (day is null)
                return Fail($"ছুটির তারিখ \"{h}\" বোঝা যায়নি (yyyy-MM-dd দিন)।");
            holidays.Add(day.Value);
        }
        var gapDays = Math.Clamp(GetInts(args, "gap_days").FirstOrDefault(), 0, 7);
        bool Working(DateTime d) => !off.Contains(d.DayOfWeek) && !holidays.Contains(d);
        var dates = new List<DateTime>();
        var cursor = start.Value;
        for (var guard = 0; dates.Count < MaxExamRoutineRows && guard < 800; guard++)
        {
            if (!Working(cursor))
            {
                cursor = cursor.AddDays(1);
                continue;
            }
            dates.Add(cursor);
            cursor = cursor.AddDays(1);
            for (var rest = 0; rest < gapDays && guard < 800; guard++)
            {
                if (Working(cursor))
                    rest++;
                cursor = cursor.AddDays(1);
            }
        }
        if (dates.Count == 0)
            return Fail("এই নিয়মে কোনো পরীক্ষার দিন পাওয়া যায়নি; ছুটির দিনগুলো দেখুন।");
        if (!Working(start.Value))
            warnings.Add($"{BnDate(start.Value)} ছুটির দিন, তাই পরীক্ষা শুরু {BnDate(dates[0])} থেকে।");

        // ---- time slots in a day
        var defaultMinutes = GetInts(args, "duration_minutes").FirstOrDefault();
        if (defaultMinutes == 0)
            defaultMinutes = 180;
        if (defaultMinutes is < 15 or > 360)
            return Fail("পরীক্ষার সময় ১৫ থেকে ৩৬০ মিনিটের মধ্যে দিন।");
        var sessions = new List<(TimeSpan Start, int Minutes)>();
        var sessionItems = GetObjects(args, "sessions");
        if (sessionItems.Count > 0)
        {
            foreach (var item in sessionItems.Take(4))
            {
                var at = ParseClock(GetString(item, "start_time"));
                if (at is null)
                    return Fail("প্রতিটি পরীক্ষার শুরুর সময় দিন, যেমন 10:00 AM।");
                var mins = GetInts(item, "duration_minutes").FirstOrDefault();
                if (mins == 0)
                    mins = defaultMinutes;
                if (mins is < 15 or > 360)
                    return Fail("পরীক্ষার সময় ১৫ থেকে ৩৬০ মিনিটের মধ্যে দিন।");
                sessions.Add((at.Value, mins));
            }
            sessions = sessions.OrderBy(x => x.Start).ToList();
        }
        else
        {
            var perDay = Math.Clamp(GetInts(args, "subjects_per_day").FirstOrDefault(), 1, 4);
            var first = GetString(args, "start_time");
            var at = first.Length == 0 ? new TimeSpan(10, 0, 0) : ParseClock(first);
            if (at is null)
                return Fail("পরীক্ষা শুরুর সময় বোঝা যায়নি, যেমন 10:00 AM লিখুন।");
            var gap = args["session_gap_minutes"] is null ? 30 : Math.Clamp(GetInts(args, "session_gap_minutes").FirstOrDefault(), 0, 240);
            var clock = at.Value;
            for (var i = 0; i < perDay; i++)
            {
                sessions.Add((clock, defaultMinutes));
                clock = clock.Add(TimeSpan.FromMinutes(defaultMinutes + gap));
            }
        }
        for (var i = 0; i < sessions.Count; i++)
        {
            var end = sessions[i].Start.Add(TimeSpan.FromMinutes(sessions[i].Minutes));
            if (end > TimeSpan.FromHours(23.5))
                return Fail("পরীক্ষা রাত ১১:৩০ এর পরে শেষ হচ্ছে; সময় দেখুন।");
            if (i + 1 < sessions.Count && end > sessions[i + 1].Start)
                return Fail("দিনের দুটি পরীক্ষার সময় একটির সাথে আরেকটি মিলে যাচ্ছে।");
        }
        var perDaySlots = sessions.Count;
        var maxSlots = Math.Min(dates.Count * perDaySlots, MaxExamRoutineRows * perDaySlots);

        // ---- subjects per class (Exam Routine page list) minus exclusions
        var excludeItems = GetObjects(args, "exclude");
        var subjectsByClass = new List<List<RoutineOptionDto>>();
        var subjectNames = new Dictionary<int, string>();
        foreach (var c in cls)
        {
            var list = (await _routines.GetExamSubjectsAsync(s, c.ClassID, ct))
                .Where(x => !excludeItems.Any(e => FirstInt(e, "subject_id") == x.Id && (FirstInt(e, "class_id") <= 0 || FirstInt(e, "class_id") == c.ClassID)))
                .ToList();
            foreach (var x in GetInts(args, "exclude_subject_ids"))
                list.RemoveAll(y => y.Id == x);
            if (list.Count == 0)
                warnings.Add($"{c.Name}: কোনো পরীক্ষার বিষয় নেই (Subject → Class দেখুন)।");
            subjectsByClass.Add(list);
            foreach (var x in list)
                subjectNames[x.Id] = x.Name;
        }
        if (subjectsByClass.All(l => l.Count == 0))
            return Fail("নির্বাচিত শ্রেণিগুলোর কোনো পরীক্ষার বিষয় পাওয়া যায়নি।");

        // ---- global subject order: user order → subject serial (SN) → shared by more classes → name
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        var sn = await SubjectSnAsync(con, subjectNames.Keys.ToList(), ct);
        var userOrder = GetInts(args, "subject_order").Where(subjectNames.ContainsKey).Distinct().ToList();
        var shared = subjectNames.Keys.ToDictionary(id => id, id => subjectsByClass.Count(l => l.Any(x => x.Id == id)));
        var order = subjectNames.Keys
            .OrderBy(id => userOrder.IndexOf(id) is var u && u >= 0 ? u : int.MaxValue)
            .ThenBy(id => sn.GetValueOrDefault(id, 9999))
            .ThenByDescending(id => shared[id])
            .ThenBy(id => subjectNames[id], StringComparer.CurrentCulture)
            .ToList();
        var pos = order.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
        var pending = subjectsByClass.Select(l => l.Select(x => x.Id).OrderBy(id => pos[id]).ToList()).ToList();
        var grid = cls.Select(_ => new int[maxSlots]).ToArray();

        // ---- fixed exams (edits by chat)
        var fixedItems = GetObjects(args, "fixed");
        foreach (var f in fixedItems)
        {
            var sid = FirstInt(f, "subject_id");
            var day = ParseExamDay(GetString(f, "date"));
            if (day is null)
                return Fail("নির্দিষ্ট পরীক্ষার তারিখ বোঝা যায়নি (yyyy-MM-dd দিন)।");
            var di = dates.IndexOf(day.Value);
            if (di < 0)
                return Fail($"{BnDate(day.Value)} এই রুটিনের পরীক্ষার দিন নয় (ছুটি/বিরতির দিন বা শুরুর আগে)।");
            var session = Math.Max(1, FirstInt(f, "session"));
            if (session > perDaySlots)
                return Fail($"দিনে {perDaySlots}টি পরীক্ষা, তাই session ১ থেকে {perDaySlots} দিন।");
            var slot = di * perDaySlots + session - 1;
            if (slot >= maxSlots)
                return Fail("নির্দিষ্ট তারিখটি রুটিনের সীমার বাইরে।");
            var classFilter = FirstInt(f, "class_id");
            var hit = 0;
            for (var c = 0; c < cls.Count; c++)
            {
                if (classFilter > 0 && cls[c].ClassID != classFilter)
                    continue;
                if (!subjectsByClass[c].Any(x => x.Id == sid))
                {
                    if (classFilter > 0)
                        return Fail($"{cls[c].Name}: বিষয়টি এই শ্রেণির পরীক্ষার বিষয়ের তালিকায় নেই।");
                    continue;
                }
                if (grid[c][slot] != 0 && grid[c][slot] != sid)
                    return Fail($"{cls[c].Name}: {BnDate(day.Value)} এ একই সময়ে দুটি পরীক্ষা নির্দিষ্ট করা হয়েছে।");
                if (grid[c][slot] == 0 && !pending[c].Remove(sid))
                    return Fail($"{cls[c].Name}: {subjectNames.GetValueOrDefault(sid, "বিষয়টি")} একাধিক তারিখে নির্দিষ্ট করা হয়েছে।");
                grid[c][slot] = sid;
                hit++;
            }
            if (hit == 0)
                return Fail("নির্দিষ্ট পরীক্ষার বিষয়টি নির্বাচিত কোনো শ্রেণির নয়।");
        }

        // ---- fill (deterministic): each slot takes the earliest pending subject; every class that still has it sits it
        var align = GetBool(args, "align") ?? true;
        var lastSlot = -1;
        for (var slot = 0; slot < maxSlots; slot++)
        {
            if (cls.Select((_, c) => grid[c][slot]).Any(x => x != 0))
                lastSlot = Math.Max(lastSlot, slot);
            var free = Enumerable.Range(0, cls.Count).Where(c => grid[c][slot] == 0 && pending[c].Count > 0).ToList();
            if (free.Count == 0)
            {
                if (pending.All(p => p.Count == 0))
                    break;
                continue;
            }
            var primary = free.SelectMany(c => pending[c]).MinBy(id => pos[id]);
            foreach (var c in free.Where(c => pending[c].Contains(primary)).ToList())
            {
                grid[c][slot] = primary;
                pending[c].Remove(primary);
            }
            foreach (var c in free.Where(c => grid[c][slot] == 0))
            {
                // other classes keep their shared subjects for the common slot; class-only subjects fill the gap
                var pick = pending[c].FirstOrDefault(id => !align || pending.Where((_, o) => o != c).All(p => !p.Contains(id)));
                if (pick == 0)
                    continue;
                grid[c][slot] = pick;
                pending[c].Remove(pick);
            }
            lastSlot = slot;
        }
        for (var slot = maxSlots - 1; slot > lastSlot; slot--)
        {
            if (cls.Select((_, c) => grid[c][slot]).Any(x => x != 0))
            {
                lastSlot = slot; // a fixed exam after the last generated one
                break;
            }
        }
        if (pending.Any(p => p.Count > 0))
            return Fail($"সব বিষয় {MaxExamRoutineRows} দিনের মধ্যে বসানো যায়নি; দিনে বেশি পরীক্ষা দিন বা বিরতি কমান।");

        // ---- rows (skip slots where nobody sits an exam)
        var payload = new ExamRoutinePayload
        {
            Name = name,
            Classes = cls.Select(c => new ExamRoutineClassPayload { ClassID = c.ClassID, Name = c.Name }).ToList()
        };
        var gridCard = new AgentGrid { Title = name, Corner = "তারিখ / সময়", Columns = cls.Select(c => c.Name).ToList() };
        var summary = new StringBuilder();
        for (var slot = 0; slot <= lastSlot; slot++)
        {
            var row = cls.Select((_, c) => grid[c][slot]).ToList();
            if (row.All(x => x == 0))
                continue;
            var date = dates[slot / perDaySlots];
            var (at, mins) = sessions[slot % perDaySlots];
            var startText = Clock(at);
            var endText = Clock(at.Add(TimeSpan.FromMinutes(mins)));
            payload.Rows.Add(new ExamRoutineRowPayload
            {
                Date = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Start = startText,
                End = endText,
                Minutes = mins,
                Subjects = row
            });
            gridCard.Rows.Add(new AgentGridRow
            {
                Label = $"{BnDate(date)} {DayBn(RoutineWeekDays[((int)date.DayOfWeek + 1) % 7])}\n{startText}-{endText}",
                Cells = row.Select(id => id > 0 ? subjectNames.GetValueOrDefault(id, "?") : "—").ToList()
            });
            summary.Append(date.ToString("yyyy-MM-dd ddd", CultureInfo.InvariantCulture)).Append(' ').Append(startText).Append(": ")
                .Append(string.Join(", ", row.Select((id, c) => (id, c)).Where(x => x.id > 0).Select(x => $"{cls[x.c].Name}={subjectNames.GetValueOrDefault(x.id, "?")}")))
                .AppendLine();
        }
        if (payload.Rows.Count > MaxExamRoutineRows)
            return Fail($"রুটিনে {payload.Rows.Count}টি সারি হচ্ছে (সর্বোচ্চ {MaxExamRoutineRows})।");
        var examDays = payload.Rows.Select(r => r.Date).Distinct().Count();
        if (holidays.Count > 0)
            warnings.Add($"ছুটির তারিখ বাদ: {string.Join(", ", holidays.Order().Select(BnDate))}।");

        var card = new AgentConfirmCard
        {
            ToolName = AgentToolNames.DraftExamRoutine,
            Kind = AgentToolNames.KindOf(AgentToolNames.DraftExamRoutine),
            Title = name,
            ClassNames = cls.Select(c => c.Name).ToList(),
            ClassIds = cls.Select(c => c.ClassID).ToList(),
            Text = $"{examDays} দিনে {payload.Rows.Count}টি পরীক্ষার সময়: {BnDate(dates[0])} থেকে {BnDate(DateTime.ParseExact(payload.Rows[^1].Date, "yyyy-MM-dd", CultureInfo.InvariantCulture))}; " +
                   $"সাপ্তাহিক ছুটি {(off.Count == 0 ? "নেই" : string.Join(", ", RoutineWeekDays.Where(d => off.Contains(DayOfWeekOf(d))).Select(DayBn)))}" +
                   (gapDays > 0 ? $", দুই পরীক্ষার মাঝে {gapDays} দিন বিরতি" : "") + "।"
        };
        card.Grids.Add(gridCard);
        card.Summary = summary.Length > 8000 ? summary.ToString(0, 8000) + "…" : summary.ToString();
        card.Warnings.AddRange(warnings.Take(20));

        return new DraftOutcome
        {
            Ok = true,
            PayloadJson = JsonSerializer.Serialize(payload, AgentStore.Json),
            ArgsJson = JsonSerializer.Serialize(new
            {
                name,
                exam_id = examId,
                class_ids = cls.Select(c => c.ClassID).ToList(),
                start_date = start.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                off_days = RoutineWeekDays.Where(d => off.Contains(DayOfWeekOf(d))).ToList(),
                holidays = holidays.Order().Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToList(),
                sessions = sessions.Select(x => new { start_time = Clock(x.Start), duration_minutes = x.Minutes }).ToList(),
                gap_days = gapDays,
                subject_order = userOrder,
                exclude = excludeItems,
                @fixed = fixedItems,
                align
            }, AgentStore.Json),
            Card = card
        };
    }

    // ------------------------------------------------------------------ execute (after confirm)

    private async Task<ExecOutcome> ExecuteExamRoutineAsync(SessionSnapshot s, string payloadJson, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<ExamRoutinePayload>(payloadJson, AgentStore.Json) ?? new ExamRoutinePayload();
        if (p.Name.Length == 0 || p.Classes.Count == 0 || p.Rows.Count == 0)
            return new ExecOutcome { Error = "খসড়াটি অসম্পূর্ণ।" };
        var allowed = (await AllowedClassesAsync(s, ct)).Select(c => c.ClassID).ToHashSet();
        if (p.Classes.Any(c => !allowed.Contains(c.ClassID)))
            return new ExecOutcome { Error = "কিছু শ্রেণি আর পাওয়া যাচ্ছে না।" };
        if ((await ExamRoutineNamesAsync(s, ct)).Contains(p.Name.Trim()))
            return new ExecOutcome { Error = $"\"{p.Name}\" নামে পরীক্ষার রুটিন আগেই আছে (হয়তো আগেই সংরক্ষণ হয়েছে)। কিছুই সংরক্ষণ হয়নি।" };

        // subjects must still belong to their class (same list as the Exam Routine page)
        for (var c = 0; c < p.Classes.Count; c++)
        {
            var valid = (await _routines.GetExamSubjectsAsync(s, p.Classes[c].ClassID, ct)).Select(x => x.Id).ToHashSet();
            if (p.Rows.Any(r => c < r.Subjects.Count && r.Subjects[c] > 0 && !valid.Contains(r.Subjects[c])))
                return new ExecOutcome { Error = $"{p.Classes[c].Name}: বিষয়ের তালিকা বদলে গেছে; আবার খসড়া করুন। কিছুই সংরক্ষণ হয়নি।" };
        }

        var req = new SaveExamRoutineRequest { RoutineID = 0, RoutineName = p.Name.Trim() };
        for (var c = 0; c < p.Classes.Count; c++)
            req.Columns.Add(new ExamRoutineColumnDto { ColumnIndex = c, ClassID = p.Classes[c].ClassID });
        foreach (var r in p.Rows)
        {
            if (!DateTime.TryParseExact(r.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                return new ExecOutcome { Error = "খসড়ার তারিখ ঠিক নেই।" };
            var row = new ExamRoutineRowDto
            {
                ExamDate = date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
                DayName = date.DayOfWeek.ToString(),
                StartTime = r.Start,
                EndTime = r.End,
                Duration = Hours(r.Minutes)
            };
            for (var c = 0; c < p.Classes.Count && c < r.Subjects.Count; c++)
            {
                if (r.Subjects[c] > 0)
                    row.Cells.Add(new ExamRoutineCellDto { ColumnIndex = c, SubjectID = r.Subjects[c] });
            }
            req.Rows.Add(row);
        }

        var saved = await _routines.SaveExamAsync(s, req, ct); // one transaction: all rows or nothing
        if (!saved.Succeeded || saved.Count <= 0)
            return new ExecOutcome { Error = "পরীক্ষার রুটিন সংরক্ষণ করা যায়নি। কিছুই সংরক্ষণ হয়নি।" };

        var links = new List<AgentLinkDto>();
        var route = await FirstRouteAsync(s, ct, "/routine/exam", "/routine/exam-bn");
        if (route is not null)
            links.Add(new AgentLinkDto { Title = "পরীক্ষার রুটিন দেখুন", Route = route });
        return new ExecOutcome
        {
            Ok = true,
            Message = $"পরীক্ষার রুটিন \"{req.RoutineName}\" সংরক্ষণ হয়েছে ({p.Classes.Count}টি শ্রেণি, {p.Rows.Count}টি সারি)। Exam Routine পেজে নামটি বেছে দেখুন/প্রিন্ট করুন।" + NotSavedText(p.NotSaved),
            ResultJson = JsonSerializer.Serialize(new { routine_id = saved.Count, rows = p.Rows.Count }, AgentStore.Json),
            Links = links
        };
    }
}
