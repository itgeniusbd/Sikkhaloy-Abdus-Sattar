using System.Data;
using System.Globalization;
using System.Text;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.DevicePush;
using C = Sikkhaloy.SyncApi.Services.DevicePush.DevicePushCommandText;
using X = Sikkhaloy.SyncApi.Services.DevicePush.DevicePushCompareText;

namespace Sikkhaloy.SyncApi.Services.DevicePush;

// "Compare with device": the device's own user list next to Sikkhaloy's active people.
//   The office asks -> user-list queries are queued (Kind UserQuery) -> the device answers on its next contact with its users
//   (cdata OPERLOG / USERINFO "USER PIN=.." lines, or querydata tablename=user) -> Hybrid_DevicePush_DeviceUser -> the comparison.
//   Done add / remove commands keep that list current, so after "send the missing" the comparison is right without asking again.
//   Needs Device_Push_DeviceData_Migration.sql; without it the compare says the script is missing and nothing else changes.
public sealed partial class DevicePushService
{
    private static volatile bool _compareOk;

    /// <summary>True when Device_Push_DeviceData_Migration.sql was run (device user table, UserListAskedAt / UserListAt).</summary>
    internal static async Task<bool> CompareReadyAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct)
    {
        if (_compareOk)
            return true;
        await using var cmd = new SqlCommand("""
SELECT CASE WHEN OBJECT_ID(N'dbo.Hybrid_DevicePush_DeviceUser', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.Hybrid_DevicePush_Device', N'UserListAskedAt') IS NOT NULL
             AND COL_LENGTH(N'dbo.Hybrid_DevicePush_Device', N'UserListAt') IS NOT NULL THEN 1 ELSE 0 END
""", con, tx);
        var ok = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
        if (ok && tx is null && System.Transactions.Transaction.Current is null)
            _compareOk = true;
        return ok;
    }

    // ------------------------------------------------------------------ device side

    /// <summary>
    /// Users in a device upload (cdata OPERLOG / USERINFO, querydata user): kept as the device's list. The first upload after the office asked
    /// replaces the old list (rows seen before the ask are dropped); later packs and unasked USER records only add / change rows.
    /// Returns how many users were read. Never throws for a database problem (the device must get its OK).
    /// </summary>
    internal async Task<int> IngestDeviceUsersAsync(PushDevice device, string? body, DateTime now, CancellationToken ct)
    {
        var users = X.ParseUsers(body).GroupBy(u => u.Pin).Select(g => g.Last()).ToList();
        if (users.Count == 0)
            return 0;
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx ?? (SqlTransaction)await con.BeginTransactionAsync(ct);
            try
            {
                if (!await CompareReadyAsync(con, tx, ct))
                {
                    if (lease.Tx is null) await tx.RollbackAsync(ct);
                    return 0;
                }
                await using (var first = new SqlCommand("""
DECLARE @Asked datetime;
SELECT @Asked = CASE WHEN UserListAskedAt IS NOT NULL AND (UserListAt IS NULL OR UserListAt < UserListAskedAt) THEN UserListAskedAt END
FROM dbo.Hybrid_DevicePush_Device WITH (UPDLOCK) WHERE DeviceID = @D;
UPDATE dbo.Hybrid_DevicePush_Device SET UserListAt = @Now WHERE DeviceID = @D;
SELECT @Asked;
""", con, tx))
                {
                    first.Parameters.Add("@Now", SqlDbType.DateTime).Value = now;
                    first.Parameters.Add("@D", SqlDbType.Int).Value = device.DeviceID;
                    if (await first.ExecuteScalarAsync(ct) is DateTime askedAt)
                    {
                        await using var drop = new SqlCommand("DELETE FROM dbo.Hybrid_DevicePush_DeviceUser WHERE DeviceID = @D AND SeenAt < @Asked", con, tx);
                        drop.Parameters.Add("@D", SqlDbType.Int).Value = device.DeviceID;
                        drop.Parameters.Add("@Asked", SqlDbType.DateTime).Value = askedAt;
                        await drop.ExecuteNonQueryAsync(ct);
                    }
                }
                await UpsertDeviceUsersAsync(con, tx, device.DeviceID, device.SchoolID, users, now, ct);
                if (lease.Tx is null) await tx.CommitAsync(ct);
                _log.LogInformation("Device push: device {Device} reported {Count} user(s) for the compare.", device.DeviceID, users.Count);
                return users.Count;
            }
            catch
            {
                if (lease.Tx is null && tx.Connection is not null) await tx.RollbackAsync(CancellationToken.None);
                throw;
            }
            finally
            {
                if (lease.Tx is null) await tx.DisposeAsync();
            }
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
            _log.LogWarning(ex, "Device push: the user list of device {Device} could not be stored.", device.DeviceID);
            return 0;
        }
    }

    private static async Task UpsertDeviceUsersAsync(SqlConnection con, SqlTransaction? tx, int deviceId, int schoolId, List<DeviceListUser> users, DateTime now, CancellationToken ct)
    {
        const int chunk = 400;   // 4 parameters a row, under the 2100 limit
        for (var start = 0; start < users.Count; start += chunk)
        {
            var part = users.Skip(start).Take(chunk).ToList();
            var values = new StringBuilder();
            await using var cmd = new SqlCommand { Connection = con, Transaction = tx };
            for (var i = 0; i < part.Count; i++)
            {
                if (i > 0) values.Append(',');
                values.Append($"(@p{i},@n{i},@c{i},@r{i})");
                cmd.Parameters.Add($"@p{i}", SqlDbType.Int).Value = part[i].Pin;
                cmd.Parameters.Add($"@n{i}", SqlDbType.NVarChar, 40).Value = (object?)part[i].Name ?? DBNull.Value;
                cmd.Parameters.Add($"@c{i}", SqlDbType.NVarChar, 20).Value = (object?)part[i].Card ?? DBNull.Value;
                cmd.Parameters.Add($"@r{i}", SqlDbType.Int).Value = (object?)part[i].Pri ?? DBNull.Value;
            }
            cmd.CommandText = $"""
MERGE dbo.Hybrid_DevicePush_DeviceUser AS t
USING (VALUES {values}) AS s (Pin, Name, Card, Pri) ON t.DeviceID = @D AND t.Pin = s.Pin
WHEN MATCHED THEN UPDATE SET Name = s.Name, Card = s.Card, Pri = s.Pri, SeenAt = @Now, SchoolID = @School
WHEN NOT MATCHED THEN INSERT (DeviceID, Pin, SchoolID, Name, Card, Pri, SeenAt) VALUES (@D, s.Pin, @School, s.Name, s.Card, s.Pri, @Now);
""";
            cmd.Parameters.Add("@D", SqlDbType.Int).Value = deviceId;
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = schoolId;
            cmd.Parameters.Add("@Now", SqlDbType.DateTime).Value = now;
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    /// <summary>After Done results: our own add / remove commands change the device list the same way (only when a list was read before).</summary>
    private async Task ApplyDoneToDeviceListAsync(SqlConnection con, SqlTransaction? tx, PushDevice device, IReadOnlyCollection<long> doneIds, DateTime now, CancellationToken ct)
    {
        if (doneIds.Count == 0 || !await CompareReadyAsync(con, tx, ct))
            return;
        var rows = new List<(int Pin, string Kind, string Text)>();
        await using (var cmd = new SqlCommand($"""
SELECT c.Pin, c.Kind, c.CommandText FROM dbo.Hybrid_DevicePush_Command AS c INNER JOIN dbo.Hybrid_DevicePush_Device AS d ON d.DeviceID = c.DeviceID
WHERE c.DeviceID = @D AND c.Status = 'Done' AND c.Pin IS NOT NULL AND d.UserListAt IS NOT NULL AND c.CommandID IN ({string.Join(",", doneIds.Take(500))})
""", con, tx))   // longs only
        {
            cmd.Parameters.Add("@D", SqlDbType.Int).Value = device.DeviceID;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                rows.Add((r.GetInt32(0), r.GetString(1), r.GetString(2)));
        }
        if (rows.Count == 0)
            return;
        var deletes = rows.Where(x => x.Kind == C.KindDelete).Select(x => x.Pin).Distinct().ToList();
        if (deletes.Count > 0)
        {
            await using var del = new SqlCommand($"DELETE FROM dbo.Hybrid_DevicePush_DeviceUser WHERE DeviceID = @D AND Pin IN ({string.Join(",", deletes)})", con, tx);   // ints only
            del.Parameters.Add("@D", SqlDbType.Int).Value = device.DeviceID;
            await del.ExecuteNonQueryAsync(ct);
        }
        var current = new Dictionary<int, (string? Name, string? Card, int? Pri)>();
        var updatePins = rows.Where(x => x.Kind == C.KindUpdate).Select(x => x.Pin).Distinct().ToList();
        if (updatePins.Count == 0)
            return;
        await using (var old = new SqlCommand($"SELECT Pin, Name, Card, Pri FROM dbo.Hybrid_DevicePush_DeviceUser WHERE DeviceID = @D AND Pin IN ({string.Join(",", updatePins)})", con, tx))   // ints only
        {
            old.Parameters.Add("@D", SqlDbType.Int).Value = device.DeviceID;
            await using var r = await old.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                current[r.GetInt32(0)] = (r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetInt32(3));
        }
        var list = new List<DeviceListUser>();
        foreach (var x in rows.Where(x => x.Kind == C.KindUpdate))
        {
            var (name, card, hasCard) = X.ParseUpdate(x.Text);
            current.TryGetValue(x.Pin, out var was);
            list.Add(new DeviceListUser(x.Pin, name ?? was.Name, hasCard ? card : was.Card, was.Pri));
        }
        await UpsertDeviceUsersAsync(con, tx, device.DeviceID, device.SchoolID, list.GroupBy(u => u.Pin).Select(g => g.Last()).ToList(), now, ct);
    }

    // ------------------------------------------------------------------ office side (DevicePushController, page access checked there)

    /// <summary>"Compare with device": queues the user-list queries for one device of the school (older waiting ones are cancelled).</summary>
    public async Task<DevicePushResult> AskDeviceUsersAsync(SessionSnapshot session, DevicePushCompareRequest? request, CancellationToken ct, DateTime? now = null)
    {
        if (request is null || request.DeviceId <= 0)
            return Fail("dp.err.notFound");
        var at = now ?? DateTime.Now;
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await UserSyncReadyAsync(con, tx, ct) || !await CompareReadyAsync(con, tx, ct))
                return Fail("dp.users.err.compareNotReady");
            var devices = await SchoolDevicesAsync(con, tx, session.SchoolID, [request.DeviceId], ct);
            if (devices.Count == 0)
                return Fail("dp.err.notFound");
            var (deviceId, serial) = devices[0];
            var queries = Options.UserQueryCommands;
            await using var cmd = new SqlCommand { Connection = con, Transaction = tx };
            var sql = new StringBuilder("""
UPDATE dbo.Hybrid_DevicePush_Command SET Status = 'Cancelled', DoneAt = @Now WHERE DeviceID = @D AND Kind = 'UserQuery' AND Status IN ('Pending', 'Sent');
UPDATE dbo.Hybrid_DevicePush_Device SET UserListAskedAt = @Now WHERE DeviceID = @D AND SchoolID = @School;

""");
            for (var i = 0; i < queries.Count; i++)
            {
                sql.Append($"INSERT INTO dbo.Hybrid_DevicePush_Command (SchoolID, DeviceID, SerialNumber, Pin, Kind, CommandText, Status, Attempts, Source, CreatedAt, CreatedBy) VALUES (@School, @D, @Sn, NULL, 'UserQuery', @q{i}, 'Pending', 0, 'Manual', @Now, @By);\n");
                cmd.Parameters.Add($"@q{i}", SqlDbType.NVarChar, 400).Value = queries[i];
            }
            cmd.CommandText = sql.ToString();
            cmd.Parameters.Add("@Now", SqlDbType.DateTime).Value = at;
            cmd.Parameters.Add("@D", SqlDbType.Int).Value = deviceId;
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
            cmd.Parameters.Add("@Sn", SqlDbType.NVarChar, 50).Value = serial;
            cmd.Parameters.Add("@By", SqlDbType.NVarChar, 100).Value = (object?)Truncate(session.UserName, 100) ?? DBNull.Value;
            await cmd.ExecuteNonQueryAsync(ct);
            _log.LogInformation("Device push: {User} asked device {Device} of school {School} for its user list.", session.UserName, deviceId, session.SchoolID);
            return new DevicePushResult { Succeeded = true, Count = queries.Count };
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: asking device {Device} for its users failed.", request.DeviceId);
            return Fail("dp.err.dbError");
        }
    }

    private sealed record KnownPin(string Type, int PersonId, string Code, string Name, string? Status);

    /// <summary>The comparison of one device of the school: the device's last list against the school's active people.</summary>
    public async Task<DevicePushCompareDto> CompareDeviceAsync(SessionSnapshot session, int deviceId, CancellationToken ct, DateTime? now = null)
    {
        var dto = new DevicePushCompareDto { DeviceId = deviceId };
        var at = now ?? DateTime.Now;
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await SchemaReadyAsync(con, tx, ct) || !await UserSyncReadyAsync(con, tx, ct) || !await CompareReadyAsync(con, tx, ct))
            {
                dto.Ready = false;
                return dto;
            }
            DateTime? lastSeen;
            await using (var d = new SqlCommand("SELECT Name, LastSeenAt, UserListAskedAt, UserListAt FROM dbo.Hybrid_DevicePush_Device WHERE DeviceID = @D AND SchoolID = @School", con, tx))
            {
                d.Parameters.Add("@D", SqlDbType.Int).Value = deviceId;
                d.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
                await using var r = await d.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct))
                {
                    dto.LoadError = "dp.err.notFound";
                    return dto;
                }
                dto.DeviceName = r.GetString(0);
                lastSeen = r.IsDBNull(1) ? null : r.GetDateTime(1);
                dto.AskedAt = r.IsDBNull(2) ? null : r.GetDateTime(2);
                dto.ListAt = r.IsDBNull(3) ? null : r.GetDateTime(3);
            }
            dto.DeviceOnline = lastSeen is DateTime ls && DevicePushOnline.IsOnline(ls, at);
            dto.HasList = dto.ListAt is not null;
            var answered = dto.ListAt is DateTime la && (dto.AskedAt is null || la >= dto.AskedAt);
            if (answered)
                dto.State = DevicePushCompareState.Ready;
            else if (dto.AskedAt is DateTime asked)
            {
                // what became of the queries of the last ask
                var open = 0; var done = 0; var failed = 0; int? code = null; DateTime? lastDone = null;
                await using (var q = new SqlCommand("SELECT Status, ReturnCode, DoneAt FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @D AND Kind = 'UserQuery' AND CreatedAt >= @Asked", con, tx))
                {
                    q.Parameters.Add("@D", SqlDbType.Int).Value = deviceId;
                    q.Parameters.Add("@Asked", SqlDbType.DateTime).Value = asked;
                    await using var r = await q.ExecuteReaderAsync(ct);
                    while (await r.ReadAsync(ct))
                    {
                        var st = r.GetString(0);
                        if (st is C.Pending or C.Sent) open++;
                        else if (st == C.Done) { done++; if (!r.IsDBNull(2) && (lastDone is null || r.GetDateTime(2) > lastDone)) lastDone = r.GetDateTime(2); }
                        else if (st == C.Failed) { failed++; if (!r.IsDBNull(1)) code ??= r.GetInt32(1); }
                    }
                }
                var waited = (at - asked).TotalSeconds;
                var limit = Options.UserQueryWaitSeconds;
                if (open > 0 && waited < limit)
                    dto.State = DevicePushCompareState.Waiting;
                else if (open == 0 && done > 0 && lastDone is DateTime ld && (at - ld).TotalSeconds < 45 && waited < limit)
                    dto.State = DevicePushCompareState.Waiting;     // answered OK: the list usually follows within seconds
                else
                {
                    dto.State = DevicePushCompareState.NoAnswer;
                    dto.NoAnswerReason = !dto.DeviceOnline ? "offline" : open == 0 && done == 0 && failed > 0 && code is not null ? "unsupported" : "timeout";
                    dto.NoAnswerCode = code;
                }
            }
            if (!dto.HasList)
                return dto;

            var device = new Dictionary<int, DeviceListUser>();
            await using (var u = new SqlCommand("SELECT Pin, Name, Card, Pri FROM dbo.Hybrid_DevicePush_DeviceUser WHERE DeviceID = @D", con, tx))
            {
                u.Parameters.Add("@D", SqlDbType.Int).Value = deviceId;
                await using var r = await u.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                    device[r.GetInt32(0)] = new DeviceListUser(r.GetInt32(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetInt32(3));
            }
            var rows = await LoadPeopleAsync(con, tx, session.SchoolID, DevicePushUserScope.All, 0, 0, null, ct);
            var dupes = await DuplicatePinsAsync(con, tx, session.SchoolID, ct);
            var stats = new DevicePushUserSendResult();
            var desired = BuildUsers(rows, dupes, stats);
            var classOf = rows.GroupBy(p => p.Type + ":" + p.PersonId.ToString(CultureInfo.InvariantCulture)).ToDictionary(g => g.Key, g => g.First().ClassName);
            var rfidOf = rows.GroupBy(p => p.Type + ":" + p.PersonId.ToString(CultureInfo.InvariantCulture)).ToDictionary(g => g.Key, g => g.First().Rfid?.Trim());
            dto.NoPin = stats.NoPin;
            dto.OnDevice = device.Count;
            dto.Online = desired.Count;
            const int cap = 1000;
            var wanted = desired.ToDictionary(x => x.Pin);
            foreach (var w in desired)
            {
                var key = w.UserType + ":" + w.PersonId.ToString(CultureInfo.InvariantCulture);
                var item = new DevicePushCompareItem
                {
                    Pin = w.Pin, Key = key, Type = w.UserType, Code = w.Code, ClassName = classOf.GetValueOrDefault(key), Name = w.Name, Card = w.Card,
                    OnlineRfid = rfidOf.GetValueOrDefault(key) is { Length: > 0 and <= 50 } raw ? raw : null
                };
                if (!device.TryGetValue(w.Pin, out var onDev))
                {
                    dto.OnlyOnlineCount++;
                    if (dto.OnlyOnline.Count < cap) dto.OnlyOnline.Add(item);
                    continue;
                }
                var nameOk = X.SameName(w.Name, onDev.Name);
                var cardOk = X.SameCard(w.Card, onDev.Card);
                if (nameOk && cardOk)
                {
                    dto.Match++;
                    continue;
                }
                item.DeviceName = onDev.Name;
                item.DeviceCard = onDev.Card;
                item.IsAdmin = onDev.Pri is > 0;
                item.CardCase = cardOk ? null : X.CardCase(w.Card, onDev.Card);
                item.Reason = !nameOk && !cardOk ? "both"
                    : !nameOk ? "name"
                    : item.CardCase == "noOnline" ? (item.OnlineRfid is null ? "cardNoOnline" : "cardBadOnline")
                    : item.CardCase == "noDevice" ? "cardNoDevice" : "card";
                dto.DifferentCount++;
                if (dto.Different.Count < cap) dto.Different.Add(item);
            }
            var extras = device.Values.Where(v => !wanted.ContainsKey(v.Pin)).OrderBy(v => v.Pin).ToList();
            if (extras.Count > 0)
            {
                var known = await KnownPinsAsync(con, tx, session.SchoolID, ct);
                foreach (var v in extras)
                {
                    dto.OnlyDeviceCount++;
                    if (v.Pri is > 0) dto.AdminsOnlyDevice++;
                    if (dto.OnlyDevice.Count >= cap)
                        continue;
                    var item = new DevicePushCompareItem { Pin = v.Pin, DeviceName = v.Name, DeviceCard = v.Card, IsAdmin = v.Pri is > 0 };
                    if (known.TryGetValue(v.Pin, out var k) && k.Count > 0)
                    {
                        var p = k[0];
                        item.Key = p.Type + ":" + p.PersonId.ToString(CultureInfo.InvariantCulture);
                        item.Type = p.Type;
                        item.Code = p.Code;
                        item.Name = p.Name;
                        item.ClassName = p.Status;   // shown under the name: e.g. "Deactive"
                        item.Reason = k.Count > 1 || dupes.Contains(v.Pin) ? "dup" : "inactive";
                    }
                    else
                        item.Reason = "unknown";
                    dto.OnlyDevice.Add(item);
                }
            }
            dto.AllMatch = dto.State == DevicePushCompareState.Ready && dto.OnlyDeviceCount == 0 && dto.OnlyOnlineCount == 0 && dto.DifferentCount == 0;
            return dto;
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: compare failed for device {Device} of school {School}.", deviceId, session.SchoolID);
            dto.LoadError = "dp.err.dbError";
            return dto;
        }
    }

    /// <summary>Every student / staff of the school with a Device ID (any status), by Device ID: to name a device user that is not active here.</summary>
    private static async Task<Dictionary<int, List<KnownPin>>> KnownPinsAsync(SqlConnection con, SqlTransaction? tx, int schoolId, CancellationToken ct)
    {
        var map = new Dictionary<int, List<KnownPin>>();
        await using var cmd = new SqlCommand("""
SELECT 'S', s.StudentID, s.DeviceID, s.ID, s.StudentsName, s.Status FROM dbo.Student AS s WHERE s.SchoolID = @School AND s.DeviceID > 0
UNION ALL
SELECT 'E', e.EmployeeID, e.DeviceID, ISNULL(v.ID, e.ID), LTRIM(RTRIM(ISNULL(v.FirstName, N'') + N' ' + ISNULL(v.LastName, N''))), e.Job_Status
FROM dbo.Employee_Info AS e
OUTER APPLY (SELECT TOP (1) x.ID, x.FirstName, x.LastName FROM dbo.VW_Emp_Info AS x WHERE x.EmployeeID = e.EmployeeID AND x.SchoolID = e.SchoolID) AS v
WHERE e.SchoolID = @School AND e.DeviceID > 0
""", con, tx);
        cmd.Parameters.Add("@School", SqlDbType.Int).Value = schoolId;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var pin = r.GetInt32(2);
            if (!map.TryGetValue(pin, out var l))
                map[pin] = l = [];
            var status = r.IsDBNull(5) ? "" : r.GetString(5).Trim();
            l.Add(new KnownPin(r.GetString(0), r.GetInt32(1), r.IsDBNull(3) ? "" : r.GetString(3).Trim(), r.IsDBNull(4) ? "" : r.GetString(4).Trim(),
                string.IsNullOrEmpty(status) ? null : status));
        }
        return map;
    }

    /// <summary>"Delete from device" for users the device has but Sikkhaloy has not (active): only PINs that are such extras in the last list;
    /// device administrators are kept unless IncludeAdmins. Queued as DATA DELETE USERINFO.</summary>
    public async Task<DevicePushResult> RemoveDeviceExtrasAsync(SessionSnapshot session, DevicePushCompareRemoveRequest? request, CancellationToken ct, DateTime? now = null)
    {
        if (request is null || request.DeviceId <= 0)
            return Fail("dp.err.notFound");
        var asked = request.Pins.Where(p => p > 0 && p <= MaxPin).Distinct().Take(5000).ToHashSet();
        if (asked.Count == 0)
            return Fail("dp.users.err.people");
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await UserSyncReadyAsync(con, tx, ct) || !await CompareReadyAsync(con, tx, ct))
                return Fail("dp.users.err.compareNotReady");
            var devices = await SchoolDevicesAsync(con, tx, session.SchoolID, [request.DeviceId], ct);
            if (devices.Count == 0)
                return Fail("dp.err.notFound");
            var (deviceId, serial) = devices[0];
            var onDevice = new Dictionary<int, int?>();
            await using (var u = new SqlCommand("SELECT Pin, Pri FROM dbo.Hybrid_DevicePush_DeviceUser WHERE DeviceID = @D", con, tx))
            {
                u.Parameters.Add("@D", SqlDbType.Int).Value = deviceId;
                await using var r = await u.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                    onDevice[r.GetInt32(0)] = r.IsDBNull(1) ? null : r.GetInt32(1);
            }
            var desired = BuildUsers(await LoadPeopleAsync(con, tx, session.SchoolID, DevicePushUserScope.All, 0, 0, null, ct),
                await DuplicatePinsAsync(con, tx, session.SchoolID, ct), new DevicePushUserSendResult()).Select(x => x.Pin).ToHashSet();
            var pins = asked.Where(p => onDevice.TryGetValue(p, out var pri) && !desired.Contains(p) && (request.IncludeAdmins || pri is not > 0)).OrderBy(p => p).ToList();
            var skipped = asked.Count - pins.Count;
            if (pins.Count == 0)
                return new DevicePushResult { Succeeded = true, Count = 0, Skipped = skipped };
            var items = pins.Select(p => new QueueItem(deviceId, serial, p, C.KindDelete, C.UserDelete(p), null, null, null, null, "drop")).ToList();
            var queued = await QueueAsync(con, tx, session.SchoolID, items, session.UserName, "Manual", now ?? DateTime.Now, ct);
            _log.LogInformation("Device push: {User} queued {Count} removal(s) of device-only users for device {Device} of school {School}.", session.UserName, queued, deviceId, session.SchoolID);
            return new DevicePushResult { Succeeded = true, Count = queued, Skipped = skipped };
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: removing device-only users failed for device {Device}.", request.DeviceId);
            return Fail("dp.err.dbError");
        }
    }

    /// <summary>The cards of these PINs in the device's last list (null = no card on the device).</summary>
    private static async Task<Dictionary<int, string?>> DeviceCardsAsync(SqlConnection con, SqlTransaction? tx, int deviceId, IReadOnlyCollection<int> pins, CancellationToken ct)
    {
        var map = new Dictionary<int, string?>();
        if (pins.Count == 0)
            return map;
        await using var cmd = new SqlCommand($"SELECT Pin, Card FROM dbo.Hybrid_DevicePush_DeviceUser WHERE DeviceID = @D AND Pin IN ({string.Join(",", pins)})", con, tx);   // ints only
        cmd.Parameters.Add("@D", SqlDbType.Int).Value = deviceId;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            map[r.GetInt32(0)] = X.CleanCard(r.IsDBNull(1) ? null : r.GetString(1));
        return map;
    }

    /// <summary>
    /// "Save the device's card in Sikkhaloy": copies the card the device has (last list) into Student.RFID / Employee_Info.RFID of the ACTIVE person
    /// with that Device ID in the office's school. Not when Sikkhaloy already has another card (unless Overwrite), and never a card another active
    /// person of the school already has. Same UPDATE the RFID page uses.
    /// </summary>
    public async Task<DevicePushCompareCardResult> SaveDeviceCardsAsync(SessionSnapshot session, DevicePushCompareCardRequest? request, CancellationToken ct)
    {
        var res = new DevicePushCompareCardResult();
        if (request is null || request.DeviceId <= 0)
        {
            res.Error = "dp.err.notFound";
            return res;
        }
        var pins = request.Pins.Where(p => p > 0 && p <= MaxPin).Distinct().Take(5000).ToList();
        if (pins.Count == 0)
        {
            res.Error = "dp.users.err.people";
            return res;
        }
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            if (!await UserSyncReadyAsync(con, lease.Tx, ct) || !await CompareReadyAsync(con, lease.Tx, ct))
            {
                res.Error = "dp.users.err.compareNotReady";
                return res;
            }
            var devices = await SchoolDevicesAsync(con, lease.Tx, session.SchoolID, [request.DeviceId], ct);
            if (devices.Count == 0)
            {
                res.Error = "dp.err.notFound";
                return res;
            }
            var cards = await DeviceCardsAsync(con, lease.Tx, devices[0].Id, pins, ct);
            var tx = lease.Tx ?? (SqlTransaction)await con.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            try
            {
                // every active person of the school with their card (for "who has this card" and "who has this Device ID")
                var people = new List<(string Type, int Id, int? Pin, string Name, string? Rfid)>();
                await using (var all = new SqlCommand("""
SELECT 'S', s.StudentID, s.DeviceID, ISNULL(s.StudentsName, N''), s.RFID FROM dbo.Student AS s WITH (UPDLOCK, HOLDLOCK) WHERE s.SchoolID = @School AND s.Status = N'Active'
UNION ALL
SELECT 'E', e.EmployeeID, e.DeviceID, LTRIM(RTRIM(ISNULL(v.FirstName, N'') + N' ' + ISNULL(v.LastName, N''))), e.RFID FROM dbo.Employee_Info AS e WITH (UPDLOCK, HOLDLOCK)
OUTER APPLY (SELECT TOP (1) x.FirstName, x.LastName FROM dbo.VW_Emp_Info AS x WHERE x.EmployeeID = e.EmployeeID AND x.SchoolID = e.SchoolID) AS v
WHERE e.SchoolID = @School AND e.Job_Status = N'Active'
""", con, tx))
                {
                    all.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
                    await using var r = await all.ExecuteReaderAsync(ct);
                    while (await r.ReadAsync(ct))
                        people.Add((r.GetString(0), r.GetInt32(1), r.IsDBNull(2) ? null : r.GetInt32(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4)));
                }
                var byCard = people.Where(p => X.CardKey(p.Rfid) is not null).GroupBy(p => X.CardKey(p.Rfid)!).ToDictionary(g => g.Key, g => g.ToList());
                foreach (var pin in pins)
                {
                    var owners = people.Where(p => p.Pin == pin).ToList();
                    if (owners.Count != 1 || !cards.TryGetValue(pin, out var card) || card is null)
                    {
                        res.Skipped++;
                        continue;
                    }
                    var who = owners[0];
                    var key = X.CardKey(card)!;
                    if (X.CardKey(who.Rfid) == key)
                        continue;   // already the same
                    if (X.CardKey(who.Rfid) is not null && !request.Overwrite)
                    {
                        res.HadCard++;
                        continue;
                    }
                    if (byCard.TryGetValue(key, out var holders) && holders.Any(h => h.Type != who.Type || h.Id != who.Id))
                    {
                        var h = holders.First(h => h.Type != who.Type || h.Id != who.Id);
                        res.Taken.Add($"{pin}: {card} ({h.Name})");
                        continue;
                    }
                    await using var upd = new SqlCommand(who.Type == "S"
                        ? "UPDATE dbo.Student SET RFID = @RFID WHERE StudentID = @Id AND SchoolID = @School"
                        : "UPDATE dbo.Employee_Info SET RFID = @RFID WHERE EmployeeID = @Id AND SchoolID = @School", con, tx);
                    upd.Parameters.Add("@RFID", SqlDbType.NVarChar, 50).Value = card;
                    upd.Parameters.Add("@Id", SqlDbType.Int).Value = who.Id;
                    upd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
                    res.Saved += await upd.ExecuteNonQueryAsync(ct);
                    if (X.CardKey(who.Rfid) is { } oldKey && byCard.TryGetValue(oldKey, out var oldHolders))
                        oldHolders.RemoveAll(h => h.Type == who.Type && h.Id == who.Id);   // their old card is free now
                    byCard[key] = [(who.Type, who.Id, who.Pin, who.Name, card)];
                }
                if (lease.Tx is null)
                    await tx.CommitAsync(ct);
            }
            catch
            {
                if (lease.Tx is null)
                    await tx.RollbackAsync(ct);
                throw;
            }
            finally
            {
                if (lease.Tx is null)
                    await tx.DisposeAsync();
            }
            res.Succeeded = true;
            _log.LogInformation("Device push: {User} saved {Count} card(s) from device {Device} into school {School} ({Taken} taken, {Had} had another card).",
                session.UserName, res.Saved, request.DeviceId, session.SchoolID, res.Taken.Count, res.HadCard);
            return res;
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: saving device cards failed for device {Device}.", request.DeviceId);
            res.Error = "dp.err.dbError";
            return res;
        }
    }

    /// <summary>
    /// "Send Sikkhaloy's data to the device" for these PINs of one device: name and card as in Sikkhaloy. A person whose card only the device has
    /// would lose it ("Card="): such PINs are sent only with AllowCardRemoval (the office confirmed), else counted in Skipped with an error when nothing went.
    /// </summary>
    public async Task<DevicePushResult> PushCompareAsync(SessionSnapshot session, DevicePushComparePushRequest? request, CancellationToken ct, DateTime? now = null)
    {
        if (request is null || request.DeviceId <= 0)
            return Fail("dp.err.notFound");
        var pins = request.Pins.Where(p => p > 0 && p <= MaxPin).Distinct().Take(5000).ToHashSet();
        if (pins.Count == 0)
            return Fail("dp.users.err.people");
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await UserSyncReadyAsync(con, tx, ct) || !await CompareReadyAsync(con, tx, ct))
                return Fail("dp.users.err.compareNotReady");
            var devices = await SchoolDevicesAsync(con, tx, session.SchoolID, [request.DeviceId], ct);
            if (devices.Count == 0)
                return Fail("dp.err.notFound");
            var (deviceId, serial) = devices[0];
            var cards = await DeviceCardsAsync(con, tx, deviceId, pins, ct);
            var users = BuildUsers(await LoadPeopleAsync(con, tx, session.SchoolID, DevicePushUserScope.All, 0, 0, null, ct),
                await DuplicatePinsAsync(con, tx, session.SchoolID, ct), new DevicePushUserSendResult()).Where(u => pins.Contains(u.Pin)).ToList();
            var items = new List<QueueItem>();
            var needConfirm = 0;
            foreach (var u in users)
            {
                var clear = u.Card is null && cards.GetValueOrDefault(u.Pin) is not null;
                if (clear && !request.AllowCardRemoval)
                {
                    needConfirm++;
                    continue;
                }
                items.Add(new QueueItem(deviceId, serial, u.Pin, C.KindUpdate, C.UserUpdate(u.Pin, u.Name, u.Card, clear), u.UserType, u.PersonId, u.Name, u.Card, "set"));
            }
            var skipped = pins.Count - items.Count;
            if (items.Count == 0)
                return new DevicePushResult { Error = needConfirm > 0 ? "dp.users.err.cardRemoval" : "dp.users.err.nobody", Skipped = skipped };
            var queued = await QueueAsync(con, tx, session.SchoolID, items, session.UserName, "Manual", now ?? DateTime.Now, ct);
            _log.LogInformation("Device push: {User} sent {Count} person(s) from the compare list to device {Device} of school {School}.", session.UserName, queued, deviceId, session.SchoolID);
            return new DevicePushResult { Succeeded = true, Count = queued, Skipped = skipped };
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: sending compare rows failed for device {Device}.", request.DeviceId);
            return Fail("dp.err.dbError");
        }
    }
}
