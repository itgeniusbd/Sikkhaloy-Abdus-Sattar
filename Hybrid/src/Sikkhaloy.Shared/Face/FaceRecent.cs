namespace Sikkhaloy.Shared.Face;

/// <summary>One person in the gate tablet's "recent attendance" slider. No photo (the tablet already holds the roster
/// thumbnails), no GPS, no score, no proof path: only who, when and the state of today.</summary>
public sealed class FaceRecentItem
{
    /// <summary>S | T</summary>
    public string T { get; set; } = "S";
    public int Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Class + roll (student) or designation (staff).</summary>
    public string Info { get; set; } = "";
    /// <summary>Latest event of today, local school time, yyyy-MM-ddTHH:mm:ss (entry / exit time; for an absent person the late-entry time of the schedule).</summary>
    public string Time { get; set; } = "";
    /// <summary>Pre | Late | Late Abs | Abs | Exit (Exit: the person already left; the count category stays the one of the entry)</summary>
    public string State { get; set; } = "Pre";
    /// <summary>Count category: P (Pre) | L (Late) | LA (Late Abs) | A (Abs)</summary>
    public string Cat { get; set; } = "P";
    /// <summary>Attendance schedule of the row (0 = manual attendance without a schedule).</summary>
    public int Sch { get; set; }
    /// <summary>Entry / exit time of that row, HH:mm ("" = none). Schedule name of the row.</summary>
    public string In { get; set; } = "";
    public string Out { get; set; } = "";
    public string SchName { get; set; } = "";
}

/// <summary>Unique people by their latest state of today.</summary>
public sealed class FaceRecentCounts
{
    public int P { get; set; }
    public int A { get; set; }
    public int L { get; set; }
    public int LA { get; set; }
}

/// <summary>A schedule of today for the tablet's schedule drop-down, with its own counts.</summary>
public sealed class FaceRecentSchedule
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Start time of the schedule today, HH:mm.</summary>
    public string Start { get; set; } = "";
    public FaceRecentCounts Counts { get; set; } = new();
}

public sealed class FaceRecentDto
{
    public string? Error { get; set; }
    /// <summary>People counted for the selected schedule (all schedules when <see cref="Schedule"/> is 0): P + L + LA + A. Not limited by the list size.</summary>
    public int Total { get; set; }
    /// <summary>The schedule the list and <see cref="Counts"/> are for (0 = all schedules).</summary>
    public int Schedule { get; set; }
    /// <summary>Real totals for the selected schedule, whatever the state filter and the list limit are.</summary>
    public FaceRecentCounts Counts { get; set; } = new();
    public List<FaceRecentSchedule> Schedules { get; set; } = [];
    /// <summary>The latest people (newest first) of the selected states, limited to the requested size.</summary>
    public List<FaceRecentItem> Items { get; set; } = [];
    /// <summary>QR scan page only: small photo data URLs by "T:Id" (null for the gate tablet, it has the roster thumbnails).</summary>
    public Dictionary<string, string>? Photos { get; set; }
}
