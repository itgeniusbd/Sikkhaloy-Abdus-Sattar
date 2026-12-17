namespace Sikkhaloy.App.Services;

/// <summary>Student / Employee RFID pages redesign. Chained from <see cref="TryAssignEndDay"/>.</summary>
public static partial class AppStrings
{
    private static bool TryRfidUi(string language, string key, out string value)
    {
        var table = string.Equals(language, "bn", StringComparison.OrdinalIgnoreCase) ? RfidUiBn : RfidUiEn;
        return table.TryGetValue(key, out value!) || RfidUiEn.TryGetValue(key, out value!);
    }

    private static readonly Dictionary<string, string> RfidUiEn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["att.rfidStuSub"] = "Student · Attendance",
        ["att.rfidAssignedShort"] = "{0} assigned"
    };

    private static readonly Dictionary<string, string> RfidUiBn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["att.rfidStuSub"] = "শিক্ষার্থী · উপস্থিতি",
        ["att.rfidAssignedShort"] = "{0} জন অ্যাসাইন"
    };
}