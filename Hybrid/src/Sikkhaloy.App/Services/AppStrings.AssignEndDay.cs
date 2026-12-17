namespace Sikkhaloy.App.Services;

/// <summary>Assign Payment Role / Pay Order: institution End Day beside the auto-fill buttons. Chained from <see cref="TryAdmissionBulk"/>.</summary>
public static partial class AppStrings
{
    private static bool TryAssignEndDay(string language, string key, out string value)
    {
        var table = string.Equals(language, "bn", StringComparison.OrdinalIgnoreCase) ? AssignEndDayBn : AssignEndDayEn;
        return table.TryGetValue(key, out value!) || AssignEndDayEn.TryGetValue(key, out value!) || TryRfidUi(language, key, out value);
    }

    private static readonly Dictionary<string, string> AssignEndDayEn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["acc.fillSessionDay"] = "Session name & {0}–{1}",
        ["acc.autoFillDay"] = "Auto Fill Dates ({0}–{1})",
        ["acc.endDay"] = "End day",
        ["acc.endDayHint"] = "End day of the month used by auto-fill (1–31). Saved for this institution on this computer.",
        ["acc.endDaySaved"] = "Saved"
    };

    private static readonly Dictionary<string, string> AssignEndDayBn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["acc.fillSessionDay"] = "সেশন নাম ও {0}-{1} ফিল",
        ["acc.autoFillDay"] = "তারিখ অটো ফিল ({0}-{1})",
        ["acc.endDay"] = "শেষ তারিখ",
        ["acc.endDayHint"] = "অটো ফিলে মাসের যে তারিখ শেষ তারিখ হবে (১–৩১)। এই কম্পিউটারে এই প্রতিষ্ঠানের জন্য সেভ থাকে।",
        ["acc.endDaySaved"] = "সেভ হয়েছে"
    };
}