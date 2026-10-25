using System.Data;
using System.Globalization;
using System.Text;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Face;

namespace Sikkhaloy.SyncApi.Services.Face;

public sealed partial class FaceAttendanceService
{
    /// <summary>
    /// Monthly staff attendance sheet as CSV (one row per active staff member, one column per day), read straight from
    /// Employee_Attendance_Record - so it also shows what the other attendance devices and manual entries wrote.
    /// P = Pre, L = Late, LA = Late Abs, A = Abs, Lv = Leave, - = no record.
    /// </summary>
    public async Task<FaceSheetDto> GetStaffSheetAsync(SessionSnapshot session, int year, int month, CancellationToken ct)
    {
        if (year < 2000 || year > 2100 || month < 1 || month > 12)
            return new FaceSheetDto { Error = "face.badRequest" };
        try
        {
            var from = new DateTime(year, month, 1);
            var to = from.AddMonths(1);
            var days = DateTime.DaysInMonth(year, month);

            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("""
SELECT v.EmployeeID, ISNULL(v.ID, N''), LTRIM(RTRIM(ISNULL(v.FirstName, N'') + N' ' + ISNULL(v.LastName, N''))), ISNULL(v.Designation, N''),
       r.AttendanceDate, r.AttendanceStatus
FROM dbo.VW_Emp_Info AS v
LEFT JOIN dbo.Employee_Attendance_Record AS r
       ON r.EmployeeID = v.EmployeeID AND r.SchoolID = v.SchoolID AND r.AttendanceDate >= @From AND r.AttendanceDate < @To
WHERE v.SchoolID = @SchoolID AND v.Job_Status = N'Active'
ORDER BY v.ID, v.EmployeeID, r.AttendanceDate
""", con);
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            cmd.Parameters.Add("@From", SqlDbType.Date).Value = from;
            cmd.Parameters.Add("@To", SqlDbType.Date).Value = to;

            var staff = new List<(int Id, string Code, string Name, string Title, string[] Cells)>();
            await using (var reader = await cmd.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    var id = reader.GetInt32(0);
                    if (staff.Count == 0 || staff[^1].Id != id)
                        staff.Add((id, reader.GetString(1).Trim(), reader.GetString(2).Trim(), reader.GetString(3).Trim(), Enumerable.Repeat("-", days).ToArray()));
                    if (!reader.IsDBNull(4))
                        staff[^1].Cells[reader.GetDateTime(4).Day - 1] = Letter(reader.IsDBNull(5) ? "" : reader.GetString(5));
                }
            }

            var csv = new StringBuilder();
            csv.Append("ID,Name,Designation");
            for (var d = 1; d <= days; d++)
                csv.Append(',').Append(d.ToString(CultureInfo.InvariantCulture));
            csv.AppendLine(",P,L,LA,A,Lv");
            foreach (var s in staff)
            {
                csv.Append(Csv(s.Code)).Append(',').Append(Csv(s.Name)).Append(',').Append(Csv(s.Title));
                foreach (var cell in s.Cells)
                    csv.Append(',').Append(cell);
                foreach (var key in new[] { "P", "L", "LA", "A", "Lv" })
                    csv.Append(',').Append(s.Cells.Count(c => c == key).ToString(CultureInfo.InvariantCulture));
                csv.AppendLine();
            }
            return new FaceSheetDto { FileName = $"staff-attendance-{year:0000}-{month:00}.csv", Csv = csv.ToString(), Rows = staff.Count };
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Staff sheet failed.");
            return new FaceSheetDto { Error = "face.dbError" };
        }
    }

    private static string Letter(string status) => status.Trim() switch
    {
        "Pre" => "P",
        "Late" => "L",
        "Late Abs" => "LA",
        "Abs" => "A",
        "Leave" => "Lv",
        var other when other.Length > 0 => other.Replace(",", " "),
        _ => "-"
    };

    private static string Csv(string value) =>
        value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
}
