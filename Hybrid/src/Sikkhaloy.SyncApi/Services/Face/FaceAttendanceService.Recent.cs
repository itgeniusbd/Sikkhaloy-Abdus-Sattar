using System.Data;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Face;

namespace Sikkhaloy.SyncApi.Services.Face;

public sealed partial class FaceAttendanceService
{
    public const int KioskRecentMax = 30;

    /// <summary>
    /// Latest successful punch of today for each person of the device's institution, newest first (students and staff).
    /// Read-only; only the name, class / designation, time and attendance state leave the server.
    /// </summary>
    public async Task<FaceRecentDto> GetKioskRecentAsync(FaceDeviceInfo device, int take, CancellationToken ct)
    {
        take = Math.Clamp(take, 1, KioskRecentMax);
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("""
WITH p AS (
    SELECT x.UserType, x.PersonID, x.Reason, x.Attendance, COALESCE(x.EffectiveTime, x.ServerTime) AS At, x.PunchID,
           ROW_NUMBER() OVER (PARTITION BY x.UserType, x.PersonID ORDER BY COALESCE(x.EffectiveTime, x.ServerTime) DESC, x.PunchID DESC) AS Rn
    FROM dbo.Hybrid_Face_Punch AS x
    WHERE x.SchoolID = @SchoolID AND x.Outcome = N'Applied' AND x.ReviewState <> N'Rejected'
      AND COALESCE(x.EffectiveTime, x.ServerTime) >= @From AND COALESCE(x.EffectiveTime, x.ServerTime) < @To
), l AS (
    SELECT TOP (@Take) UserType, PersonID, Reason, Attendance, At, COUNT(*) OVER () AS Total
    FROM p WHERE Rn = 1
    ORDER BY At DESC, PunchID DESC
)
SELECT l.UserType, l.PersonID, l.Reason, l.Attendance, l.At, l.Total,
       CASE l.UserType WHEN 'S' THEN s.StudentsName ELSE LTRIM(RTRIM(ISNULL(v.FirstName, N'') + N' ' + ISNULL(v.LastName, N''))) END,
       CASE l.UserType WHEN 'S' THEN ISNULL(c.Class, N'') + CASE WHEN ISNULL(sc.RollNo, N'') = N'' THEN N'' ELSE N' #' + sc.RollNo END
                       ELSE ISNULL(v.Designation, N'') END
FROM l
LEFT JOIN dbo.Student AS s ON l.UserType = 'S' AND s.StudentID = l.PersonID AND s.SchoolID = @SchoolID
LEFT JOIN dbo.StudentsClass AS sc ON l.UserType = 'S' AND sc.StudentID = l.PersonID AND sc.SchoolID = @SchoolID AND sc.EducationYearID = @Year
LEFT JOIN dbo.CreateClass AS c ON c.ClassID = sc.ClassID
LEFT JOIN dbo.VW_Emp_Info AS v ON l.UserType = 'T' AND v.EmployeeID = l.PersonID AND v.SchoolID = @SchoolID
ORDER BY l.At DESC
""", con) { CommandTimeout = 20 };
            var year = await CurrentYearAsync(con, null, device.SchoolID, ct);
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = device.SchoolID;
            cmd.Parameters.Add("@Year", SqlDbType.Int).Value = year;
            cmd.Parameters.Add("@Take", SqlDbType.Int).Value = take;
            cmd.Parameters.Add("@From", SqlDbType.DateTime).Value = DateTime.Today;
            cmd.Parameters.Add("@To", SqlDbType.DateTime).Value = DateTime.Today.AddDays(1);
            var dto = new FaceRecentDto();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                dto.Total = reader.GetInt32(5);
                var name = reader.IsDBNull(6) ? "" : reader.GetString(6).Trim();
                if (name.Length == 0)
                    continue;
                dto.Items.Add(new FaceRecentItem
                {
                    T = reader.GetString(0),
                    Id = reader.GetInt32(1),
                    Name = name,
                    Info = reader.IsDBNull(7) ? "" : reader.GetString(7).Trim(),
                    Time = reader.GetDateTime(4).ToString("yyyy-MM-ddTHH:mm:ss"),
                    State = reader.IsDBNull(2) == false && reader.GetString(2) == "Exit" ? "Exit"
                        : reader.IsDBNull(3) ? "Pre" : reader.GetString(3)
                });
            }
            return dto;
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face kiosk recent list failed.");
            return new FaceRecentDto { Error = "face.dbError" };
        }
    }
}