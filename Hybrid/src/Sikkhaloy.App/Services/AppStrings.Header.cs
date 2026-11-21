namespace Sikkhaloy.App.Services;

/// <summary>Strings of the top header bar that are not in the main tables. Chained from <see cref="TryDevicePush"/>.</summary>
public static partial class AppStrings
{
    private static bool TryHeaderUi(string language, string key, out string value)
    {
        var table = string.Equals(language, "bn", StringComparison.OrdinalIgnoreCase) ? HeaderUiBn : HeaderUiEn;
        return table.TryGetValue(key, out value!) || HeaderUiEn.TryGetValue(key, out value!) || TryTutorLaunch(language, key, out value);
    }

    private static readonly Dictionary<string, string> HeaderUiEn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["header.reload"] = "Reload"
    };

    private static readonly Dictionary<string, string> HeaderUiBn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["header.reload"] = "\u09B0\u09BF\u09B2\u09CB\u09A1"
    };
}