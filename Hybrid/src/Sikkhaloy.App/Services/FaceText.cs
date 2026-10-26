using System.Globalization;
using Sikkhaloy.Shared.Face;

namespace Sikkhaloy.App.Services;

/// <summary>Texts of the face pages that come from server codes (error codes, punch reasons), in the app language.</summary>
public static class FaceText
{
    /// <summary>Text of a server error code ("face.dbError", "auth.expired", ...). Unknown codes (already text) are returned as they are.</summary>
    public static string ErrorText(AppLocale locale, string? code)
    {
        if (string.IsNullOrEmpty(code))
            return "";
        return AppStrings.GetOr(locale.Code, "face.err." + code, code);
    }

    /// <summary>Text of a punch result reason ("NoMatch", "Outside", "SessionOver", ...); <paramref name="fallback"/> when the code is not known.</summary>
    public static string ReasonText(AppLocale locale, string? reason, string? fallback = null)
    {
        if (!string.IsNullOrEmpty(reason))
        {
            var key = "face.r." + reason;
            var text = AppStrings.GetOr(locale.Code, key, "");
            if (text.Length > 0)
                return text;
        }
        return string.IsNullOrEmpty(fallback) ? AppStrings.GetOr(locale.Code, "face.r.BadRequest", "") : fallback;
    }
    /// <summary>One-line text for a punch result, built from its fields so it follows the app language (the server's Message is only a fallback).</summary>
    public static string PunchText(AppLocale locale, FacePunchResult r)
    {
        var lang = locale.Code;
        var name = r.Name ?? "";
        var time = ClockText.Format(r.Time);
        if (r.Outcome is "Applied" or "Duplicate")
        {
            if (name.Length == 0)
                return AppStrings.GetOr(lang, "face.res.dupShort", r.Message);
            var key = r.Outcome == "Duplicate" ? "face.res.dup"
                : r.Reason == "Exit" ? "face.res.exit"
                : r.Attendance switch { "Pre" => "face.res.pre", "Late" => "face.res.late", _ => "face.res.lateAbs" };
            var text = string.Format(CultureInfo.InvariantCulture, AppStrings.GetOr(lang, key, r.Message), name, time);
            return time.Length == 0 ? text.Replace(" ()", "") : text;
        }
        return ReasonText(locale, r.Reason, r.Message);
    }
}
