namespace Sikkhaloy.Shared.Face;

/// <summary>One person in the gate tablet's "recent attendance" slider. No photo (the tablet already holds the roster
/// thumbnails), no GPS, no score, no proof path: only who and when.</summary>
public sealed class FaceRecentItem
{
    /// <summary>S | T</summary>
    public string T { get; set; } = "S";
    public int Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Class + roll (student) or designation (staff).</summary>
    public string Info { get; set; } = "";
    /// <summary>Latest successful punch of today, local school time, yyyy-MM-ddTHH:mm:ss.</summary>
    public string Time { get; set; } = "";
    /// <summary>Pre | Late | Late Abs | Exit</summary>
    public string State { get; set; } = "Pre";
}

public sealed class FaceRecentDto
{
    public string? Error { get; set; }
    /// <summary>People of this institution with a successful punch today (not only the ones in <see cref="Items"/>).</summary>
    public int Total { get; set; }
    public List<FaceRecentItem> Items { get; set; } = [];
}