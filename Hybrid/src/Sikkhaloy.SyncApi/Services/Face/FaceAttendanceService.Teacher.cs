using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Face;

namespace Sikkhaloy.SyncApi.Services.Face;

public sealed partial class FaceAttendanceService
{
    /// <summary>Everything the teacher's phone needs for the punch screen: geofence, rules, own enrolled faces, today's state.</summary>
    public async Task<FaceMyStatusDto> GetMyStatusAsync(SessionSnapshot session, CancellationToken ct)
    {
        if (!session.IsTeacher || session.EmployeeID <= 0)
            return new FaceMyStatusDto { Error = "face.notTeacher" };
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            if (!await SchemaReadyAsync(con, ct))
                return new FaceMyStatusDto { Error = "face.noSchema" };
            var settings = await LoadSettingsAsync(con, null, session.SchoolID, ct);
            var dto = new FaceMyStatusDto
            {
                Enabled = settings.TeacherPhoneEnabled && settings.GeofenceSet,
                Latitude = settings.Latitude,
                Longitude = settings.Longitude,
                RadiusMeters = settings.RadiusMeters,
                Liveness = settings.TeacherLiveness,
                LivenessMode = settings.LivenessMode,
                MaxDistance = settings.MaxDistance,
                ProofSkipScore = ProofPolicy.ClientSkipScore(settings.MaxDistance, settings.LowScoreMargin),
                ProofSamplePercent = ProofPolicy.SamplePercent
            };
            if (!settings.TeacherPhoneEnabled)
                dto.Error = "face.phoneOff";
            else if (!settings.GeofenceSet)
                dto.Error = "face.noGeofence";

            await using (var cmd = new SqlCommand("""
SELECT TOP (1) LTRIM(RTRIM(ISNULL(FirstName, N'') + N' ' + ISNULL(LastName, N''))), ISNULL(ID, N'')
FROM dbo.VW_Emp_Info WHERE EmployeeID = @Id AND SchoolID = @SchoolID
""", con))
            {
                cmd.Parameters.Add("@Id", SqlDbType.Int).Value = session.EmployeeID;
                cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    dto.Name = reader.GetString(0).Trim();
                    dto.Code = reader.GetString(1).Trim();
                }
            }

            foreach (var descriptor in await LoadDescriptorsAsync(con, session.SchoolID, FaceKinds.Teacher, session.EmployeeID, ct))
                dto.Descriptors.Add(Convert.ToBase64String(FaceMath.ToBytes(descriptor)));
            if (dto.Descriptors.Count == 0 && dto.Error is null)
                dto.Error = "face.notEnrolled";

            await using (var today = new SqlCommand("""
SELECT TOP (1) AttendanceStatus, EntryTime, ExitTime FROM dbo.Employee_Attendance_Record
WHERE SchoolID = @SchoolID AND EmployeeID = @Id AND AttendanceDate = CAST(GETDATE() AS date)
ORDER BY Employee_Attendance_RecordID
""", con))
            {
                today.Parameters.Add("@Id", SqlDbType.Int).Value = session.EmployeeID;
                today.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                await using var reader = await today.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct) && !reader.IsDBNull(0) && !reader.IsDBNull(1))
                {
                    var entry = ((TimeSpan)reader.GetValue(1)).ToString(@"hh\:mm", CultureInfo.InvariantCulture);
                    dto.Today = reader.GetString(0).Trim() + " " + entry
                        + (reader.IsDBNull(2) ? "" : "|" + ((TimeSpan)reader.GetValue(2)).ToString(@"hh\:mm", CultureInfo.InvariantCulture));
                }
            }
            await using (var all = new SqlCommand("""
SELECT ISNULL(r.Attendance_ScheduleID, 0), ISNULL(LTRIM(RTRIM(s.ScheduleName)), N''), r.AttendanceStatus, r.EntryTime, r.ExitTime
FROM dbo.Employee_Attendance_Record AS r
LEFT JOIN dbo.Attendance_Schedule AS s ON s.ScheduleID = r.Attendance_ScheduleID AND s.SchoolID = r.SchoolID
WHERE r.SchoolID = @SchoolID AND r.EmployeeID = @Id AND r.AttendanceDate = CAST(GETDATE() AS date)
  AND r.AttendanceStatus IS NOT NULL AND r.EntryTime IS NOT NULL
ORDER BY r.EntryTime, r.Employee_Attendance_RecordID
""", con))
            {
                all.Parameters.Add("@Id", SqlDbType.Int).Value = session.EmployeeID;
                all.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                await using var reader = await all.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    dto.TodaySchedules.Add(new FaceMyScheduleDto
                    {
                        ScheduleId = reader.GetInt32(0), Name = reader.GetString(1), Status = reader.GetString(2).Trim(),
                        In = ((TimeSpan)reader.GetValue(3)).ToString(@"hh\:mm", CultureInfo.InvariantCulture),
                        Out = reader.IsDBNull(4) ? null : ((TimeSpan)reader.GetValue(4)).ToString(@"hh\:mm", CultureInfo.InvariantCulture)
                    });
            }
            return dto;
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face my-status failed.");
            return new FaceMyStatusDto { Error = "face.dbError" };
        }
    }
}
