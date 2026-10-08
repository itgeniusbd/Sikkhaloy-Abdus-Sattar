namespace Sikkhaloy.Shared.Exam;

/// <summary>
/// The one rule for an obtained-marks cell, shared by the marks input pages (live red highlight + check before save)
/// and the server's save validation, so the page never accepts what the server would reject (and vice versa).
/// </summary>
public static class MarksRules
{
    public const string Over = "over";
    public const string Negative = "neg";

    /// <summary>Null when the cell is fine (absent, empty, or within 0..full); otherwise <see cref="Over"/> / <see cref="Negative"/>.</summary>
    public static string? Problem(double? marks, double fullMark, bool absent)
    {
        if (absent || marks is not double m)
            return null;
        if (double.IsNaN(m) || double.IsInfinity(m) || m < 0)
            return Negative;
        // same comparison the save used before (a mark above the full mark; 0 is always allowed)
        return m > 0 && m > fullMark ? Over : null;
    }
}
