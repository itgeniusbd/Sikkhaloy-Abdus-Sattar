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

/// <summary>Validated class-routine draft: one routine template (days + periods) assigned to one or more classes/sections.</summary>
public sealed class RoutinePayload
{
    public string Name { get; set; } = "";
    public List<string> Days { get; set; } = [];
    /// <summary>All periods in time order, breaks included (OffTime = true).</summary>
    public List<RoutinePeriodDraft> Periods { get; set; } = [];
    public List<RoutineTargetPayload> Targets { get; set; } = [];
    /// <summary>Photo routines: red items that will not be saved (listed again in the result message).</summary>
    public List<string> NotSaved { get; set; } = [];
}

public sealed class RoutineTargetPayload
{
    public int ClassID { get; set; }
    public int SectionID { get; set; }
    public int GroupID { get; set; }
    public int ShiftID { get; set; }
    public string Label { get; set; } = "";
    public List<RoutineCellPayload> Cells { get; set; } = [];
}

public sealed class RoutineCellPayload
{
    public string Day { get; set; } = "";
    /// <summary>Index into <see cref="RoutinePayload.Periods"/> (teaching periods only).</summary>
    public int Period { get; set; }
    public int SubjectID { get; set; }
    public int TeacherID { get; set; }
}

/// <summary>
/// Class routine through the agent: the LLM only gathers inputs and edits (arguments); a deterministic C# solver
/// (<see cref="RoutineSolver"/>) builds a clash-free timetable from the school's own subjects (SubjectForGroup) and
/// teacher-subject assignments (TecherSubject). Saved after confirm through <see cref="RoutineService"/> exactly like
/// the Routine Create + Assign pages (RoutineInfo, RoutineDay, RoutineTime, RoutineForClass). Office users only.
/// </summary>
public sealed partial class AgentTools
{
    internal static readonly string[] RoutineWeekDays = ["Sat", "Sun", "Mon", "Tue", "Wed", "Thu", "Fri"];
    private const int MaxRoutineTargets = 30;
    private const int MaxRoutineNameLength = 50;

    private static LlmToolDef RoutineDefinition(string name) => name switch
    {
        AgentToolNames.RoutineOptions => Def(name,
            "ক্লাস রুটিন বানানোর তথ্য। class_ids ছাড়া: শ্রেণি, প্রতিটির শাখা/গ্রুপ/শিফট ও আগের রুটিনের নাম। class_ids দিলে: প্রতিটি শ্রেণির বিষয় ও সেই বিষয়ের শিক্ষক (Teacher-Subject assignment থেকে)।",
            Obj(("class_ids", IntArr("শ্রেণির id (ঐচ্ছিক)")))),
        AgentToolNames.DraftClassRoutine => Def(name,
            "ক্লাস রুটিনের খসড়া ও গ্রিড প্রিভিউ কার্ড তৈরি করে। সার্ভারের সলভার নিশ্চিত করে কোনো শিক্ষক একই সময়ে দুই জায়গায় নেই (অন্য সংরক্ষিত রুটিনসহ) এবং প্রতিটি বিষয় সপ্তাহে নির্দিষ্ট সংখ্যক বার আছে। পরিবর্তন চাইলে আগের আর্গুমেন্টসহ একই টুল আবার ডাকবে (fixed / subject_counts / teacher_overrides / seed বদলে)। নিশ্চিত না করা পর্যন্ত কিছু সংরক্ষণ হয় না।",
            Obj(("name", Str("রুটিনের নাম (সর্বোচ্চ ৫০ অক্ষর), যেমন \"Class Routine 2026\"")),
                ("classes", ObjArr("যে শ্রেণি/শাখাগুলোর রুটিন (routine_options থেকে id; শাখা আলাদা হলে প্রতিটি শাখা আলাদা আইটেম)",
                    ("class_id", Int("শ্রেণির id")), ("section_id", Int("শাখার id (ঐচ্ছিক)")), ("group_id", Int("গ্রুপের id (ঐচ্ছিক)")), ("shift_id", Int("শিফটের id (ঐচ্ছিক)")))),
                ("off_days", StrArr("সাপ্তাহিক ছুটির দিন, যেমন [\"Fri\"] (Sat Sun Mon Tue Wed Thu Fri বা বাংলায়); না দিলে শুধু শুক্রবার")),
                ("periods_per_day", Int("দিনে কয়টি ক্লাস পিরিয়ড (বিরতি বাদে)")),
                ("start_time", Str("প্রথম পিরিয়ড শুরুর সময়, যেমন \"10:00 AM\"")),
                ("period_minutes", Int("প্রতি পিরিয়ড কত মিনিট")),
                ("break_after", Int("কত নম্বর পিরিয়ডের পরে টিফিন বিরতি (0 = নেই)")),
                ("break_minutes", Int("বিরতি কত মিনিট (ডিফল্ট ৩০)")),
                ("subject_counts", ObjArr("কোন বিষয় সপ্তাহে কতবার (না দিলে বাকি পিরিয়ড সমানভাবে ভাগ হবে)",
                    ("subject_id", Int("বিষয়ের id")), ("per_week", Int("সপ্তাহে কতবার")), ("class_id", Int("শুধু এই শ্রেণির জন্য (ঐচ্ছিক)")))),
                ("exclude_subject_ids", IntArr("রুটিনে রাখবে না এমন বিষয়ের id (ঐচ্ছিক)")),
                ("teacher_overrides", ObjArr("কোন বিষয় কোন শিক্ষক নেবেন (শুধু Teacher-Subject এ assign করা শিক্ষক)",
                    ("subject_id", Int("বিষয়ের id")), ("teacher_id", Int("শিক্ষকের id (routine_options থেকে)")), ("class_id", Int("শুধু এই শ্রেণির জন্য (ঐচ্ছিক)")))),
                ("fixed", ObjArr("ব্যবহারকারীর নির্দিষ্ট করা ঘর, যেমন রবিবার ২য় পিরিয়ড ৬ষ্ঠ শ্রেণিতে ইংরেজি",
                    ("class_id", Int("শ্রেণির id")), ("section_id", Int("শাখার id (ঐচ্ছিক)")), ("day", Str("দিন, যেমন Sun")),
                    ("period", Int("কত নম্বর পিরিয়ড (১ থেকে, বিরতি বাদে)")), ("subject_id", Int("বিষয়ের id")))),
                ("seed", Int("একই নিয়মে অন্যভাবে সাজাতে 1, 2, 3 ... (ঐচ্ছিক)"))),
            "name", "classes", "periods_per_day", "start_time", "period_minutes"),
        _ => ExamRoutineDefinition(name)
    };

    private static JsonObject StrArr(string d) => new() { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = d };

    private static JsonObject ObjArr(string d, params (string Name, JsonObject Schema)[] props) => new()
    {
        ["type"] = "array",
        ["description"] = d,
        ["items"] = Obj(props)
    };

    private static List<JsonObject> GetObjects(JsonObject o, string name, int max = 400) =>
        o[name] is JsonArray arr ? arr.OfType<JsonObject>().Take(max).ToList() : [];

    private static List<string> GetStrings(JsonObject o, string name)
    {
        if (o[name] is JsonArray arr)
            return arr.Take(50).Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToString() ?? "").ToList();
        var single = GetString(o, name);
        return single.Length == 0 ? [] : Regex.Split(single, @"[,;/]+|\s+(?:and|ও|আর)\s+").ToList();
    }

    // ------------------------------------------------------------------ day / time helpers (shared with exam routine)

    private static readonly (string Code, string[] Names, string Bn)[] DayNames =
    [
        ("Sat", ["sat", "saturday", "শনি", "শনিবার"], "শনি"),
        ("Sun", ["sun", "sunday", "রবি", "রবিবার", "রোববার"], "রবি"),
        ("Mon", ["mon", "monday", "সোম", "সোমবার"], "সোম"),
        ("Tue", ["tue", "tues", "tuesday", "মঙ্গল", "মঙ্গলবার"], "মঙ্গল"),
        ("Wed", ["wed", "wednesday", "বুধ", "বুধবার"], "বুধ"),
        ("Thu", ["thu", "thur", "thurs", "thursday", "বৃহস্পতি", "বৃহস্পতিবার", "বিষ্যুদ", "বিস্যুদবার"], "বৃহস্পতি"),
        ("Fri", ["fri", "friday", "শুক্র", "শুক্রবার"], "শুক্র")
    ];

    internal static string? DayCode(string? text)
    {
        var t = (text ?? "").Trim().Trim('.').ToLowerInvariant();
        if (t.Length == 0)
            return null;
        foreach (var (code, names, _) in DayNames)
        {
            if (names.Contains(t))
                return code;
        }
        return null;
    }

    internal static string DayBn(string code) => DayNames.FirstOrDefault(d => d.Code == code).Bn ?? code;

    internal static DayOfWeek DayOfWeekOf(string code) => code switch
    {
        "Sat" => DayOfWeek.Saturday,
        "Sun" => DayOfWeek.Sunday,
        "Mon" => DayOfWeek.Monday,
        "Tue" => DayOfWeek.Tuesday,
        "Wed" => DayOfWeek.Wednesday,
        "Thu" => DayOfWeek.Thursday,
        _ => DayOfWeek.Friday
    };

    /// <summary>"10:00 AM", "10:30", "10 am", "সকাল ১০টা", "২:৩০ pm" → time of day. Hours 1-6 without AM/PM are taken as PM (school day).</summary>
    internal static TimeSpan? ParseClock(string? text)
    {
        var t = BanglaText.NormalizeDigits(text ?? "").ToLowerInvariant().Trim();
        if (t.Length == 0)
            return null;
        var m = Regex.Match(t, @"(\d{1,2})(?:\s*[:.]\s*(\d{2}))?\s*(am|pm|a\.m\.|p\.m\.)?");
        if (!m.Success)
            return null;
        var h = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var min = m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
        if (h > 23 || min > 59)
            return null;
        var ampm = m.Groups[3].Success ? m.Groups[3].Value.Replace(".", "") : "";
        if (ampm.Length == 0)
        {
            if (t.Contains("সকাল") || t.Contains("ভোর"))
                ampm = "am";
            else if (t.Contains("দুপুর") || t.Contains("বিকাল") || t.Contains("বিকেল") || t.Contains("সন্ধ্যা"))
                ampm = "pm";
        }
        if (ampm == "pm" && h < 12)
            h += 12;
        else if (ampm == "am" && h == 12)
            h = 0;
        else if (ampm.Length == 0 && h is >= 1 and <= 6)
            h += 12;
        return new TimeSpan(h, min, 0);
    }

    internal static string Clock(TimeSpan t) => DateTime.Today.Add(t).ToString("h:mm tt", CultureInfo.InvariantCulture);

    private static readonly string[] BnOrdinals = ["১ম", "২য়", "৩য়", "৪র্থ", "৫ম", "৬ষ্ঠ", "৭ম", "৮ম", "৯ম", "১০ম", "১১তম", "১২তম"];

    private static string PeriodName(int n) => (n >= 1 && n <= BnOrdinals.Length ? BnOrdinals[n - 1] : n.ToString(CultureInfo.InvariantCulture)) + " পিরিয়ড";

    // ------------------------------------------------------------------ data

    private sealed record RtSubject(int Id, string Name, int Sn);
    private sealed record RtTeacher(int Id, string Name);

    private async Task<List<RtSubject>> RoutineSubjectsAsync(SqlConnection con, int classId, int groupId, CancellationToken ct)
    {
        // same list as the Routine Assign page (RoutineService.LoadSubjectsAsync)
        await using var cmd = new SqlCommand("""
SELECT s.SubjectID, MAX(s.SubjectName) AS SubjectName, MAX(ISNULL(s.SN, 9999)) AS SN
FROM dbo.SubjectForGroup g
INNER JOIN dbo.Subject s ON g.SubjectID = s.SubjectID
WHERE g.ClassID = @ClassID AND (g.SubjectGroupID LIKE @GroupID)
GROUP BY s.SubjectID
ORDER BY MAX(ISNULL(s.SN, 9999)), MAX(s.SubjectName)
""", con);
        cmd.Parameters.AddWithValue("@ClassID", classId);
        cmd.Parameters.AddWithValue("@GroupID", groupId <= 0 ? "%" : groupId.ToString(CultureInfo.InvariantCulture));
        var list = new List<RtSubject>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new RtSubject(Convert.ToInt32(r["SubjectID"]), (r["SubjectName"]?.ToString() ?? "").Trim(), Convert.ToInt32(r["SN"])));
        return list;
    }

    /// <summary>(class, subject) → teachers from dbo.TecherSubject (the teachers the Assign page offers).</summary>
    private async Task<Dictionary<(int ClassId, int SubjectId), List<RtTeacher>>> RoutineTeachersAsync(
        SqlConnection con, SessionSnapshot s, IReadOnlyCollection<int> classIds, CancellationToken ct)
    {
        var map = new Dictionary<(int, int), List<RtTeacher>>();
        if (classIds.Count == 0)
            return map;
        await using var cmd = new SqlCommand($"""
SELECT DISTINCT ts.ClassID, ts.SubjectID, ts.TeacherID,
       LTRIM(RTRIM(ISNULL(t.FirstName, N'') + N' ' + ISNULL(t.LastName, N''))) AS Name
FROM dbo.TecherSubject ts
INNER JOIN dbo.Teacher t ON ts.TeacherID = t.TeacherID
WHERE ts.SchoolID = @SchoolID AND ts.ClassID IN ({string.Join(",", classIds.Select((_, i) => "@C" + i))})
ORDER BY ts.TeacherID
""", con);
        cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
        var i = 0;
        foreach (var id in classIds)
            cmd.Parameters.AddWithValue("@C" + i++, id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            if (r["SubjectID"] is DBNull || r["ClassID"] is DBNull)
                continue;
            var key = (Convert.ToInt32(r["ClassID"]), Convert.ToInt32(r["SubjectID"]));
            if (!map.TryGetValue(key, out var list))
                map[key] = list = [];
            var tid = Convert.ToInt32(r["TeacherID"]);
            if (list.All(x => x.Id != tid))
                list.Add(new RtTeacher(tid, r["Name"]?.ToString() ?? ""));
        }
        return map;
    }

    /// <summary>Periods already taken by each teacher in other saved routines of this year (the Assign page refuses these).</summary>
    private async Task<List<(int Teacher, string Day, TimeSpan Start, TimeSpan End)>> TeacherBusyAsync(
        SqlConnection con, SessionSnapshot s, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("""
SELECT c.TeacherID, c.Day, t.StartTime, t.EndTime
FROM dbo.RoutineForClass c
INNER JOIN dbo.RoutineTime t ON c.RoutineTimeID = t.RoutineTimeID
WHERE c.SchoolID = @SchoolID AND c.EducationYearID = @YearID AND c.TeacherID <> 0
""", con);
        cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
        cmd.Parameters.AddWithValue("@YearID", s.EducationYearID);
        var list = new List<(int, string, TimeSpan, TimeSpan)>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            if (r["StartTime"] is TimeSpan a && r["EndTime"] is TimeSpan b && r["TeacherID"] is not DBNull)
                list.Add((Convert.ToInt32(r["TeacherID"]), r["Day"]?.ToString() ?? "", a, b));
        }
        return list;
    }

    private async Task<bool> RoutineNameExistsAsync(SessionSnapshot s, string name, CancellationToken ct) =>
        (await _routines.GetNamesAsync(s, false, ct)).Any(x => string.Equals(x.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));

    // ------------------------------------------------------------------ routine_options (read)

    private async Task<string> RoutineOptionsAsync(SessionSnapshot s, JsonObject args, CancellationToken ct)
    {
        var classes = (await AllowedClassesAsync(s, ct)).Where(c => c.ClassID > 0).OrderBy(c => c.SortOrder).ToList();
        var wanted = GetInts(args, "class_ids").Where(x => x > 0).Distinct().ToList();
        if (wanted.Count == 0)
        {
            var structure = await _structure.GetAsync(s, ct);
            var routines = await _routines.GetNamesAsync(s, false, ct);
            return JsonSerializer.Serialize(new
            {
                classes = classes.Take(MaxListRows).Select(c =>
                {
                    var parts = structure.AssignedParts(c.ClassID);
                    return new
                    {
                        id = c.ClassID,
                        name = c.Name,
                        sections = parts.Sections.Select(x => new { id = x.ServerId, name = x.Name }),
                        groups = parts.Groups.Select(x => new { id = x.ServerId, name = x.Name }),
                        shifts = parts.Shifts.Select(x => new { id = x.ServerId, name = x.Name })
                    };
                }),
                existing_routines = routines.Take(100).Select(r => new { id = r.RoutineInfoID, name = r.Name, assigned = r.Assigned }),
                note = "বিষয় ও শিক্ষক জানতে class_ids দিয়ে আবার ডাকুন।"
            }, AgentStore.Json);
        }

        var allowed = classes.ToDictionary(c => c.ClassID, c => c.Name);
        var ids = wanted.Where(allowed.ContainsKey).Take(MaxRoutineTargets).ToList();
        if (ids.Count == 0)
            return Error("এই শ্রেণিগুলো পাওয়া যায়নি। list_classes / routine_options থেকে id নিন।");
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        var teachers = await RoutineTeachersAsync(con, s, ids, ct);
        var result = new List<object>();
        foreach (var id in ids)
        {
            var subjects = await RoutineSubjectsAsync(con, id, 0, ct);
            result.Add(new
            {
                id,
                name = allowed[id],
                subjects = subjects.Select(x => new
                {
                    id = x.Id,
                    name = x.Name,
                    teachers = teachers.TryGetValue((id, x.Id), out var t) ? t.Select(y => new { id = y.Id, name = y.Name }).ToList() : []
                })
            });
        }
        return JsonSerializer.Serialize(new { classes = result }, AgentStore.Json);
    }

    // ------------------------------------------------------------------ draft_class_routine

    private sealed class RtTarget
    {
        public int ClassId;
        public int SectionId;
        public int GroupId;
        public int ShiftId;
        public string Label = "";
        public List<RtSubject> Subjects = [];
        public Dictionary<int, int> Counts = [];
        public Dictionary<int, int> Teacher = [];
    }

    private async Task<DraftOutcome> DraftClassRoutineAsync(SessionSnapshot s, JsonObject args, CancellationToken ct)
    {
        if (IsPhotoSource(args))
            return await DraftClassRoutineFromPhotoAsync(s, args, ct);
        // ---- name
        var name = Clean(GetString(args, "name"));
        if (name.Length == 0)
            return Fail("রুটিনের একটি নাম দিন, যেমন \"Class Routine 2026\"।");
        if (name.Length > MaxRoutineNameLength)
            return Fail($"রুটিনের নাম সর্বোচ্চ {MaxRoutineNameLength} অক্ষর হতে পারে।");
        if (await RoutineNameExistsAsync(s, name, ct))
            return Fail($"\"{name}\" নামে আগেই একটি রুটিন আছে। অন্য নাম দিন।");

        // ---- classes / sections
        var classes = (await AllowedClassesAsync(s, ct)).Where(c => c.ClassID > 0).GroupBy(c => c.ClassID).ToDictionary(g => g.Key, g => g.First());
        var structure = await _structure.GetAsync(s, ct);
        var items = GetObjects(args, "classes");
        if (items.Count == 0)
            items = GetInts(args, "class_ids").Select(id => new JsonObject { ["class_id"] = id }).ToList();
        if (items.Count == 0)
            return Fail("কোন শ্রেণি/শাখার রুটিন হবে বলুন (routine_options)।");
        var targets = new List<RtTarget>();
        foreach (var item in items)
        {
            var classId = FirstInt(item, "class_id");
            if (!classes.TryGetValue(classId, out var cls))
                return Fail("কিছু শ্রেণির id এই প্রতিষ্ঠানে নেই। routine_options থেকে সঠিক id নিন।");
            var parts = structure.AssignedParts(classId);
            var sectionId = FirstInt(item, "section_id");
            var groupId = FirstInt(item, "group_id");
            var shiftId = FirstInt(item, "shift_id");
            var section = parts.Sections.FirstOrDefault(x => x.ServerId == sectionId);
            var group = parts.Groups.FirstOrDefault(x => x.ServerId == groupId);
            var shift = parts.Shifts.FirstOrDefault(x => x.ServerId == shiftId);
            if ((sectionId > 0 && section is null) || (groupId > 0 && group is null) || (shiftId > 0 && shift is null))
                return Fail($"{cls.Name}: শাখা/গ্রুপ/শিফটের id এই শ্রেণির নয়। routine_options দেখে নিন।");
            if (targets.Any(t => t.ClassId == classId && t.SectionId == sectionId && t.GroupId == groupId && t.ShiftId == shiftId))
                continue;
            var label = string.Join(" ", new[] { cls.Name, group?.Name, section?.Name, shift?.Name }.Where(x => !string.IsNullOrWhiteSpace(x)));
            targets.Add(new RtTarget { ClassId = classId, SectionId = sectionId, GroupId = groupId, ShiftId = shiftId, Label = label });
        }
        if (targets.Count > MaxRoutineTargets)
            return Fail($"একবারে সর্বোচ্চ {MaxRoutineTargets}টি শ্রেণি/শাখার রুটিন করা যায়।");

        // ---- days
        var offRaw = GetStrings(args, "off_days");
        var off = new HashSet<string>();
        foreach (var d in offRaw.Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            var code = DayCode(d);
            if (code is null)
                return Fail($"\"{d}\" দিনটি বোঝা যায়নি। Sat/Sun/Mon/Tue/Wed/Thu/Fri বা বাংলায় দিন লিখুন।");
            off.Add(code);
        }
        if (args["off_days"] is null)
            off.Add("Fri");
        var days = RoutineWeekDays.Where(d => !off.Contains(d)).ToList();
        if (days.Count == 0)
            return Fail("সপ্তাহে অন্তত একটি ক্লাসের দিন থাকতে হবে।");

        // ---- periods
        var perDay = FirstInt(args, "periods_per_day");
        var minutes = FirstInt(args, "period_minutes");
        var start = ParseClock(GetString(args, "start_time"));
        if (perDay is < 1 or > 12)
            return Fail("দিনে কয়টি পিরিয়ড (১ থেকে ১২) তা বলুন।");
        if (minutes is < 15 or > 120)
            return Fail("প্রতি পিরিয়ড কত মিনিট (১৫ থেকে ১২০) তা বলুন।");
        if (start is null)
            return Fail("প্রথম পিরিয়ড কখন শুরু হবে বলুন, যেমন 10:00 AM।");
        var breakAfter = FirstInt(args, "break_after");
        var breakMinutes = FirstInt(args, "break_minutes");
        if (breakAfter >= perDay)
            breakAfter = 0;
        if (breakAfter > 0 && breakMinutes == 0)
            breakMinutes = 30;
        if (breakAfter > 0 && breakMinutes is < 5 or > 120)
            return Fail("বিরতি ৫ থেকে ১২০ মিনিটের মধ্যে দিন।");
        var periods = new List<RoutinePeriodDraft>();
        var teaching = new List<int>(); // teaching period number (0-based) -> index in periods
        var clock = start.Value;
        for (var n = 1; n <= perDay; n++)
        {
            var end = clock.Add(TimeSpan.FromMinutes(minutes));
            teaching.Add(periods.Count);
            periods.Add(new RoutinePeriodDraft { Period = PeriodName(n), StartTime = Clock(clock), EndTime = Clock(end), Duration = minutes + " min" });
            clock = end;
            if (n == breakAfter)
            {
                end = clock.Add(TimeSpan.FromMinutes(breakMinutes));
                periods.Add(new RoutinePeriodDraft { Period = "টিফিন বিরতি", StartTime = Clock(clock), EndTime = Clock(end), Duration = breakMinutes + " min", OffTime = true });
                clock = end;
            }
        }
        if (clock >= TimeSpan.FromHours(23.5))
            return Fail("রুটিন রাত ১১:৩০ এর পরে শেষ হচ্ছে; শুরুর সময়/পিরিয়ড দেখুন।");
        var periodTimes = periods.Select(p => (Start: ParseClock(p.StartTime)!.Value, End: ParseClock(p.EndTime)!.Value)).ToList();

        // ---- subjects, teachers, counts
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        var teacherMap = await RoutineTeachersAsync(con, s, targets.Select(t => t.ClassId).Distinct().ToList(), ct);
        var exclude = GetInts(args, "exclude_subject_ids").ToHashSet();
        var countItems = GetObjects(args, "subject_counts");
        var overrideItems = GetObjects(args, "teacher_overrides");
        var slotsPerTarget = days.Count * perDay;
        var warnings = new List<string>();
        var teacherNames = new Dictionary<int, string>();
        foreach (var list in teacherMap.Values)
        {
            foreach (var t in list)
                teacherNames[t.Id] = t.Name;
        }
        var load = new Dictionary<int, int>();
        foreach (var target in targets)
        {
            target.Subjects = (await RoutineSubjectsAsync(con, target.ClassId, target.GroupId, ct)).Where(x => !exclude.Contains(x.Id)).ToList();
            if (target.Subjects.Count == 0)
                return Fail($"{target.Label}: কোনো বিষয় পাওয়া যায়নি (Subject → Class এ বিষয় যোগ করা আছে কি না দেখুন)।");
            var subjectIds = target.Subjects.Select(x => x.Id).ToHashSet();

            // explicit weekly counts: class-specific first, then global
            foreach (var c in countItems)
            {
                var sid = FirstInt(c, "subject_id");
                var cid = FirstInt(c, "class_id");
                var n = GetInts(c, "per_week").FirstOrDefault();
                if (!subjectIds.Contains(sid) || (cid > 0 && cid != target.ClassId) || n < 0)
                    continue;
                if (cid > 0 || !target.Counts.ContainsKey(sid))
                    target.Counts[sid] = n;
            }
            var fixedSum = target.Counts.Values.Sum();
            if (fixedSum > slotsPerTarget)
                return Fail($"{target.Label}: সপ্তাহে মোট {slotsPerTarget}টি পিরিয়ড, কিন্তু বিষয়গুলোর জন্য চাওয়া হয়েছে {fixedSum}টি।");
            var rest = target.Subjects.Where(x => !target.Counts.ContainsKey(x.Id)).ToList();
            var free = slotsPerTarget - fixedSum;
            if (rest.Count > 0)
            {
                var each = free / rest.Count;
                var extra = free % rest.Count;
                for (var i = 0; i < rest.Count; i++)
                    target.Counts[rest[i].Id] = each + (i < extra ? 1 : 0);
                var zero = rest.Where(x => target.Counts[x.Id] == 0).Select(x => x.Name).ToList();
                if (zero.Count > 0)
                    warnings.Add($"{target.Label}: পিরিয়ড কম, তাই {string.Join(", ", zero)} সপ্তাহে একবারও রাখা যায়নি। বিষয় বাদ দিন বা সংখ্যা ঠিক করে দিন।");
            }
            else if (free > 0)
            {
                warnings.Add($"{target.Label}: সপ্তাহে {free}টি পিরিয়ড ফাঁকা থাকবে।");
            }

            // teacher per subject: override → the only assigned teacher → least-loaded assigned teacher
            foreach (var subject in target.Subjects.Where(x => target.Counts[x.Id] > 0))
            {
                var options = teacherMap.TryGetValue((target.ClassId, subject.Id), out var l) ? l : [];
                var ov = overrideItems.FirstOrDefault(o => FirstInt(o, "subject_id") == subject.Id && FirstInt(o, "class_id") == target.ClassId)
                         ?? overrideItems.FirstOrDefault(o => FirstInt(o, "subject_id") == subject.Id && FirstInt(o, "class_id") <= 0);
                int teacherId;
                if (ov is not null)
                {
                    teacherId = FirstInt(ov, "teacher_id");
                    if (options.All(t => t.Id != teacherId))
                        return Fail($"{target.Label}: এই শিক্ষককে {subject.Name} বিষয়ে assign করা নেই (Teacher → Subject assign দেখুন)।");
                }
                else if (options.Count == 0)
                {
                    teacherId = 0;
                    warnings.Add($"{target.Label}: {subject.Name} বিষয়ে কোনো শিক্ষক assign করা নেই; শিক্ষক ছাড়া রাখা হলো।");
                }
                else
                {
                    teacherId = options.OrderBy(t => load.GetValueOrDefault(t.Id)).ThenBy(t => t.Id).First().Id;
                }
                target.Teacher[subject.Id] = teacherId;
                if (teacherId > 0)
                    load[teacherId] = load.GetValueOrDefault(teacherId) + target.Counts[subject.Id];
            }
        }

        // ---- fixed cells (edits by chat)
        var pins = new List<SolverPin>();
        foreach (var f in GetObjects(args, "fixed"))
        {
            var classId = FirstInt(f, "class_id");
            var sectionId = FirstInt(f, "section_id");
            var matches = targets.Select((t, i) => (t, i)).Where(x => x.t.ClassId == classId && (sectionId <= 0 || x.t.SectionId == sectionId)).ToList();
            if (matches.Count != 1)
                return Fail("নির্দিষ্ট ঘরের শ্রেণি/শাখা মেলেনি (একই শ্রেণির একাধিক শাখা থাকলে section_id দিন)।");
            var (target, ti) = matches[0];
            var code = DayCode(GetString(f, "day"));
            var di = code is null ? -1 : days.IndexOf(code);
            if (di < 0)
                return Fail($"নির্দিষ্ট ঘরের দিন \"{GetString(f, "day")}\" রুটিনের দিনগুলোর মধ্যে নেই।");
            var period = FirstInt(f, "period");
            if (period < 1 || period > perDay)
                return Fail($"পিরিয়ড নম্বর ১ থেকে {perDay} এর মধ্যে দিন।");
            var sid = FirstInt(f, "subject_id");
            if (target.Subjects.All(x => x.Id != sid))
                return Fail($"{target.Label}: নির্দিষ্ট ঘরের বিষয়টি এই শ্রেণির বিষয়ের তালিকায় নেই।");
            if (!target.Teacher.ContainsKey(sid))
            {
                var options = teacherMap.TryGetValue((target.ClassId, sid), out var l) ? l : [];
                target.Teacher[sid] = options.FirstOrDefault()?.Id ?? 0;
                target.Counts[sid] = Math.Max(1, target.Counts.GetValueOrDefault(sid));
            }
            pins.Add(new SolverPin { Target = ti, Day = di, Period = period - 1, SubjectId = sid, TeacherId = target.Teacher[sid] });
        }
        foreach (var g in pins.GroupBy(p => (p.Target, p.SubjectId)))
        {
            var t = targets[g.Key.Target];
            if (g.Count() > t.Counts[g.Key.SubjectId])
                t.Counts[g.Key.SubjectId] = g.Count();
        }
        foreach (var (t, i) in targets.Select((t, i) => (t, i)))
        {
            if (t.Counts.Values.Sum() > slotsPerTarget)
                return Fail($"{t.Label}: নির্দিষ্ট ঘরসহ বিষয়ের মোট সংখ্যা সপ্তাহের পিরিয়ডের ({slotsPerTarget}) চেয়ে বেশি।");
        }

        // ---- teachers' periods already used in other saved routines
        var busy = new HashSet<(int, int, int)>();
        var busyRows = await TeacherBusyAsync(con, s, ct);
        var involved = targets.SelectMany(t => t.Teacher.Values).Where(x => x > 0).ToHashSet();
        foreach (var (teacher, day, bStart, bEnd) in busyRows.Where(b => involved.Contains(b.Teacher)))
        {
            var di = days.IndexOf(day);
            if (di < 0)
                continue;
            for (var p = 0; p < teaching.Count; p++)
            {
                var (ps, pe) = periodTimes[teaching[p]];
                if (ps < bEnd && bStart < pe)
                    busy.Add((teacher, di, p));
            }
        }

        // ---- solve (deterministic)
        var lessons = new List<SolverLesson>();
        for (var i = 0; i < targets.Count; i++)
        {
            foreach (var subject in targets[i].Subjects)
            {
                var n = targets[i].Counts.GetValueOrDefault(subject.Id);
                if (n > 0)
                    lessons.Add(new SolverLesson { Target = i, SubjectId = subject.Id, TeacherId = targets[i].Teacher.GetValueOrDefault(subject.Id), Count = n });
            }
        }
        var seed = Math.Max(0, FirstInt(args, "seed"));
        var budget = Math.Clamp(40_000_000 / Math.Max(1, lessons.Count * slotsPerTarget), 2000, 200000);
        var solved = RoutineSolver.Solve(new SolverInput
        {
            Targets = targets.Count,
            Days = days.Count,
            Periods = perDay,
            Lessons = lessons,
            Pins = pins,
            Busy = busy,
            Seed = seed,
            Budget = budget
        });
        if (solved.PinError is not null)
            return Fail(solved.PinError);
        var subjectNames = targets.SelectMany(t => t.Subjects).GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First().Name);
        foreach (var (ti, sid, missing) in solved.Unplaced)
            warnings.Add($"{targets[ti].Label}: {subjectNames.GetValueOrDefault(sid, "?")} এর {missing}টি ক্লাস বসানো যায়নি (শিক্ষক অন্য শ্রেণিতে ব্যস্ত)। সংখ্যা কমান বা অন্য শিক্ষক দিন।");
        if (solved.Level >= 1 && solved.Unplaced.Count == 0)
            warnings.Add("কিছু বিষয় একই দিনে একাধিকবার রাখতে হয়েছে (শিক্ষকের সময় মেলাতে)।");
        if (busy.Count > 0)
            warnings.Add("অন্য সংরক্ষিত রুটিনে শিক্ষকদের যে সময় আগেই ব্যস্ত, সেগুলো বাদ দিয়ে সাজানো হয়েছে।");

        // ---- payload + preview
        var payload = new RoutinePayload { Name = name, Days = days, Periods = periods };
        var card = new AgentConfirmCard
        {
            ToolName = AgentToolNames.DraftClassRoutine,
            Kind = AgentToolNames.KindOf(AgentToolNames.DraftClassRoutine),
            Title = name,
            ClassNames = targets.Select(t => t.Label).ToList(),
            ClassIds = targets.Select(t => t.ClassId).Distinct().ToList(),
            Text = $"{days.Count} দিন ({string.Join(", ", days.Select(DayBn))}), দিনে {perDay}টি পিরিয়ড × {minutes} মিনিট, {periods[0].StartTime} – {periods[^1].EndTime}" +
                   (breakAfter > 0 ? $", {BnOrdinals[breakAfter - 1]} পিরিয়ডের পরে {breakMinutes} মিনিট বিরতি" : "") + "।"
        };
        var summary = new StringBuilder();
        for (var i = 0; i < targets.Count; i++)
        {
            var t = targets[i];
            var tp = new RoutineTargetPayload { ClassID = t.ClassId, SectionID = t.SectionId, GroupID = t.GroupId, ShiftID = t.ShiftId, Label = t.Label };
            var grid = new AgentGrid
            {
                Title = t.Label,
                Corner = "দিন",
                Columns = periods.Select(p => (p.OffTime ? "বিরতি" : p.Period.Replace(" পিরিয়ড", "")) + "\n" + p.StartTime + "-" + p.EndTime).ToList()
            };
            summary.Append(t.Label).Append(": ");
            for (var d = 0; d < days.Count; d++)
            {
                var row = new AgentGridRow { Label = DayBn(days[d]) };
                var line = new List<string>();
                for (var pi = 0; pi < periods.Count; pi++)
                {
                    if (periods[pi].OffTime)
                    {
                        row.Cells.Add("—");
                        continue;
                    }
                    var p = teaching.IndexOf(pi);
                    var slot = d * perDay + p;
                    var sid = solved.Subject[i][slot];
                    var tid = solved.Teacher[i][slot];
                    tp.Cells.Add(new RoutineCellPayload { Day = days[d], Period = pi, SubjectID = sid, TeacherID = sid > 0 ? tid : 0 });
                    var subjectName = sid > 0 ? subjectNames.GetValueOrDefault(sid, "?") : "";
                    row.Cells.Add(sid > 0 ? subjectName + (tid > 0 ? "\n" + teacherNames.GetValueOrDefault(tid, "") : "") : "");
                    line.Add($"{p + 1}:{(sid > 0 ? subjectName : "-")}");
                }
                grid.Rows.Add(row);
                summary.Append(days[d]).Append(' ').Append(string.Join(",", line)).Append("; ");
            }
            summary.AppendLine();
            card.Grids.Add(grid);
            payload.Targets.Add(tp);
        }
        card.Summary = summary.Length > 8000 ? summary.ToString(0, 8000) + "…" : summary.ToString();
        card.Warnings.AddRange(warnings.Take(20));

        return new DraftOutcome
        {
            Ok = true,
            PayloadJson = JsonSerializer.Serialize(payload, AgentStore.Json),
            ArgsJson = JsonSerializer.Serialize(new
            {
                name,
                classes = targets.Select(t => new { class_id = t.ClassId, section_id = t.SectionId, group_id = t.GroupId, shift_id = t.ShiftId }),
                off_days = RoutineWeekDays.Where(off.Contains).ToList(),
                periods_per_day = perDay,
                start_time = Clock(start.Value),
                period_minutes = minutes,
                break_after = breakAfter,
                break_minutes = breakMinutes,
                subject_counts = countItems,
                exclude_subject_ids = exclude.Order().ToList(),
                teacher_overrides = overrideItems,
                @fixed = GetObjects(args, "fixed"),
                seed
            }, AgentStore.Json),
            Card = card
        };
    }

    // ------------------------------------------------------------------ execute (after confirm)

    private async Task<ExecOutcome> ExecuteClassRoutineAsync(SessionSnapshot s, string payloadJson, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<RoutinePayload>(payloadJson, AgentStore.Json) ?? new RoutinePayload();
        if (p.Name.Length == 0 || p.Days.Count == 0 || p.Periods.Count == 0 || p.Targets.Count == 0)
            return new ExecOutcome { Error = "খসড়াটি অসম্পূর্ণ।" };
        var allowed = (await AllowedClassesAsync(s, ct)).Select(c => c.ClassID).ToHashSet();
        if (p.Targets.Any(t => !allowed.Contains(t.ClassID)))
            return new ExecOutcome { Error = "কিছু শ্রেণি আর পাওয়া যাচ্ছে না।" };
        if (await RoutineNameExistsAsync(s, p.Name, ct))
            return new ExecOutcome { Error = $"\"{p.Name}\" নামে রুটিন আগেই আছে (হয়তো আগেই সংরক্ষণ হয়েছে)। কিছুই সংরক্ষণ হয়নি।" };

        // 1) routine name (Routine Create page)
        var saved = await _routines.SaveNameAsync(s, new SaveRoutineNameRequest { Name = p.Name }, ct);
        if (!saved.Succeeded)
            return new ExecOutcome { Error = "রুটিনের নাম সংরক্ষণ করা যায়নি।" };
        var id = (await _routines.GetNamesAsync(s, false, ct))
            .Where(x => string.Equals(x.Name.Trim(), p.Name.Trim(), StringComparison.OrdinalIgnoreCase))
            .Select(x => x.RoutineInfoID).DefaultIfEmpty(0).Max();
        if (id <= 0)
            return new ExecOutcome { Error = "রুটিনের নাম সংরক্ষণ করা যায়নি।" };

        try
        {
            // 2) days + periods (Routine Create page)
            var created = await _routines.CreateAsync(s, new CreateClassRoutineRequest { RoutineInfoID = id, Days = p.Days, Periods = p.Periods }, ct);
            if (!created.Succeeded)
                return await RollbackRoutineAsync(s, id, "দিন ও পিরিয়ড সংরক্ষণ করা যায়নি" + (created.Error is { Length: > 0 } e ? $" ({e})" : ""), ct);
            var template = await _routines.GetTemplateAsync(s, id, ct);
            var timeIds = new Dictionary<int, (int Id, string Start, string End)>();
            for (var i = 0; i < p.Periods.Count; i++)
            {
                var start = ParseClock(p.Periods[i].StartTime);
                var match = template.Periods.FirstOrDefault(x => ParseClock(x.StartTime) == start && x.OffTime == p.Periods[i].OffTime);
                if (match is null)
                    return await RollbackRoutineAsync(s, id, "পিরিয়ডের সময় মেলানো যায়নি", ct);
                timeIds[i] = (match.RoutineTimeID, match.StartTime, match.EndTime);
            }

            // 3) one assignment per class/section (Routine Assign page; it re-checks teacher clashes)
            foreach (var t in p.Targets)
            {
                var req = new AssignRoutineRequest { ClassID = t.ClassID, RoutineInfoID = id, GroupID = t.GroupID, SectionID = t.SectionID, ShiftID = t.ShiftID };
                foreach (var c in t.Cells)
                {
                    if (!timeIds.TryGetValue(c.Period, out var time))
                        return await RollbackRoutineAsync(s, id, "পিরিয়ড মেলানো যায়নি", ct);
                    req.Cells.Add(new AssignRoutineCell
                    {
                        Day = c.Day,
                        RoutineTimeID = time.Id,
                        SubjectID = c.SubjectID,
                        TeacherID = c.SubjectID > 0 ? c.TeacherID : 0,
                        StartTime = time.Start,
                        EndTime = time.End
                    });
                }
                var assigned = await _routines.AssignAsync(s, req, ct);
                if (!assigned.Succeeded)
                {
                    var why = assigned.Error switch
                    {
                        "rt.teacherBusy" => "একই সময়ে একজন শিক্ষক দুই জায়গায়",
                        "rt.already" => "এই শ্রেণিতে রুটিন আগেই আছে",
                        { Length: > 0 } e => e,
                        _ => "অজানা সমস্যা"
                    };
                    return await RollbackRoutineAsync(s, id, $"{t.Label}: রুটিন বসানো যায়নি ({why})", ct);
                }
            }
        }
        catch
        {
            await RollbackRoutineAsync(s, id, "", CancellationToken.None);
            throw;
        }

        var links = new List<AgentLinkDto>();
        var route = await FirstRouteAsync(s, ct, "/routine/class", "/routine/assign");
        if (route is not null)
            links.Add(new AgentLinkDto { Title = "ক্লাস রুটিন দেখুন", Route = route });
        return new ExecOutcome
        {
            Ok = true,
            Message = $"ক্লাস রুটিন \"{p.Name}\" সংরক্ষণ হয়েছে ({p.Targets.Count}টি শ্রেণি/শাখা)।" + NotSavedText(p.NotSaved),
            ResultJson = JsonSerializer.Serialize(new { routine_info_id = id, targets = p.Targets.Count }, AgentStore.Json),
            Links = links
        };
    }

    /// <summary>Removes the half-created routine (RoutineService.DeleteNameAsync wipes days, times, assignments and the name).</summary>
    private async Task<ExecOutcome> RollbackRoutineAsync(SessionSnapshot s, int id, string why, CancellationToken ct)
    {
        try
        {
            await _routines.DeleteNameAsync(s, id, CancellationToken.None);
        }
        catch (SqlException)
        {
            return new ExecOutcome { Error = why + "। আংশিক রুটিনটি মুছতেও সমস্যা হয়েছে; Routine Create পেজ থেকে মুছে দিন।" };
        }
        return new ExecOutcome { Error = why + "। কিছুই সংরক্ষণ হয়নি।" };
    }
}
