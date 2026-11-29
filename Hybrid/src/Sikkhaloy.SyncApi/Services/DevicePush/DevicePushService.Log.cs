using System.Data;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.DevicePush;

namespace Sikkhaloy.SyncApi.Services.DevicePush;

// Stored punches (Hybrid_DevicePush_Log) the office can clean up: delete one, delete the stuck ones in bulk, process one. Every statement is limited to the
// SchoolID of the session. A punch that became attendance (Applied / Duplicate, or RecordID set) is never removed by the bulk delete; the single delete removes
// its log line only after an explicit IncludeApplied. The attendance records themselves are never touched here.
public sealed partial class DevicePushService
{
    private static readonly string StuckList = string.Join(", ", DevicePushResults.Stuck.Select(r => "N'" + r + "'"));

    /// <summary>Counts of the stuck punches (not applied: Unmapped, Future, Disabled, TooOld, Rejected) by result, reason and device, deleted devices included.</summary>
    public async Task<DevicePushStuckDto> StuckAsync(SessionSnapshot session, CancellationToken ct)
    {
        var page = new DevicePushStuckDto();
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await SchemaReadyAsync(con, tx, ct))
                return page;
            var takeColumn = await TakeColumnReadyAsync(con, tx, ct);
            await using var cmd = new SqlCommand($"""
SELECT l.Result, ISNULL(l.Reason, N''), l.DeviceID, ISNULL(MAX(d.Name), N''), MAX(CASE WHEN d.DeviceID IS NULL THEN 1 ELSE 0 END),
       MAX(CASE WHEN d.DeviceID IS NOT NULL AND {(takeColumn ? "d.TakeAttendance = 0" : "1 = 0")} THEN 1 ELSE 0 END), COUNT(*)
FROM dbo.Hybrid_DevicePush_Log AS l
LEFT JOIN dbo.Hybrid_DevicePush_Device AS d ON d.DeviceID = l.DeviceID AND d.SchoolID = l.SchoolID
WHERE l.SchoolID = @School AND l.RecordID IS NULL AND l.Result IN ({StuckList})
GROUP BY l.Result, ISNULL(l.Reason, N''), l.DeviceID
ORDER BY COUNT(*) DESC, l.Result, l.DeviceID
""", con, tx);
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var result = reader.GetString(0);
                var switchOff = reader.GetInt32(5) == 1 && result == DevicePushResults.Disabled;
                page.Groups.Add(new DevicePushStuckGroupDto
                {
                    Result = result,
                    Reason = reader.GetString(1) is { Length: > 0 } reason ? reason : null,
                    DeviceId = reader.GetInt32(2),
                    DeviceName = reader.GetString(3),
                    DeviceDeleted = reader.GetInt32(4) == 1,
                    Count = reader.GetInt32(6),
                    CanProcess = DevicePushResults.IsProcessable(result) && !switchOff
                });
            }
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: stuck punch counts failed for school {School}.", session.SchoolID);
            page.LoadError = "dp.err.dbError";
        }
        return page;
    }

    /// <summary>Delete chosen stored punches of this school. Applied / Duplicate / RecordID rows only with <see cref="DevicePushLogIdsRequest.IncludeApplied"/>.</summary>
    public async Task<DevicePushResult> DeleteLogsAsync(SessionSnapshot session, DevicePushLogIdsRequest? request, CancellationToken ct)
    {
        var ids = (request?.LogIds ?? []).Where(i => i > 0).Distinct().Take(500).ToList();
        if (ids.Count == 0)
            return new DevicePushResult { Succeeded = true };
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await SchemaReadyAsync(con, tx, ct))
                return Fail("dp.err.noSchema");
            var protect = request!.IncludeApplied ? "" : $" AND RecordID IS NULL AND Result NOT IN (N'{DevicePushResults.Applied}', N'{DevicePushResults.Duplicate}')";
            await using var cmd = new SqlCommand($"DELETE FROM dbo.Hybrid_DevicePush_Log WHERE SchoolID = @School AND LogID IN ({string.Join(",", ids)}){protect}", con, tx);
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
            var deleted = await cmd.ExecuteNonQueryAsync(ct);
            return new DevicePushResult { Succeeded = true, Count = deleted, Skipped = ids.Count - deleted };
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: deleting punches failed for school {School}.", session.SchoolID);
            return Fail("dp.err.dbError");
        }
    }

    /// <summary>Delete the stuck punches of this school that match the filters. Never an applied punch, never a row with a RecordID.</summary>
    public async Task<DevicePushResult> PurgeStuckAsync(SessionSnapshot session, DevicePushPurgeRequest? request, CancellationToken ct)
    {
        request ??= new DevicePushPurgeRequest();
        if (request.Result is { Length: > 0 } result && !DevicePushResults.Stuck.Contains(result))
            return Fail("dp.err.badFilter");
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await SchemaReadyAsync(con, tx, ct))
                return Fail("dp.err.noSchema");
            var sql = $"""
DELETE l
FROM dbo.Hybrid_DevicePush_Log AS l
LEFT JOIN dbo.Hybrid_DevicePush_Device AS d ON d.DeviceID = l.DeviceID AND d.SchoolID = l.SchoolID
WHERE l.SchoolID = @School AND l.RecordID IS NULL AND l.Result IN ({StuckList})
""";
            await using var cmd = new SqlCommand(sql, con, tx);
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
            if (request.Result is { Length: > 0 } r)
            {
                cmd.CommandText += " AND l.Result = @Result";
                cmd.Parameters.Add("@Result", SqlDbType.VarChar, 16).Value = r;
            }
            if (request.EmptyReason)
                cmd.CommandText += " AND ISNULL(l.Reason, N'') = N''";
            else if (request.Reason is { Length: > 0 } reason)
            {
                cmd.CommandText += " AND ISNULL(l.Reason, N'') = @Reason";
                cmd.Parameters.Add("@Reason", SqlDbType.VarChar, 24).Value = reason.Length > 24 ? reason[..24] : reason;
            }
            if (request.DeviceId is { } deviceId)
            {
                cmd.CommandText += " AND l.DeviceID = @Device";
                cmd.Parameters.Add("@Device", SqlDbType.Int).Value = deviceId;
            }
            if (request.OnlyDeletedDevices)
                cmd.CommandText += " AND d.DeviceID IS NULL";
            var deleted = await cmd.ExecuteNonQueryAsync(ct);
            return new DevicePushResult { Succeeded = true, Count = deleted };
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: deleting stuck punches failed for school {School}.", session.SchoolID);
            return Fail("dp.err.dbError");
        }
    }
}