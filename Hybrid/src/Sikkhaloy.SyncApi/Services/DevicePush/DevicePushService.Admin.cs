using System.Data;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.DevicePush;
using Sikkhaloy.SyncApi.Services.Face;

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
            var takeColumn = await TakeColumnReadyAsync(con, tx, ct);
            page.PushToggleReady = takeColumn;
            await using var cmd = new SqlCommand($"""
SELECT d.DeviceID, d.SerialNumber, d.Name, d.Location, d.IsActive, d.AuthMode, d.AllowedIps, d.ClockOffsetMin, d.CreatedAt, d.LastSeenAt,
       d.LastPushAt, d.LastPushCount, d.TotalPushed, d.ClockSkewSec,
       (SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log AS l WHERE l.DeviceID = d.DeviceID AND l.ReceivedAt >= @Today),
       (SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log AS l WHERE l.DeviceID = d.DeviceID AND l.Result = N'Unmapped'),
       {(takeColumn ? "d.TakeAttendance" : "CAST(1 AS bit)")},
       (SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log AS l WHERE l.DeviceID = d.DeviceID AND l.Result = N'Disabled')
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
                    UnmappedCount = reader.GetInt32(15),
                    TakeAttendance = reader.GetBoolean(16),
                    DisabledCount = reader.GetInt32(17)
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
        var shortCode = request.ShortCode && IsToken(request.AuthMode) ? DevicePushProtocol.NewShortCode() : null;
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await SchemaReadyAsync(con, tx, ct))
                return new DevicePushCreateResult { Error = "dp.err.noSchema" };
            if (shortCode is not null && !await ShortColumnReadyAsync(con, tx, ct))
                return new DevicePushCreateResult { Error = "dp.err.shortNeedsSql" };
            await using var cmd = new SqlCommand($"""
INSERT INTO dbo.Hybrid_DevicePush_Device (SchoolID, SerialNumber, Name, Location, AuthMode, TokenHash, AllowedIps, ClockOffsetMin, CreatedBy{(shortCode is null ? "" : ", ShortCodeHash")})
OUTPUT INSERTED.DeviceID
VALUES (@School, @Sn, @Name, @Loc, @Mode, @Hash, @Ips, @Offset, @User{(shortCode is null ? "" : ", @Short")})
""", con, tx);
            if (shortCode is not null)
                cmd.Parameters.Add("@Short", SqlDbType.Binary, 32).Value = DevicePushProtocol.HashShortCode(serial, shortCode);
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
            return new DevicePushCreateResult
            {
                Succeeded = true, DeviceID = id, Token = token, TokenUrl = TokenUrl(setup, token),
                ShortCode = shortCode, ShortAddress = shortCode is null ? null : ShortAddress(setup, shortCode)
            };
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            // An SN belongs to one school at a time. Your own school: say so. Another school: only say it is taken (never which school);
            // that school has to delete the device on its Device push page, then the SN is free.
            return new DevicePushCreateResult { Error = await OwnsSerialAsync(session.SchoolID, serial, ct) ? "dp.err.snOwn" : "dp.err.snTaken" };
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: registering a device failed for school {School}.", session.SchoolID);
            return new DevicePushCreateResult { Error = "dp.err.dbError" };
        }
    }

    private async Task<bool> OwnsSerialAsync(int schoolId, string serial, CancellationToken ct)
    {
        try
        {
            await using var lease = await LeaseAsync(ct);
            await using var cmd = new SqlCommand("SELECT 1 FROM dbo.Hybrid_DevicePush_Device WHERE SerialNumber = @Sn AND SchoolID = @School", lease.Con, lease.Tx);
            cmd.Parameters.Add("@Sn", SqlDbType.NVarChar, 50).Value = serial;
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = schoolId;
            return await cmd.ExecuteScalarAsync(ct) is not null;
        }
        catch (SqlException)
        {
            return false;
        }
    }

    internal static string TokenUrl(DevicePushSetupDto setup, string token) => setup.BaseUrl.TrimEnd('/') + "/dp/" + token;

    /// <summary>The string to type as the server address on the device for a short code: the host (and a non-standard port) without the scheme, then /dp/CODE.</summary>
    internal static string ShortAddress(DevicePushSetupDto setup, string shortCode)
    {
        var bare = setup.BaseUrl.TrimEnd('/');
        var at = bare.IndexOf("://", StringComparison.Ordinal);
        if (at >= 0)
            bare = bare[(at + 3)..];
        return bare + "/dp/" + shortCode;
    }

    public async Task<DevicePushResult> UpdateAsync(SessionSnapshot session, DevicePushUpdateRequest? request, CancellationToken ct, DateTime? now = null)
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
            var takeColumn = await TakeColumnReadyAsync(con, tx, ct);
            if (!takeColumn && !request.TakeAttendance)
                return Fail("dp.err.noSchema");      // switching a device's attendance off needs Device_Push_Migration.sql item 7
            int? offsetBefore = null;
            var takeBefore = true;
            await using (var old = new SqlCommand($"""SELECT ClockOffsetMin, {(takeColumn ? "TakeAttendance" : "CAST(1 AS bit)")} FROM dbo.Hybrid_DevicePush_Device WHERE DeviceID = @Id AND SchoolID = @School""", con, tx))
            {
                old.Parameters.Add("@Id", SqlDbType.Int).Value = request.DeviceID;
                old.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
                await using var was = await old.ExecuteReaderAsync(ct);
                if (await was.ReadAsync(ct))
                {
                    offsetBefore = was.GetInt16(0);
                    takeBefore = was.GetBoolean(1);
                }
            }
            await using var cmd = new SqlCommand($"""
UPDATE dbo.Hybrid_DevicePush_Device
SET Name = @Name, Location = @Loc, IsActive = @Active, AuthMode = @Mode, AllowedIps = @Ips, ClockOffsetMin = @Offset{(takeColumn ? ", TakeAttendance = @Take" : "")}
WHERE DeviceID = @Id AND SchoolID = @School
""", con, tx);
            if (takeColumn)
                cmd.Parameters.Add("@Take", SqlDbType.Bit).Value = request.TakeAttendance;
            cmd.Parameters.Add("@Name", SqlDbType.NVarChar, 100).Value = name;
            cmd.Parameters.Add("@Loc", SqlDbType.NVarChar, 200).Value = (object?)Truncate(request.Location?.Trim(), 200) ?? DBNull.Value;
            cmd.Parameters.Add("@Active", SqlDbType.Bit).Value = request.IsActive;
            cmd.Parameters.Add("@Mode", SqlDbType.TinyInt).Value = IsToken(request.AuthMode) ? (byte)0 : (byte)1;
            cmd.Parameters.Add("@Ips", SqlDbType.NVarChar, 200).Value = (object?)Truncate(request.AllowedIps?.Trim(), 200) ?? DBNull.Value;
            cmd.Parameters.Add("@Offset", SqlDbType.SmallInt).Value = (short)Math.Clamp(request.ClockOffsetMinutes, -840, 840);
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = request.DeviceID;
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
            if (await cmd.ExecuteNonQueryAsync(ct) == 0)
                return Fail("dp.err.notFound");
            var saved = new DevicePushResult { Succeeded = true };
            // A new clock offset: the punches that were refused for a wrong clock (Future) are tried again at once with the corrected time,
            // so nothing waits for somebody to press a button. Old ones only become attendance (the SMS window rule still applies).
            // The same when the device's attendance is switched back on: the punches kept as DeviceOff are evaluated again.
            var turnedOn = takeColumn && !takeBefore && request.TakeAttendance;
            if (turnedOn || (offsetBefore is int b && b != Math.Clamp(request.ClockOffsetMinutes, -840, 840)))
            {
                try
                {
                    var again = await ReprocessAsync(session, now ?? DateTime.Now, ct);
                    if (again.Succeeded)
                        saved.Count = again.Count;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogWarning(ex, "Device push: reprocess after a clock offset / attendance switch change failed for device {Device}.", request.DeviceID);
                }
            }
            return saved;
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: updating device {Device} failed.", request.DeviceID);
            return Fail("dp.err.dbError");
        }
    }

    /// <summary>A new secret for the device (the old one stops working at once).</summary>
    public async Task<DevicePushCreateResult> NewTokenAsync(SessionSnapshot session, int deviceId, DevicePushSetupDto setup, CancellationToken ct, bool withShortCode = false)
    {
        var token = DevicePushProtocol.NewToken();
        var shortCode = withShortCode ? DevicePushProtocol.NewShortCode() : null;
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            var shortColumn = await ShortColumnReadyAsync(con, tx, ct);
            if (shortCode is not null && !shortColumn)
                return new DevicePushCreateResult { Error = "dp.err.shortNeedsSql" };
            string? serial;
            await using (var find = new SqlCommand("SELECT SerialNumber FROM dbo.Hybrid_DevicePush_Device WHERE DeviceID = @Id AND SchoolID = @School", con, tx))
            {
                find.Parameters.Add("@Id", SqlDbType.Int).Value = deviceId;
                find.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
                serial = await find.ExecuteScalarAsync(ct) as string;
            }
            if (serial is null)
                return new DevicePushCreateResult { Error = "dp.err.notFound" };
            // a new secret replaces BOTH: the old long secret and any old short code stop working; the short code only exists again when asked for
            await using var cmd = new SqlCommand($"UPDATE dbo.Hybrid_DevicePush_Device SET TokenHash = @Hash{(shortColumn ? ", ShortCodeHash = @Short" : "")} WHERE DeviceID = @Id AND SchoolID = @School", con, tx);
            cmd.Parameters.Add("@Hash", SqlDbType.Binary, 32).Value = DevicePushProtocol.HashToken(token);
            if (shortColumn)
                cmd.Parameters.Add("@Short", SqlDbType.Binary, 32).Value = shortCode is null ? DBNull.Value : DevicePushProtocol.HashShortCode(serial, shortCode);
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = deviceId;
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
            if (await cmd.ExecuteNonQueryAsync(ct) == 0)
                return new DevicePushCreateResult { Error = "dp.err.notFound" };
            return new DevicePushCreateResult
            {
                Succeeded = true, DeviceID = deviceId, Token = token, TokenUrl = TokenUrl(setup, token),
                ShortCode = shortCode, ShortAddress = shortCode is null ? null : ShortAddress(setup, shortCode)
            };
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: new secret for device {Device} failed.", deviceId);
            return new DevicePushCreateResult { Error = "dp.err.dbError" };
        }
    }

    /// <summary>
    /// Removes the device from the school and frees its serial number: the same device can then be registered by another school (or again by this one).
    /// The raw punch log rows stay (they carry the school id, so the school's history and the replay guard are intact; a device id is never reused). The
    /// attendance rows the punches made are not touched. Only the owning school can delete; another school's id finds nothing.
    /// </summary>
    public async Task<DevicePushResult> DeleteAsync(SessionSnapshot session, int deviceId, CancellationToken ct)
    {
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            await using var cmd = new SqlCommand("DELETE FROM dbo.Hybrid_DevicePush_Device WHERE DeviceID = @Id AND SchoolID = @School", con, tx);
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = deviceId;
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
            _lastTouch.TryRemove(deviceId, out _);
            return await cmd.ExecuteNonQueryAsync(ct) > 0 ? new DevicePushResult { Succeeded = true } : Fail("dp.err.notFound");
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

    /// <summary>
    /// Newest punches of the school. <paramref name="scope"/>: null = every result (the original list); "today" = only the punches that became attendance (Applied) on
    /// today's school date, ONE per attendance record (its latest punch: an entry and the exit of the same record are one card, the exit one tags it); "stuck" = only the punches that are still waiting (the Stuck results). An older server ignores the scope, the page then filters the list itself.
    /// </summary>
    public async Task<DevicePushRecentPageDto> RecentAsync(SessionSnapshot session, int take, CancellationToken ct, string? scope = null, DateTime? now = null)
    {
        var page = new DevicePushRecentPageDto();
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await SchemaReadyAsync(con, tx, ct))
                return page;
            var takeColumn = await TakeColumnReadyAsync(con, tx, ct);
            var scopeSql = scope switch
            {
                "today" => $" AND l.Result = N'{DevicePushResults.Applied}' AND l.SchoolTime >= @Today AND l.SchoolTime < DATEADD(day, 1, @Today)"
                + $" AND (l.RecordID IS NULL OR l.LogID = (SELECT MAX(l2.LogID) FROM dbo.Hybrid_DevicePush_Log AS l2 WHERE l2.SchoolID = l.SchoolID AND ISNULL(l2.UserType, N'') = ISNULL(l.UserType, N'') AND l2.RecordID = l.RecordID AND l2.Result = N'{DevicePushResults.Applied}' AND l2.SchoolTime >= @Today AND l2.SchoolTime < DATEADD(day, 1, @Today)))",   // one card per attendance record: its latest punch (entry, then exit)
                "stuck" => " AND l.Result IN (" + string.Join(", ", DevicePushResults.Stuck.Select(r => "N'" + r + "'")) + ")",   // constants, never user text
                _ => ""
            };
            await using var cmd = new SqlCommand($"""
SELECT TOP (@Take) l.SchoolTime, l.Pin, l.Result, l.Reason, ISNULL(d.Name, N''), l.ReceivedAt, l.UserType, l.PersonID,
       l.LogID, l.RecordID, d.DeviceID, {(takeColumn ? "d.TakeAttendance" : "CAST(1 AS bit)")}
FROM dbo.Hybrid_DevicePush_Log AS l
LEFT JOIN dbo.Hybrid_DevicePush_Device AS d ON d.DeviceID = l.DeviceID AND d.SchoolID = l.SchoolID
WHERE l.SchoolID = @School{scopeSql} ORDER BY l.LogID DESC
""", con, tx);
            if (scope == "today")
                cmd.Parameters.Add("@Today", SqlDbType.DateTime).Value = (now ?? DateTime.Now).Date;
            cmd.Parameters.Add("@Take", SqlDbType.Int).Value = Math.Clamp(take, 1, 200);
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
            var facts = new List<(DateTime Received, string? UserType, int PersonId)>();
            var records = new List<int>();
            await using (var reader = await cmd.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    page.Items.Add(new DevicePushRecentDto
                    {
                        SchoolTime = reader.GetDateTime(0), Pin = reader.GetInt32(1), Result = reader.GetString(2),
                        Reason = reader.IsDBNull(3) ? null : reader.GetString(3), DeviceName = reader.GetString(4),
                        LogId = reader.GetInt64(8), DeviceDeleted = reader.IsDBNull(10),
                        IsProtected = DevicePushResults.IsProtected(reader.GetString(2)) || !reader.IsDBNull(9)
                    });
                    var last = page.Items[^1];
                    var switchOff = !reader.IsDBNull(10) && !reader.GetBoolean(11) && last.Result == DevicePushResults.Disabled;
                    last.CanProcess = DevicePushResults.IsProcessable(last.Result) && reader.IsDBNull(9) && !switchOff;
                    facts.Add((reader.GetDateTime(5), reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? 0 : reader.GetInt32(7)));
                    records.Add(reader.IsDBNull(9) ? 0 : reader.GetInt32(9));
                }
            }
            try
            {
                // rows stored before the exact reasons existed say only "PersonNotFound": work the cause out now (the same check a reprocess stores)
                var diagnosed = new Dictionary<(string?, int), string>();
                for (var i = 0; i < page.Items.Count; i++)
                {
                    if (page.Items[i].Reason != "PersonNotFound" || facts[i].PersonId <= 0)
                        continue;
                    var key = (facts[i].UserType, facts[i].PersonId);
                    if (!diagnosed.TryGetValue(key, out var code))
                        diagnosed[key] = code = await DiagnosePersonAsync(con, tx, session.SchoolID, key.Item1, key.Item2, ct);
                    page.Items[i].Reason = code;
                }
            }
            catch (SqlException ex)
            {
                _log.LogWarning(ex, "Device push: could not work out why a person was not found for school {School}.", session.SchoolID);
            }
            try
            {
                await FillPeopleAsync(con, tx, session.SchoolID, page.Items, facts, ct);
                page.PeopleReady = true;
            }
            catch (SqlException ex)
            {
                _log.LogWarning(ex, "Device push: could not read the names of the recent punches for school {School}.", session.SchoolID);   // cards fall back to "ID n"
            }
            try
            {
                await FillAttendanceAsync(con, tx, session.SchoolID, page.Items, facts, records, ct);
                page.StatusReady = true;
            }
            catch (SqlException ex)
            {
                _log.LogWarning(ex, "Device push: could not read the attendance status of the recent punches for school {School}.", session.SchoolID);   // cards fall back to the punch result
            }
            try
            {
                await FillNoMessageAsync(con, tx, session.SchoolID, page.Items, facts, ct);
            }
            catch (SqlException ex)
            {
                _log.LogWarning(ex, "Device push: could not work out the no-message reasons for school {School}.", session.SchoolID);   // the list itself is still fine
            }
            if (scope == "today")
            {
                try
                {
                    await AddRecordOnlyAsync(con, tx, session.SchoolID, (now ?? DateTime.Now).Date, page, ct);
                }
                catch (SqlException ex)
                {
                    _log.LogWarning(ex, "Device push: could not add today's records without a punch for school {School}.", session.SchoolID);   // the punch cards are still fine
                }
            }
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: recent list failed for school {School}.", session.SchoolID);
            page.LoadError = "dp.err.dbError";
        }
        return page;
    }

    private const int RecordOnlyCap = 150;

    /// <summary>
    /// "Today" list: today's attendance records of this school that have no device punch at all (no log row points at them) - auto absent, manual and Face records -
    /// so a student who is Absent (or Late Abs) shows up although nothing was ever punched. Read only, one batch query per table limited to the school and
    /// the day, absent / late-absent first, at most <see cref="RecordOnlyCap"/> per table; names, photo, status, schedule and times come from the same helpers as
    /// the punch cards. Leave / Bunk records are not shown (they are not one of the four outcomes). The cards are merged into the list by their entry time; the ones
    /// without an entry time (absent) go last. A record that already has a punch card is never added twice (the query skips every record a log row points at).
    /// </summary>
    internal static async Task AddRecordOnlyAsync(SqlConnection con, SqlTransaction? tx, int schoolId, DateTime today, DevicePushRecentPageDto page, CancellationToken ct)
    {
        var extra = new List<DevicePushRecentDto>();
        var facts = new List<(DateTime Received, string? UserType, int PersonId)>();
        var records = new List<int>();
        foreach (var student in new[] { true, false })
        {
            var sql = student
                ? """
SELECT TOP (@Cap) r.AttendanceRecordID, r.StudentID, r.EntryTime, CONVERT(int, ISNULL(r.IsFromDevice, 0))
FROM dbo.Attendance_Record AS r
WHERE r.SchoolID = @School AND r.AttendanceDate = @Today AND r.Attendance IN (N'Pre', N'Late', N'Late Abs', N'Abs')
  AND NOT EXISTS (SELECT 1 FROM dbo.Hybrid_DevicePush_Log AS l WHERE l.SchoolID = r.SchoolID AND l.UserType = 'S' AND l.RecordID = r.AttendanceRecordID)
ORDER BY CASE WHEN r.Attendance IN (N'Abs', N'Late Abs') THEN 0 ELSE 1 END, r.EntryTime DESC, r.AttendanceRecordID DESC
"""
                : """
SELECT TOP (@Cap) r.Employee_Attendance_RecordID, r.EmployeeID, r.EntryTime, CONVERT(int, ISNULL(r.IsFromDevice, 0))
FROM dbo.Employee_Attendance_Record AS r
WHERE r.SchoolID = @School AND r.AttendanceDate = @Today AND r.AttendanceStatus IN (N'Pre', N'Late', N'Late Abs', N'Abs')
  AND NOT EXISTS (SELECT 1 FROM dbo.Hybrid_DevicePush_Log AS l WHERE l.SchoolID = r.SchoolID AND l.UserType = 'E' AND l.RecordID = r.Employee_Attendance_RecordID)
ORDER BY CASE WHEN r.AttendanceStatus IN (N'Abs', N'Late Abs') THEN 0 ELSE 1 END, r.EntryTime DESC, r.Employee_Attendance_RecordID DESC
""";
            await using var cmd = new SqlCommand(sql, con, tx);
            cmd.Parameters.Add("@Cap", SqlDbType.Int).Value = RecordOnlyCap;
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = schoolId;
            cmd.Parameters.Add("@Today", SqlDbType.Date).Value = today;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var recordId = r.GetInt32(0);
                var entry = r.IsDBNull(2) ? (TimeSpan?)null : r.GetTimeSpan(2);
                var fromDevice = r.GetInt32(3) == 1;
                if (entry == TimeSpan.Zero)
                    entry = null;
                extra.Add(new DevicePushRecentDto
                {
                    SchoolTime = today + (entry ?? TimeSpan.Zero), Result = DevicePushResults.Applied, DeviceName = "", DeviceDeleted = false,
                    LogId = -(2L * recordId) - (student ? 1 : 2), IsProtected = true, NoPunch = true,
                    Source = !fromDevice ? "manual" : entry is null ? "auto" : "face"
                });
                facts.Add((today, student ? "S" : "E", r.GetInt32(1)));
                records.Add(recordId);
            }
        }
        if (extra.Count == 0)
            return;
        await FillAttendanceAsync(con, tx, schoolId, extra, facts, records, ct);
        try
        {
            await FillPeopleAsync(con, tx, schoolId, extra, facts, ct);
        }
        catch (SqlException)
        {
            // no names: the cards say "ID 0" like any punch whose person is unknown
        }
        extra.RemoveAll(i => i.Status is null);      // the record vanished between the two reads
        page.Items = [.. page.Items.Concat(extra).OrderByDescending(i => i.SchoolTime)];
    }
    /// <summary>
    /// Name and photo path of the person behind each recent punch (read only, two batch queries for the whole list, never more than the school's own rows;
    /// the punch log itself holds no names). A punch whose ID matched nobody, or a person deleted since, keeps no name.
    /// </summary>
    internal static async Task FillPeopleAsync(
        SqlConnection con, SqlTransaction? tx, int schoolId, List<DevicePushRecentDto> items,
        List<(DateTime Received, string? UserType, int PersonId)> facts, CancellationToken ct)
    {
        // 1. the person the punch was applied / stored for (UserType + PersonID of the log row): exact, no guessing
        var students = new HashSet<int>();
        var employees = new HashSet<int>();
        var unknownPins = new HashSet<int>();
        for (var i = 0; i < items.Count && i < facts.Count; i++)
        {
            if (facts[i].PersonId > 0 && facts[i].UserType == "S") students.Add(facts[i].PersonId);
            else if (facts[i].PersonId > 0 && facts[i].UserType == "E") employees.Add(facts[i].PersonId);
            else if (items[i].Pin > 0) unknownPins.Add(items[i].Pin);
        }
        var studentNames = await ReadNamesAsync(con, tx, schoolId, students,
            "SELECT StudentID, ISNULL(StudentsName, N'') FROM dbo.Student WHERE SchoolID = @School AND StudentID IN ({0})", ct);
        var employeeNames = await ReadNamesAsync(con, tx, schoolId, employees,
            "SELECT EmployeeID, LTRIM(RTRIM(ISNULL(FirstName, N'') + N' ' + ISNULL(LastName, N''))) FROM dbo.VW_Emp_Info WHERE SchoolID = @School AND EmployeeID IN ({0})", ct);
        // 2. a punch that stored no person (an ID nobody had at that moment): whoever has that Device ID now, when it is exactly one person of this school
        var byPinStudents = await ReadPinMatchesAsync(con, tx, schoolId, unknownPins,
            "SELECT StudentID, DeviceID, ISNULL(StudentsName, N'') FROM dbo.Student WHERE SchoolID = @School AND DeviceID IN ({0})", ct);
        var byPinStaff = await ReadPinMatchesAsync(con, tx, schoolId, unknownPins,
            "SELECT e.EmployeeID, e.DeviceID, LTRIM(RTRIM(ISNULL(v.FirstName, N'') + N' ' + ISNULL(v.LastName, N''))) FROM dbo.Employee_Info AS e INNER JOIN dbo.VW_Emp_Info AS v ON v.EmployeeID = e.EmployeeID AND v.SchoolID = e.SchoolID WHERE e.SchoolID = @School AND e.DeviceID IN ({0})", ct);
        for (var i = 0; i < items.Count && i < facts.Count; i++)
        {
            var id = facts[i].PersonId;
            if (id > 0 && facts[i].UserType == "S" && studentNames.TryGetValue(id, out var sn))
                SetPerson(items[i], schoolId, "S", id, sn);
            else if (id > 0 && facts[i].UserType == "E" && employeeNames.TryGetValue(id, out var en))
                SetPerson(items[i], schoolId, "E", id, en);
            else if (id <= 0 || facts[i].UserType is not ("S" or "E"))
            {
                byPinStudents.TryGetValue(items[i].Pin, out var s);
                byPinStaff.TryGetValue(items[i].Pin, out var e);
                if ((s?.Count ?? 0) + (e?.Count ?? 0) != 1)
                    continue;       // nobody, or two people share the number: no guess
                if (s is { Count: 1 }) SetPerson(items[i], schoolId, "S", s[0].Id, s[0].Name);
                else SetPerson(items[i], schoolId, "E", e![0].Id, e[0].Name);
            }
        }
    }

    /// <summary>
    /// Attendance outcome of every applied punch: the status (Pre / Late / Late Abs / Abs, the exact text of the attendance row, the same the Face kiosk and the
    /// attendance display show) and the schedule of the real Attendance_Record / Employee_Attendance_Record the punch points to (log RecordID), read in two
    /// batch queries limited to this school. A punch is an exit when the push stored the reason "Exit" (the Face flow's own word). Read-only; rows that no
    /// longer exist (deleted attendance) keep no status and the card shows the plain punch result.
    /// </summary>
    internal static async Task FillAttendanceAsync(
        SqlConnection con, SqlTransaction? tx, int schoolId, List<DevicePushRecentDto> items,
        List<(DateTime Received, string? UserType, int PersonId)> facts, List<int> records, CancellationToken ct)
    {
        var students = new HashSet<int>();
        var employees = new HashSet<int>();
        for (var i = 0; i < items.Count && i < facts.Count && i < records.Count; i++)
        {
            if (records[i] <= 0 || !DevicePushResults.IsProtected(items[i].Result))
                continue;
            if (facts[i].UserType == "S") students.Add(records[i]);
            else if (facts[i].UserType == "E") employees.Add(records[i]);
        }
        var studentRows = await ReadRecordsAsync(con, tx, schoolId, students, """
SELECT r.AttendanceRecordID, r.Attendance, ISNULL(r.Attendance_ScheduleID, 0), ISNULL(sch.ScheduleName, N''), r.EntryTime, r.ExitTime, CONVERT(int, ISNULL(r.Is_OUT, 0))
FROM dbo.Attendance_Record AS r
LEFT JOIN dbo.Attendance_Schedule AS sch ON sch.ScheduleID = r.Attendance_ScheduleID AND sch.SchoolID = r.SchoolID
WHERE r.SchoolID = @School AND r.AttendanceRecordID IN ({0})
""", ct);
        var employeeRows = await ReadRecordsAsync(con, tx, schoolId, employees, """
SELECT r.Employee_Attendance_RecordID, r.AttendanceStatus, ISNULL(r.Attendance_ScheduleID, 0), ISNULL(sch.ScheduleName, N''), r.EntryTime, r.ExitTime, CONVERT(int, ISNULL(r.Is_OUT, 0))
FROM dbo.Employee_Attendance_Record AS r
LEFT JOIN dbo.Attendance_Schedule AS sch ON sch.ScheduleID = r.Attendance_ScheduleID AND sch.SchoolID = r.SchoolID
WHERE r.SchoolID = @School AND r.Employee_Attendance_RecordID IN ({0})
""", ct);
        for (var i = 0; i < items.Count && i < facts.Count && i < records.Count; i++)
        {
            if (records[i] <= 0 || !DevicePushResults.IsProtected(items[i].Result))
                continue;
            var rows = facts[i].UserType == "S" ? studentRows : facts[i].UserType == "E" ? employeeRows : null;
            if (rows is null || !rows.TryGetValue(records[i], out var row))
                continue;
            items[i].Status = row.Status;
            items[i].ScheduleId = row.ScheduleId;
            items[i].ScheduleName = row.ScheduleName.Length == 0 ? null : row.ScheduleName;
            items[i].InTime = row.In;
            items[i].OutTime = row.Out;
            items[i].IsExit = items[i].Result == DevicePushResults.Applied && items[i].Reason == "Exit";
        }
    }

    private static async Task<Dictionary<int, (string Status, int ScheduleId, string ScheduleName, TimeSpan? In, TimeSpan? Out)>> ReadRecordsAsync(
        SqlConnection con, SqlTransaction? tx, int schoolId, HashSet<int> ids, string sqlWithList, CancellationToken ct)
    {
        var rows = new Dictionary<int, (string, int, string, TimeSpan?, TimeSpan?)>();
        if (ids.Count == 0)
            return rows;
        await using var cmd = new SqlCommand(string.Format(sqlWithList, string.Join(",", ids)), con, tx);   // ints only
        cmd.Parameters.Add("@School", SqlDbType.Int).Value = schoolId;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var entry = r.IsDBNull(4) ? (TimeSpan?)null : r.GetTimeSpan(4);
            var exit = r.IsDBNull(5) ? (TimeSpan?)null : r.GetTimeSpan(5);
            rows[r.GetInt32(0)] = (r.IsDBNull(1) ? "" : r.GetString(1).Trim(), r.GetInt32(2), r.GetString(3),
                entry is { } e && e != TimeSpan.Zero ? e : null,
                exit is { } x && x != TimeSpan.Zero && r.GetInt32(6) == 1 ? x : null);   // out only when really exited (Face rule: ExitTime and Is_OUT = 1); 00:00 = no time
        }
        return rows;
    }

    private static void SetPerson(DevicePushRecentDto item, int schoolId, string type, int id, string name)
    {
        item.PersonType = type;
        item.PersonId = id;
        item.PersonName = name;
        item.PhotoPath = $"/api/public/website/{schoolId}/{(type == "S" ? "students" : "teachers")}/{id}/photo";
    }

    private static async Task<Dictionary<int, List<(int Id, string Name)>>> ReadPinMatchesAsync(
        SqlConnection con, SqlTransaction? tx, int schoolId, HashSet<int> pins, string sqlWithList, CancellationToken ct)
    {
        var found = new Dictionary<int, List<(int Id, string Name)>>();
        if (pins.Count == 0)
            return found;
        await using var cmd = new SqlCommand(string.Format(sqlWithList, string.Join(",", pins)), con, tx);   // ints only
        cmd.Parameters.Add("@School", SqlDbType.Int).Value = schoolId;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            if (r.IsDBNull(1))
                continue;
            var pin = r.GetInt32(1);
            if (!found.TryGetValue(pin, out var list))
                found[pin] = list = [];
            list.Add((r.GetInt32(0), r.IsDBNull(2) ? "" : r.GetString(2)));
        }
        return found;
    }

    private static async Task<Dictionary<int, string>> ReadNamesAsync(
        SqlConnection con, SqlTransaction? tx, int schoolId, HashSet<int> ids, string sqlWithList, CancellationToken ct)
    {
        var names = new Dictionary<int, string>();
        if (ids.Count == 0)
            return names;
        await using var cmd = new SqlCommand(string.Format(sqlWithList, string.Join(",", ids)), con, tx);   // ints only: nothing user typed reaches the text
        cmd.Parameters.Add("@School", SqlDbType.Int).Value = schoolId;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            names[r.GetInt32(0)] = r.IsDBNull(1) ? "" : r.GetString(1);
        return names;
    }
    /// <summary>
    /// What the recent list tells about a missing message (SMS settings and mobile numbers of the school, nothing else is read). Only reasons that are certain
    /// are reported: a punch refused for a wrong clock, SMS off, SMS timeout 0 / window over, a student without a mobile number. A guardian push is not
    /// known here, so the SMS wording is used. Staff on-time entry / exit get no SMS by design, so no reason is shown for them.
    /// </summary>
    private async Task FillNoMessageAsync(
        SqlConnection con, SqlTransaction? tx, int schoolId, List<DevicePushRecentDto> items,
        List<(DateTime Received, string? UserType, int PersonId)> facts, CancellationToken ct)
    {
        bool allOn = false, studentOn = false, employeeOn = false;
        var timeout = 0;
        await using (var cmd = new SqlCommand("""
SELECT TOP (1) ISNULL(Is_All_SMS_On, 0), ISNULL(Is_Student_All_SMS_Active, 0), ISNULL(Is_Employee_SMS_Active, 0), ISNULL(SMS_TimeOut_Minute, 0)
FROM dbo.Attendance_Device_Setting WHERE SchoolID = @School ORDER BY AttendanceSettingID
""", con, tx))
        {
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = schoolId;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                allOn = r.GetBoolean(0);
                studentOn = r.GetBoolean(1);
                employeeOn = r.GetBoolean(2);
                timeout = r.GetInt32(3);
            }
        }
        var students = facts.Where((f, i) => items[i].Result == DevicePushResults.Applied && f.UserType == "S" && f.PersonId > 0).Select(f => f.PersonId).Distinct().ToList();
        var withNumber = new HashSet<int>();
        if (students.Count > 0)
        {
            await using var cmd = new SqlCommand($"""
SELECT s.StudentID
FROM dbo.Student AS s
LEFT JOIN dbo.VW_Attendance_Stu_Setting AS v ON v.StudentID = s.StudentID AND v.SchoolID = s.SchoolID
WHERE s.SchoolID = @School AND s.StudentID IN ({string.Join(",", students)})
  AND (NULLIF(LTRIM(RTRIM(v.SMSPhoneNo)), N') IS NOT NULL OR NULLIF(LTRIM(RTRIM(s.SMSPhoneNo)), N') IS NOT NULL)
""", con, tx);
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = schoolId;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                withNumber.Add(r.GetInt32(0));
        }
        for (var i = 0; i < items.Count; i++)
        {
            var f = facts[i];
            var smsOn = allOn && (f.UserType == "S" ? studentOn : employeeOn);
            items[i].NoMessage = NoMessageReason(items[i].Result, f.UserType, items[i].SchoolTime, f.Received, smsOn, timeout, f.UserType == "S" ? withNumber.Contains(f.PersonId) : null);
        }
    }

    internal static string? NoMessageReason(string result, string? userType, DateTime schoolTime, DateTime received, bool smsOn, int timeoutMinutes, bool? hasNumber)
    {
        if (result == DevicePushResults.Future)
            return "ClockWrong";
        if (result != DevicePushResults.Applied || userType != "S")
            return null;
        if (!smsOn)
            return "SmsOff";
        if (hasNumber == false)
            return "NoNumber";
        if (timeoutMinutes <= 0)
            return "TimeoutZero";
        return FaceSmsWindow.IsWithin(schoolTime.Date, schoolTime.TimeOfDay, timeoutMinutes, received) ? null : "TooLate";
    }

    /// <summary>
    /// Tries again the punches that could not be applied: PIN not mapped yet (Unmapped), device clock offset fixed since (Future), attendance switched
    /// back on (Disabled: the device's push switch was off = DeviceOff, or the student / employee switch). Same decision and notification code as a new push (old punches: attendance only, no SMS / push outside the window).
    /// <paramref name="shared"/> / <paramref name="tx"/> are for tests.
    /// </summary>
    internal Task<DevicePushResult> ReprocessAsync(
        SessionSnapshot session, DateTime now, CancellationToken ct, SqlConnection? shared = null, SqlTransaction? outer = null) =>
        ReprocessCoreAsync(session, now, null, ct, shared, outer);

    /// <summary>
    /// Process chosen stored punches (the per-row button): only rows of the session's school that are still stuck and processable; the rest is ignored.
    /// </summary>
    internal Task<DevicePushResult> ProcessAsync(
        SessionSnapshot session, IReadOnlyCollection<long> logIds, DateTime now, CancellationToken ct, SqlConnection? shared = null, SqlTransaction? outer = null) =>
        logIds.Count == 0 ? Task.FromResult(new DevicePushResult { Succeeded = true }) : ReprocessCoreAsync(session, now, logIds, ct, shared, outer);

    private async Task<DevicePushResult> ReprocessCoreAsync(
        SessionSnapshot session, DateTime now, IReadOnlyCollection<long>? only, CancellationToken ct, SqlConnection? shared, SqlTransaction? outer)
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
            var takeColumn = await TakeColumnReadyAsync(con, outer, ct);
            // The punch row belongs to the SCHOOL (SchoolID): a deleted device (no device row left) does not stop it. Its switch and clock offset are gone, so it counts as
            // "takes attendance" and its stored school time is used as it is (it already had the offset applied). Everything else is the same decision as a new push:
            // PIN of this school, student / employee switches, BackfillDays (TooOld), future check, dedupe, SMS time window (no SMS / push outside it).
            var rows = new List<(long LogId, int Pin, DateTime SchoolTime, bool Take)>();
            var idFilter = only is null ? "" : $" AND l.LogID IN ({string.Join(",", only.Distinct().Take(500))})";
            await using (var cmd = new SqlCommand($"""
SELECT TOP (2000) l.LogID, l.Pin, CASE WHEN d.DeviceID IS NULL THEN ISNULL(l.SchoolTime, l.DeviceTime) ELSE DATEADD(MINUTE, -d.ClockOffsetMin, l.DeviceTime) END,
       CASE WHEN d.DeviceID IS NULL THEN CAST(1 AS bit) ELSE {(takeColumn ? "d.TakeAttendance" : "CAST(1 AS bit)")} END
FROM dbo.Hybrid_DevicePush_Log AS l
LEFT JOIN dbo.Hybrid_DevicePush_Device AS d ON d.DeviceID = l.DeviceID AND d.SchoolID = l.SchoolID
WHERE l.SchoolID = @School AND l.RecordID IS NULL AND l.Result IN (N'Unmapped', N'Future', N'Disabled', N'Rejected'){(takeColumn ? " AND (d.DeviceID IS NULL OR d.TakeAttendance = 1 OR l.Result <> N'Disabled')" : "")}{idFilter}
ORDER BY 3, l.LogID
""", con, outer))
            {
                cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    rows.Add((reader.GetInt64(0), reader.GetInt32(1), reader.GetDateTime(2), reader.GetBoolean(3)));
            }

            var applied = 0;
            foreach (var row in rows)
            {
                var schoolTime = row.SchoolTime;
                var tx = outer ?? (SqlTransaction)await con.BeginTransactionAsync(ct);
                try
                {
                    var outcome = await EvaluateAsync(con, tx, session.SchoolID, row.Take, row.Pin, schoolTime, now, ct);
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