using System.Data;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.DevicePush;

namespace Sikkhaloy.SyncApi.Services.DevicePush;

// The office side: register a device, edit it, new secret, unmapped PINs, recent punches, reprocess. Every call is for the school of the session.
public sealed partial class DevicePushService
{
    private static DevicePushResult Fail(string error) => new() { Error = error };

    private static bool IsToken(string? mode) => !string.Equals(mode, DevicePushAuth.SerialOnly, StringComparison.OrdinalIgnoreCase);

    public async Task<DevicePushPageDto> ListAsync(SessionSnapshot session, DevicePushSetupDto setup, CancellationToken ct, DateTime? now = null)
    {
        var serverNow = now ?? DateTime.Now;
        var page = new DevicePushPageDto { BackfillDays = Options.BackfillDays, Setup = setup, ServerNow = serverNow };
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await SchemaReadyAsync(con, tx, ct))
            {
                page.SchemaReady = false;
                return page;
            }
            await using var cmd = new SqlCommand("""
SELECT d.DeviceID, d.SerialNumber, d.Name, d.Location, d.IsActive, d.AuthMode, d.AllowedIps, d.ClockOffsetMin, d.CreatedAt, d.LastSeenAt,
       d.LastPushAt, d.LastPushCount, d.TotalPushed, d.ClockSkewSec,
       (SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log AS l WHERE l.DeviceID = d.DeviceID AND l.ReceivedAt >= @Today),
       (SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log AS l WHERE l.DeviceID = d.DeviceID AND l.Result = N'Unmapped')
FROM dbo.Hybrid_DevicePush_Device AS d WHERE d.SchoolID = @School ORDER BY d.IsActive DESC, d.Name, d.DeviceID
""", con, tx);
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
            cmd.Parameters.Add("@Today", SqlDbType.DateTime).Value = serverNow.Date;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                page.Devices.Add(new DevicePushDeviceDto
                {
                    DeviceID = reader.GetInt32(0),
                    SerialNumber = reader.GetString(1),
                    Name = reader.GetString(2),
                    Location = reader.IsDBNull(3) ? null : reader.GetString(3),
                    IsActive = reader.GetBoolean(4),
                    AuthMode = reader.GetByte(5) == 0 ? DevicePushAuth.Token : DevicePushAuth.SerialOnly,
                    AllowedIps = reader.IsDBNull(6) ? null : reader.GetString(6),
                    ClockOffsetMinutes = reader.GetInt16(7),
                    CreatedAt = reader.GetDateTime(8),
                    LastSeenAt = reader.IsDBNull(9) ? null : reader.GetDateTime(9),
                    IsOnline = !reader.IsDBNull(9) && DevicePushOnline.IsOnline(reader.GetDateTime(9), serverNow),
                    LastPushAt = reader.IsDBNull(10) ? null : reader.GetDateTime(10),
                    LastPushCount = reader.GetInt32(11),
                    TotalPushed = reader.GetInt64(12),
                    ClockSkewSeconds = reader.IsDBNull(13) ? null : reader.GetInt32(13),
                    TodayPushed = reader.GetInt32(14),
                    UnmappedCount = reader.GetInt32(15)
                });
            }
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: listing devices failed for school {School}.", session.SchoolID);
            page.LoadError = "dp.err.dbError";
        }
        return page;
    }

    /// <summary>Registers a device under the school and returns its secret once (only the SHA-256 is stored).</summary>
    public async Task<DevicePushCreateResult> CreateAsync(SessionSnapshot session, DevicePushCreateRequest? request, DevicePushSetupDto setup, CancellationToken ct)
    {
        if (request is null)
            return new DevicePushCreateResult { Error = "dp.err.badRequest" };
        var serial = (request.SerialNumber ?? "").Trim();
        var name = (request.Name ?? "").Trim();
        if (!DevicePushProtocol.IsValidSerial(serial))
            return new DevicePushCreateResult { Error = "dp.err.badSerial" };
        if (name.Length is 0 or > 100)
            return new DevicePushCreateResult { Error = "dp.err.badName" };
        if (!DevicePushProtocol.IpListValid(request.AllowedIps))
            return new DevicePushCreateResult { Error = "dp.err.badIp" };
        var offset = Math.Clamp(request.ClockOffsetMinutes, -840, 840);
        var token = DevicePushProtocol.NewToken();
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await SchemaReadyAsync(con, tx, ct))
                return new DevicePushCreateResult { Error = "dp.err.noSchema" };
            await using var cmd = new SqlCommand("""
INSERT INTO dbo.Hybrid_DevicePush_Device (SchoolID, SerialNumber, Name, Location, AuthMode, TokenHash, AllowedIps, ClockOffsetMin, CreatedBy)
OUTPUT INSERTED.DeviceID
VALUES (@School, @Sn, @Name, @Loc, @Mode, @Hash, @Ips, @Offset, @User)
""", con, tx);
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
            cmd.Parameters.Add("@Sn", SqlDbType.NVarChar, 50).Value = serial;
            cmd.Parameters.Add("@Name", SqlDbType.NVarChar, 100).Value = name;
            cmd.Parameters.Add("@Loc", SqlDbType.NVarChar, 200).Value = (object?)Truncate(request.Location?.Trim(), 200) ?? DBNull.Value;
            cmd.Parameters.Add("@Mode", SqlDbType.TinyInt).Value = IsToken(request.AuthMode) ? (byte)0 : (byte)1;
            cmd.Parameters.Add("@Hash", SqlDbType.Binary, 32).Value = DevicePushProtocol.HashToken(token);
            cmd.Parameters.Add("@Ips", SqlDbType.NVarChar, 200).Value = (object?)Truncate(request.AllowedIps?.Trim(), 200) ?? DBNull.Value;
            cmd.Parameters.Add("@Offset", SqlDbType.SmallInt).Value = (short)offset;
            cmd.Parameters.Add("@User", SqlDbType.NVarChar, 100).Value = (object?)Truncate(session.UserName, 100) ?? DBNull.Value;
            var id = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
            return new DevicePushCreateResult { Succeeded = true, DeviceID = id, Token = token, TokenUrl = TokenUrl(setup, token) };
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            return new DevicePushCreateResult { Error = "dp.err.snTaken" };      // an SN belongs to one school only
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: registering a device failed for school {School}.", session.SchoolID);
            return new DevicePushCreateResult { Error = "dp.err.dbError" };
        }
    }

    internal static string TokenUrl(DevicePushSetupDto setup, string token) => setup.BaseUrl.TrimEnd('/') + "/dp/" + token;

    public async Task<DevicePushResult> UpdateAsync(SessionSnapshot session, DevicePushUpdateRequest? request, CancellationToken ct)
    {
        if (request is null || request.DeviceID <= 0)
            return Fail("dp.err.badRequest");
        var name = (request.Name ?? "").Trim();
        if (name.Length is 0 or > 100)
            return Fail("dp.err.badName");
        if (!DevicePushProtocol.IpListValid(request.AllowedIps))
            return Fail("dp.err.badIp");
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            await using var cmd = new SqlCommand("""
UPDATE dbo.Hybrid_DevicePush_Device
SET Name = @Name, Location = @Loc, IsActive = @Active, AuthMode = @Mode, AllowedIps = @Ips, ClockOffsetMin = @Offset
WHERE DeviceID = @Id AND SchoolID = @School
""", con, tx);
            cmd.Parameters.Add("@Name", SqlDbType.NVarChar, 100).Value = name;
            cmd.Parameters.Add("@Loc", SqlDbType.NVarChar, 200).Value = (object?)Truncate(request.Location?.Trim(), 200) ?? DBNull.Value;
            cmd.Parameters.Add("@Active", SqlDbType.Bit).Value = request.IsActive;
            cmd.Parameters.Add("@Mode", SqlDbType.TinyInt).Value = IsToken(request.AuthMode) ? (byte)0 : (byte)1;
            cmd.Parameters.Add("@Ips", SqlDbType.NVarChar, 200).Value = (object?)Truncate(request.AllowedIps?.Trim(), 200) ?? DBNull.Value;
            cmd.Parameters.Add("@Offset", SqlDbType.SmallInt).Value = (short)Math.Clamp(request.ClockOffsetMinutes, -840, 840);
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = request.DeviceID;
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
            return await cmd.ExecuteNonQueryAsync(ct) > 0 ? new DevicePushResult { Succeeded = true } : Fail("dp.err.notFound");
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: updating device {Device} failed.", request.DeviceID);
            return Fail("dp.err.dbError");
        }
    }

    /// <summary>A new secret for the device (the old one stops working at once).</summary>
    public async Task<DevicePushCreateResult> NewTokenAsync(SessionSnapshot session, int deviceId, DevicePushSetupDto setup, CancellationToken ct)
    {
        var token = DevicePushProtocol.NewToken();
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            await using var cmd = new SqlCommand("UPDATE dbo.Hybrid_DevicePush_Device SET TokenHash = @Hash WHERE DeviceID = @Id AND SchoolID = @School", con, tx);
            cmd.Parameters.Add("@Hash", SqlDbType.Binary, 32).Value = DevicePushProtocol.HashToken(token);
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = deviceId;
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
            if (await cmd.ExecuteNonQueryAsync(ct) == 0)
                return new DevicePushCreateResult { Error = "dp.err.notFound" };
            return new DevicePushCreateResult { Succeeded = true, DeviceID = deviceId, Token = token, TokenUrl = TokenUrl(setup, token) };
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: new secret for device {Device} failed.", deviceId);
            return new DevicePushCreateResult { Error = "dp.err.dbError" };
        }
    }

    /// <summary>Deletes a device that never sent anything (a wrong serial number). A device with history can only be switched off.</summary>
    public async Task<DevicePushResult> DeleteAsync(SessionSnapshot session, int deviceId, CancellationToken ct)
    {
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            await using var cmd = new SqlCommand("""
DELETE d FROM dbo.Hybrid_DevicePush_Device AS d
WHERE d.DeviceID = @Id AND d.SchoolID = @School AND d.TotalPushed = 0
  AND NOT EXISTS (SELECT 1 FROM dbo.Hybrid_DevicePush_Log AS l WHERE l.DeviceID = d.DeviceID)
""", con, tx);
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = deviceId;
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
            return await cmd.ExecuteNonQueryAsync(ct) > 0 ? new DevicePushResult { Succeeded = true } : Fail("dp.err.hasHistory");
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: deleting device {Device} failed.", deviceId);
            return Fail("dp.err.dbError");
        }
    }

    /// <summary>PINs that nobody has yet, with how many punches each sent. Give the student / teacher this number as the Device ID, then reprocess.</summary>
    public async Task<DevicePushUnmappedPageDto> UnmappedAsync(SessionSnapshot session, CancellationToken ct)
    {
        var page = new DevicePushUnmappedPageDto();
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await SchemaReadyAsync(con, tx, ct))
                return page;
            await using var cmd = new SqlCommand("""
SELECT TOP (200) l.Pin, COUNT(*), MIN(l.SchoolTime), MAX(l.SchoolTime), MIN(d.Name)
FROM dbo.Hybrid_DevicePush_Log AS l
INNER JOIN dbo.Hybrid_DevicePush_Device AS d ON d.DeviceID = l.DeviceID
WHERE l.SchoolID = @School AND l.Result = N'Unmapped'
GROUP BY l.Pin, l.DeviceID
ORDER BY MAX(l.SchoolTime) DESC
""", con, tx);
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                page.Items.Add(new DevicePushUnmappedDto
                {
                    Pin = reader.GetInt32(0), Count = reader.GetInt32(1), FirstAt = reader.GetDateTime(2), LastAt = reader.GetDateTime(3),
                    DeviceName = reader.GetString(4)
                });
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: unmapped list failed for school {School}.", session.SchoolID);
            page.LoadError = "dp.err.dbError";
        }
        return page;
    }

    public async Task<DevicePushRecentPageDto> RecentAsync(SessionSnapshot session, int take, CancellationToken ct)
    {
        var page = new DevicePushRecentPageDto();
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await SchemaReadyAsync(con, tx, ct))
                return page;
            await using var cmd = new SqlCommand("""
SELECT TOP (@Take) l.SchoolTime, l.Pin, l.Result, l.Reason, d.Name
FROM dbo.Hybrid_DevicePush_Log AS l
INNER JOIN dbo.Hybrid_DevicePush_Device AS d ON d.DeviceID = l.DeviceID
WHERE l.SchoolID = @School ORDER BY l.LogID DESC
""", con, tx);
            cmd.Parameters.Add("@Take", SqlDbType.Int).Value = Math.Clamp(take, 1, 200);
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                page.Items.Add(new DevicePushRecentDto
                {
                    SchoolTime = reader.GetDateTime(0), Pin = reader.GetInt32(1), Result = reader.GetString(2),
                    Reason = reader.IsDBNull(3) ? null : reader.GetString(3), DeviceName = reader.GetString(4)
                });
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: recent list failed for school {School}.", session.SchoolID);
            page.LoadError = "dp.err.dbError";
        }
        return page;
    }

    /// <summary>
    /// Tries again the punches that could not be applied: PIN not mapped yet (Unmapped), device clock offset fixed since (Future), attendance switched
    /// back on (Disabled). Same decision and notification code as a new push (old punches: attendance only, no SMS / push outside the window).
    /// <paramref name="shared"/> / <paramref name="tx"/> are for tests.
    /// </summary>
    internal async Task<DevicePushResult> ReprocessAsync(
        SessionSnapshot session, DateTime now, CancellationToken ct, SqlConnection? shared = null, SqlTransaction? outer = null)
    {
        shared ??= TestConnection;
        outer ??= TestTransaction;
        SqlConnection? own = null;
        try
        {
            var con = shared;
            if (con is null)
            {
                own = _connections.Create();
                await own.OpenAsync(ct);
                con = own;
            }
            if (!await SchemaReadyAsync(con, outer, ct))
                return Fail("dp.err.noSchema");
            var rows = new List<(long LogId, int Pin, DateTime DeviceTime, int Offset)>();
            await using (var cmd = new SqlCommand("""
SELECT TOP (2000) l.LogID, l.Pin, l.DeviceTime, d.ClockOffsetMin
FROM dbo.Hybrid_DevicePush_Log AS l
INNER JOIN dbo.Hybrid_DevicePush_Device AS d ON d.DeviceID = l.DeviceID
WHERE l.SchoolID = @School AND l.Result IN (N'Unmapped', N'Future', N'Disabled')
ORDER BY l.DeviceTime, l.LogID
""", con, outer))
            {
                cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    rows.Add((reader.GetInt64(0), reader.GetInt32(1), reader.GetDateTime(2), reader.GetInt16(3)));
            }

            var applied = 0;
            foreach (var row in rows)
            {
                var schoolTime = row.DeviceTime.AddMinutes(-row.Offset);
                var tx = outer ?? (SqlTransaction)await con.BeginTransactionAsync(ct);
                try
                {
                    var outcome = await EvaluateAsync(con, tx, session.SchoolID, row.Pin, schoolTime, now, ct);
                    await using (var upd = new SqlCommand("""
UPDATE dbo.Hybrid_DevicePush_Log
SET SchoolTime = @ST, Result = @Result, Reason = @Reason, UserType = @UserType, PersonID = @Person, RecordID = @Record
WHERE LogID = @Id
""", con, tx))
                    {
                        upd.Parameters.Add("@ST", SqlDbType.DateTime).Value = schoolTime;
                        upd.Parameters.Add("@Result", SqlDbType.VarChar, 16).Value = outcome.Result;
                        upd.Parameters.Add("@Reason", SqlDbType.VarChar, 24).Value = (object?)Truncate(outcome.Reason, 24) ?? DBNull.Value;
                        upd.Parameters.Add("@UserType", SqlDbType.Char, 1).Value = (object?)outcome.UserType ?? DBNull.Value;
                        upd.Parameters.Add("@Person", SqlDbType.Int).Value = outcome.PersonId > 0 ? outcome.PersonId : DBNull.Value;
                        upd.Parameters.Add("@Record", SqlDbType.Int).Value = outcome.RecordId > 0 ? outcome.RecordId : DBNull.Value;
                        upd.Parameters.Add("@Id", SqlDbType.BigInt).Value = row.LogId;
                        await upd.ExecuteNonQueryAsync(ct);
                    }
                    if (outer is null)
                        await tx.CommitAsync(ct);
                    if (outcome.Result == DevicePushResults.Applied)
                    {
                        applied++;
                        if (outcome.Notice is not null)
                            NoticeSink(outcome.Notice);
                    }
                }
                catch
                {
                    if (outer is null)
                        await tx.RollbackAsync(ct);
                    throw;
                }
                finally
                {
                    if (outer is null)
                        await tx.DisposeAsync();
                }
            }
            return new DevicePushResult { Succeeded = true, Count = applied };
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: reprocess failed for school {School}.", session.SchoolID);
            return Fail("dp.err.dbError");
        }
        finally
        {
            if (own is not null)
                await own.DisposeAsync();
        }
    }
}