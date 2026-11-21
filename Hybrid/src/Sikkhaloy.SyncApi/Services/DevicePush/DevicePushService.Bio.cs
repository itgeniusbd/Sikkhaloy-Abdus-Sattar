using System.Collections.Concurrent;
using System.Data;
using System.Globalization;
using System.Text;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.DevicePush;
using B = Sikkhaloy.SyncApi.Services.DevicePush.DevicePushBioText;
using C = Sikkhaloy.SyncApi.Services.DevicePush.DevicePushCommandText;

namespace Sikkhaloy.SyncApi.Services.DevicePush;

// Fingerprint BACKUP and RESTORE over the same ADMS connection (no re-enrolment after a wiped or replaced device):
//   Store:   the EXISTING dbo.Device_Finger_Print_Record, exactly as the desktop attendance software (AttendanceDevice + Attendance_API / V2 API)
//            uses it: SchoolID, DeviceID = the person's device user number (PIN), Finger_Index 0-9, Temp_Data = the ZK template string (base64, the
//            same text the SDK's GetUserTmpExStr gives and ADMS sends as TMP), Flag = 0 invalid / 1 valid / 3 duress. So fingerprints the desktop
//            software saved can be restored over ADMS, and the desktop software can restore what ADMS backed up. One row per school + PIN + finger
//            (old duplicate rows are all updated, none deleted). Only PINs of the school's own students / staff are stored.
//   Backup:  the office asks -> fingerprint queries are queued (Kind BioQuery) -> the device uploads FINGERTMP / BIODATA records (cdata, querydata).
//            A device with AutoBackupBio = 1 is told (handshake TransFlag) to send new enrolments by itself, so they are backed up as they happen.
//   Restore: per target device: DATA UPDATE USERINFO first, then the person's fingerprints (FINGERTMP, or BIODATA if that is what the device sends),
//            only where the template's algorithm (ZKFinger 10 = "SS21" header) matches the device's fingerprint version; unknown = sent and reported.
//   Faces are NOT stored: the desktop software reads every row of this table as a fingerprint (SetUserTmpExStr, finger count / colours) and its upload
//            deletes and re-writes all rows of a PIN, so a face row would be sent as a wrong fingerprint and silently wiped. Faces are skipped and counted.
// SENSITIVE: templates are biometric data. They are never logged, never returned to the browser (only counts), and only for the school's own devices.
// Needs Device_Push_DeviceData_Migration.sql; without it the backup buttons say the script is missing.
public sealed partial class DevicePushService
{
    private static volatile bool _bioOk;
    private readonly ConcurrentDictionary<int, string> _lastInfo = new();

    internal static async Task<bool> BioReadyAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct)
    {
        if (_bioOk)
            return true;
        await using var cmd = new SqlCommand("""
SELECT CASE WHEN OBJECT_ID(N'dbo.Device_Finger_Print_Record', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.Hybrid_DevicePush_Command', N'CommandText') = -1
             AND COL_LENGTH(N'dbo.Hybrid_DevicePush_Device', N'AutoBackupBio') IS NOT NULL AND COL_LENGTH(N'dbo.Hybrid_DevicePush_Device', N'BioAskedAt') IS NOT NULL
             AND COL_LENGTH(N'dbo.Hybrid_DevicePush_Device', N'BioAt') IS NOT NULL AND COL_LENGTH(N'dbo.Hybrid_DevicePush_Device', N'FpVersion') IS NOT NULL
             AND COL_LENGTH(N'dbo.Hybrid_DevicePush_Device', N'FaceVersion') IS NOT NULL AND COL_LENGTH(N'dbo.Hybrid_DevicePush_Device', N'BioReceived') IS NOT NULL
             AND COL_LENGTH(N'dbo.Hybrid_DevicePush_Device', N'BioFormat') IS NOT NULL THEN 1 ELSE 0 END
""", con, tx);
        var ok = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
        if (ok && tx is null && System.Transactions.Transaction.Current is null)
            _bioOk = true;
        return ok;
    }

    // ------------------------------------------------------------------ device side

    /// <summary>Handshake: true = this device should send new enrolments (users, fingerprints, faces) by itself. False on any problem.</summary>
    internal async Task<bool> AutoBackupBioAsync(PushDevice device, CancellationToken ct)
    {
        try
        {
            await using var lease = await LeaseAsync(ct);
            if (!await BioReadyAsync(lease.Con, lease.Tx, ct))
                return false;
            await using var cmd = new SqlCommand("SELECT AutoBackupBio FROM dbo.Hybrid_DevicePush_Device WHERE DeviceID = @D", lease.Con, lease.Tx);
            cmd.Parameters.Add("@D", SqlDbType.Int).Value = device.DeviceID;
            return await cmd.ExecuteScalarAsync(ct) is true;
        }
        catch (SqlException)
        {
            return false;
        }
    }

    /// <summary>The device's fingerprint / face algorithm versions from its INFO (getrequest) or options upload; stored when they change.</summary>
    internal async Task NoteDeviceInfoAsync(PushDevice device, string? info, string? options, CancellationToken ct)
    {
        var (fp, face) = B.Versions(info, options);
        if (fp is null && face is null)
            return;
        var key = (fp ?? "") + "|" + (face ?? "");
        if (_lastInfo.TryGetValue(device.DeviceID, out var last) && last == key)
            return;
        try
        {
            await using var lease = await LeaseAsync(ct);
            if (!await BioReadyAsync(lease.Con, lease.Tx, ct))
                return;
            await using var cmd = new SqlCommand("UPDATE dbo.Hybrid_DevicePush_Device SET FpVersion = ISNULL(@Fp, FpVersion), FaceVersion = ISNULL(@Face, FaceVersion) WHERE DeviceID = @D", lease.Con, lease.Tx);
            cmd.Parameters.Add("@Fp", SqlDbType.VarChar, 10).Value = (object?)fp ?? DBNull.Value;
            cmd.Parameters.Add("@Face", SqlDbType.VarChar, 10).Value = (object?)face ?? DBNull.Value;
            cmd.Parameters.Add("@D", SqlDbType.Int).Value = device.DeviceID;
            await cmd.ExecuteNonQueryAsync(ct);
            _lastInfo[device.DeviceID] = key;
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Device push: the algorithm versions of device {Device} could not be stored.", device.DeviceID);
        }
    }

    /// <summary>
    /// Fingerprints in a device upload, stored in Device_Finger_Print_Record (desktop format, see the top of this file): per school + PIN + finger,
    /// the newest wins. Faces, other biometrics, fingers outside 0-9 and PINs that are not the school's students / staff are skipped.
    /// Returns how many fingerprints were stored. Never logs template data; never throws for a database problem (the device must get its OK).
    /// </summary>
    internal async Task<int> IngestTemplatesAsync(PushDevice device, string? body, string? tableHint, DateTime now, CancellationToken ct)
    {
        var list = B.Parse(body, tableHint);
        if (list.Count == 0)
            return 0;
        var fingers = list.Where(t => t.BioType == 1 && t.No is >= 0 and <= 9 && t.Idx == 0)
            .GroupBy(t => (t.Pin, t.No)).Select(g => g.Last()).ToList();
        var skipped = list.Count - fingers.Count;
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            if (!await BioReadyAsync(con, lease.Tx, ct))
                return 0;
            var known = await KnownPinsAsync(con, lease.Tx, device.SchoolID, ct);
            fingers = fingers.Where(t => known.ContainsKey(t.Pin)).ToList();
            var format = list.Any(t => t.Source == B.SrcBio) && !list.Any(t => t.Source == B.SrcFinger) ? B.SrcBio : list.Any(t => t.Source == B.SrcFinger) ? B.SrcFinger : null;
            var tx = lease.Tx ?? (SqlTransaction)await con.BeginTransactionAsync(ct);
            try
            {
                const int chunk = 200;   // 4 parameters a row
                for (var start = 0; start < fingers.Count; start += chunk)
                {
                    var part = fingers.Skip(start).Take(chunk).ToList();
                    var values = new StringBuilder();
                    await using var cmd = new SqlCommand { Connection = con, Transaction = tx };
                    for (var i = 0; i < part.Count; i++)
                    {
                        if (i > 0) values.Append(',');
                        values.Append($"(@p{i},@x{i},@f{i},@t{i})");
                        cmd.Parameters.Add($"@p{i}", SqlDbType.Int).Value = part[i].Pin;
                        cmd.Parameters.Add($"@x{i}", SqlDbType.Int).Value = part[i].No;
                        cmd.Parameters.Add($"@f{i}", SqlDbType.Int).Value = B.FlagOf(part[i]);
                        cmd.Parameters.Add($"@t{i}", SqlDbType.NVarChar, -1).Value = part[i].Tmp;
                    }
                    cmd.CommandText = $"""
DECLARE @s TABLE (Pin int NOT NULL, Idx int NOT NULL, Flag int NOT NULL, Tmp nvarchar(max) NOT NULL, PRIMARY KEY (Pin, Idx));
INSERT INTO @s (Pin, Idx, Flag, Tmp) VALUES {values};
UPDATE f SET Temp_Data = s.Tmp, Flag = s.Flag
FROM dbo.Device_Finger_Print_Record AS f WITH (UPDLOCK, HOLDLOCK) INNER JOIN @s AS s ON f.SchoolID = @School AND f.DeviceID = s.Pin AND f.Finger_Index = s.Idx;
INSERT INTO dbo.Device_Finger_Print_Record (SchoolID, DeviceID, Finger_Index, Temp_Data, Flag)
SELECT @School, s.Pin, s.Idx, s.Tmp, s.Flag FROM @s AS s
WHERE NOT EXISTS (SELECT 1 FROM dbo.Device_Finger_Print_Record AS f WITH (UPDLOCK, HOLDLOCK) WHERE f.SchoolID = @School AND f.DeviceID = s.Pin AND f.Finger_Index = s.Idx);
""";
                    cmd.Parameters.Add("@School", SqlDbType.Int).Value = device.SchoolID;
                    await cmd.ExecuteNonQueryAsync(ct);
                }
                await using (var at = new SqlCommand("""
UPDATE dbo.Hybrid_DevicePush_Device SET BioAt = @Now, BioReceived = ISNULL(BioReceived, 0) + @N, BioFormat = ISNULL(@Format, BioFormat) WHERE DeviceID = @D
""", con, tx))
                {
                    at.Parameters.Add("@Now", SqlDbType.DateTime).Value = now;
                    at.Parameters.Add("@N", SqlDbType.Int).Value = fingers.Count;
                    at.Parameters.Add("@Format", SqlDbType.VarChar, 10).Value = (object?)format ?? DBNull.Value;
                    at.Parameters.Add("@D", SqlDbType.Int).Value = device.DeviceID;
                    await at.ExecuteNonQueryAsync(ct);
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
            _log.LogInformation("Device push: device {Device} sent {Count} fingerprint(s) for the backup ({Skipped} face / other record(s) skipped).", device.DeviceID, fingers.Count, skipped);   // counts only
            return fingers.Count;
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
            _log.LogWarning("Device push: fingerprints of device {Device} could not be stored ({Error}).", device.DeviceID, ex.GetType().Name);   // no data in the log
            return 0;
        }
    }

    // ------------------------------------------------------------------ office side (DevicePushController, page access checked there)

    /// <summary>"Back up fingerprints": queues the fingerprint queries for one device of the school (PerPerson: one query per active person).</summary>
    public async Task<DevicePushResult> AskBioBackupAsync(SessionSnapshot session, DevicePushBioAskRequest? request, CancellationToken ct, DateTime? now = null)
    {
        if (request is null || request.DeviceId <= 0)
            return Fail("dp.err.notFound");
        var at = now ?? DateTime.Now;
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await UserSyncReadyAsync(con, tx, ct) || !await BioReadyAsync(con, tx, ct))
                return Fail("dp.users.err.bioNotReady");
            var devices = await SchoolDevicesAsync(con, tx, session.SchoolID, [request.DeviceId], ct);
            if (devices.Count == 0)
                return Fail("dp.err.notFound");
            var (deviceId, serial) = devices[0];
            var queries = new List<(int? Pin, string Text)>();
            if (request.PerPerson)
            {
                var users = BuildUsers(await LoadPeopleAsync(con, tx, session.SchoolID, DevicePushUserScope.All, 0, 0, null, ct),
                    await DuplicatePinsAsync(con, tx, session.SchoolID, ct), new DevicePushUserSendResult());
                foreach (var u in users.Take(5000))
                    foreach (var q in B.PinQueries(u.Pin))
                        queries.Add((u.Pin, q));
            }
            else
                queries.AddRange(Options.BioQueryCommands.Select(q => ((int?)null, q)));
            await using (var reset = new SqlCommand("""
UPDATE dbo.Hybrid_DevicePush_Command SET Status = 'Cancelled', DoneAt = @Now WHERE DeviceID = @D AND Kind = 'BioQuery' AND Status IN ('Pending', 'Sent');
UPDATE dbo.Hybrid_DevicePush_Device SET BioAskedAt = @Now, BioReceived = 0 WHERE DeviceID = @D AND SchoolID = @School;
""", con, tx))
            {
                reset.Parameters.Add("@Now", SqlDbType.DateTime).Value = at;
                reset.Parameters.Add("@D", SqlDbType.Int).Value = deviceId;
                reset.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
                await reset.ExecuteNonQueryAsync(ct);
            }
            var queued = await InsertRawCommandsAsync(con, tx, session.SchoolID, deviceId, serial, B.KindBioQuery, queries, session.UserName, at, ct);
            _log.LogInformation("Device push: {User} asked device {Device} of school {School} for its fingerprints ({Count} queries).", session.UserName, deviceId, session.SchoolID, queued);
            return new DevicePushResult { Succeeded = true, Count = queued };
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: asking device {Device} for its templates failed.", request.DeviceId);
            return Fail("dp.err.dbError");
        }
    }

    /// <summary>Commands written as they are (queries, templates): nvarchar(max) text, in the given order, 50 a batch.</summary>
    private static async Task<int> InsertRawCommandsAsync(SqlConnection con, SqlTransaction? tx, int schoolId, int deviceId, string serial, string kind,
        List<(int? Pin, string Text)> commands, string? by, DateTime now, CancellationToken ct)
    {
        var total = 0;
        for (var start = 0; start < commands.Count; start += 50)
        {
            var part = commands.Skip(start).Take(50).ToList();
            var sql = new StringBuilder();
            await using var cmd = new SqlCommand { Connection = con, Transaction = tx };
            for (var i = 0; i < part.Count; i++)
            {
                sql.Append($"INSERT INTO dbo.Hybrid_DevicePush_Command (SchoolID, DeviceID, SerialNumber, Pin, Kind, CommandText, Status, Attempts, Source, CreatedAt, CreatedBy) VALUES (@School, @D, @Sn, @p{i}, @Kind, @t{i}, 'Pending', 0, 'Manual', @Now, @By);\n");
                cmd.Parameters.Add($"@p{i}", SqlDbType.Int).Value = (object?)part[i].Pin ?? DBNull.Value;
                cmd.Parameters.Add($"@t{i}", SqlDbType.NVarChar, -1).Value = part[i].Text;
            }
            cmd.CommandText = sql.ToString();
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = schoolId;
            cmd.Parameters.Add("@D", SqlDbType.Int).Value = deviceId;
            cmd.Parameters.Add("@Sn", SqlDbType.NVarChar, 50).Value = serial;
            cmd.Parameters.Add("@Kind", SqlDbType.VarChar, 12).Value = kind;
            cmd.Parameters.Add("@Now", SqlDbType.DateTime).Value = now;
            cmd.Parameters.Add("@By", SqlDbType.NVarChar, 100).Value = (object?)Truncate(by, 100) ?? DBNull.Value;
            await cmd.ExecuteNonQueryAsync(ct);
            total += part.Count;
        }
        return total;
    }

    /// <summary>What the server has backed up for the school (counts only) and the backup state of each of its devices.</summary>
    public async Task<DevicePushBioStatusDto> BioStatusAsync(SessionSnapshot session, CancellationToken ct, DateTime? now = null)
    {
        var dto = new DevicePushBioStatusDto();
        var at = now ?? DateTime.Now;
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await SchemaReadyAsync(con, tx, ct) || !await UserSyncReadyAsync(con, tx, ct) || !await BioReadyAsync(con, tx, ct))
            {
                dto.Ready = false;
                return dto;
            }
            var active = BuildUsers(await LoadPeopleAsync(con, tx, session.SchoolID, DevicePushUserScope.All, 0, 0, null, ct),
                await DuplicatePinsAsync(con, tx, session.SchoolID, ct), new DevicePushUserSendResult()).Select(u => u.Pin).ToHashSet();
            dto.ActivePeople = active.Count;
            await using (var s = new SqlCommand("""
SELECT DISTINCT DeviceID, Finger_Index FROM dbo.Device_Finger_Print_Record
WHERE SchoolID = @School AND DeviceID IS NOT NULL AND Finger_Index BETWEEN 0 AND 9 AND Temp_Data IS NOT NULL AND Temp_Data <> N''
""", con, tx))
            {
                s.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
                var people = new HashSet<int>();
                await using var r = await s.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var pin = r.GetInt32(0);
                    dto.StoredFingers++;
                    if (!active.Contains(pin))
                        continue;
                    dto.Fingers++;
                    people.Add(pin);
                }
                dto.PeopleFinger = people.Count;
            }
            await using (var d = new SqlCommand("""
SELECT d.DeviceID, d.FpVersion, d.FaceVersion, d.AutoBackupBio, d.BioAskedAt, d.BioAt, d.LastSeenAt,
       ISNULL(d.BioReceived, 0),
       (SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command AS c WHERE c.DeviceID = d.DeviceID AND c.Kind = 'BioQuery' AND c.Status IN ('Pending', 'Sent') AND c.CreatedAt >= ISNULL(d.BioAskedAt, '19000101')),
       (SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command AS c WHERE c.DeviceID = d.DeviceID AND c.Kind = 'BioQuery' AND c.Status = 'Done' AND c.CreatedAt >= ISNULL(d.BioAskedAt, '19000101')),
       (SELECT TOP (1) c.ReturnCode FROM dbo.Hybrid_DevicePush_Command AS c WHERE c.DeviceID = d.DeviceID AND c.Kind = 'BioQuery' AND c.Status = 'Failed' AND c.CreatedAt >= ISNULL(d.BioAskedAt, '19000101') ORDER BY c.CommandID),
       (SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command AS c WHERE c.DeviceID = d.DeviceID AND c.Kind = 'BioRestore' AND c.Status IN ('Pending', 'Sent')),
       (SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command AS c WHERE c.DeviceID = d.DeviceID AND c.Kind = 'BioRestore' AND c.Status = 'Failed'),
       (SELECT MAX(c.DoneAt) FROM dbo.Hybrid_DevicePush_Command AS c WHERE c.DeviceID = d.DeviceID AND c.Kind = 'BioQuery' AND c.Status = 'Done'),
       d.BioFormat
FROM dbo.Hybrid_DevicePush_Device AS d WHERE d.SchoolID = @School ORDER BY d.DeviceID
""", con, tx))
            {
                d.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
                await using var r = await d.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var dev = new DevicePushBioDeviceDto
                    {
                        DeviceId = r.GetInt32(0),
                        FpVersion = r.IsDBNull(1) ? null : r.GetString(1),
                        FaceVersion = r.IsDBNull(2) ? null : r.GetString(2),
                        AutoBackup = r.GetBoolean(3),
                        AskedAt = r.IsDBNull(4) ? null : r.GetDateTime(4),
                        LastAt = r.IsDBNull(5) ? null : r.GetDateTime(5),
                        ReceivedSinceAsk = r.GetInt32(7),
                        RestoreWaiting = r.GetInt32(11),
                        RestoreFailed = r.GetInt32(12),
                        Format = r.IsDBNull(14) ? null : r.GetString(14)
                    };
                    if (dev.LastAt is DateTime la && (dto.LastAt is null || la > dto.LastAt))
                        dto.LastAt = la;
                    var online = !r.IsDBNull(6) && DevicePushOnline.IsOnline(r.GetDateTime(6), at);
                    var open = r.GetInt32(8);
                    var done = r.GetInt32(9);
                    int? code = r.IsDBNull(10) ? null : r.GetInt32(10);
                    DateTime? lastDone = r.IsDBNull(13) ? null : r.GetDateTime(13);
                    if (dev.AskedAt is DateTime asked)
                    {
                        var waited = (at - asked).TotalSeconds;
                        if (dev.ReceivedSinceAsk > 0 && open == 0)
                            dev.State = DevicePushCompareState.Ready;
                        else if (open > 0 && (waited < Options.UserQueryWaitSeconds || dev.ReceivedSinceAsk > 0))
                            dev.State = DevicePushCompareState.Waiting;
                        else if (open == 0 && done > 0 && lastDone is DateTime ld && (at - ld).TotalSeconds < 45)
                            dev.State = DevicePushCompareState.Waiting;
                        else if (dev.ReceivedSinceAsk > 0)
                            dev.State = DevicePushCompareState.Ready;
                        else
                        {
                            dev.State = DevicePushCompareState.NoAnswer;
                            dev.NoAnswerReason = !online ? "offline" : done == 0 && code is not null ? "unsupported" : "timeout";
                            dev.NoAnswerCode = code;
                        }
                    }
                    dto.Devices.Add(dev);
                }
            }
            return dto;
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: backup status failed for school {School}.", session.SchoolID);
            dto.LoadError = "dp.err.dbError";
            return dto;
        }
    }

    /// <summary>Automatic backup of new enrolments for one device of the school (handshake TransFlag, from the device's next handshake).</summary>
    public async Task<DevicePushResult> SetAutoBackupAsync(SessionSnapshot session, DevicePushAutoSyncRequest? request, CancellationToken ct)
    {
        if (request is null || request.DeviceId <= 0)
            return Fail("dp.err.notFound");
        try
        {
            await using var lease = await LeaseAsync(ct);
            if (!await BioReadyAsync(lease.Con, lease.Tx, ct))
                return Fail("dp.users.err.bioNotReady");
            await using var cmd = new SqlCommand("UPDATE dbo.Hybrid_DevicePush_Device SET AutoBackupBio = @On WHERE DeviceID = @D AND SchoolID = @School", lease.Con, lease.Tx);
            cmd.Parameters.Add("@On", SqlDbType.Bit).Value = request.On;
            cmd.Parameters.Add("@D", SqlDbType.Int).Value = request.DeviceId;
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
            return await cmd.ExecuteNonQueryAsync(ct) == 0 ? Fail("dp.err.notFound") : new DevicePushResult { Succeeded = true };
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: auto backup switch failed for device {Device}.", request.DeviceId);
            return Fail("dp.err.dbError");
        }
    }

    /// <summary>
    /// "Send fingerprints from the server": for each chosen device of the school and each chosen active person that has a backup:
    /// DATA UPDATE USERINFO (so the user exists), then the person's fingerprints, skipping those whose algorithm version does not match the device.
    /// PreviewOnly counts and queues nothing.
    /// </summary>
    public async Task<DevicePushBioRestoreResult> RestoreBioAsync(SessionSnapshot session, DevicePushBioRestoreRequest? request, CancellationToken ct, DateTime? now = null)
    {
        var res = new DevicePushBioRestoreResult();
        if (request is null || request.Scope is not (DevicePushUserScope.All or DevicePushUserScope.People))
        {
            res.Error = "dp.users.err.scope";
            return res;
        }
        if (request.Scope == DevicePushUserScope.People && request.People.Count == 0)
        {
            res.Error = "dp.users.err.people";
            return res;
        }
        var at = now ?? DateTime.Now;
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await UserSyncReadyAsync(con, tx, ct) || !await BioReadyAsync(con, tx, ct))
            {
                res.Error = "dp.users.err.bioNotReady";
                return res;
            }
            var devices = await SchoolDevicesAsync(con, tx, session.SchoolID, request.DeviceIds, ct);
            if (devices.Count == 0)
            {
                res.Error = "dp.users.err.device";
                return res;
            }
            var users = BuildUsers(await LoadPeopleAsync(con, tx, session.SchoolID, request.Scope, 0, 0, request.People, ct),
                await DuplicatePinsAsync(con, tx, session.SchoolID, ct), new DevicePushUserSendResult());
            var byPin = users.ToDictionary(u => u.Pin);
            var fingers = new Dictionary<int, List<(int Idx, int Flag, string Tmp)>>();
            await using (var t = new SqlCommand("""
SELECT DeviceID, Finger_Index, ISNULL(Flag, 1), Temp_Data FROM
  (SELECT DeviceID, Finger_Index, Flag, Temp_Data, ROW_NUMBER() OVER (PARTITION BY DeviceID, Finger_Index ORDER BY Finger_PrintID DESC) AS rn
   FROM dbo.Device_Finger_Print_Record
   WHERE SchoolID = @School AND DeviceID IS NOT NULL AND Finger_Index BETWEEN 0 AND 9 AND Temp_Data IS NOT NULL AND Temp_Data <> N'') AS x
WHERE rn = 1 ORDER BY DeviceID, Finger_Index
""", con, tx))
            {
                t.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
                await using var r = await t.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var pin = r.GetInt32(0);
                    if (!byPin.ContainsKey(pin))
                        continue;
                    if (!fingers.TryGetValue(pin, out var l))
                        fingers[pin] = l = [];
                    l.Add((r.GetInt32(1), r.GetInt32(2), r.GetString(3)));
                }
            }
            res.Devices = devices.Count;
            res.NoBackup = users.Count(u => !fingers.ContainsKey(u.Pin));
            res.People = fingers.Count;
            foreach (var (deviceId, serial) in devices)
            {
                string? fp = null, format = null;
                await using (var v = new SqlCommand("SELECT FpVersion, BioFormat FROM dbo.Hybrid_DevicePush_Device WHERE DeviceID = @D", con, tx))
                {
                    v.Parameters.Add("@D", SqlDbType.Int).Value = deviceId;
                    await using var r = await v.ExecuteReaderAsync(ct);
                    if (await r.ReadAsync(ct))
                    {
                        fp = r.IsDBNull(0) ? null : r.GetString(0);
                        format = r.IsDBNull(1) ? null : r.GetString(1);
                    }
                }
                format = format == B.SrcBio ? B.SrcBio : Options.BioRestoreFormat;
                var userItems = new List<QueueItem>();
                var bio = new List<(int? Pin, string Text)>();
                foreach (var (pin, list) in fingers)
                {
                    var u = byPin[pin];
                    var any = false;
                    foreach (var (idx, flag, tmp) in list)
                    {
                        var ver = B.TemplateVersion(tmp);
                        if (!B.Compatible(ver, fp, out var unknown))
                        {
                            res.Incompatible++;
                            continue;
                        }
                        if (unknown) res.Unchecked++;
                        res.Fingers++;
                        bio.Add((pin, B.FingerCommand(pin, idx, flag, tmp, format, ver)));
                        any = true;
                    }
                    if (any)
                        userItems.Add(new QueueItem(deviceId, serial, pin, C.KindUpdate, C.UserUpdate(pin, u.Name, u.Card), u.UserType, u.PersonId, u.Name, u.Card, "set"));
                }
                if (request.PreviewOnly)
                    continue;
                if (userItems.Count == 0)
                    continue;
                var pins = string.Join(",", userItems.Select(u => u.Pin.ToString(CultureInfo.InvariantCulture)));   // ints only
                await using (var cancel = new SqlCommand($"UPDATE dbo.Hybrid_DevicePush_Command SET Status = 'Cancelled', DoneAt = @Now WHERE DeviceID = @D AND Kind = 'BioRestore' AND Status = 'Pending' AND Pin IN ({pins})", con, tx))
                {
                    cancel.Parameters.Add("@Now", SqlDbType.DateTime).Value = at;
                    cancel.Parameters.Add("@D", SqlDbType.Int).Value = deviceId;
                    await cancel.ExecuteNonQueryAsync(ct);   // a new restore of a person replaces the one that has not gone yet
                }
                res.Queued += await QueueAsync(con, tx, session.SchoolID, userItems, session.UserName, "Manual", at, ct);   // the users first ...
                res.Queued += await InsertRawCommandsAsync(con, tx, session.SchoolID, deviceId, serial, B.KindBio, bio, session.UserName, at, ct);   // ... then their fingerprints
            }
            res.Succeeded = true;
            if (!request.PreviewOnly)
                _log.LogInformation("Device push: {User} queued {Count} restore command(s) (fingerprints) for {Devices} device(s) of school {School}.",
                    session.UserName, res.Queued, devices.Count, session.SchoolID);
            return res;
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: restore failed for school {School}.", session.SchoolID);
            res.Error = "dp.err.dbError";
            return res;
        }
    }
}
