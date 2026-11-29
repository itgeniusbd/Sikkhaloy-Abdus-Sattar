using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Face;

namespace Sikkhaloy.SyncApi.Services.Face;

public sealed partial class FaceAttendanceService
{
    public const int KioskRecentMax = 60;
    private const int KioskScheduleMax = 24;
    private static readonly string[] RecentCategories = ["P", "L", "LA", "A"];

    /// <summary>
    /// Today's attendance of the device's institution for the tablet's slider: every person's latest state (Present, Late,
    /// Late-Absent, Absent) from the attendance tables, whatever wrote it (this gate, another gate, the teacher phone, the
    /// auto-absent job, manual / desktop attendance), newest first. One person is counted once: per schedule when
    /// <paramref name="scheduleId"/> is given, else by the latest state over all schedules. <paramref name="states"/> (P, L, LA, A;
    /// null = all) only limits the list, never the counts. Read-only; only name, class / designation, time and state leave the server.
    /// </summary>
    public async Task<FaceRecentDto> GetKioskRecentAsync(FaceDeviceInfo device, int take, int scheduleId, string? states, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            return await LoadKioskRecentAsync(con, null, device.SchoolID, DateTime.Today, take, scheduleId, states, ct);
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face kiosk recent list failed.");
            return new FaceRecentDto { Error = "face.dbError" };
        }
    }

    /// <summary>The query behind <see cref="GetKioskRecentAsync"/>; <paramref name="today"/> and the connection / transaction are parameters so it can be tested on fixtures.</summary>
    public async Task<FaceRecentDto> LoadKioskRecentAsync(
        SqlConnection con, SqlTransaction? tx, int schoolId, DateTime today, int take, int scheduleId, string? states, CancellationToken ct)
    {
        take = Math.Clamp(take, 1, KioskRecentMax);
        scheduleId = Math.Max(0, scheduleId);
        var wanted = ParseRecentStates(states);
        {
            var year = await CurrentYearAsync(con, tx, schoolId, ct);
            today = today.Date;
            await using var cmd = new SqlCommand("""
SELECT u.UserType, u.PersonID, u.Sch, u.Cat, u.St, u.Ev, u.Exited, u.RowId, u.InT, u.OutT
INTO #r
FROM (
    SELECT N'S' AS UserType, r.StudentID AS PersonID, ISNULL(r.Attendance_ScheduleID, 0) AS Sch, r.AttendanceRecordID AS RowId,
           CASE r.Attendance WHEN N'Pre' THEN N'P' WHEN N'Late' THEN N'L' WHEN N'Late Abs' THEN N'LA' ELSE N'A' END AS Cat,
           r.Attendance AS St, r.EntryTime, r.ExitTime, CAST(CASE WHEN r.ExitTime IS NOT NULL AND r.Is_OUT = 1 THEN 1 ELSE 0 END AS bit) AS Exited
    FROM dbo.Attendance_Record AS r
    WHERE r.SchoolID = @SchoolID AND r.AttendanceDate = @Date AND r.Attendance IN (N'Pre', N'Late', N'Late Abs', N'Abs')
    UNION ALL
    SELECT N'T', e.EmployeeID, ISNULL(e.Attendance_ScheduleID, 0), e.Employee_Attendance_RecordID,
           CASE e.AttendanceStatus WHEN N'Pre' THEN N'P' WHEN N'Late' THEN N'L' WHEN N'Late Abs' THEN N'LA' ELSE N'A' END,
           e.AttendanceStatus, e.EntryTime, e.ExitTime, CAST(CASE WHEN e.ExitTime IS NOT NULL AND e.Is_OUT = 1 THEN 1 ELSE 0 END AS bit)
    FROM dbo.Employee_Attendance_Record AS e
    WHERE e.SchoolID = @SchoolID AND e.AttendanceDate = @Date AND e.AttendanceStatus IN (N'Pre', N'Late', N'Late Abs', N'Abs')
) AS x
CROSS APPLY (SELECT x.UserType, x.PersonID, x.Sch, x.Cat, x.St, x.RowId, x.Exited, x.EntryTime AS InT, x.ExitTime AS OutT,
                    CASE WHEN x.Cat = N'A' THEN ISNULL((SELECT TOP (1) CASE WHEN d.LateEntryTime IS NULL OR d.LateEntryTime < ISNULL(d.StartTime, '00:00') THEN ISNULL(d.StartTime, '00:00') ELSE d.LateEntryTime END
                                                        FROM dbo.Attendance_Schedule_Day AS d
                                                        WHERE d.ScheduleID = x.Sch AND d.SchoolID = @SchoolID AND d.Day = @Day
                                                        ORDER BY ISNULL(d.Is_OnDay, 0) DESC), CAST('00:00' AS time))
                         WHEN x.Exited = 1 THEN x.ExitTime ELSE x.EntryTime END AS Ev) AS u
WHERE u.Ev IS NOT NULL;

-- latest state per person (selected schedule, or over all schedules)
SELECT UserType, PersonID, Sch, Cat, St, Ev, Exited, RowId, InT, OutT
INTO #l
FROM (SELECT *, ROW_NUMBER() OVER (PARTITION BY UserType, PersonID ORDER BY Ev DESC, RowId DESC) AS Rn
      FROM #r WHERE @Sch = 0 OR Sch = @Sch) AS q
WHERE Rn = 1;

-- 1: counts of the selection
SELECT Cat, COUNT(*) FROM #l GROUP BY Cat;
-- 2: counts per schedule (one row per person and schedule already)
SELECT Sch, Cat, COUNT(*) FROM #r WHERE Sch > 0 GROUP BY Sch, Cat;
-- 3: schedules of today (working today, or with attendance today)
SELECT TOP (@MaxSch) s.ScheduleID, s.ScheduleName, MIN(CASE WHEN d.StartTime IS NULL THEN CAST('00:00' AS time) ELSE d.StartTime END) AS Start
FROM dbo.Attendance_Schedule AS s
LEFT JOIN dbo.Attendance_Schedule_Day AS d ON d.ScheduleID = s.ScheduleID AND d.SchoolID = s.SchoolID AND d.Day = @Day AND ISNULL(d.Is_OnDay, 0) = 1
WHERE s.SchoolID = @SchoolID
  AND (d.ScheduleDayID IS NOT NULL OR s.ScheduleID IN (SELECT Sch FROM #r WHERE Sch > 0))
GROUP BY s.ScheduleID, s.ScheduleName
ORDER BY MIN(CASE WHEN d.StartTime IS NULL THEN CAST('00:00' AS time) ELSE d.StartTime END), s.ScheduleID;
-- 4: the list
WITH t AS (
    SELECT TOP (@Take) UserType, PersonID, Sch, Cat, St, Ev, Exited, RowId, InT, OutT
    FROM #l
    WHERE CHARINDEX(N',' + Cat + N',', @Wanted) > 0
    ORDER BY Ev DESC, RowId DESC
)
SELECT t.UserType, t.PersonID, t.Sch, t.Cat, t.St, t.Ev, t.Exited,
       CASE t.UserType WHEN N'S' THEN s.StudentsName ELSE LTRIM(RTRIM(ISNULL(v.FirstName, N'') + N' ' + ISNULL(v.LastName, N''))) END,
       CASE t.UserType WHEN N'S' THEN ISNULL(c.Class, N'') + CASE WHEN ISNULL(sc.RollNo, N'') = N'' THEN N'' ELSE N' #' + sc.RollNo END
                       ELSE ISNULL(v.Designation, N'') END,
       t.InT, t.OutT, ISNULL(sn.ScheduleName, N'')
FROM t
LEFT JOIN dbo.Attendance_Schedule AS sn ON sn.ScheduleID = t.Sch AND sn.SchoolID = @SchoolID
LEFT JOIN dbo.Student AS s ON t.UserType = N'S' AND s.StudentID = t.PersonID AND s.SchoolID = @SchoolID
LEFT JOIN dbo.StudentsClass AS sc ON t.UserType = N'S' AND sc.StudentID = t.PersonID AND sc.SchoolID = @SchoolID AND sc.EducationYearID = @Year
LEFT JOIN dbo.CreateClass AS c ON c.ClassID = sc.ClassID
LEFT JOIN dbo.VW_Emp_Info AS v ON t.UserType = N'T' AND v.EmployeeID = t.PersonID AND v.SchoolID = @SchoolID
ORDER BY t.Ev DESC, t.RowId DESC;
""", con, tx) { CommandTimeout = 20 };
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            cmd.Parameters.Add("@Year", SqlDbType.Int).Value = year;
            cmd.Parameters.Add("@Take", SqlDbType.Int).Value = take;
            cmd.Parameters.Add("@Sch", SqlDbType.Int).Value = scheduleId;
            cmd.Parameters.Add("@MaxSch", SqlDbType.Int).Value = KioskScheduleMax;
            cmd.Parameters.Add("@Date", SqlDbType.Date).Value = today;
            cmd.Parameters.Add("@Day", SqlDbType.NVarChar, 50).Value = today.ToString("dddd", CultureInfo.InvariantCulture);
            cmd.Parameters.Add("@Wanted", SqlDbType.NVarChar, 20).Value = "," + string.Join(',', wanted) + ",";

            var dto = new FaceRecentDto { Schedule = scheduleId };
            var perSchedule = new Dictionary<int, FaceRecentCounts>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                AddCount(dto.Counts, reader.GetString(0), reader.GetInt32(1));
            dto.Total = dto.Counts.P + dto.Counts.L + dto.Counts.LA + dto.Counts.A;

            await reader.NextResultAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var id = reader.GetInt32(0);
                if (!perSchedule.TryGetValue(id, out var counts))
                    perSchedule[id] = counts = new FaceRecentCounts();
                AddCount(counts, reader.GetString(1), reader.GetInt32(2));
            }

            await reader.NextResultAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var id = reader.GetInt32(0);
                dto.Schedules.Add(new FaceRecentSchedule
                {
                    Id = id,
                    Name = reader.IsDBNull(1) ? "" : reader.GetString(1).Trim(),
                    Start = reader.IsDBNull(2) ? "" : ((TimeSpan)reader.GetValue(2)).ToString(@"hh\:mm", CultureInfo.InvariantCulture),
                    Counts = perSchedule.GetValueOrDefault(id) ?? new FaceRecentCounts()
                });
            }

            await reader.NextResultAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var name = reader.IsDBNull(7) ? "" : reader.GetString(7).Trim();
                if (name.Length == 0)
                    continue;
                var state = reader.GetString(4).Trim();
                dto.Items.Add(new FaceRecentItem
                {
                    T = reader.GetString(0),
                    Id = reader.GetInt32(1),
                    Sch = reader.GetInt32(2),
                    Cat = reader.GetString(3),
                    Name = name,
                    Info = reader.IsDBNull(8) ? "" : reader.GetString(8).Trim(),
                    Time = today.Add((TimeSpan)reader.GetValue(5)).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                    State = reader.GetBoolean(6) ? "Exit" : state,
                    In = ClockOf(reader.GetValue(9)),
                    Out = ClockOf(reader.GetValue(10)),
                    SchName = reader.IsDBNull(11) ? "" : reader.GetString(11).Trim()
                });
            }
            return dto;
        }
    }

    /// <summary>HH:mm of an entry / exit column (time or datetime), "" when empty.</summary>
    private static string ClockOf(object value) => value switch
    {
        TimeSpan t => t.ToString(@"hh\:mm", CultureInfo.InvariantCulture),
        DateTime d => d.ToString("HH:mm", CultureInfo.InvariantCulture),
        _ => ""
    };

    private static void AddCount(FaceRecentCounts counts, string cat, int n)
    {
        switch (cat)
        {
            case "P": counts.P += n; break;
            case "L": counts.L += n; break;
            case "LA": counts.LA += n; break;
            default: counts.A += n; break;
        }
    }

    /// <summary>null = all four; "P,A" -> P and A; "-" (or nothing valid) = nobody (every box unticked).</summary>
    internal static string[] ParseRecentStates(string? states)
    {
        if (states is null)
            return RecentCategories;
        var picked = states.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.ToUpperInvariant()).Where(x => RecentCategories.Contains(x)).Distinct().ToArray();
        return picked.Length == 0 ? ["-"] : picked;
    }
}
