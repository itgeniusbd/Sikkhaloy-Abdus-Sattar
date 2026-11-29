namespace Sikkhaloy.SyncApi.Services.Face;

internal enum AbsentAction { Absent, Leave }

/// <summary>One row the auto-absent job has to write for a person: the schedule it belongs to and what kind of row.</summary>
internal sealed record AbsentPlan(ScheduleSlot Slot, AbsentAction Action);

/// <summary>
/// Which attendance rows the server must add for a person once the late-entry time of a schedule has passed, the same
/// outcome as the desktop attendance software (everybody of the schedule who has not been marked by the late time is Abs,
/// somebody on approved leave is Leave) but decided per schedule, so a person with a morning and an afternoon schedule is
/// judged separately for each. Pure logic over the loaded schedules and rows: unit-testable without a database.
///
/// A schedule is covered (nothing to add) when the person has a row for it, or a row without a schedule id (manual
/// attendance counts for the day, like in <see cref="FaceScheduleRules"/>), or when the person punched in another
/// schedule while this one was running (two overlapping schedules are one attendance, not an attendance plus an absence).
/// </summary>
/// <summary>The decision for one school: does the auto-absent job serve it, is it a mixed (desktop + face) school, and why.</summary>
internal readonly record struct AutoAbsentDecision(bool On, bool Mixed, string Reason);

internal static class FaceAutoAbsentRules
{
    /// <summary>
    /// The one place that turns the stored switch into a decision (used by the job and by the settings page, so they never disagree).
    /// <paramref name="flag"/>: Hybrid_Face_Setting.AutoAbsent (0 = off, 1 = on, null / no column = auto).
    /// Reasons: forced-off, forced-on, auto-tablet (no desktop / device activity), auto-desktop (activity seen), auto-config-off
    /// (FaceAutoAbsent:DefaultForFaceSchools = false), face-off (no kiosk, no phone punch, no gate device: the job does not run for the school).
    /// </summary>
    internal static AutoAbsentDecision Resolve(int? flag, bool desktopActivity, bool faceOn, AutoAbsentPolicy policy)
    {
        if (flag == 0)
            return new(false, false, "forced-off");
        if (!faceOn)
            return new(false, false, "face-off");
        if (flag == 1)
            return new(true, desktopActivity, "forced-on");
        if (!policy.DefaultForFaceSchools)
            return new(false, false, "auto-config-off");
        return desktopActivity ? new(false, false, "auto-desktop") : new(true, false, "auto-tablet");
    }

    internal static IReadOnlyList<AbsentPlan> Plan(
        IReadOnlyList<ScheduleSlot> slots, IReadOnlyList<ScheduleRecord> records, bool onLeave, TimeSpan now, TimeSpan grace)
    {
        var due = slots.Where(s => s.OnDay && now > s.Late + grace).OrderBy(s => s.Start).ThenBy(s => s.ScheduleId).ToList();
        if (due.Count == 0)
            return [];

        if (onLeave)
            // one Leave row for the day is enough, and none when the person already has any row (a manual mark wins)
            return records.Count == 0 ? [new AbsentPlan(due[0], AbsentAction.Leave)] : [];

        var plans = new List<AbsentPlan>();
        foreach (var slot in due)
        {
            var covered = records.Any(r => r.ScheduleId == slot.ScheduleId || r.ScheduleId is null or 0)
                || records.Any(r => !r.IsAbsent && !r.IsLeave && r.Entry is { } entry && entry >= slot.Start && entry < slot.End);
            if (!covered)
                plans.Add(new AbsentPlan(slot, AbsentAction.Absent));
        }
        return plans;
    }
}
