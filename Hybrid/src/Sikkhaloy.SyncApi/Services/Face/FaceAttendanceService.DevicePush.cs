using System.Data;
using Microsoft.Data.SqlClient;

namespace Sikkhaloy.SyncApi.Services.Face;

public sealed partial class FaceAttendanceService
{
    /// <summary>Which Device push objects exist (the page's tables are optional): the device table, the punch log, and the per-device TakeAttendance column (Device_Push_Migration.sql item 7).</summary>
    internal readonly record struct PushSchema(bool Device, bool Log, bool Take);

    internal static async Task<PushSchema> PushSchemaAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("""
SELECT CASE WHEN OBJECT_ID(N'dbo.Hybrid_DevicePush_Device', N'U') IS NULL THEN 0 ELSE 1 END,
       CASE WHEN OBJECT_ID(N'dbo.Hybrid_DevicePush_Log', N'U') IS NULL THEN 0 ELSE 1 END,
       CASE WHEN OBJECT_ID(N'dbo.Hybrid_DevicePush_Device', N'U') IS NULL THEN 0 WHEN COL_LENGTH(N'dbo.Hybrid_DevicePush_Device', N'TakeAttendance') IS NULL THEN 0 ELSE 1 END
""", con, tx);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return new PushSchema(reader.GetInt32(0) == 1, reader.GetInt32(1) == 1, reader.GetInt32(2) == 1);
    }

    /// <summary>
    /// SQL fragment: the active Device push devices of a school that TAKE attendance (a device without the per-device switch column always does).
    /// Such a school uses the push path for attendance, whatever the desktop 'Device attendance' toggle says.
    /// </summary>
    internal static string PushTakingDevicesWhere(PushSchema s, string schoolExpr) =>
        $"SchoolID = {schoolExpr} AND IsActive = 1" + (s.Take ? " AND TakeAttendance = 1" : "");

    /// <summary>Does the school have an active registered push device that takes attendance? (used by the auto-absent school selection and the settings page)</summary>
    internal static async Task<bool> HasPushAttendanceDeviceAsync(SqlConnection con, SqlTransaction? tx, int schoolId, CancellationToken ct)
    {
        var s = await PushSchemaAsync(con, tx, ct);
        if (!s.Device)
            return false;
        await using var cmd = new SqlCommand($"SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.Hybrid_DevicePush_Device WHERE {PushTakingDevicesWhere(s, "@SchoolID")}) THEN 1 ELSE 0 END", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
    }

    /// <summary>
    /// Device push as a "desktop handles attendance" signal for auto absent: an active device registered on the Device push page that does NOT take
    /// attendance (its per-device switch is off) pushed punches since <paramref name="from"/>. Its punches are kept but not applied, so the desktop software
    /// reading the same device is what marks attendance, and it marks the absent rows itself. A device that takes attendance is NOT a desktop signal:
    /// the server applied its punches and auto absent must keep running for that school (otherwise the first push punch of the day would switch it off).
    /// False when the device push tables or the per-device switch do not exist (then every device takes attendance).
    /// </summary>
    internal static async Task<bool> HasDevicePushActivityAsync(SqlConnection con, SqlTransaction? tx, int schoolId, DateTime from, CancellationToken ct)
    {
        var s = await PushSchemaAsync(con, tx, ct);
        if (!s.Device || !s.Take)
            return false;
        await using var cmd = new SqlCommand("""
SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.Hybrid_DevicePush_Device
                         WHERE SchoolID = @SchoolID AND IsActive = 1 AND TakeAttendance = 0 AND LastPushAt >= @From) THEN 1 ELSE 0 END
""", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@From", SqlDbType.DateTime).Value = from;
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
    }
}