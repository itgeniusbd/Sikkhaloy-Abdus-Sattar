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
    internal const string PhotoSource = AgentRoutineArgs.PhotoSource;
    /// <summary>Red rows listed on the card itself (all of them stay in the inline editor and in the summary count).</summary>
    private const int MaxBadRows = 150;
    /// <summary>Abuse bound for one photo routine card (cells / exam entries). Above this the user is asked to split it.</summary>
    internal const int MaxPhotoCells = 5000;
    private const int MaxPhotoExamClasses = 60;
    private const int MaxPhotoExamRows = 400;
    private const int MaxPhotoTargets = 100;
    private const int MaxPhotoPeriods = 20;
    /// <summary>Above this many classes the editor only carries subject lists for the classes in the routine.</summary>
    private const int MaxEditorClasses = 80;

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

    private static string TooManyCells(int count) =>
        $"ছবিতে {count}টির বেশি ঘর পাওয়া গেছে; একটি কার্ডে সর্বোচ্চ {MaxPhotoCells}টি ঘর রাখা যায়। রুটিনটি কয়েক ভাগে (যেমন শ্রেণি অনুযায়ী আলাদা ছবি, আলাদা বার্তায়) পাঠান।";

    private static AgentGrid BadGrid(List<List<string>> bad, int more, string first, string second)
    {
        var grid = new AgentGrid
        {
            Title = $"লাল — ঠিক না করলে সংরক্ষণ হবে না ({bad.Count + more})",
            Corner = "#",
            Columns = [first, second, "কারণ"],
            Danger = true
        };
        for (var i = 0; i < bad.Count; i++)
            grid.Rows.Add(new AgentGridRow { Label = (i + 1).ToString(CultureInfo.InvariantCulture), Cells = bad[i] });
        if (more > 0)
            grid.Rows.Add(new AgentGridRow { Label = "…", Cells = ["", "", $"আরও {more}টি — 'সম্পাদনা' খুলে 'শুধু লাল' দেখুন"] });
        return grid;
    }

    /// <summary>Red items of a photo routine, repeated in the "saved" message so nothing is lost silently.</summary>
    internal static string NotSavedText(IReadOnlyList<string>? notSaved)
    {
        if (notSaved is null || notSaved.Count == 0)
            return "";
        var shown = notSaved.Take(30).ToList();
        return $" সংরক্ষণ হয়নি (লাল, {notSaved.Count}টি): " + string.Join("; ", shown) + (notSaved.Count > shown.Count ? $" … আরও {notSaved.Count - shown.Count}টি" : "") + "।";
    }

    private static int DayOrder(string? day)
    {
        var i = Array.IndexOf(RoutineWeekDays, day);
        return i < 0 ? 99 : i;
    }

    // ------------------------------------------------------------------ exam routine from a photo

    private sealed class ExamPhotoItem
    {
        public AgentRoutineItem View = new();
        public DateTime? Date;
        public TimeSpan? Start;
        public TimeSpan? End;
        public int Sort;
        public string SubjectName = "";
        public bool Ok => View.Error.Length == 0;
    }

    /// <summary>Top-level arguments kept when the panel / chat edits re-propose the card (everything except the cells).</summary>
    private static string BaseArgs(JsonObject args, string name)
    {
        var o = (JsonObject)args.DeepClone();
        o.Remove("entries");
        o.Remove("cells");
        o.Remove("periods");
        o["source"] = PhotoSource;
        o["name"] = name;
        return o.ToJsonString();
    }

    private async Task<DraftOutcome> DraftExamRoutineFromPhotoAsync(SessionSnapshot s, JsonObject args, CancellationToken ct)
    {
        var allowed = (await AllowedClassesAsync(s, ct)).Where(c => c.ClassID > 0).GroupBy(c => c.ClassID).Select(g => g.First())
            .OrderBy(c => c.SortOrder).ToList();
        if (allowed.Count == 0)
            return Fail("এই প্রতিষ্ঠানে কোনো শ্রেণি পাওয়া যায়নি।");
        var classOptions = allowed.Select(c => new ExamOptionDto { Id = c.ClassID, Name = c.Name }).ToList();
        var sort = allowed.ToDictionary(c => c.ClassID, c => c.SortOrder);
        var entries = GetObjects(args, "entries", MaxPhotoCells + 1);
        if (entries.Count == 0)
            return Fail("ছবিতে পরীক্ষার রুটিনের কোনো সারি পড়া যায়নি। পুরো রুটিনটি সোজা করে, পরিষ্কার আলোতে আবার ছবি তুলুন।");
        if (entries.Count > MaxPhotoCells)
            return Fail(TooManyCells(MaxPhotoCells));

        var yearHint = YearHint(args);
        var today = AiTime.DhakaToday;
        var warnings = new List<string>();
        var subjectCache = new Dictionary<int, List<ExamOptionDto>>();
        async Task<List<ExamOptionDto>> SubjectsOf(int classId)
        {
            if (!subjectCache.TryGetValue(classId, out var list))
            {
                list = (await _routines.GetExamSubjectsAsync(s, classId, ct)).Select(x => new ExamOptionDto { Id = x.Id, Name = x.Name }).ToList();
                subjectCache[classId] = list;
            }
            return list;
        }

        // ---- read every entry; nothing is dropped: unreadable / unmatched entries stay as red items
        var items = new List<ExamPhotoItem>();
        var dayMismatch = new SortedSet<DateTime>();
        foreach (var e in entries)
        {
            var v = new AgentRoutineItem
            {
                Date = PText(e["date"]),
                Start = PText(e["start"]),
                End = PText(e["end"]),
                Day = PText(e["day"]),
                ClassText = Clean(PText(e["class"])),
                SubjectText = Clean(PText(e["subject"])),
                Low = PFlag(e["low"])
            };
            if (v.ClassText.Length == 0 && v.SubjectText.Length == 0 && v.Date.Length == 0 && v.Start.Length == 0)
                continue; // an empty box of the printed sheet
            var it = new ExamPhotoItem { View = v };
            items.Add(it);
            var errors = new List<string>();

            it.Date = ParsePhotoDate(v.Date, yearHint);
            if (it.Date is { } date)
                v.Date = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            else
                errors.Add("তারিখ পড়া যায়নি");
            it.Start = ParseClock(v.Start);
            if (it.Start is { } start)
            {
                v.Start = Clock(start);
                var end = ParseClock(v.End);
                var guess = PFlag(e["end_guess"]);
                if (end is null || end <= start)
                {
                    end = start.Add(TimeSpan.FromMinutes(180));
                    guess = true;
                }
                var minutes = (int)(end.Value - start).TotalMinutes;
                if (minutes is < 10 or > 360 || end.Value.TotalHours >= 24)
                {
                    errors.Add("সময় ঠিক নেই");
                }
                else
                {
                    it.End = end;
                    v.End = Clock(end.Value);
                    if (guess)
                        v.Note = AgentRoutineArgs.EndGuessNote;
                }
            }
            else
            {
                errors.Add("শুরুর সময় পড়া যায়নি");
            }

            ExamOptionDto? cls = null;
            var classId = FirstInt(e, "class_id");
            if (classId > 0)
                cls = classOptions.FirstOrDefault(c => c.Id == classId);
            cls ??= NameMatch.Find(v.ClassText, classOptions, digitsMustAgree: true);
            if (cls is null)
            {
                errors.Add(v.ClassText.Length == 0 ? "শ্রেণি লেখা নেই" : "শ্রেণি মেলেনি");
            }
            else
            {
                v.ClassId = cls.Id;
                v.ClassText = cls.Name;
                it.Sort = sort.GetValueOrDefault(cls.Id);
                var subjects = await SubjectsOf(cls.Id);
                ExamOptionDto? subject = null;
                var subjectId = FirstInt(e, "subject_id");
                if (subjectId > 0)
                    subject = subjects.FirstOrDefault(x => x.Id == subjectId);
                subject ??= NameMatch.Find(v.SubjectText, subjects, digitsMustAgree: true);
                if (subject is null)
                {
                    errors.Add(v.SubjectText.Length == 0 ? "বিষয় লেখা নেই" : "এই শ্রেণির বিষয়ের তালিকায় মেলেনি");
                }
                else
                {
                    v.SubjectId = subject.Id;
                    v.SubjectText = subject.Name;
                    it.SubjectName = subject.Name;
                }
            }
            if (errors.Count > 0)
                v.Error = string.Join("; ", errors);
            if (it.Date is { } d2 && DayCode(v.Day) is { } dayCode && DayOfWeekOf(dayCode) != d2.DayOfWeek)
                dayMismatch.Add(d2);
        }
        if (items.Count == 0)
            return Fail("ছবিতে পরীক্ষার রুটিনের কোনো সারি পড়া যায়নি। পুরো রুটিনটি সোজা করে, পরিষ্কার আলোতে আবার ছবি তুলুন।");

        // ---- clashes (checked again after every edit): same class + same slot, or overlapping times on one day
        var duplicates = 0;
        var owner = new Dictionary<(DateTime, TimeSpan, TimeSpan, int), ExamPhotoItem>();
        var twins = new HashSet<ExamPhotoItem>();
        foreach (var it in items.Where(x => x.Ok).OrderBy(x => x.Date).ThenBy(x => x.Start).ThenBy(x => x.End))
        {
            var key = (it.Date!.Value, it.Start!.Value, it.End!.Value, it.View.ClassId);
            if (owner.TryGetValue(key, out var first))
            {
                if (first.View.SubjectId == it.View.SubjectId)
                {
                    // the same box read twice (e.g. overlapping parts of a big photo): keep one
                    first.View.Low &= it.View.Low;
                    twins.Add(it);
                    duplicates++;
                }
                else
                {
                    it.View.Error = $"একই সময়ে এই শ্রেণির আরেকটি পরীক্ষা ({first.SubjectName})";
                }
                continue;
            }
            owner[key] = it;
        }
        items.RemoveAll(twins.Contains);
        foreach (var g in items.Where(x => x.Ok).GroupBy(x => (x.View.ClassId, x.Date!.Value)))
        {
            ExamPhotoItem? prev = null;
            foreach (var it in g.OrderBy(x => x.Start).ThenBy(x => x.End))
            {
                if (prev is not null && it.Start < prev.End)
                {
                    it.View.Error = $"একই শ্রেণির {prev.SubjectName} ({Clock(prev.Start!.Value)}-{Clock(prev.End!.Value)}) পরীক্ষার সময়ের সাথে মিলে যায়";
                    continue;
                }
                prev = it;
            }
        }

        var ok = items.Where(x => x.Ok).ToList();
        var usedClasses = ok.Select(x => x.View.ClassId).ToHashSet();
        var cls2 = allowed.Where(c => usedClasses.Contains(c.ClassID)).ToList();
        if (cls2.Count > MaxPhotoExamClasses)
            return Fail($"ছবিতে {cls2.Count}টি শ্রেণি পাওয়া গেছে; একটি পরীক্ষার রুটিনে সর্বোচ্চ {MaxPhotoExamClasses}টি শ্রেণি রাখা যায়। শ্রেণি অনুযায়ী ভাগ করে আলাদা ছবিতে পাঠান।");
        var keys = ok.Select(x => (Date: x.Date!.Value, Start: x.Start!.Value, End: x.End!.Value)).Distinct()
            .OrderBy(k => k.Date).ThenBy(k => k.Start).ThenBy(k => k.End).ToList();
        if (keys.Count > MaxPhotoExamRows)
            return Fail($"ছবিতে {keys.Count}টি পরীক্ষার সময় পাওয়া গেছে; একটি রুটিনে সর্বোচ্চ {MaxPhotoExamRows}টি। রুটিনটি ভাগ করে পাঠান।");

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

        // ---- payload + preview (only the valid items are saved)
        var payload = new ExamRoutinePayload
        {
            Name = name,
            Classes = cls2.Select(c => new ExamRoutineClassPayload { ClassID = c.ClassID, Name = c.Name }).ToList()
        };
        var gridCard = new AgentGrid { Title = name, Corner = "তারিখ / সময়", Columns = cls2.Select(c => c.Name).ToList() };
        var summary = new StringBuilder();
        var lowCells = 0;
        var byKey = ok.GroupBy(x => (x.Date!.Value, x.Start!.Value, x.End!.Value)).ToDictionary(g => g.Key, g => g.ToDictionary(x => x.View.ClassId));
        foreach (var k in keys)
        {
            var row = byKey[k];
            var subjects = cls2.Select(c => row.TryGetValue(c.ClassID, out var x) ? x.View.SubjectId : 0).ToList();
            var flags = cls2.Select(c => row.TryGetValue(c.ClassID, out var x) && (x.View.Low || x.View.Note.Length > 0)).ToList();
            lowCells += cls2.Count(c => row.TryGetValue(c.ClassID, out var x) && x.View.Low);
            var startText = Clock(k.Start);
            var endText = Clock(k.End);
            payload.Rows.Add(new ExamRoutineRowPayload
            {
                Date = k.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Start = startText,
                End = endText,
                Minutes = (int)(k.End - k.Start).TotalMinutes,
                Subjects = subjects
            });
            gridCard.Rows.Add(new AgentGridRow
            {
                Label = $"{BnDate(k.Date)} {DayBn(RoutineWeekDays[((int)k.Date.DayOfWeek + 1) % 7])}\n{startText}-{endText}",
                Cells = cls2.Select(c => row.TryGetValue(c.ClassID, out var x) ? x.SubjectName : "—").ToList(),
                Flags = flags
            });
            summary.Append(k.Date.ToString("yyyy-MM-dd ddd", CultureInfo.InvariantCulture)).Append(' ').Append(startText).Append('-').Append(endText).Append(": ")
                .Append(string.Join(", ", cls2.Where(c => row.ContainsKey(c.ClassID)).Select(c => $"{c.Name}={row[c.ClassID].SubjectName}")))
                .AppendLine();
        }

        var red = items.Where(x => !x.Ok).ToList();
        payload.NotSaved = red.Select(x => $"{x.View.Date} {x.View.Start} {x.View.ClassText}/{x.View.SubjectText}".Trim()).ToList();
        var bad = new List<List<string>>();
        var badMore = 0;
        foreach (var it in red)
            AddBad(bad, ref badMore, it.View.ClassText, it.View.SubjectText, $"{(it.Date is { } d ? BnDate(d) : it.View.Date)} {it.View.Start}: {it.View.Error}".Trim());
        if (red.Count > 0)
        {
            summary.AppendLine($"লাল (সংরক্ষণ হবে না, {red.Count}টি):");
            foreach (var it in red.Take(60))
                summary.AppendLine($"- {it.View.Date} {it.View.Start} {it.View.ClassText} / {it.View.SubjectText}: {it.View.Error}");
        }

        if (red.Count > 0)
            warnings.Add($"{red.Count}টি ঘর লাল — ঠিক না করলে সংরক্ষণ হবে না। 'সম্পাদনা' চেপে ঘরেই ঠিক করুন, অথবা চ্যাটে লিখুন (যেমন \"১৫/১১ সপ্তম শ্রেণি বাংলা ১ম পত্র করো\")।");
        if (ok.Count == 0)
            warnings.Insert(0, "এখনো সংরক্ষণযোগ্য কোনো ঘর নেই — লাল ঘরগুলোর শ্রেণি/বিষয় বেছে দিন।");
        if (lowCells > 0)
            warnings.Add($"{lowCells}টি ঘর অনিশ্চিত (হলুদ) — ছবির সাথে মিলিয়ে নিন।");
        var guessed = ok.Count(x => x.View.Note == AgentRoutineArgs.EndGuessNote);
        if (guessed > 0)
            warnings.Add($"{guessed}টি ঘরে শেষের সময় পড়া যায়নি; ৩ ঘণ্টা ধরা হয়েছে — দরকার হলে 'সম্পাদনা'-তে ঠিক করুন।");
        if (dayMismatch.Count > 0)
            warnings.Add($"এই তারিখগুলোতে ছবির বার ও ক্যালেন্ডারের বার মেলেনি (সাল ভুল হতে পারে): {string.Join(", ", dayMismatch.Take(6).Select(BnDate))}।");
        if (keys.Any(k => k.Date < today))
            warnings.Add($"কিছু তারিখ আজকের আগের ({string.Join(", ", keys.Where(k => k.Date < today).Select(k => k.Date).Distinct().Take(4).Select(BnDate))}) — সাল ঠিক আছে কিনা দেখুন।");
        var repeated = ok.GroupBy(x => (x.View.ClassId, x.View.SubjectId)).Where(g => g.Select(x => x.Date).Distinct().Count() > 1)
            .Select(g => $"{g.First().View.ClassText}: {g.First().SubjectName} ({string.Join(", ", g.Select(x => BnDate(x.Date!.Value)).Distinct().Take(3))})").ToList();
        if (repeated.Count > 0)
            warnings.Add("একই বিষয় একাধিকবার: " + string.Join("; ", repeated.Take(4)) + "।");
        if (yearHint == 0 && keys.Count > 0)
            warnings.Add($"ছবিতে সাল লেখা নেই; {keys[0].Date.Year} ধরা হয়েছে।");
        if (duplicates > 0)
            warnings.Add($"{duplicates}টি ঘর দুবার পড়া হয়েছিল (হুবহু এক) — একবার রাখা হয়েছে।");

        var examDays = payload.Rows.Select(r => r.Date).Distinct().Count();
        var card = new AgentConfirmCard
        {
            ToolName = AgentToolNames.DraftExamRoutine,
            Kind = AgentToolNames.KindOf(AgentToolNames.DraftExamRoutine),
            Title = name,
            ClassNames = cls2.Select(c => c.Name).ToList(),
            ClassIds = cls2.Select(c => c.ClassID).ToList(),
            Text = keys.Count > 0
                ? $"ছবি থেকে: {cls2.Count}টি শ্রেণি, {examDays} দিনে {payload.Rows.Count}টি পরীক্ষার সময় ({BnDate(keys[0].Date)} থেকে {BnDate(keys[^1].Date)}), মোট {ok.Count}টি ঘর" + (red.Count > 0 ? $"; লাল {red.Count}টি।" : "।")
                : $"ছবি থেকে {items.Count}টি ঘর পড়া হয়েছে, কিন্তু এখনো কোনোটি সংরক্ষণযোগ্য নয় (সব লাল)।"
        };
        if (keys.Count > 0)
            card.Grids.Add(gridCard);
        if (bad.Count > 0)
            card.Grids.Add(BadGrid(bad, badMore, "শ্রেণি", "বিষয়"));
        card.Summary = summary.Length > 9000 ? summary.ToString(0, 9000) + "…" : summary.ToString();
        card.Warnings.AddRange(warnings.Take(20));

        // ---- inline editor: every item + the school's own lists
        var editor = new AgentRoutineEditor
        {
            Kind = "exam",
            Name = name,
            BaseArgsJson = BaseArgs(args, name),
            Classes = classOptions.Select(c => new AgentOption { Id = c.Id, Name = c.Name }).ToList(),
            Items = items.OrderBy(x => x.Date ?? DateTime.MaxValue).ThenBy(x => x.Start ?? TimeSpan.MaxValue).ThenBy(x => x.Sort).Select(x => x.View).ToList()
        };
        var optionClasses = allowed.Count <= MaxEditorClasses
            ? allowed.Select(c => c.ClassID).ToList()
            : items.Select(x => x.View.ClassId).Where(id => id > 0).Distinct().ToList();
        foreach (var id in optionClasses)
            editor.Subjects.Add(new AgentOptionGroup { Key = id, Options = (await SubjectsOf(id)).Select(x => new AgentOption { Id = x.Id, Name = x.Name }).ToList() });
        card.RoutineEdit = editor;

        return new DraftOutcome
        {
            Ok = true,
            PayloadJson = JsonSerializer.Serialize(payload, AgentStore.Json),
            ArgsJson = AgentRoutineArgs.Build(editor),
            Card = card,
            TaskKey = AiTaskKeys.ExamRoutinePhoto
        };
    }

    // ------------------------------------------------------------------ class routine from a photo

    private sealed class ClassPhotoItem
    {
        public AgentRoutineItem View = new();
        public int Pi = -1;
        public int Sort;
        public string Label = "";
        public string SubjectName = "";
        public string TeacherName = "";
        public bool Ok => View.Error.Length == 0;
    }

    private async Task<DraftOutcome> DraftClassRoutineFromPhotoAsync(SessionSnapshot s, JsonObject args, CancellationToken ct)
    {
        var allowed = (await AllowedClassesAsync(s, ct)).Where(c => c.ClassID > 0).GroupBy(c => c.ClassID).Select(g => g.First())
            .OrderBy(c => c.SortOrder).ToList();
        if (allowed.Count == 0)
            return Fail("এই প্রতিষ্ঠানে কোনো শ্রেণি পাওয়া যায়নি।");
        var classOptions = allowed.Select(c => new ExamOptionDto { Id = c.ClassID, Name = c.Name }).ToList();
        var structure = await _structure.GetAsync(s, ct);

        // ---- periods (time order; breaks kept as off periods)
        var rawPeriods = GetObjects(args, "periods", MaxPhotoPeriods + 1);
        if (rawPeriods.Count == 0)
            return Fail("ছবিতে পিরিয়ডের সময় পড়া যায়নি। রুটিনে সময় লেখা না থাকলে ছবির সাথে বার্তায় লিখে দিন (যেমন: ১ম পিরিয়ড সকাল ১০টা, প্রতিটি ৪৫ মিনিট, ৩য় পিরিয়ডের পরে ৩০ মিনিট টিফিন)।");
        if (rawPeriods.Count > MaxPhotoPeriods)
            return Fail($"ছবিতে {MaxPhotoPeriods}টির বেশি পিরিয়ড/বিরতি পাওয়া গেছে; একটি রুটিনে সর্বোচ্চ {MaxPhotoPeriods}টি। পিরিয়ডের সময়গুলো বার্তায় লিখে আবার পাঠান।");
        var plist = new List<(int No, TimeSpan Start, TimeSpan End, bool Break)>();
        foreach (var p in rawPeriods)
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
        var slots = new List<AgentRoutineSlot>();
        var byNo = new Dictionary<int, int>();       // printed period number -> index in periods
        var byOrdinal = new Dictionary<int, int>();  // 1st, 2nd ... teaching period -> index in periods
        var ordinalOf = new Dictionary<int, int>();  // index in periods -> 1-based teaching period
        var n = 0;
        foreach (var p in plist)
        {
            var mins = (int)(p.End - p.Start).TotalMinutes;
            if (p.Break)
            {
                periods.Add(new RoutinePeriodDraft { Period = "টিফিন বিরতি", StartTime = Clock(p.Start), EndTime = Clock(p.End), Duration = mins + " min", OffTime = true });
                slots.Add(new AgentRoutineSlot { No = 0, Start = Clock(p.Start), End = Clock(p.End), Break = true });
                continue;
            }
            n++;
            byOrdinal[n] = periods.Count;
            ordinalOf[periods.Count] = n;
            if (p.No > 0)
                byNo.TryAdd(p.No, periods.Count);
            periods.Add(new RoutinePeriodDraft { Period = PeriodName(n), StartTime = Clock(p.Start), EndTime = Clock(p.End), Duration = mins + " min" });
            slots.Add(new AgentRoutineSlot { No = n, Start = Clock(p.Start), End = Clock(p.End) });
        }
        int? PeriodIndex(int no) => no <= 0 ? null : byNo.TryGetValue(no, out var a) ? a : byOrdinal.TryGetValue(no, out var b) ? b : null;

        // ---- cells: every cell is kept; unmatched ones become red items (never silently dropped)
        var warnings = new List<string>();
        var defClass = Clean(PText(args["class"]));
        var defSection = Clean(PText(args["section"]));
        var defShift = Clean(PText(args["shift"]));
        var pinnedClass = FirstInt(args, "class_id");
        var sort = allowed.ToDictionary(c => c.ClassID, c => c.SortOrder);
        var noSection = new HashSet<string>();

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        var subjectCache = new Dictionary<int, List<ExamOptionDto>>();
        async Task<List<ExamOptionDto>> SubjectsOf(int classId)
        {
            if (!subjectCache.TryGetValue(classId, out var list))
            {
                list = (await RoutineSubjectsAsync(con, classId, 0, ct)).Select(x => new ExamOptionDto { Id = x.Id, Name = x.Name }).ToList();
                subjectCache[classId] = list;
            }
            return list;
        }
        var teacherMap = await RoutineTeachersAsync(con, s, allowed.Select(c => c.ClassID).Take(500).ToList(), ct);

        var cells = GetObjects(args, "cells", MaxPhotoCells + 1);
        if (cells.Count == 0)
            return Fail("ছবিতে রুটিনের কোনো ঘর (বিষয়) পড়া যায়নি। পুরো রুটিনটি সোজা করে, পরিষ্কার আলোতে আবার ছবি তুলুন।");
        if (cells.Count > MaxPhotoCells)
            return Fail(TooManyCells(MaxPhotoCells));
        var items = new List<ClassPhotoItem>();
        foreach (var c in cells)
        {
            // cells written back by this code / the editor carry ids (no top-level defaults for those)
            var normalized = c.ContainsKey("section_id");
            var subjectText = Clean(PText(c["subject"]));
            var breakWord = Regex.IsMatch(subjectText, @"^(tiffin|break|recess|টিফিন|বিরতি|ছুটি|-+|—|x)$", RegexOptions.IgnoreCase);
            if (!normalized && (subjectText.Length == 0 || breakWord))
                continue; // an empty box / break column of the printed sheet
            var ownClass = Clean(PText(c["class"]));
            var v = new AgentRoutineItem
            {
                Day = PText(c["day"]),
                Period = FirstInt(c, "period"),
                ClassText = ownClass.Length > 0 ? ownClass : defClass,
                SectionText = Clean(PText(c["section"])),
                ShiftText = c.ContainsKey("shift") ? Clean(PText(c["shift"])) : defShift,
                SubjectText = subjectText,
                TeacherText = Clean(PText(c["teacher"])),
                Low = PFlag(c["low"])
            };
            if (!normalized && v.SectionText.Length == 0 && ownClass.Length == 0)
                v.SectionText = defSection;
            var it = new ClassPhotoItem { View = v };
            items.Add(it);
            var errors = new List<string>();

            if (DayCode(v.Day) is { } day)
                v.Day = day;
            else
                errors.Add("বার পড়া যায়নি");
            if (PeriodIndex(v.Period) is { } pi)
            {
                it.Pi = pi;
                v.Period = ordinalOf[pi];
            }
            else
            {
                errors.Add("পিরিয়ড মেলেনি");
            }

            ExamOptionDto? cls = null;
            var classId = FirstInt(c, "class_id");
            if (classId > 0)
                cls = classOptions.FirstOrDefault(x => x.Id == classId);
            cls ??= NameMatch.Find(v.ClassText, classOptions, digitsMustAgree: true);
            if (cls is null && ownClass.Length == 0 && pinnedClass > 0)
                cls = classOptions.FirstOrDefault(x => x.Id == pinnedClass);
            if (cls is null && v.ClassText.Length == 0 && classOptions.Count == 1)
                cls = classOptions[0];
            if (cls is null)
            {
                errors.Add(v.ClassText.Length == 0 ? "শ্রেণি লেখা নেই" : "শ্রেণি মেলেনি");
                v.Error = string.Join("; ", errors);
                continue;
            }
            v.ClassId = cls.Id;
            v.ClassText = cls.Name;
            it.Sort = sort.GetValueOrDefault(cls.Id);
            var parts = structure.AssignedParts(cls.Id);
            var sectionOptions = parts.Sections.Select(x => new ExamOptionDto { Id = x.ServerId, Name = x.Name }).ToList();
            var sectionId = FirstInt(c, "section_id");
            var section = sectionId > 0 ? sectionOptions.FirstOrDefault(x => x.Id == sectionId) : null;
            if (section is null && v.SectionText.Length > 0)
            {
                section = NameMatch.Find(v.SectionText, sectionOptions);
                if (section is null)
                    errors.Add("শাখা মেলেনি");
            }
            v.SectionId = section?.Id ?? 0;
            if (section is not null)
                v.SectionText = section.Name;
            else if (v.SectionText.Length == 0 && parts.Sections.Count > 0)
                noSection.Add(cls.Name);
            var shiftOptions = parts.Shifts.Select(x => new ExamOptionDto { Id = x.ServerId, Name = x.Name }).ToList();
            var shiftId = FirstInt(c, "shift_id");
            var shift = shiftId > 0 ? shiftOptions.FirstOrDefault(x => x.Id == shiftId) : null;
            if (shift is null && v.ShiftText.Length > 0)
                shift = NameMatch.Find(v.ShiftText, shiftOptions);
            v.ShiftId = shift?.Id ?? 0;
            if (shift is not null)
                v.ShiftText = shift.Name;
            else if (v.ShiftText.Length > 0)
                v.Note = "শিফট মেলেনি — শিফট ছাড়া ধরা হয়েছে";
            it.Label = string.Join(" ", new[] { cls.Name, section?.Name, shift?.Name }.Where(x => !string.IsNullOrWhiteSpace(x)));

            var subjects = await SubjectsOf(cls.Id);
            ExamOptionDto? subject = null;
            var subjectId = FirstInt(c, "subject_id");
            if (subjectId > 0)
                subject = subjects.FirstOrDefault(x => x.Id == subjectId);
            subject ??= subjectText.Length > 0 && !breakWord ? NameMatch.Find(subjectText, subjects, digitsMustAgree: true) : null;
            if (subject is null)
            {
                errors.Add(subjectText.Length == 0 ? "বিষয় লেখা নেই" : "এই শ্রেণির বিষয়ের তালিকায় মেলেনি");
            }
            else
            {
                v.SubjectId = subject.Id;
                v.SubjectText = subject.Name;
                it.SubjectName = subject.Name;
                // teacher: only one of the teachers assigned to this class + subject (TecherSubject), like the Assign page
                var candidates = (teacherMap.GetValueOrDefault((cls.Id, subject.Id)) ?? []).Select(x => new ExamOptionDto { Id = x.Id, Name = x.Name }).ToList();
                var teacherId = FirstInt(c, "teacher_id");
                var teacher = teacherId > 0 ? candidates.FirstOrDefault(x => x.Id == teacherId) : null;
                if (teacher is null && v.TeacherText.Length > 0)
                {
                    teacher = NameMatch.Find(v.TeacherText, candidates);
                    if (teacher is null)
                        v.Note = (v.Note.Length > 0 ? v.Note + "; " : "") + "শিক্ষক মেলেনি (এই বিষয়ের নির্ধারিত শিক্ষকদের মধ্যে নেই) — শিক্ষক ছাড়া সংরক্ষণ হবে";
                }
                if (teacher is not null)
                {
                    v.TeacherId = teacher.Id;
                    v.TeacherText = teacher.Name;
                    it.TeacherName = teacher.Name;
                }
            }
            if (errors.Count > 0)
                v.Error = string.Join("; ", errors);
        }
        if (items.Count == 0)
            return Fail("ছবিতে রুটিনের কোনো ঘর (বিষয়) পড়া যায়নি। পুরো রুটিনটি সোজা করে, পরিষ্কার আলোতে আবার ছবি তুলুন।");

        // ---- clashes (checked again after every edit; the Assign page refuses the same):
        // one subject per class/section box, a teacher in one class at a time, and not in another saved routine
        var duplicates = 0;
        var twins = new HashSet<ClassPhotoItem>();
        var boxes = new Dictionary<(int, int, int, string, int), ClassPhotoItem>();
        var teacherAt = new Dictionary<(int, string, int), ClassPhotoItem>();
        var busy = await TeacherBusyAsync(con, s, ct);
        foreach (var it in items.Where(x => x.Ok).OrderBy(x => x.Sort).ThenBy(x => x.Label)
                     .ThenBy(x => DayOrder(x.View.Day)).ThenBy(x => x.Pi))
        {
            var v = it.View;
            var box = (v.ClassId, v.SectionId, v.ShiftId, v.Day, it.Pi);
            if (boxes.TryGetValue(box, out var first))
            {
                if (first.View.SubjectId == v.SubjectId && (v.TeacherId == 0 || v.TeacherId == first.View.TeacherId))
                {
                    first.View.Low &= v.Low;
                    twins.Add(it);
                    duplicates++;
                }
                else
                {
                    v.Error = $"একই ঘরে আরেকটি বিষয় আছে ({first.SubjectName})";
                }
                continue;
            }
            if (v.TeacherId > 0)
            {
                if (teacherAt.TryGetValue((v.TeacherId, v.Day, it.Pi), out var other))
                {
                    v.Error = $"শিক্ষক {it.TeacherName} একই সময়ে {other.Label}-এ ক্লাস নিচ্ছেন — অন্য শিক্ষক বাছুন বা শিক্ষক মুছে দিন";
                    continue;
                }
                var (ps, pe) = (ParseClock(periods[it.Pi].StartTime)!.Value, ParseClock(periods[it.Pi].EndTime)!.Value);
                if (busy.Any(b => b.Teacher == v.TeacherId && (DayCode(b.Day) ?? b.Day) == v.Day && b.Start < pe && ps < b.End))
                {
                    v.Error = $"শিক্ষক {it.TeacherName} এই সময়ে অন্য (সংরক্ষিত) রুটিনে ক্লাস নিচ্ছেন — অন্য শিক্ষক বাছুন বা শিক্ষক মুছে দিন";
                    v.Outside = true;
                    continue;
                }
                teacherAt[(v.TeacherId, v.Day, it.Pi)] = it;
            }
            boxes[box] = it;
        }
        items.RemoveAll(twins.Contains);

        var ok = items.Where(x => x.Ok).ToList();
        var targets = ok.GroupBy(x => (x.View.ClassId, x.View.SectionId, x.View.ShiftId))
            .Select(g => (Key: g.Key, Label: g.First().Label, Sort: g.First().Sort, Cells: g.ToDictionary(x => (x.View.Day, x.Pi))))
            .OrderBy(t => t.Sort).ThenBy(t => t.Label).ToList();
        if (targets.Count > MaxPhotoTargets)
            return Fail($"ছবিতে {targets.Count}টি শ্রেণি/শাখা পাওয়া গেছে; একটি রুটিনে সর্বোচ্চ {MaxPhotoTargets}টি। শ্রেণি অনুযায়ী ভাগ করে আলাদা ছবিতে পাঠান।");

        var days = RoutineWeekDays.Where(d => ok.Any(x => x.View.Day == d)).ToList();
        var name = Clean(GetString(args, "name"));
        if (name.Length == 0)
            name = Clean(PText(args["title"]));
        if (name.Length == 0)
            name = (targets.Count == 1 ? targets[0].Label + " " : "") + "ক্লাস রুটিন (ছবি)";
        var taken = (await _routines.GetNamesAsync(s, false, ct)).Select(x => x.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        name = UniqueName(name, taken, MaxRoutineNameLength);

        var teachingIdx = Enumerable.Range(0, periods.Count).Where(i => !periods[i].OffTime).ToList();
        var payload = new RoutinePayload { Name = name, Days = days, Periods = periods };
        var red = items.Where(x => !x.Ok).ToList();
        var card = new AgentConfirmCard
        {
            ToolName = AgentToolNames.DraftClassRoutine,
            Kind = AgentToolNames.KindOf(AgentToolNames.DraftClassRoutine),
            Title = name,
            ClassNames = targets.Select(t => t.Label).ToList(),
            ClassIds = targets.Select(t => t.Key.ClassId).Distinct().ToList(),
            Text = ok.Count > 0
                ? $"ছবি থেকে: {targets.Count}টি শ্রেণি/শাখা, {days.Count} দিন ({string.Join(", ", days.Select(DayBn))}), দিনে {teachingIdx.Count}টি পিরিয়ড, {periods[0].StartTime} – {periods[^1].EndTime}; মোট {ok.Count}টি ঘর" + (red.Count > 0 ? $", লাল {red.Count}টি।" : "।")
                : $"ছবি থেকে {items.Count}টি ঘর পড়া হয়েছে, কিন্তু এখনো কোনোটি সংরক্ষণযোগ্য নয় (সব লাল)।"
        };
        var summary = new StringBuilder();
        summary.Append("পিরিয়ড: ").AppendLine(string.Join(", ", slots.Select(x => (x.Break ? "বিরতি" : x.No.ToString(CultureInfo.InvariantCulture)) + "=" + x.Start + "-" + x.End)));
        var lowCells = 0;
        foreach (var t in targets)
        {
            var tp = new RoutineTargetPayload { ClassID = t.Key.ClassId, SectionID = t.Key.SectionId, ShiftID = t.Key.ShiftId, Label = t.Label };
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
                    var has = t.Cells.TryGetValue((d, pi), out var x);
                    tp.Cells.Add(new RoutineCellPayload { Day = d, Period = pi, SubjectID = has ? x!.View.SubjectId : 0, TeacherID = has ? x!.View.TeacherId : 0 });
                    row.Cells.Add(has ? x!.SubjectName + (x.View.TeacherId > 0 ? "\n" + x.TeacherName : "") : "");
                    row.Flags.Add(has && (x!.View.Low || x.View.Note.Length > 0));
                    if (has && x!.View.Low)
                        lowCells++;
                    line.Add($"{ordinalOf[pi]}:{(has ? x!.SubjectName + (x.View.TeacherId > 0 ? "/" + x.TeacherName : "") : "-")}");
                }
                grid.Rows.Add(row);
                summary.Append(d).Append(' ').Append(string.Join(",", line)).Append("; ");
            }
            summary.AppendLine();
            card.Grids.Add(grid);
            payload.Targets.Add(tp);
        }
        payload.NotSaved = red.Select(x => $"{x.View.Day} {x.View.Period} {x.View.ClassText} {x.View.SectionText}/{x.View.SubjectText}".Trim()).ToList();
        var bad = new List<List<string>>();
        var badMore = 0;
        foreach (var it in red)
            AddBad(bad, ref badMore, string.Join(" ", new[] { it.View.ClassText, it.View.SectionText }.Where(x => x.Length > 0)), it.View.SubjectText,
                $"{(DayCode(it.View.Day) is { } dc ? DayBn(dc) : it.View.Day)} {(it.View.Period > 0 ? it.View.Period.ToString(CultureInfo.InvariantCulture) : "")}: {it.View.Error}".Trim());
        if (bad.Count > 0)
            card.Grids.Add(BadGrid(bad, badMore, "শ্রেণি", "বিষয়"));
        if (red.Count > 0)
        {
            summary.AppendLine($"লাল (সংরক্ষণ হবে না, {red.Count}টি):");
            foreach (var it in red.Take(60))
                summary.AppendLine($"- {it.View.Day} {it.View.Period} {it.View.ClassText} {it.View.SectionText} / {it.View.SubjectText} / {it.View.TeacherText}: {it.View.Error}");
        }

        if (red.Count > 0)
            warnings.Add($"{red.Count}টি ঘর লাল — ঠিক না করলে সংরক্ষণ হবে না। 'সম্পাদনা' চেপে ঘরেই ঠিক করুন, অথবা চ্যাটে লিখুন (যেমন \"বৃহস্পতিবার ৩য় পিরিয়ড গণিত করো\")।");
        if (ok.Count == 0)
            warnings.Insert(0, "এখনো সংরক্ষণযোগ্য কোনো ঘর নেই — লাল ঘরগুলোর শ্রেণি/বিষয় বেছে দিন।");
        if (lowCells > 0)
            warnings.Add($"{lowCells}টি ঘর অনিশ্চিত (হলুদ) — ছবির সাথে মিলিয়ে নিন।");
        var teacherMiss = ok.Where(x => x.View.Note.Contains("শিক্ষক মেলেনি")).Select(x => $"{x.Label} {x.SubjectName} ({x.View.TeacherText})").Distinct().ToList();
        if (teacherMiss.Count > 0)
            warnings.Add($"শিক্ষক মেলেনি (Subject-এ নির্ধারিত শিক্ষকদের মধ্যে নেই) — শিক্ষক ছাড়া রাখা হবে: {string.Join("; ", teacherMiss.Take(5))}{(teacherMiss.Count > 5 ? " …" : "")}।");
        if (noSection.Count > 0)
            warnings.Add($"শাখা লেখা নেই, পুরো শ্রেণির জন্য ধরা হয়েছে: {string.Join(", ", noSection.Take(5))}।");
        if (duplicates > 0)
            warnings.Add($"{duplicates}টি ঘর দুবার পড়া হয়েছিল (হুবহু এক) — একবার রাখা হয়েছে।");
        card.Summary = summary.Length > 9000 ? summary.ToString(0, 9000) + "…" : summary.ToString();
        card.Warnings.AddRange(warnings.Take(20));

        // ---- inline editor: every item + the school's own lists (subjects, sections, shifts, Teacher-Subject teachers)
        var editor = new AgentRoutineEditor
        {
            Kind = "class",
            Name = name,
            BaseArgsJson = BaseArgs(args, name),
            Classes = classOptions.Select(c => new AgentOption { Id = c.Id, Name = c.Name }).ToList(),
            Periods = slots,
            Days = RoutineWeekDays.Select(d => new AgentOptionText { Code = d, Name = DayBn(d) }).ToList(),
            Items = items.OrderBy(x => x.View.ClassId == 0 ? int.MaxValue : x.Sort).ThenBy(x => x.Label)
                .ThenBy(x => DayOrder(x.View.Day)).ThenBy(x => x.View.Period)
                .Select(x => x.View).ToList()
        };
        var optionClasses = allowed.Count <= MaxEditorClasses
            ? allowed.Select(c => c.ClassID).ToList()
            : items.Select(x => x.View.ClassId).Where(id => id > 0).Distinct().ToList();
        foreach (var id in optionClasses)
        {
            var subjects = await SubjectsOf(id);
            editor.Subjects.Add(new AgentOptionGroup { Key = id, Options = subjects.Select(x => new AgentOption { Id = x.Id, Name = x.Name }).ToList() });
            var parts = structure.AssignedParts(id);
            if (parts.Sections.Count > 0)
                editor.Sections.Add(new AgentOptionGroup { Key = id, Options = parts.Sections.Select(x => new AgentOption { Id = x.ServerId, Name = x.Name }).ToList() });
            if (parts.Shifts.Count > 0)
                editor.Shifts.Add(new AgentOptionGroup { Key = id, Options = parts.Shifts.Select(x => new AgentOption { Id = x.ServerId, Name = x.Name }).ToList() });
            foreach (var sub in subjects)
            {
                if (teacherMap.TryGetValue((id, sub.Id), out var list) && list.Count > 0)
                    editor.Teachers.Add(new AgentTeacherGroup { ClassId = id, SubjectId = sub.Id, Options = list.Select(x => new AgentOption { Id = x.Id, Name = x.Name }).ToList() });
            }
        }
        card.RoutineEdit = editor;

        return new DraftOutcome
        {
            Ok = true,
            PayloadJson = JsonSerializer.Serialize(payload, AgentStore.Json),
            ArgsJson = AgentRoutineArgs.Build(editor),
            Card = card,
            TaskKey = AiTaskKeys.RoutinePhoto
        };
    }
}
