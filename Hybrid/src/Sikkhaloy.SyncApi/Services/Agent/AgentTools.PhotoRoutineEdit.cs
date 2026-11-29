using System.Globalization;
using System.Text.Json.Nodes;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Exam;
using Sikkhaloy.SyncApi.Services.Agent.Llm;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>Result of applying typed chat corrections to the stored arguments of an open photo-routine card.</summary>
public sealed class PhotoEditOutcome
{
    public string ArgsJson { get; set; } = "{}";
    public List<string> Done { get; set; } = [];
    public List<string> Missed { get; set; } = [];
    public int Changed { get; set; }
}

/// <summary>
/// edit_photo_routine: typed corrections ("বৃহস্পতিবার ৩য় পিরিয়ড গণিত করো") applied to the open photo-routine card's
/// stored arguments. No photo is read again; the card is re-validated by the same draft code (ids, clashes) and updated
/// in place (AgentService). Changes only touch the arguments; nothing is saved until the user confirms the card.
/// </summary>
public sealed partial class AgentTools
{
    internal static bool IsPhotoRoutineTool(string toolName) =>
        toolName is AgentToolNames.DraftClassRoutine or AgentToolNames.DraftExamRoutine;

    internal static bool IsPhotoArgs(string? argsJson)
    {
        if (string.IsNullOrWhiteSpace(argsJson))
            return false;
        try
        {
            return JsonNode.Parse(argsJson) is JsonObject o && IsPhotoSource(o);
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    private static LlmToolDef PhotoEditDefinition(string name) => Def(name,
        "ছবি থেকে বানানো (এখনো নিশ্চিত না করা) ক্লাস/পরীক্ষার রুটিন কার্ডে ঘর বদলায়, মুছে বা যোগ করে — ছবি আবার পড়ে না, " +
        "একই কার্ড আপডেট হয় এবং শ্রেণি/বিষয়/শিক্ষক ও সংঘাত আবার যাচাই হয়। যেমন 'বৃহস্পতিবার ৩য় পিরিয়ড গণিত করো', " +
        "'১৫/১১ সপ্তম শ্রেণির পরীক্ষা ইংরেজি ১ম পত্র', 'রবিবার ২য় পিরিয়ডের শিক্ষক রহিম', 'শনিবার ৫ম পিরিয়ড মুছে দাও'। " +
        "শ্রেণি একাধিক থাকলে কোন শ্রেণি/শাখা তা দেবে; না জানলে জিজ্ঞেস করবে। draft_* আবার ডাকবে না।",
        Obj(
            ("changes", ObjArr("এক বা একাধিক পরিবর্তন",
                ("op", Enum("set = ঘরের বিষয়/শিক্ষক/সময় বদলানো (ঘর না থাকলে যোগ), add = নতুন ঘর, delete = ঘর মুছে ফেলা", "set", "add", "delete")),
                ("class", Str("কোন শ্রেণির ঘর (যেমন 'সপ্তম')")),
                ("section", Str("কোন শাখা (ক্লাস রুটিন)")),
                ("day", Str("কোন বার (ক্লাস রুটিন), যেমন 'বৃহস্পতিবার'")),
                ("period", Int("কোন পিরিয়ড (১ = ১ম ক্লাস পিরিয়ড; বিরতি গণনা হয় না)")),
                ("date", Str("কোন তারিখ (পরীক্ষার রুটিন), যেমন '15/11' বা '2026-11-15'")),
                ("start", Str("কোন শুরুর সময় (পরীক্ষার রুটিন), যেমন '10:00 AM'")),
                ("old_subject", Str("বর্তমান বিষয় দিয়ে ঘর চেনাতে (যেমন 'গণিতের বদলে ইংরেজি' হলে 'গণিত')")),
                ("subject", Str("নতুন বিষয়")),
                ("teacher", Str("নতুন শিক্ষক (ক্লাস রুটিন)")),
                ("no_teacher", new JsonObject { ["type"] = "boolean", ["description"] = "true = শিক্ষক মুছে দাও" }),
                ("end", Str("নতুন শেষের সময় (পরীক্ষার রুটিন)")),
                ("to_class", Str("ঘরটি অন্য শ্রেণিতে সরাতে")),
                ("to_day", Str("ঘরটি অন্য বারে সরাতে")),
                ("to_period", Int("ঘরটি অন্য পিরিয়ডে সরাতে")),
                ("to_date", Str("পরীক্ষাটি অন্য তারিখে সরাতে")),
                ("to_start", Str("পরীক্ষাটি অন্য শুরুর সময়ে সরাতে")))),
            ("name", Str("রুটিনের নতুন নাম (ঐচ্ছিক)")),
            ("clear_low", new JsonObject { ["type"] = "boolean", ["description"] = "true = সব হলুদ (অনিশ্চিত) চিহ্ন তুলে দাও (ব্যবহারকারী মিলিয়ে দেখেছেন বললে)" })),
        "changes");

    internal async Task<PhotoEditOutcome> ApplyPhotoRoutineChangesAsync(SessionSnapshot s, string toolName, string storedArgsJson, JsonObject edit, CancellationToken ct)
    {
        var args = JsonNode.Parse(string.IsNullOrWhiteSpace(storedArgsJson) ? "{}" : storedArgsJson) as JsonObject ?? new JsonObject();
        var exam = toolName == AgentToolNames.DraftExamRoutine;
        var listName = exam ? "entries" : "cells";
        if (args[listName] is not JsonArray list)
            args[listName] = list = new JsonArray();
        var outcome = new PhotoEditOutcome();
        var yearHint = YearHint(args);

        var allowed = (await AllowedClassesAsync(s, ct)).Where(c => c.ClassID > 0).GroupBy(c => c.ClassID).Select(g => g.First()).ToList();
        var classOptions = allowed.Select(c => new ExamOptionDto { Id = c.ClassID, Name = c.Name }).ToList();
        var structure = exam ? null : await _structure.GetAsync(s, ct);

        var newName = Clean(GetString(edit, "name"));
        if (newName.Length > 0)
        {
            args["name"] = newName;
            outcome.Done.Add($"নাম: {newName}");
            outcome.Changed++;
        }
        if (PFlag(edit["clear_low"]))
        {
            foreach (var o in list.OfType<JsonObject>())
                o.Remove("low");
            outcome.Done.Add("সব হলুদ চিহ্ন তুলে দেওয়া হয়েছে");
            outcome.Changed++;
        }

        foreach (var ch in GetObjects(edit, "changes", 200))
        {
            var op = GetString(ch, "op").Trim().ToLowerInvariant();
            if (op is not ("set" or "add" or "delete"))
                op = "set";
            var classText = Clean(PText(ch["class"]));
            var sectionText = Clean(PText(ch["section"]));
            var dayText = PText(ch["day"]);
            var period = FirstInt(ch, "period");
            var dateText = PText(ch["date"]);
            var startText = PText(ch["start"]);
            var oldSubject = Clean(PText(ch["old_subject"]));
            var subject = Clean(PText(ch["subject"]));
            var teacher = Clean(PText(ch["teacher"]));
            var what = string.Join(" ", new[] { classText, sectionText, dayText, period > 0 ? period + " পিরিয়ড" : "", dateText, startText, oldSubject }.Where(x => x.Length > 0));
            if (what.Length == 0)
                what = "?";

            int? classId = null;
            if (classText.Length > 0)
            {
                var cls = NameMatch.Find(classText, classOptions, digitsMustAgree: true);
                if (cls is null)
                {
                    outcome.Missed.Add($"{what}: শ্রেণি '{classText}' মেলেনি");
                    continue;
                }
                classId = cls.Id;
            }
            int? sectionId = null;
            if (!exam && sectionText.Length > 0 && classId is { } cid)
            {
                var sec = NameMatch.Find(sectionText, structure!.AssignedParts(cid).Sections.Select(x => new ExamOptionDto { Id = x.ServerId, Name = x.Name }).ToList());
                if (sec is null)
                {
                    outcome.Missed.Add($"{what}: শাখা '{sectionText}' মেলেনি");
                    continue;
                }
                sectionId = sec.Id;
            }
            var day = dayText.Length > 0 ? DayCode(dayText) : null;
            if (dayText.Length > 0 && day is null)
            {
                outcome.Missed.Add($"{what}: বার বোঝা যায়নি");
                continue;
            }
            var date = dateText.Length > 0 ? ParsePhotoDate(dateText, yearHint) : null;
            if (dateText.Length > 0 && date is null)
            {
                outcome.Missed.Add($"{what}: তারিখ বোঝা যায়নি");
                continue;
            }
            var start = startText.Length > 0 ? ParseClock(startText) : null;

            bool Matches(JsonObject o)
            {
                if (classId is { } c && FirstInt(o, "class_id") != c
                    && NameMatch.Find(PText(o["class"]), classOptions.Where(x => x.Id == c).ToList(), digitsMustAgree: true) is null)
                    return false;
                if (sectionId is { } sid && FirstInt(o, "section_id") != sid)
                    return false;
                if (sectionId is null && sectionText.Length > 0
                    && NameMatch.Find(sectionText, [new ExamOptionDto { Id = 1, Name = PText(o["section"]) }]) is null)
                    return false;
                if (day is not null && (DayCode(PText(o["day"])) ?? "") != day)
                    return false;
                if (period > 0 && FirstInt(o, "period") != period)
                    return false;
                if (date is { } d && ParsePhotoDate(PText(o["date"]), yearHint) != d)
                    return false;
                if (start is { } st && ParseClock(PText(o["start"])) != st)
                    return false;
                if (oldSubject.Length > 0 && NameMatch.Find(oldSubject, [new ExamOptionDto { Id = 1, Name = PText(o["subject"]) }]) is null)
                    return false;
                return true;
            }

            var positional = day is not null || period > 0 || date is not null || start is not null || oldSubject.Length > 0;
            var matches = op == "add" ? new List<JsonObject>() : list.OfType<JsonObject>().Where(Matches).ToList();
            if (op != "add" && !positional)
            {
                outcome.Missed.Add($"{what}: কোন ঘর তা বোঝা যায়নি (বার/পিরিয়ড বা তারিখ/সময় দিন)");
                continue;
            }
            if (op != "add" && classId is null && matches.Count > 1)
            {
                var targets = matches.Select(o => (PText(o["class"]) + " " + PText(o["section"])).Trim()).Distinct().ToList();
                if (targets.Count > 1)
                {
                    outcome.Missed.Add($"{what}: একাধিক শ্রেণিতে মেলে ({string.Join(", ", targets.Take(6))}) — কোন শ্রেণি/শাখা বলুন");
                    continue;
                }
            }

            if (op == "delete")
            {
                if (matches.Count == 0)
                {
                    outcome.Missed.Add($"{what}: এমন ঘর পাওয়া যায়নি");
                    continue;
                }
                foreach (var o in matches)
                    list.Remove(o);
                outcome.Done.Add($"{what}: {matches.Count}টি ঘর মুছে ফেলা হয়েছে");
                outcome.Changed += matches.Count;
                continue;
            }

            if (matches.Count == 0)
            {
                // set on an empty box = add (e.g. "বৃহস্পতিবার ৩য় পিরিয়ড গণিত করো" where the photo had nothing)
                var added = NewPhotoItem(exam, list, ch, classId, classOptions, sectionId, day, period, date, start, subject, teacher, out var why);
                if (added is null)
                {
                    outcome.Missed.Add($"{what}: {why}");
                    continue;
                }
                list.Add(added);
                outcome.Done.Add($"{what}: নতুন ঘর যোগ হয়েছে ({subject})");
                outcome.Changed++;
                continue;
            }

            var changedHere = false;
            foreach (var o in matches)
            {
                if (subject.Length > 0)
                {
                    o["subject"] = subject;
                    o.Remove("subject_id");
                    // the teacher is matched again among the new subject's teachers (or kept as text → saved without)
                    o.Remove("teacher_id");
                    changedHere = true;
                }
                if (!exam && teacher.Length > 0)
                {
                    o["teacher"] = teacher;
                    o.Remove("teacher_id");
                    changedHere = true;
                }
                if (!exam && PFlag(ch["no_teacher"]))
                {
                    o["teacher"] = "";
                    o.Remove("teacher_id");
                    changedHere = true;
                }
                var toClass = Clean(PText(ch["to_class"]));
                if (toClass.Length > 0)
                {
                    o["class"] = toClass;
                    o.Remove("class_id");
                    o.Remove("subject_id");
                    o.Remove("teacher_id");
                    if (!exam)
                    {
                        o["section"] = "";
                        o["section_id"] = 0;
                        o["shift_id"] = 0;
                    }
                    changedHere = true;
                }
                if (exam)
                {
                    var end = PText(ch["end"]);
                    var toDate = PText(ch["to_date"]);
                    var toStart = PText(ch["to_start"]);
                    if (toDate.Length > 0)
                    {
                        o["date"] = ParsePhotoDate(toDate, yearHint)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? toDate;
                        o.Remove("day");
                        changedHere = true;
                    }
                    if (toStart.Length > 0 && ParseClock(toStart) is { } ns)
                    {
                        var os = ParseClock(PText(o["start"]));
                        var oe = ParseClock(PText(o["end"]));
                        o["start"] = Clock(ns);
                        if (end.Length == 0 && os is { } a && oe is { } b && b > a && ns + (b - a) < TimeSpan.FromHours(24))
                            o["end"] = Clock(ns + (b - a));
                        changedHere = true;
                    }
                    if (end.Length > 0 && ParseClock(end) is { } ne)
                    {
                        o["end"] = Clock(ne);
                        o.Remove("end_guess");
                        changedHere = true;
                    }
                }
                else
                {
                    var toDay = PText(ch["to_day"]);
                    var toPeriod = FirstInt(ch, "to_period");
                    if (toDay.Length > 0 && DayCode(toDay) is { } nd)
                    {
                        o["day"] = nd;
                        changedHere = true;
                    }
                    if (toPeriod > 0)
                    {
                        o["period"] = toPeriod;
                        changedHere = true;
                    }
                }
                o.Remove("low");
            }
            if (!changedHere)
            {
                outcome.Missed.Add($"{what}: কী বদলাতে হবে তা বোঝা যায়নি");
                continue;
            }
            outcome.Done.Add($"{what}: {matches.Count}টি ঘর বদলানো হয়েছে");
            outcome.Changed += matches.Count;
        }

        if (list.Count > MaxPhotoCells)
            outcome.Missed.Add($"ঘরের সংখ্যা সর্বোচ্চ {MaxPhotoCells}টি ছাড়িয়ে যাচ্ছে।");
        outcome.ArgsJson = args.ToJsonString();
        return outcome;
    }

    private static JsonObject? NewPhotoItem(bool exam, JsonArray list, JsonObject ch, int? classId, List<ExamOptionDto> classOptions,
        int? sectionId, string? day, int period, DateTime? date, TimeSpan? start, string subject, string teacher, out string why)
    {
        why = "";
        if (subject.Length == 0)
        {
            why = "নতুন ঘরের বিষয় দিন";
            return null;
        }
        var items = list.OfType<JsonObject>().ToList();
        // class: given, or the only class/section in the routine
        JsonObject? template = null;
        if (classId is null)
        {
            var targets = items.GroupBy(o => (FirstInt(o, "class_id"), FirstInt(o, "section_id"), FirstInt(o, "shift_id"))).Where(g => g.Key.Item1 > 0).ToList();
            if (targets.Count != 1)
            {
                why = "কোন শ্রেণি/শাখা তা বলুন";
                return null;
            }
            template = targets[0].First();
        }
        else
        {
            template = items.FirstOrDefault(o => FirstInt(o, "class_id") == classId && (sectionId is null || FirstInt(o, "section_id") == sectionId));
        }
        var className = classId is { } cid ? classOptions.First(c => c.Id == cid).Name : PText(template!["class"]);
        var classIdValue = classId ?? FirstInt(template!, "class_id");
        if (exam)
        {
            if (date is null || start is null)
            {
                why = "নতুন পরীক্ষার তারিখ ও শুরুর সময় দিন";
                return null;
            }
            var endText = PText(ch["end"]);
            var end = endText.Length > 0 ? ParseClock(endText) : null;
            if (end is null)
            {
                // same slot of another class on that day
                var twin = items.FirstOrDefault(o => PText(o["date"]) == date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) && ParseClock(PText(o["start"])) == start);
                end = twin is null ? null : ParseClock(PText(twin["end"]));
            }
            var o = new JsonObject
            {
                ["date"] = date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["start"] = Clock(start.Value),
                ["end"] = end is { } e ? Clock(e) : "",
                ["class"] = className,
                ["class_id"] = classIdValue,
                ["subject"] = subject
            };
            return o;
        }
        if (day is null || period <= 0)
        {
            why = "নতুন ঘরের বার ও পিরিয়ড দিন";
            return null;
        }
        return new JsonObject
        {
            ["day"] = day,
            ["period"] = period,
            ["class"] = className,
            ["class_id"] = classIdValue,
            ["section"] = template is not null && (sectionId is null || FirstInt(template, "section_id") == sectionId) ? PText(template["section"]) : "",
            ["section_id"] = sectionId ?? (template is not null ? FirstInt(template, "section_id") : 0),
            ["shift"] = template is not null ? PText(template["shift"]) : "",
            ["shift_id"] = template is not null ? FirstInt(template, "shift_id") : 0,
            ["subject"] = subject,
            ["teacher"] = teacher
        };
    }
}
