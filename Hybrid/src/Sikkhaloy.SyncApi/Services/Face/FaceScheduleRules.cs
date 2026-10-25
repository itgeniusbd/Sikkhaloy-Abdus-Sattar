namespace Sikkhaloy.SyncApi.Services.Face;

/// <summary>One schedule of the person for the punch date (Attendance_Schedule_Day of an assigned Attendance_Schedule).</summary>
internal sealed record ScheduleSlot(int ScheduleId, TimeSpan Start, TimeSpan Late, TimeSpan End, bool OnDay);

/// <summary>An existing attendance row of the person for the punch date (any source: device, manual, leave, absent fill).</summary>
internal sealed record ScheduleRecord(int Id, int? ScheduleId, string? Status, TimeSpan? Entry, TimeSpan? Exit, string? Reason)
{
    public bool IsAbsent => string.Equals(Status, "Abs", StringComparison.OrdinalIgnoreCase);
    public bool IsLeave => string.Equals(Status, "Leave", StringComparison.OrdinalIgnoreCase);
}

internal enum ScheduleAction { Entry, Exit, Duplicate, Reject }

/// <summary>What one punch does: which schedule, which existing row, and why a rejected punch was rejected.</summary>
internal sealed record ScheduleDecision(ScheduleAction Action, ScheduleSlot? Slot, ScheduleRecord? Record, string? Reason);

/// <summary>
/// Picks the schedule a face / GPS punch belongs to when a person has several schedules on one day (the device flow keeps one
/// Employee_Attendance_Record / Attendance_Record row per person, date and Attendance_ScheduleID, so a punch must land on the
/// right schedule). Pure logic over the loaded schedules and rows, so it is unit-testable without a database.
///
/// Order of the decision for a punch at time <c>at</c>:
///  1. the schedule whose window [Start, End) contains <c>at</c> (several: the one without an entry yet, then the latest start);
///  2. between / after schedules: the exit of the schedule that ended last and still has an entry without an exit;
///  3. before a schedule: the early entry (Pre) of the nearest upcoming schedule (Duplicate if it has its row, or if the\n///     person left an earlier schedule less than 30 minutes ago);
///  4. after the last schedule: Duplicate when it already has its row, otherwise SessionOver (no entry after the end time).
/// A row with no schedule id (manual attendance) counts as the row of whichever schedule the punch falls on.
/// </summary>
internal static class FaceScheduleRules
{
    /// <summary>A punch this soon after an exit is the same person tapping again, not the early entry of the next schedule.</summary>
    private static readonly TimeSpan RepunchWindow = TimeSpan.FromMinutes(30);

    /// <summary>Pre until the start time, Late until the late-entry time, Late Abs after it (same rule as the device flow).</summary>
    internal static string StatusFor(TimeSpan at, ScheduleSlot slot) =>
        at <= slot.Start ? "Pre" : at <= slot.Late ? "Late" : "Late Abs";

    internal static ScheduleDecision Decide(IReadOnlyList<ScheduleSlot> slots, IReadOnlyList<ScheduleRecord> records, TimeSpan at)
    {
        if (slots.Count == 0)
            return new ScheduleDecision(ScheduleAction.Reject, null, null, "NoSchedule");
        var on = slots.Where(s => s.OnDay).OrderBy(s => s.Start).ThenBy(s => s.End).ThenBy(s => s.ScheduleId).ToList();
        if (on.Count == 0)
            return new ScheduleDecision(ScheduleAction.Reject, null, null, "OffDay");

        ScheduleRecord? RowOf(ScheduleSlot s) =>
            records.FirstOrDefault(r => r.ScheduleId == s.ScheduleId) ?? records.FirstOrDefault(r => r.ScheduleId is null or 0);

        // 1. the schedule that is running now
        var running = on.Where(s => at >= s.Start && at < s.End)
            .Select(s => (Slot: s, Row: RowOf(s)))
            .OrderBy(x => x.Row is null || x.Row.IsAbsent ? 0 : 1)
            .ThenByDescending(x => x.Slot.Start)
            .ToList();
        if (running.Count > 0)
            return EntryFor(running[0].Slot, running[0].Row);

        // 2. a schedule that ended and still has an open entry: this punch is its exit
        var open = on.Where(s => at >= s.End)
            .Select(s => (Slot: s, Row: RowOf(s)))
            .Where(x => x.Row is { IsAbsent: false, IsLeave: false, Entry: not null, Exit: null })
            .OrderByDescending(x => x.Slot.End)
            .ToList();
        if (open.Count > 0)
            return new ScheduleDecision(ScheduleAction.Exit, open[0].Slot, open[0].Row, null);

        // 3. between schedules / before the first: a second punch just after an exit is a Duplicate of that row (double tap at
        //    the gate), otherwise this is the early entry (Pre) of the nearest upcoming schedule
        var upcoming = on.Where(s => s.Start > at).ToList();
        if (upcoming.Count > 0)
        {
            var justLeft = on.Where(s => s.End <= at)
                .Select(s => (Slot: s, Row: RowOf(s)))
                .Where(x => x.Row is { Exit: not null } && at - x.Row.Exit.Value < RepunchWindow)
                .OrderByDescending(x => x.Row!.Exit)
                .ToList();
            if (justLeft.Count > 0)
                return new ScheduleDecision(ScheduleAction.Duplicate, justLeft[0].Slot, justLeft[0].Row, null);
            return EntryFor(upcoming[0], RowOf(upcoming[0]));
        }

        // 4. after the last schedule
        var last = on.OrderBy(s => s.End).ThenBy(s => s.Start).Last();
        var lastRow = RowOf(last);
        if (lastRow is { IsLeave: true })
            return new ScheduleDecision(ScheduleAction.Reject, last, lastRow, "OnLeave");
        if (lastRow is { IsAbsent: false })
            return new ScheduleDecision(ScheduleAction.Duplicate, last, lastRow, null);
        return new ScheduleDecision(ScheduleAction.Reject, last, lastRow, "SessionOver");
    }

    private static ScheduleDecision EntryFor(ScheduleSlot slot, ScheduleRecord? row)
    {
        if (row is null || row.IsAbsent)
            return new ScheduleDecision(ScheduleAction.Entry, slot, row, null);
        if (row.IsLeave)
            return new ScheduleDecision(ScheduleAction.Reject, slot, row, "OnLeave");
        return new ScheduleDecision(ScheduleAction.Duplicate, slot, row, null);
    }
}