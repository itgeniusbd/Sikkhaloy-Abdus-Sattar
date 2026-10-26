using System.Data;
using Microsoft.Data.SqlClient;

namespace Sikkhaloy.SyncApi.Services.Face;

public sealed partial class FaceAttendanceService
{
    /// <summary>
    /// Third attendance path as a "device activity" signal for auto absent: an active device registered on the Device push page (Hybrid_DevicePush_Device)
    /// pushed punches since <paramref name="from"/>. A school whose devices send straight to the server is not a tablet-only school, so the server
    /// does not mark absent on its own (same rule as for desktop software). False when the device push tables do not exist.
    /// </summary>
    internal static async Task<bool> HasDevicePushActivityAsync(SqlConnection con, SqlTransaction? tx, int schoolId, DateTime from, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("""
IF OBJECT_ID(N'dbo.Hybrid_DevicePush_Device', N'U') IS NULL
    SELECT 0;
ELSE
    SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.Hybrid_DevicePush_Device
                             WHERE SchoolID = @SchoolID AND IsActive = 1 AND LastPushAt >= @From) THEN 1 ELSE 0 END;
""", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@From", SqlDbType.DateTime).Value = from;
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
    }
}