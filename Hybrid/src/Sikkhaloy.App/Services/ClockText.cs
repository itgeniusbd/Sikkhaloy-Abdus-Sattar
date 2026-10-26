using System.Globalization;

namespace Sikkhaloy.App.Services;

/// <summary>
/// The one place that turns an attendance clock time into text for the screen: 12 hour with AM / PM ("6:36 PM"), the same in every
/// language and culture (Invariant). Display only: stored values, SMS text, sorting and filters keep the 24 hour data.
/// Seconds are shown only when the value has them (non zero); text that is not a time is returned unchanged.
/// </summary>
public static class ClockText
{
    private static readonly string[] Formats =
    [
        "H:mm", "HH:mm", "H:mm:ss", "HH:mm:ss", "H:mm:ss.FFFFFFF", "HH:mm:ss.FFFFFFF",
        "h:mm tt", "hh:mm tt", "h:mm:ss tt", "hh:mm:ss tt", "h:mmtt", "hh:mmtt"
    ];

    public static string Format(TimeSpan time, bool seconds = false) =>
        Format(DateTime.Today.Add(time), seconds);

    public static string Format(DateTime time, bool seconds = false) =>
        time.ToString(seconds || time.Second != 0 ? "h:mm:ss tt" : "h:mm tt", CultureInfo.InvariantCulture);

    public static string Format(DateTime? time, string empty = "") => time is { } t ? Format(t) : empty;

    /// <summary>"18:36", "18:36:05" or "6:36 PM" -> "6:36 PM". Empty -> <paramref name="empty"/>; anything else is returned as it came.</summary>
    public static string Format(string? value, string empty = "")
    {
        var text = (value ?? "").Trim();
        if (text.Length == 0)
            return empty;
        if (DateTime.TryParseExact(text, Formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var time))
            return Format(time);
        return text;
    }

    /// <summary>Like <see cref="Format(string?, string)"/>, but a missing value and midnight (a column that holds no time) give null.</summary>
    public static string? FormatOrNull(string? value)
    {
        var text = (value ?? "").Trim();
        if (text.Length == 0)
            return null;
        if (DateTime.TryParseExact(text, Formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var time))
            return time.TimeOfDay == TimeSpan.Zero ? null : Format(time);
        return text;
    }

    /// <summary>A date and its time, e.g. "26-10-2026 6:36 PM" (<paramref name="datePattern"/> is the date part only).</summary>
    public static string Stamp(DateTime value, string datePattern = "dd-MM-yyyy") =>
        value.ToString(datePattern, CultureInfo.InvariantCulture) + " " + Format(value);
}