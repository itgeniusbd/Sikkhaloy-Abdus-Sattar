using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace Sikkhaloy.SyncApi.Services.Face;

/// <summary>
/// The attendance SMS texts of the desktop attendance software (Attendance_API AttendanceSmsTemplateHelper), same placeholders,
/// same default English / Bangla texts, same lookup in SMS_Template (active template of the school first, then an inactive one,
/// then the legacy type, then any Attendance template that carries the type's marker). Dates and times use the invariant (English)
/// format, "8 Jan 26" and "8:05 AM".
/// </summary>
internal static class FaceSmsTemplates
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Pre -> Entry, Late Abs -> LateAbs, Abs -> Absent; Late and Exit stay.</summary>
    internal static string Normalize(string attendanceType)
    {
        if (string.Equals(attendanceType, "Pre", StringComparison.OrdinalIgnoreCase))
            return "Entry";
        if (string.Equals(attendanceType, "Late Abs", StringComparison.OrdinalIgnoreCase))
            return "LateAbs";
        if (string.Equals(attendanceType, "Abs", StringComparison.OrdinalIgnoreCase))
            return "Absent";
        return attendanceType;
    }

    internal static string Apply(
        string template,
        string personName,
        string displayId,
        string schoolName,
        DateTime attendanceDate,
        TimeSpan? entryTime,
        TimeSpan? exitTime,
        TimeSpan startTime,
        string className,
        string roll,
        string scheduleName,
        string attendanceType)
    {
        if (string.IsNullOrWhiteSpace(template))
            return string.Empty;
        var entryDateTime = entryTime.HasValue
            ? attendanceDate.Date.Add(entryTime.Value)
            : attendanceDate;
        var exitDateTime = exitTime.HasValue
            ? attendanceDate.Date.Add(exitTime.Value)
            : attendanceDate;
        var lateMinutes = entryTime.HasValue
            ? Math.Max(0, (int)(entryTime.Value - startTime).TotalMinutes)
            : 0;
        return template
            .Replace("{StudentName}", personName ?? string.Empty)
            .Replace("{EmployeeName}", personName ?? string.Empty)
            .Replace("{ID}", displayId ?? string.Empty)
            .Replace("{SchoolName}", schoolName ?? string.Empty)
            .Replace("{Date}", attendanceDate.ToString("d MMM yy", Inv))
            .Replace("{Class}", className ?? string.Empty)
            .Replace("{Roll}", roll ?? string.Empty)
            .Replace("{ScheduleName}", scheduleName ?? string.Empty)
            .Replace("{Status}", attendanceType ?? string.Empty)
            .Replace("{EntryTime}", entryTime.HasValue ? entryDateTime.ToString("h:mm tt", Inv) : string.Empty)
            .Replace("{ExitTime}", exitTime.HasValue ? exitDateTime.ToString("h:mm tt", Inv) : string.Empty)
            .Replace("{LateMinutes}", lateMinutes.ToString(Inv));
    }

    internal static string DefaultStudent(string attendanceType, bool isEnglish)
    {
        switch (Normalize(attendanceType))
        {
            case "Pre":
            case "Entry":
                return isEnglish
                    ? "Respected Guardian, {StudentName} has safely entered in {SchoolName} at {EntryTime}. Schedule: {ScheduleName}. Date: {Date}"
                    : "\u09b8\u09ae\u09cd\u09ae\u09be\u09a8\u09bf\u09a4 \u0985\u09ad\u09bf\u09ad\u09be\u09ac\u0995, {StudentName} \u09a8\u09bf\u09b0\u09be\u09aa\u09a6\u09c7 {SchoolName} \u098f {EntryTime} \u098f \u09aa\u09cd\u09b0\u09ac\u09c7\u09b6 \u0995\u09b0\u09c7\u099b\u09c7\u0964 \u09b6\u09bf\u09a1\u09bf\u0989\u09b2: {ScheduleName}\u0964 \u09a4\u09be\u09b0\u09bf\u0996: {Date}";
            case "Late":
                return isEnglish
                    ? "Respected guardian, {StudentName} today({Date}) late {LateMinutes} min from schedule \"{ScheduleName}\", entry time {EntryTime}. {SchoolName}"
                    : "\u09b8\u09ae\u09cd\u09ae\u09be\u09a8\u09bf\u09a4 \u0985\u09ad\u09bf\u09ad\u09be\u09ac\u0995, {StudentName} \u0986\u099c({Date}) \"{ScheduleName}\" \u09b6\u09bf\u09a1\u09bf\u0989\u09b2\u09c7 {LateMinutes} \u09ae\u09bf. \u09ac\u09bf\u09b2\u09ae\u09cd\u09ac\u09c7 \u09aa\u09cd\u09b0\u09ac\u09c7\u09b6 \u0995\u09b0\u09c7\u099b\u09c7\u0964 \u09aa\u09cd\u09b0\u09ac\u09c7\u09b6 \u09b8\u09ae\u09af\u09bc {EntryTime}\u0964 {SchoolName}";
            case "LateAbs":
                return isEnglish
                    ? "Respected guardian, {StudentName} today({Date}) late absent from schedule \"{ScheduleName}\", entry time {EntryTime}. {SchoolName}"
                    : "\u09b8\u09ae\u09cd\u09ae\u09be\u09a8\u09bf\u09a4 \u0985\u09ad\u09bf\u09ad\u09be\u09ac\u0995, {StudentName} \u0986\u099c({Date}) \"{ScheduleName}\" \u09b6\u09bf\u09a1\u09bf\u0989\u09b2\u09c7 \u09ac\u09bf\u09b2\u09ae\u09cd\u09ac\u09c7 \u0985\u09a8\u09c1\u09aa\u09b8\u09cd\u09a5\u09bf\u09a4\u0964 \u09aa\u09cd\u09b0\u09ac\u09c7\u09b6 \u09b8\u09ae\u09af\u09bc {EntryTime}\u0964 {SchoolName}";
            case "Absent":
                return isEnglish
                    ? "Respected guardian, {StudentName} today({Date}) absent from schedule \"{ScheduleName}\", please send to class regularly. {SchoolName}"
                    : "\u09b8\u09ae\u09cd\u09ae\u09be\u09a8\u09bf\u09a4 \u0985\u09ad\u09bf\u09ad\u09be\u09ac\u0995, {StudentName} \u0986\u099c({Date}) \"{ScheduleName}\" \u09b6\u09bf\u09a1\u09bf\u0989\u09b2\u09c7 \u0985\u09a8\u09c1\u09aa\u09b8\u09cd\u09a5\u09bf\u09a4, \u0985\u09a8\u09c1\u0997\u09cd\u09b0\u09b9 \u0995\u09b0\u09c7 \u09a8\u09bf\u09af\u09bc\u09ae\u09bf\u09a4 \u0995\u09cd\u09b2\u09be\u09b8\u09c7 \u09aa\u09be\u09a0\u09be\u09a8\u0964 {SchoolName}";
            case "Exit":
                return isEnglish
                    ? "Respected guardian, {StudentName} has exited today({Date}) from {SchoolName} at {ExitTime}. Schedule: {ScheduleName}"
                    : "\u09b8\u09ae\u09cd\u09ae\u09be\u09a8\u09bf\u09a4 \u0985\u09ad\u09bf\u09ad\u09be\u09ac\u0995, {StudentName} \u0986\u099c({Date}) {SchoolName} \u09a5\u09c7\u0995\u09c7 {ExitTime} \u098f \u09aa\u09cd\u09b0\u09b8\u09cd\u09a5\u09be\u09a8 \u0995\u09b0\u09c7\u099b\u09c7\u0964 \u09b6\u09bf\u09a1\u09bf\u0989\u09b2: {ScheduleName}";
            default:
                return string.Empty;
        }
    }

    internal static string DefaultEmployee(string attendanceType, bool isEnglish, bool toOwnNumber)
    {
        if (isEnglish)
        {
            if (toOwnNumber)
            {
                switch (attendanceType)
                {
                    case "LateAbs":
                        return "Dear {EmployeeName}, you are marked late absent today ({Date}) for schedule \"{ScheduleName}\". Entry time {EntryTime}. {SchoolName}";
                    case "Absent":
                        return "Dear {EmployeeName}, you are marked absent today ({Date}) for schedule \"{ScheduleName}\". {SchoolName}";
                    case "Late":
                        return "Dear {EmployeeName}, you are {LateMinutes} min late today ({Date}) for schedule \"{ScheduleName}\". Entry time {EntryTime}. {SchoolName}";
                    default:
                        return string.Empty;
                }
            }
            switch (attendanceType)
            {
                case "LateAbs":
                    return "Attendance notice: {EmployeeName} is late absent today ({Date}) from schedule \"{ScheduleName}\", entry time {EntryTime}. {SchoolName}";
                case "Absent":
                    return "Attendance notice: {EmployeeName} is absent today ({Date}) from schedule \"{ScheduleName}\". {SchoolName}";
                case "Late":
                    return "Attendance notice: {EmployeeName} is {LateMinutes} min late today ({Date}) from schedule \"{ScheduleName}\", entry time {EntryTime}. {SchoolName}";
                default:
                    return string.Empty;
            }
        }
        if (toOwnNumber)
        {
            switch (attendanceType)
            {
                case "LateAbs":
                    return "{EmployeeName}, \u0986\u09aa\u09a8\u09bf \u0986\u099c({Date}) \"{ScheduleName}\" \u09b6\u09bf\u09a1\u09bf\u0989\u09b2\u09c7 \u09ac\u09bf\u09b2\u09ae\u09cd\u09ac\u09c7 \u0985\u09a8\u09c1\u09aa\u09b8\u09cd\u09a5\u09bf\u09a4\u0964 \u09aa\u09cd\u09b0\u09ac\u09c7\u09b6 \u09b8\u09ae\u09af\u09bc {EntryTime}\u0964 {SchoolName}";
                case "Absent":
                    return "{EmployeeName}, \u0986\u09aa\u09a8\u09bf \u0986\u099c({Date}) \"{ScheduleName}\" \u09b6\u09bf\u09a1\u09bf\u0989\u09b2\u09c7 \u0985\u09a8\u09c1\u09aa\u09b8\u09cd\u09a5\u09bf\u09a4\u0964 {SchoolName}";
                case "Late":
                    return "{EmployeeName}, \u0986\u09aa\u09a8\u09bf \u0986\u099c({Date}) \"{ScheduleName}\" \u09b6\u09bf\u09a1\u09bf\u0989\u09b2\u09c7 {LateMinutes} \u09ae\u09bf. \u09ac\u09bf\u09b2\u09ae\u09cd\u09ac\u09c7 \u09aa\u09cd\u09b0\u09ac\u09c7\u09b6 \u0995\u09b0\u09c7\u099b\u09c7\u09a8\u0964 \u09aa\u09cd\u09b0\u09ac\u09c7\u09b6 \u09b8\u09ae\u09af\u09bc {EntryTime}\u0964 {SchoolName}";
                default:
                    return string.Empty;
            }
        }
        switch (attendanceType)
        {
            case "LateAbs":
                return "\u09b9\u09be\u099c\u09bf\u09b0\u09be \u09ac\u09bf\u099c\u09cd\u099e\u09aa\u09cd\u09a4\u09bf: {EmployeeName} \u0986\u099c({Date}) \"{ScheduleName}\" \u09b6\u09bf\u09a1\u09bf\u0989\u09b2\u09c7 \u09ac\u09bf\u09b2\u09ae\u09cd\u09ac\u09c7 \u0985\u09a8\u09c1\u09aa\u09b8\u09cd\u09a5\u09bf\u09a4\u0964 \u09aa\u09cd\u09b0\u09ac\u09c7\u09b6 \u09b8\u09ae\u09af\u09bc {EntryTime}\u0964 {SchoolName}";
            case "Absent":
                return "\u09b9\u09be\u099c\u09bf\u09b0\u09be \u09ac\u09bf\u099c\u09cd\u099e\u09aa\u09cd\u09a4\u09bf: {EmployeeName} \u0986\u099c({Date}) \"{ScheduleName}\" \u09b6\u09bf\u09a1\u09bf\u0989\u09b2\u09c7 \u0985\u09a8\u09c1\u09aa\u09b8\u09cd\u09a5\u09bf\u09a4\u0964 {SchoolName}";
            case "Late":
                return "\u09b9\u09be\u099c\u09bf\u09b0\u09be \u09ac\u09bf\u099c\u09cd\u099e\u09aa\u09cd\u09a4\u09bf: {EmployeeName} \u0986\u099c({Date}) \"{ScheduleName}\" \u09b6\u09bf\u09a1\u09bf\u0989\u09b2\u09c7 {LateMinutes} \u09ae\u09bf. \u09ac\u09bf\u09b2\u09ae\u09cd\u09ac\u09c7 \u09aa\u09cd\u09b0\u09ac\u09c7\u09b6 \u0995\u09b0\u09c7\u099b\u09c7\u09a8\u0964 \u09aa\u09cd\u09b0\u09ac\u09c7\u09b6 \u09b8\u09ae\u09af\u09bc {EntryTime}\u0964 {SchoolName}";
            default:
                return string.Empty;
        }
    }

    /// <summary>The school's own template for a normalized type, else null (the caller then uses the default text).</summary>
    internal static async Task<string?> ResolveAsync(SqlConnection con, SqlTransaction? tx, int schoolId, string normalizedType, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(normalizedType) || !await TableExistsAsync(con, tx, ct))
            return null;
        foreach (var activeOnly in new[] { true, false })
        {
            var result = await QueryAsync(con, tx, schoolId, normalizedType, activeOnly, ct);
            if (!string.IsNullOrWhiteSpace(result))
                return result;
            if (normalizedType == "Entry")
            {
                result = await QueryAsync(con, tx, schoolId, "Present", activeOnly, ct);
                if (!string.IsNullOrWhiteSpace(result))
                    return result;
            }
            result = await FindByMarkerAsync(con, tx, schoolId, normalizedType, activeOnly, ct);
            if (!string.IsNullOrWhiteSpace(result))
                return result;
        }
        return null;
    }

    private static async Task<bool> TableExistsAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("SELECT CASE WHEN OBJECT_ID(N'dbo.SMS_Template', N'U') IS NULL THEN 0 ELSE 1 END", con, tx);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
    }

    private static async Task<string?> QueryAsync(SqlConnection con, SqlTransaction? tx, int schoolId, string type, bool activeOnly, CancellationToken ct)
    {
        await using var cmd = new SqlCommand($"""
SELECT TOP (1) MessageTemplate FROM dbo.SMS_Template
WHERE SchoolID = @SchoolID AND TemplateType = @Type AND TemplateCategory = N'Attendance'{(activeOnly ? " AND IsActive = 1" : "")}
ORDER BY CreatedDate DESC
""", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@Type", SqlDbType.NVarChar, 50).Value = type;
        return (await cmd.ExecuteScalarAsync(ct) as string)?.Trim();
    }

    private static async Task<string?> FindByMarkerAsync(SqlConnection con, SqlTransaction? tx, int schoolId, string type, bool activeOnly, CancellationToken ct)
    {
        string[] types;
        string marker;
        switch (type)
        {
            case "Exit": types = ["Exit"]; marker = "{ExitTime}"; break;
            case "Late": types = ["Late"]; marker = "{LateMinutes}"; break;
            case "LateAbs": types = ["LateAbs", "Late"]; marker = "{LateMinutes}"; break;
            case "Entry": types = ["Entry", "Present"]; marker = "{EntryTime}"; break;
            case "Absent": types = ["Absent"]; marker = "{ScheduleName}"; break;
            default: return null;
        }
        await using var cmd = new SqlCommand($"""
SELECT TOP (1) MessageTemplate FROM dbo.SMS_Template
WHERE SchoolID = @SchoolID AND TemplateCategory = N'Attendance' AND TemplateType IN ({string.Join(",", types.Select((_, i) => "@T" + i))})
  AND MessageTemplate LIKE @Marker{(activeOnly ? " AND IsActive = 1" : "")}
ORDER BY CreatedDate DESC
""", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        for (var i = 0; i < types.Length; i++)
            cmd.Parameters.Add("@T" + i, SqlDbType.NVarChar, 50).Value = types[i];
        cmd.Parameters.Add("@Marker", SqlDbType.NVarChar, 100).Value = "%" + marker + "%";
        return (await cmd.ExecuteScalarAsync(ct) as string)?.Trim();
    }
}
