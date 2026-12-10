namespace Sikkhaloy.App.Services;

/// <summary>Student portal menu names added with the menu reorder. Chained from <see cref="TryTutorLaunch"/>.</summary>
public static partial class AppStrings
{
    private static bool TryPortalMenu(string language, string key, out string value)
    {
        var table = string.Equals(language, "bn", StringComparison.OrdinalIgnoreCase) ? PortalMenuBn : PortalMenuEn;
        return table.TryGetValue(key, out value!) || PortalMenuEn.TryGetValue(key, out value!) || TryHifzDaily(language, key, out value);
    }

    private static readonly Dictionary<string, string> PortalMenuEn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["stu.menuProfile"] = "Student Profile",
        ["stu.menuFeedback"] = "Feedback & suggestion",
        ["stu.switchChild"] = "Switch child",
        ["stu.childCurrent"] = "Current",
        ["stu.rankSchoolShort"] = "School"
    };

    private static readonly Dictionary<string, string> PortalMenuBn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["stu.menuProfile"] = "শিক্ষার্থীর প্রোফাইল",
        ["stu.menuFeedback"] = "মতামত ও পরামর্শ",
        ["stu.switchChild"] = "সন্তান পরিবর্তন",
        ["stu.childCurrent"] = "বর্তমান",
        ["stu.rankSchoolShort"] = "প্রতিষ্ঠান"
    };
}
