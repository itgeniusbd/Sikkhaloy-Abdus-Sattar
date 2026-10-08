using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Exam;
using Sikkhaloy.Shared.Routine;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>
/// Routines read from a photo (AgentService OCR, source = "photo"): the vision model only transcribes the printed sheet;
/// this code maps every class / subject / teacher / day / period to the school's own lists (tolerant names) and builds the
/// same payload as the generators, so confirm saves through the same Exam Routine / Routine Create + Assign path.
/// Anything that does not match is listed in a red table and is never saved; uncertain cells are yellow.
/// </summary>
public sealed partial class AgentTools
{
    internal const string PhotoSource = "photo";
    private const int MaxBadRows = 40;

    private static bool IsPhotoSource(JsonObject args) =>
        string.Equals(GetString(args, "source"), PhotoSource, StringComparison.OrdinalIgnoreCase);

    /// <summary>String or number as text (the model may write "2026" or 2026).</summary>
    private static string PText(JsonNode? n)
    {
        if (n is not JsonValue v)
            return "";
        if (v.TryGetValue<string>(out var s))
            return (s ?? "").Trim();
        return v.ToJsonString().Trim('"').Trim();
    }

    private static bool PFlag(JsonNode? n) =>
        n is JsonValue v && ((v.TryGetValue<bool>(out var b) && b)
                             || (v.TryGetValue<string>(out var s) && string.Equals(s?.Trim(), "true", StringComparison.OrdinalIgnoreCase)));

    private static int YearHint(JsonObject args)
    {
        foreach (var key in new[] { "year", "title", "exam", "name" })
        {
            var m = Regex.Match(BanglaText.NormalizeDigits(PText(args[key])), @"(?<!\d)(20\d{2})(?!\d)");
            if (m.Success)
                return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        }
        return 0;
    }

    /// <summary>"15/11", "15-11-2026", "15.11.26", "2026-11-15", "১৫ নভেম্বর" (year from the sheet, else the coming date).</summary>
    internal static DateTime? ParsePhotoDate(string? text, int yearHint)
    {
        var t = BanglaText.NormalizeDigits(text ?? "").Trim();
        if (t.Length == 0)
            return null;
        var today = AiTime.DhakaToday;
        var m = Regex.Match(t, @"^(\d{1,2})\s*[./\-]\s*(\d{1,2})(?:\s*[./\-]\s*(\d{2,4}))?$");
        if (m.Success)
        {
            var d = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var mo = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            int y;
            if (m.Groups[3].Success)
            {
                y = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                if (y < 100)
                    y += 2000;
            }
            else
            {
                y = yearHint > 0 ? yearHint : today.Year;
            }
            if (y is < 2000 or > 2100 || mo is < 1 or > 12 || d < 1 || d > DateTime.DaysInMonth(y, mo))
                return null;
            var date = new DateTime(y, mo, d);
            if (!m.Groups[3].Success && yearHint == 0 && date < today.AddDays(-60))
                date = date.AddYears(1);
            return date;
        }
        var parsed = ParseExamDay(t);
        if (parsed is { } p && yearHint > 0 && !Regex.IsMatch(t, @"\d{4}") && p.Day <= DateTime.DaysInMonth(yearHint, p.Month))
            return new DateTime(yearHint, p.Month, p.Day);
        return parsed;
    }

    private static string UniqueName(string name, ISet<string> taken, int max)
    {
        if (name.Length > max)
            name = name[..max].Trim();
        if (!taken.Contains(name))
            return name;
        for (var n = 2; n < 100; n++)
        {
            var suffix = $" ({n})";
            var head = name.Length + suffix.Length > max ? name[..(max - suffix.Length)].Trim() : name;
            if (!taken.Contains(head + suffix))
                return head + suffix;
        }
        return name;
    }

    private static void AddBad(List<List<string>> bad, ref int more, string a, string b, string why)
    {
        if (bad.Count >= MaxBadRows)
        {
            more++;
            return;
        }
        bad.Add([a.Length > 0 ? Cut(a, 40) : "?", b.Length > 0 ? Cut(b, 40) : "?", Cut(why, 120)]);
    }

    private static string Cut(string text, int max) => text.Length > max ? text[..max] + "…" : text;

    private static AgentGrid BadGrid(List<List<string>> bad, int more, string first, string second)
    {
        var grid = new AgentGrid
        {
            Title = $"মেলেনি — সংরক্ষণ হবে না ({bad.Count + more})",
            Corner = "#",
            Columns = [first, second, "কারণ"],
            Danger = true
        };
        for (var i = 0; i < bad.Count; i++)
            grid.Rows.Add(new AgentGridRow { Label = (i + 1).ToString(CultureInfo.InvariantCulture), Cells = bad[i] });
        if (more > 0)
            grid.Rows.Add(new AgentGridRow { Label = "…", Cells = ["", "", $"আরও {more}টি"] });
        return grid;
    }

    private static string BadSample(List<List<string>> bad) =>
        string.Join("; ", bad.Take(4).Select(b => $"{b[0]} / {b[1]}: {b[2]}"));

    // ------------------------------------------------------------------ exam routine from a photo

    private async Task<DraftOutcome> DraftExamRoutineFromPhotoAsync(SessionSnapshot s, JsonObject args, CancellationToken ct)
    {
        var allowed = (await AllowedClassesAsync(s, ct)).Where(c => c.ClassID > 0).GroupBy(c => c.ClassID).Select(g => g.First()).ToList();
        if (allowed.Count == 0)
            return Fail("এই প্রতিষ্ঠানে কোনো শ্রেণি পাওয়া যায়নি।");
        var classOptions = allowed.Select(c => new ExamOptionDto { Id = c.ClassID, Name = c.Name }).ToList();
        var entries = GetObjects(args, "entries");
        if (entries.Count == 0)
            return Fail("ছবিতে পরীক্ষার রুটিনের কোনো সারি পড়া যায়নি। পুরো রুটিনটি সোজা করে, পরিষ্কার আলোতে আবার ছবি তুলুন।");

        var yearHint = YearHint(args);
        var today = AiTime.DhakaToday;
        var warnings = new List<string>();
        var bad = new List<List<string>>();
        var badMore = 0;
        var subjectCache = new Dictionary<int, List<ExamOptionDto>>();
        var subjectNames = new Dictionary<int, string>();
        var slots = new Dictionary<(DateTime Date, TimeSpan Start, TimeSpan End), Dictionary<int, (int Subject, bool Low)>>();
        var dayMismatch = new SortedSet<DateTime>();
        var defaultedEnd = 0;
        var seen = new Dictionary<(int Class, int Subject), DateTime>();
        var repeated = new List<string>();

        foreach (var e in entries)
        {
            var classText = Clean(PText(e["class"]));
            var subjectText = Clean(PText(e["subject"]));
            var dateText = PText(e["date"]);
            var startText = PText(e["start"]);
            var at = (dateText + " " + startText).Trim();
            string Why(string reason) => at.Length > 0 ? $"{at}: {reason}" : reason;

            var date = ParsePhotoDate(dateText, yearHint);
            if (date is null)
            {
                AddBad(bad, ref badMore, classText, subjectText, Why("তারিখ পড়া যায়নি"));
                continue;
            }
            var start = ParseClock(startText);
            if (start is null)
            {
                AddBad(bad, ref badMore, classText, subjectText, Why("শুরুর সময় পড়া যায়নি"));
                continue;
            }
            var end = ParseClock(PText(e["end"]));
            if (end is null || end <= start)
            {
                end = start.Value.Add(TimeSpan.FromMinutes(180));
                defaultedEnd++;
            }
            var minutes = (int)(end.Value - start.Value).TotalMinutes;
            if (minutes is < 10 or > 360 || end.Value.TotalHours >= 24)
            {
                AddBad(bad, ref badMore, classText, subjectText, Why("সময় ঠিক নেই"));
                continue;
            }
            var cls = NameMatch.Find(classText, classOptions, digitsMustAgree: true);
            if (cls is null)
            {
                AddBad(bad, ref badMore, classText, subjectText, Why(classText.Length == 0 ? "শ্রেণি লেখা নেই" : "শ্রেণি মেলেনি"));
                continue;
            }
            if (!subjectCache.TryGetValue(cls.Id, out var subjects))
            {
                subjects = (await _routines.GetExamSubjectsAsync(s, cls.Id, ct)).Select(x => new ExamOptionDto { Id = x.Id, Name = x.Name }).ToList();
                subjectCache[cls.Id] = subjects;
            }
            var subject = NameMatch.Find(subjectText, subjects, digitsMustAgree: true);
            if (subject is null)
            {
                AddBad(bad, ref badMore, cls.Name, subjectText, Why(subjectText.Length == 0 ? "বিষয় লেখা নেই" : "এই শ্রেণির বিষয়ের তালিকায় মেলেনি"));
                continue;
            }
            if (DayCode(PText(e["day"])) is { } dayCode && DayOfWeekOf(dayCode) != date.Value.DayOfWeek)
                dayMismatch.Add(date.Value);

            var key = (date.Value, start.Value, end.Value);
            if (!slots.TryGetValue(key, out var row))
                slots[key] = row = [];
            if (row.TryGetValue(cls.Id, out var existing))
            {
                if (existing.Subject != subject.Id)
                    AddBad(bad, ref badMore, cls.Name, subject.Name, Why($"একই সময়ে এই শ্রেণির আরেকটি পরীক্ষা ({subjectNames.GetValueOrDefault(existing.Subject, "?")})"));
                continue;
            }
            row[cls.Id] = (subject.Id, PFlag(e["low"]));
            subjectNames[subject.Id] = subject.Name;
            if (seen.TryGetValue((cls.Id, subject.Id), out var firstDate))
                repeated.Add($"{cls.Name}: {subject.Name} ({BnDate(firstDate)}, {BnDate(date.Value)})");
            else
                seen[(cls.Id, subject.Id)] = date.Value;
        }

        // a class cannot sit two exams whose times overlap on the same day
        foreach (var classId in slots.Values.SelectMany(r => r.Keys).Distinct().ToList())
        {
            var mine = slots.Where(x => x.Value.ContainsKey(classId)).Select(x => x.Key).OrderBy(k => k.Date).ThenBy(k => k.Start).ToList();
            for (var i = 1; i < mine.Count; i++)
            {
                var prev = mine.Take(i).LastOrDefault(k => slots[k].ContainsKey(classId));
                if (prev.Date != mine[i].Date || mine[i].Start >= prev.End)
                    continue;
                var clsName = classOptions.First(c => c.Id == classId).Name;
                AddBad(bad, ref badMore, clsName, subjectNames.GetValueOrDefault(slots[mine[i]][classId].Subject, "?"),
                    $"{BnDate(mine[i].Date)} {Clock(mine[i].Start)}: একই শ্রেণির আগের পরীক্ষার সময়ের সাথে মিলে যায়");
                slots[mine[i]].Remove(classId);
            }
        }
        foreach (var k in slots.Where(x => x.Value.Count == 0).Select(x => x.Key).ToList())
            slots.Remove(k);

        if (slots.Count == 0)
            return Fail("ছবির পরীক্ষার রুটিনের কোনো সারি এই প্রতিষ্ঠানের শ্রেণি/বিষয়ের সাথে মেলানো যায়নি" +
                        (bad.Count > 0 ? $" (যেমন: {BadSample(bad)})" : "") + "। শ্রেণি ও বিষয়ের নাম পরিষ্কার দেখা যায় এমন ছবি দিন, অথবা বার্তায় শ্রেণির নাম লিখে দিন।");

        var usedClasses = slots.Values.SelectMany(r => r.Keys).ToHashSet();
        var cls2 = allowed.Where(c => usedClasses.Contains(c.ClassID)).OrderBy(c => c.SortOrder).ToList();
        if (cls2.Count > MaxExamRoutineClasses)
            return Fail($"ছবিতে {cls2.Count}টি শ্রেণি পাওয়া গেছে; একবারে সর্বোচ্চ {MaxExamRoutineClasses}টি শ্রেণির রুটিন করা যায়।");
        var keys = slots.Keys.OrderBy(k => k.Date).ThenBy(k => k.Start).ThenBy(k => k.End).ToList();
        if (keys.Count > MaxExamRoutineRows)
            return Fail($"ছবিতে {keys.Count}টি পরীক্ষার সময় পাওয়া গেছে; একটি রুটিনে সর্বোচ্চ {MaxExamRoutineRows}টি।");

        // ---- name (exam name + "রুটিন", else the printed title), made unique
        var name = Clean(GetString(args, "name"));
        if (name.Length == 0)
        {
            var examText = Clean(PText(args["exam"]));
            var title = Clean(PText(args["title"]));
            var filters = await _exams.GetFiltersAsync(s, "input", 0, 0, null, null, null, 0, ct);
            var examId = FirstInt(args, "exam_id");
            var exam = examId > 0 ? filters.Exams.FirstOrDefault(x => x.Id == examId) : null;
            exam ??= NameMatch.Find(examText.Length > 0 ? examText : title, filters.Exams);
            name = exam is not null ? exam.Name + " রুটিন" : examText.Length > 0 ? examText : title;
            if (name.Length > 0 && yearHint > 0 && !BanglaText.NormalizeDigits(name).Contains(yearHint.ToString(CultureInfo.InvariantCulture)))
                name += " " + yearHint.ToString(CultureInfo.InvariantCulture);
            if (name.Length == 0)
                name = "পরীক্ষার রুটিন (ছবি)";
        }
        name = UniqueName(Clean(name), await ExamRoutineNamesAsync(s, ct), MaxExamRoutineNameLength);

        // ---- payload + preview
        var payload = new ExamRoutinePayload
        {
            Name = name,
            Classes = cls2.Select(c => new ExamRoutineClassPayload { ClassID = c.ClassID, Name = c.Name }).ToList()
        };
        var gridCard = new AgentGrid { Title = name, Corner = "তারিখ / সময়", Columns = cls2.Select(c => c.Name).ToList() };
        var summary = new StringBuilder();
        var lowCells = 0;
        foreach (var k in keys)
        {
            var row = slots[k];
            var subjects = cls2.Select(c => row.TryGetValue(c.ClassID, out var x) ? x.Subject : 0).ToList();
            var flags = cls2.Select(c => row.TryGetValue(c.ClassID, out var x) && x.Low).ToList();
            lowCells += flags.Count(f => f);
            var startText = Clock(k.Start);
            var endText = Clock(k.End);
            var minutes = (int)(k.End - k.Start).TotalMinutes;
            payload.Rows.Add(new ExamRoutineRowPayload
            {
                Date = k.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Start = startText,
                End = endText,
                Minutes = minutes,
                Subjects = subjects
            });
            gridCard.Rows.Add(new AgentGridRow
            {
                Label = $"{BnDate(k.Date)} {DayBn(RoutineWeekDays[((int)k.Date.DayOfWeek + 1) % 7])}\n{startText}-{endText}",
                Cells = subjects.Select(id => id > 0 ? subjectNames.GetValueOrDefault(id, "?") : "—").ToList(),
                Flags = flags
            });
            summary.Append(k.Date.ToString("yyyy-MM-dd ddd", CultureInfo.InvariantCulture)).Append(' ').Append(startText).Append(": ")
                .Append(string.Join(", ", subjects.Select((id, c) => (id, c)).Where(x => x.id > 0).Select(x => $"{cls2[x.c].Name}={subjectNames.GetValueOrDefault(x.id, "?")}")))
                .AppendLine();
        }

        if (bad.Count > 0)
            warnings.Add($"{bad.Count + badMore}টি ঘর মেলেনি (লাল তালিকা) — সেগুলো সংরক্ষণ হবে না; পরে Exam Routine পেজে যোগ করুন।");
        if (lowCells > 0)
            warnings.Add($"{lowCells}টি ঘর অনিশ্চিত (হলুদ) — ছবির সাথে মিলিয়ে নিন।");
        if (defaultedEnd > 0)
            warnings.Add($"{defaultedEnd}টি সারিতে শেষের সময় পড়া যায়নি; ৩ ঘণ্টা ধরা হয়েছে — ভুল হলে Exam Routine পেজে ঠিক করুন।");
        if (dayMismatch.Count > 0)
            warnings.Add($"এই তারিখগুলোতে ছবির বার ও ক্যালেন্ডারের বার মেলেনি (সাল ভুল হতে পারে): {string.Join(", ", dayMismatch.Take(6).Select(BnDate))}।");
        if (keys.Any(k => k.Date < today))
            warnings.Add($"কিছু তারিখ আজকের আগের ({string.Join(", ", keys.Where(k => k.Date < today).Select(k => k.Date).Distinct().Take(4).Select(BnDate))}) — সাল ঠিক আছে কিনা দেখুন।");
        if (repeated.Count > 0)
            warnings.Add("একই বিষয় একাধিকবার: " + string.Join("; ", repeated.Take(4)) + "।");
        if (yearHint == 0)
            warnings.Add($"ছবিতে সাল লেখা নেই; {keys[0].Date.Year} ধরা হয়েছে।");

        var examDays = payload.Rows.Select(r => r.Date).Distinct().Count();
        var card = new AgentConfirmCard
        {
            ToolName = AgentToolNames.DraftExamRoutine,
            Kind = AgentToolNames.KindOf(AgentToolNames.DraftExamRoutine),
            Title = name,
            ClassNames = cls2.Select(c => c.Name).ToList(),
            ClassIds = cls2.Select(c => c.ClassID).ToList(),
            Text = $"ছবি থেকে: {cls2.Count}টি শ্রেণি, {examDays} দিনে {payload.Rows.Count}টি পরীক্ষার সময় ({BnDate(keys[0].Date)} থেকে {BnDate(keys[^1].Date)})।"
        };
        card.Grids.Add(gridCard);
        if (bad.Count > 0)
            card.Grids.Add(BadGrid(bad, badMore, "শ্রেণি", "বিষয়"));
        card.Summary = summary.Length > 8000 ? summary.ToString(0, 8000) + "…" : summary.ToString();
        card.Warnings.AddRange(warnings.Take(20));

        var argsOut = (JsonObject)args.DeepClone();
        argsOut["name"] = name;
        return new DraftOutcome
        {
            Ok = true,
            PayloadJson = JsonSerializer.Serialize(payload, AgentStore.Json),
            ArgsJson = argsOut.ToJsonString(),
            Card = card,
            TaskKey = AiTaskKeys.ExamRoutinePhoto
        };
    }

    // ------------------------------------------------------------------ class routine from a photo

    private sealed class PhotoTarget
    {
        public int ClassId;
        public int SectionId;
        public int ShiftId;
        public int Sort;
        public string Label = "";
        public Dictionary<(string Day, int Period), (int Subject, int Teacher, bool Low)> Cells = [];
    }

    private async Task<DraftOutcome> DraftClassRoutineFromPhotoAsync(SessionSnapshot s, JsonObject args, CancellationToken ct)
    {
        var allowed = (await AllowedClassesAsync(s, ct)).Where(c => c.ClassID > 0).GroupBy(c => c.ClassID).Select(g => g.First()).ToList();
        if (allowed.Count == 0)
            return Fail("এই প্রতিষ্ঠানে কোনো শ্রেণি পাওয়া যায়নি।");
        var classOptions = allowed.Select(c => new ExamOptionDto { Id = c.ClassID, Name = c.Name }).ToList();
        var structure = await _structure.GetAsync(s, ct);

        // ---- periods (time order; breaks kept as off periods)
        var rawPeriods = GetObjects(args, "periods");
        if (rawPeriods.Count == 0)
            return Fail("ছবিতে পিরিয়ডের সময় পড়া যায়নি। রুটিনে সময় লেখা না থাকলে ছবির সাথে বার্তায় লিখে দিন (যেমন: ১ম পিরিয়ড সকাল ১০টা, প্রতিটি ৪৫ মিনিট, ৩য় পিরিয়ডের পরে ৩০ মিনিট টিফিন)।");
        var plist = new List<(int No, TimeSpan Start, TimeSpan End, bool Break)>();
        foreach (var p in rawPeriods.Take(16))
        {
            var startText = PText(p["start"]);
            var endText = PText(p["end"]);
            var st = ParseClock(startText);
            var en = ParseClock(endText);
            var no = FirstInt(p, "no");
            if (st is null || en is null || en <= st)
                return Fail($"পিরিয়ড {(no > 0 ? no.ToString(CultureInfo.InvariantCulture) : "?")} এর সময় ('{Cut(startText, 12)} - {Cut(endText, 12)}') পড়া যায়নি। সময়গুলো বার্তায় লিখে আবার ছবি দিন।");
            plist.Add((no, st.Value, en.Value, PFlag(p["break"])));
        }
        plist = plist.OrderBy(x => x.Start).ToList();
        for (var i = 1; i < plist.Count; i++)
        {
            if (plist[i].Start < plist[i - 1].End)
                return Fail($"পিরিয়ডের সময় একটির সাথে আরেকটি মিলে যায় ({Clock(plist[i - 1].Start)}-{Clock(plist[i - 1].End)} ও {Clock(plist[i].Start)}-{Clock(plist[i].End)})। সময়গুলো বার্তায় ঠিক করে লিখে আবার ছবি দিন।");
        }
        var teachingCount = plist.Count(x => !x.Break);
        if (teachingCount is < 1 or > 12)
            return Fail("রুটিনে ১ থেকে ১২টি ক্লাসের পিরিয়ড থাকতে হবে।");
        var periods = new List<RoutinePeriodDraft>();
        var byNo = new Dictionary<int, int>();       // printed period number -> index in periods
        var byOrdinal = new Dictionary<int, int>();  // 1st, 2nd ... teaching period -> index in periods
        var n = 0;
        foreach (var p in plist)
        {
            var mins = (int)(p.End - p.Start).TotalMinutes;
            if (p.Break)
            {
                periods.Add(new RoutinePeriodDraft { Period = "টিফিন বিরতি", StartTime = Clock(p.Start), EndTime = Clock(p.End), Duration = mins + " min", OffTime = true });
                continue;
            }
            n++;
            byOrdinal[n] = periods.Count;
            if (p.No > 0)
                byNo.TryAdd(p.No, periods.Count);
            periods.Add(new RoutinePeriodDraft { Period = PeriodName(n), StartTime = Clock(p.Start), EndTime = Clock(p.End), Duration = mins + " min" });
        }
        int? PeriodIndex(int no) => no <= 0 ? null : byNo.TryGetValue(no, out var a) ? a : byOrdinal.TryGetValue(no, out var b) ? b : null;

        // ---- cells
        var warnings = new List<string>();
        var bad = new List<List<string>>();
        var badMore = 0;
        var defClass = Clean(PText(args["class"]));
        var defSection = Clean(PText(args["section"]));
        var defShift = Clean(PText(args["shift"]));
        var pinnedClass = FirstInt(args, "class_id");
        var sort = allowed.ToDictionary(c => c.ClassID, c => c.SortOrder);
        var targets = new Dictionary<(int Class, int Section, int Shift), PhotoTarget>();
        var subjectNames = new Dictionary<int, string>();
        var teacherNames = new Dictionary<int, string>();
        var noSection = new HashSet<string>();
        var teacherMiss = new List<string>();
        var lowCells = 0;

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        var subjectCache = new Dictionary<int, List<ExamOptionDto>>();
        var teacherMap = await RoutineTeachersAsync(con, s, allowed.Select(c => c.ClassID).Take(500).ToList(), ct);

        var cells = GetObjects(args, "cells");
        if (cells.Count == 0)
            return Fail("ছবিতে রুটিনের কোনো ঘর (বিষয়) পড়া যায়নি। পুরো রুটিনটি সোজা করে, পরিষ্কার আলোতে আবার ছবি তুলুন।");
        foreach (var c in cells)
        {
            var subjectText = Clean(PText(c["subject"]));
            if (subjectText.Length == 0 || Regex.IsMatch(subjectText, @"^(tiffin|break|recess|টিফিন|বিরতি|ছুটি|-+|—|x)$", RegexOptions.IgnoreCase))
                continue;
            var ownClass = Clean(PText(c["class"]));
            var classText = ownClass.Length > 0 ? ownClass : defClass;
            var dayText = PText(c["day"]);
            var periodNo = FirstInt(c, "period");
            var at = $"{dayText} {(periodNo > 0 ? periodNo.ToString(CultureInfo.InvariantCulture) : "")}".Trim();
            string Why(string reason) => at.Length > 0 ? $"{at}: {reason}" : reason;

            var day = DayCode(dayText);
            if (day is null)
            {
                AddBad(bad, ref badMore, classText, subjectText, Why("বার পড়া যায়নি"));
                continue;
            }
            if (PeriodIndex(periodNo) is not { } pi)
            {
                AddBad(bad, ref badMore, classText, subjectText, Why("পিরিয়ড মেলেনি"));
                continue;
            }
            var cls = NameMatch.Find(classText, classOptions, digitsMustAgree: true);
            if (cls is null && ownClass.Length == 0 && pinnedClass > 0)
                cls = classOptions.FirstOrDefault(x => x.Id == pinnedClass);
            if (cls is null && classText.Length == 0 && classOptions.Count == 1)
                cls = classOptions[0];
            if (cls is null)
            {
                AddBad(bad, ref badMore, classText, subjectText, Why(classText.Length == 0 ? "শ্রেণি লেখা নেই (বার্তায় শ্রেণির নাম লিখে দিন)" : "শ্রেণি মেলেনি"));
                continue;
            }
            var parts = structure.AssignedParts(cls.Id);
            var sectionText = Clean(PText(c["section"]));
            if (sectionText.Length == 0 && ownClass.Length == 0)
                sectionText = defSection;
            var sectionId = 0;
            if (sectionText.Length > 0)
            {
                var sec = NameMatch.Find(sectionText, parts.Sections.Select(x => new ExamOptionDto { Id = x.ServerId, Name = x.Name }).ToList());
                if (sec is null)
                {
                    AddBad(bad, ref badMore, $"{cls.Name} {sectionText}", subjectText, Why("শাখা মেলেনি"));
                    continue;
                }
                sectionId = sec.Id;
            }
            else if (parts.Sections.Count > 0)
            {
                noSection.Add(cls.Name);
            }
            var shiftId = defShift.Length > 0
                ? NameMatch.Find(defShift, parts.Shifts.Select(x => new ExamOptionDto { Id = x.ServerId, Name = x.Name }).ToList())?.Id ?? 0
                : 0;

            if (!subjectCache.TryGetValue(cls.Id, out var subjects))
            {
                subjects = (await RoutineSubjectsAsync(con, cls.Id, 0, ct)).Select(x => new ExamOptionDto { Id = x.Id, Name = x.Name }).ToList();
                subjectCache[cls.Id] = subjects;
            }
            var subject = NameMatch.Find(subjectText, subjects, digitsMustAgree: true);
            if (subject is null)
            {
                AddBad(bad, ref badMore, cls.Name, subjectText, Why("এই শ্রেণির বিষয়ের তালিকায় মেলেনি"));
                continue;
            }
            subjectNames[subject.Id] = subject.Name;

            // teacher: only one of the teachers assigned to this class + subject (TecherSubject), like the Assign page
            var teacherId = 0;
            var teacherText = Clean(PText(c["teacher"]));
            if (teacherText.Length > 0)
            {
                var candidates = teacherMap.GetValueOrDefault((cls.Id, subject.Id)) ?? [];
                var t = NameMatch.Find(teacherText, candidates.Select(x => new ExamOptionDto { Id = x.Id, Name = x.Name }).ToList());
                if (t is null)
                {
                    teacherMiss.Add($"{cls.Name} {subject.Name} ({teacherText})");
                }
                else
                {
                    teacherId = t.Id;
                    teacherNames[t.Id] = t.Name;
                }
            }

            var key = (cls.Id, sectionId, shiftId);
            if (!targets.TryGetValue(key, out var target))
            {
                var section = parts.Sections.FirstOrDefault(x => x.ServerId == sectionId);
                var shift = parts.Shifts.FirstOrDefault(x => x.ServerId == shiftId);
                targets[key] = target = new PhotoTarget
                {
                    ClassId = cls.Id,
                    SectionId = sectionId,
                    ShiftId = shiftId,
                    Sort = sort.GetValueOrDefault(cls.Id),
                    Label = string.Join(" ", new[] { cls.Name, section?.Name, shift?.Name }.Where(x => !string.IsNullOrWhiteSpace(x)))
                };
            }
            if (target.Cells.TryGetValue((day, pi), out var old))
            {
                if (old.Subject != subject.Id)
                    AddBad(bad, ref badMore, target.Label, subject.Name, Why($"একই ঘরে আরেকটি বিষয় ({subjectNames.GetValueOrDefault(old.Subject, "?")})"));
                continue;
            }
            var low = PFlag(c["low"]);
            if (low)
                lowCells++;
            target.Cells[(day, pi)] = (subject.Id, teacherId, low);
        }

        if (targets.Count == 0)
            return Fail("ছবির রুটিনের কোনো ঘর এই প্রতিষ্ঠানের শ্রেণি/বিষয়ের সাথে মেলানো যায়নি" +
                        (bad.Count > 0 ? $" (যেমন: {BadSample(bad)})" : "") + "। শ্রেণি ও বিষয়ের নাম পরিষ্কার দেখা যায় এমন ছবি দিন, অথবা বার্তায় শ্রেণির নাম লিখে দিন।");
        if (targets.Count > MaxRoutineTargets)
            return Fail($"ছবিতে {targets.Count}টি শ্রেণি/শাখা পাওয়া গেছে; একবারে সর্বোচ্চ {MaxRoutineTargets}টি।");

        // ---- teacher clashes: inside this routine, then against other saved routines (the Assign page refuses both)
        var dropped = 0;
        var used = new HashSet<(int Teacher, string Day, int Period)>();
        var busy = await TeacherBusyAsync(con, s, ct);
        foreach (var t in targets.Values.OrderBy(x => x.Sort).ThenBy(x => x.Label))
        {
            foreach (var cellKey in t.Cells.Keys.ToList())
            {
                var v = t.Cells[cellKey];
                if (v.Teacher == 0)
                    continue;
                var (ps, pe) = (ParseClock(periods[cellKey.Period].StartTime)!.Value, ParseClock(periods[cellKey.Period].EndTime)!.Value);
                var clash = !used.Add((v.Teacher, cellKey.Day, cellKey.Period))
                            || busy.Any(b => b.Teacher == v.Teacher && (DayCode(b.Day) ?? b.Day) == cellKey.Day && b.Start < pe && ps < b.End);
                if (clash)
                {
                    t.Cells[cellKey] = (v.Subject, 0, true);
                    dropped++;
                }
            }
        }

        var days = RoutineWeekDays.Where(d => targets.Values.Any(t => t.Cells.Keys.Any(k => k.Day == d))).ToList();
        var name = Clean(GetString(args, "name"));
        if (name.Length == 0)
            name = Clean(PText(args["title"]));
        var ordered = targets.Values.OrderBy(x => x.Sort).ThenBy(x => x.Label).ToList();
        if (name.Length == 0)
            name = (ordered.Count == 1 ? ordered[0].Label + " " : "") + "ক্লাস রুটিন (ছবি)";
        var taken = (await _routines.GetNamesAsync(s, false, ct)).Select(x => x.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        name = UniqueName(name, taken, MaxRoutineNameLength);

        var teachingIdx = Enumerable.Range(0, periods.Count).Where(i => !periods[i].OffTime).ToList();
        var payload = new RoutinePayload { Name = name, Days = days, Periods = periods };
        var card = new AgentConfirmCard
        {
            ToolName = AgentToolNames.DraftClassRoutine,
            Kind = AgentToolNames.KindOf(AgentToolNames.DraftClassRoutine),
            Title = name,
            ClassNames = ordered.Select(t => t.Label).ToList(),
            ClassIds = ordered.Select(t => t.ClassId).Distinct().ToList(),
            Text = $"ছবি থেকে: {days.Count} দিন ({string.Join(", ", days.Select(DayBn))}), দিনে {teachingIdx.Count}টি পিরিয়ড, {periods[0].StartTime} – {periods[^1].EndTime}।"
        };
        var summary = new StringBuilder();
        foreach (var t in ordered)
        {
            var tp = new RoutineTargetPayload { ClassID = t.ClassId, SectionID = t.SectionId, ShiftID = t.ShiftId, Label = t.Label };
            var grid = new AgentGrid
            {
                Title = t.Label,
                Corner = "দিন",
                Columns = periods.Select(p => (p.OffTime ? "বিরতি" : p.Period.Replace(" পিরিয়ড", "")) + "\n" + p.StartTime + "-" + p.EndTime).ToList()
            };
            summary.Append(t.Label).Append(": ");
            foreach (var d in days)
            {
                var row = new AgentGridRow { Label = DayBn(d) };
                var line = new List<string>();
                for (var pi = 0; pi < periods.Count; pi++)
                {
                    if (periods[pi].OffTime)
                    {
                        row.Cells.Add("—");
                        row.Flags.Add(false);
                        continue;
                    }
                    var has = t.Cells.TryGetValue((d, pi), out var v);
                    tp.Cells.Add(new RoutineCellPayload { Day = d, Period = pi, SubjectID = has ? v.Subject : 0, TeacherID = has ? v.Teacher : 0 });
                    var subjectName = has ? subjectNames.GetValueOrDefault(v.Subject, "?") : "";
                    row.Cells.Add(has ? subjectName + (v.Teacher > 0 ? "\n" + teacherNames.GetValueOrDefault(v.Teacher, "") : "") : "");
                    row.Flags.Add(has && v.Low);
                    line.Add($"{teachingIdx.IndexOf(pi) + 1}:{(has ? subjectName : "-")}");
                }
                grid.Rows.Add(row);
                summary.Append(d).Append(' ').Append(string.Join(",", line)).Append("; ");
            }
            summary.AppendLine();
            card.Grids.Add(grid);
            payload.Targets.Add(tp);
        }
        if (bad.Count > 0)
            card.Grids.Add(BadGrid(bad, badMore, "শ্রেণি", "বিষয়"));

        if (bad.Count > 0)
            warnings.Add($"{bad.Count + badMore}টি ঘর মেলেনি (লাল তালিকা) — সেগুলো সংরক্ষণ হবে না; পরে Routine Assign পেজে যোগ করুন।");
        if (lowCells > 0 || dropped > 0)
            warnings.Add($"{lowCells + dropped}টি ঘর অনিশ্চিত (হলুদ) — ছবির সাথে মিলিয়ে নিন।");
        if (dropped > 0)
            warnings.Add($"{dropped}টি ঘরে শিক্ষক একই সময়ে অন্য ক্লাসে/অন্য রুটিনে আছেন — সেখানে শিক্ষক ছাড়া রাখা হয়েছে।");
        if (teacherMiss.Count > 0)
            warnings.Add($"শিক্ষক মেলেনি (Subject-এ নির্ধারিত শিক্ষকদের মধ্যে নেই) — শিক্ষক ছাড়া রাখা হয়েছে: {string.Join("; ", teacherMiss.Distinct().Take(5))}{(teacherMiss.Distinct().Count() > 5 ? " …" : "")}।");
        if (noSection.Count > 0)
            warnings.Add($"শাখা লেখা নেই, পুরো শ্রেণির জন্য ধরা হয়েছে: {string.Join(", ", noSection.Take(5))}।");
        if (rawPeriods.Count > 16)
            warnings.Add("১৬টির বেশি পিরিয়ড — প্রথম ১৬টি নেওয়া হয়েছে।");
        card.Summary = summary.Length > 8000 ? summary.ToString(0, 8000) + "…" : summary.ToString();
        card.Warnings.AddRange(warnings.Take(20));

        var argsOut = (JsonObject)args.DeepClone();
        argsOut["name"] = name;
        return new DraftOutcome
        {
            Ok = true,
            PayloadJson = JsonSerializer.Serialize(payload, AgentStore.Json),
            ArgsJson = argsOut.ToJsonString(),
            Card = card,
            TaskKey = AiTaskKeys.RoutinePhoto
        };
    }
}
