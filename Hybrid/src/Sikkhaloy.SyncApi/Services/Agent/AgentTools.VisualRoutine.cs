using System.Globalization;
using System.Text.Json;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>
/// Visual mode for routine cards: the app opens the real routine pages and fills them step by step through the pages'
/// own controls, asks "সাবমিট করবো?", then presses the pages' own save (same API as the buttons).
/// Exam routine: one page (/routine/exam): name, class columns (each loads its subjects), rows (date, time, subjects), save.
/// Class routine: two pages: /routine/create (name, days, periods; the first save = the Yes) and then /routine/assign once
/// per class / section (subjects + teachers per day, save). Credits are charged once on Yes; a failed first save refunds.
/// </summary>
public sealed partial class AgentTools
{
    private async Task<string?> ExamRoutinePlanAsync(SessionSnapshot s, string json, AgentPagePlan plan, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<ExamRoutinePayload>(json, AgentStore.Json) ?? new ExamRoutinePayload();
        var route = await FirstRouteAsync(s, ct, "/routine/exam", "/routine/exam-bn");
        if (route is null)
            return "পরীক্ষার রুটিন পেজের অনুমতি আপনার নেই।";
        if (p.Name.Length == 0 || p.Classes.Count == 0 || p.Rows.Count == 0)
            return "কার্ডে সংরক্ষণযোগ্য কোনো ঘর নেই (লাল ঘরগুলো আগে ঠিক করুন)।";
        if ((await ExamRoutineNamesAsync(s, ct)).Contains(p.Name.Trim()))
            return $"\"{p.Name}\" নামে পরীক্ষার রুটিন আগেই আছে (হয়তো আগেই সংরক্ষণ হয়েছে)।";
        plan.Route = route;
        plan.Steps.Add(new AgentPageStep { Op = "new", Field = "routine", Value = p.Name, Phase = "filter", Target = "er-name" });
        for (var c = 0; c < p.Classes.Count; c++)
        {
            plan.Steps.Add(new AgentPageStep
            {
                Op = "select", Field = "column", Id = p.Classes[c].ClassID, Value = c.ToString(CultureInfo.InvariantCulture),
                Phase = "classes", Target = $"er-col-{c}"
            });
        }
        for (var r = 0; r < p.Rows.Count; r++)
        {
            var row = p.Rows[r];
            plan.Steps.Add(new AgentPageStep
            {
                Op = "row", Field = "exam", Id = r, Value = row.Date, Value2 = row.Start, Value3 = row.End,
                Slots = row.Subjects.Select((id, c) => new AgentPageSlot { Index = c, Id = id }).Where(x => x.Id > 0).ToList(),
                Phase = "rows", Target = $"er-row-{r}"
            });
        }
        plan.Steps.Add(new AgentPageStep { Op = "submit", Field = "submit", Phase = "submit", Target = "er-save" });
        if (p.NotSaved.Count > 0)
            plan.AskNote = $"লাল {p.NotSaved.Count}টি ঘর সংরক্ষণ হবে না।";
        return null;
    }

    private async Task<string?> ClassRoutinePlanAsync(SessionSnapshot s, string json, AgentPagePlan plan, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<RoutinePayload>(json, AgentStore.Json) ?? new RoutinePayload();
        if (!await _guard.HasRouteAsync(s, AgentPermissionGuard.RouteRoutineCreate, ct) || !await _guard.HasRouteAsync(s, AgentPermissionGuard.RouteRoutineAssign, ct))
            return "Routine Create ও Routine Assign পেজের অনুমতি দরকার।";
        if (p.Name.Length == 0 || p.Days.Count == 0 || p.Periods.Count == 0 || p.Targets.Count == 0)
            return "কার্ডে সংরক্ষণযোগ্য কোনো ঘর নেই (লাল ঘরগুলো আগে ঠিক করুন)।";
        if (await RoutineNameExistsAsync(s, p.Name, ct))
            return $"\"{p.Name}\" নামে রুটিন আগেই আছে (হয়তো আগেই সংরক্ষণ হয়েছে)।";

        plan.Route = AgentPermissionGuard.RouteRoutineCreate;
        plan.Steps.Add(new AgentPageStep { Op = "new", Field = "routine", Value = p.Name, Phase = "filter", Target = "rc-name" });
        plan.Steps.Add(new AgentPageStep { Op = "days", Field = "days", Value = string.Join(",", p.Days), Phase = "filter", Target = "rc-days" });
        foreach (var period in p.Periods)
        {
            plan.Steps.Add(new AgentPageStep
            {
                Op = "period", Field = "period", Value = period.Period, Value2 = period.StartTime, Value3 = period.EndTime, Flag = period.OffTime,
                Phase = "periods", Target = "rc-periods"
            });
        }
        plan.Steps.Add(new AgentPageStep { Op = "submit", Field = "create", Phase = "submit", Target = "rc-save" });
        plan.Steps.Add(new AgentPageStep { Op = "page", Field = "page", Value = AgentPermissionGuard.RouteRoutineAssign, Phase = "page" });
        foreach (var t in p.Targets)
        {
            plan.Steps.Add(new AgentPageStep
            {
                Op = "select", Field = "target", Id = t.ClassID, Value = p.Name,
                Slots =
                [
                    new AgentPageSlot { Index = 0, Id = t.SectionID },
                    new AgentPageSlot { Index = 1, Id = t.GroupID },
                    new AgentPageSlot { Index = 2, Id = t.ShiftID }
                ],
                Phase = "targets", Target = "ra-class"
            });
            foreach (var day in p.Days)
            {
                var cells = t.Cells.Where(c => c.Day == day && c.SubjectID > 0 && c.Period >= 0 && c.Period < p.Periods.Count).ToList();
                if (cells.Count == 0)
                    continue;
                plan.Steps.Add(new AgentPageStep
                {
                    Op = "row", Field = "day", Value = day,
                    Slots = cells.Select(c => new AgentPageSlot { Index = c.Period, Text = p.Periods[c.Period].StartTime, Id = c.SubjectID, Id2 = c.TeacherID }).ToList(),
                    Phase = "cells", Target = $"ra-day-{day}"
                });
            }
            plan.Steps.Add(new AgentPageStep { Op = "submit", Field = "assign", Value = t.Label, Phase = "submit", Target = "ra-save" });
        }
        plan.AskNote = $"হ্যাঁ দিলে রুটিনের নাম, দিন ও পিরিয়ড সংরক্ষণ হবে; তারপর Routine Assign পেজে {p.Targets.Count}টি শ্রেণি/শাখায় একে একে বিষয়/শিক্ষক বসিয়ে নিজে থেকেই সংরক্ষণ করবো।"
                       + (p.NotSaved.Count > 0 ? $" লাল {p.NotSaved.Count}টি ঘর সংরক্ষণ হবে না।" : "");
        return null;
    }
}
