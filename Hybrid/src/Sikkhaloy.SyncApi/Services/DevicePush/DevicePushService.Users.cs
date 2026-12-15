using System.Collections.Concurrent;
using System.Data;
using System.Globalization;
using System.Text;
using System.Transactions;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.DevicePush;
using Sikkhaloy.SyncApi.Services.Face;
using C = Sikkhaloy.SyncApi.Services.DevicePush.DevicePushCommandText;

namespace Sikkhaloy.SyncApi.Services.DevicePush;

// Server -> device user sync over the same ADMS connection the punches use (no desktop software, no DHCP switching):
//   queue (Hybrid_DevicePush_Command) -> the device's poll (getrequest) gets "C:<id>:DATA UPDATE USERINFO ..." -> its result (devicecmd) marks Done / Failed.
//   The office queues people by hand ("Send users to device"); a device with AutoSyncUsers = 1 is also kept in step automatically: on its poll (at most every
//   DevicePush:UserSyncSeconds) the server compares the school's active people with what it last sent (Hybrid_DevicePush_UserState) and queues only the
//   difference. That catches every way a person is added or changed (office pages, admission, the offline desktop app's sync, SQL triggers that give the
//   Device ID) without touching any save path, so a save can never fail because of a device.
// The PIN is the person's Device ID (Student.DeviceID / Employee_Info.DeviceID): the same number EvaluateAsync matches an ATTLOG punch with.
public sealed partial class DevicePushService
{
    private static volatile bool _userSyncOk;
    private readonly ConcurrentDictionary<int, DateTime> _lastReconcile = new();
    private readonly ConcurrentDictionary<int, byte> _reconciling = new();

    /// <summary>Largest Device ID (device user number / PIN) sent to a device: 9 digits.</summary>
    internal const int MaxPin = 999_999_999;

    internal sealed record PersonRow(string Type, int PersonId, int? Pin, string Code, string Name, string? Rfid, string? ClassName);

    private sealed record QueueItem(int DeviceId, string Serial, int Pin, string Kind, string Text, string? UserType, int? PersonId, string? Name, string? Card, string StateOp);

    /// <summary>True when Device_Push_UserSync_Migration.sql was run (queue, state table, AutoSyncUsers column).</summary>
    internal static async Task<bool> UserSyncReadyAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct)
    {
        if (_userSyncOk)
            return true;
        await using var cmd = new SqlCommand("""
SELECT CASE WHEN OBJECT_ID(N'dbo.Hybrid_DevicePush_Command', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.Hybrid_DevicePush_UserState', N'U') IS NOT NULL
             AND COL_LENGTH(N'dbo.Hybrid_DevicePush_Device', N'AutoSyncUsers') IS NOT NULL THEN 1 ELSE 0 END
""", con, tx);
        var ok = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
        if (ok && tx is null && Transaction.Current is null)
            _userSyncOk = true;
        return ok;
    }

    /// <summary>The getrequest answer for a Security PUSH device: each "C:&lt;id&gt;:&lt;command&gt;" line translated to the table command form.</summary>
    internal static string TranslatePollForSecurity(string poll)
    {
        if (string.IsNullOrEmpty(poll) || poll == "OK")
            return poll;
        var sb = new System.Text.StringBuilder();
        foreach (var raw in poll.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0)
                continue;
            if (line.StartsWith("C:", StringComparison.Ordinal))
            {
                var second = line.IndexOf(':', 2);
                if (second > 0)
                    line = line[..(second + 1)] + DevicePushSecurityText.Translate(line[(second + 1)..]);
            }
            sb.Append(line).Append('\n');
        }
        return sb.Length == 0 ? "OK" : sb.ToString();
    }

    // ------------------------------------------------------------------ device side (IclockController)

    /// <summary>
    /// The answer to the device's poll (GET /iclock/getrequest): up to DevicePush:CommandsPerPoll queued commands as "C:&lt;id&gt;:&lt;command&gt;" lines,
    /// marked Sent. A Sent command without a result after DevicePush:CommandTimeoutSeconds is handed out again; after DevicePush:CommandMaxAttempts
    /// tries it is Failed (Error = Timeout). "OK" = nothing to do (also when the user sync script was not run). Never throws for a database problem.
    /// </summary>
    internal async Task<string> NextCommandsAsync(PushDevice device, DateTime now, CancellationToken ct)
    {
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await UserSyncReadyAsync(con, tx, ct))
                return "OK";
            await AutoSyncIfDueAsync(con, tx, device, now, ct);
            if (_security?.IsSecurity(device.Serial) == true)
                await QueueAccessAuthorizationsAsync(con, tx, device, now, ct);

            var stale = now.AddSeconds(-Options.CommandTimeoutSeconds);
            await using (var expire = new SqlCommand("""
UPDATE dbo.Hybrid_DevicePush_Command SET Status = 'Failed', Error = 'Timeout', DoneAt = @Now
WHERE DeviceID = @D AND Status = 'Sent' AND SentAt < @Stale AND Attempts >= @Max
""", con, tx))
            {
                expire.Parameters.Add("@Now", SqlDbType.DateTime).Value = now;
                expire.Parameters.Add("@D", SqlDbType.Int).Value = device.DeviceID;
                expire.Parameters.Add("@Stale", SqlDbType.DateTime).Value = stale;
                expire.Parameters.Add("@Max", SqlDbType.Int).Value = Options.CommandMaxAttempts;
                await expire.ExecuteNonQueryAsync(ct);
            }
            var handed = new List<(long Id, string Text)>();
            await using (var take = new SqlCommand("""
;WITH q AS (
    SELECT TOP (@N) CommandID, CommandText, Status, SentAt, Attempts
    FROM dbo.Hybrid_DevicePush_Command WITH (ROWLOCK, UPDLOCK, READPAST)
    WHERE DeviceID = @D AND (Status = 'Pending' OR (Status = 'Sent' AND SentAt < @Stale))
    ORDER BY CommandID)
UPDATE q SET Status = 'Sent', SentAt = @Now, Attempts = CASE WHEN Attempts < 255 THEN Attempts + 1 ELSE 255 END
OUTPUT inserted.CommandID, inserted.CommandText;
""", con, tx))
            {
                take.Parameters.Add("@N", SqlDbType.Int).Value = Options.CommandsPerPoll;
                take.Parameters.Add("@D", SqlDbType.Int).Value = device.DeviceID;
                take.Parameters.Add("@Stale", SqlDbType.DateTime).Value = stale;
                take.Parameters.Add("@Now", SqlDbType.DateTime).Value = now;
                await using var r = await take.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                    handed.Add((r.GetInt64(0), r.GetString(1)));
            }
            if (handed.Count > 0)
                _log.LogInformation("Device push: {Count} command(s) handed to device {Device}.", handed.Count, device.DeviceID);
            return C.PollText(handed.OrderBy(h => h.Id));
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
            _log.LogWarning(ex, "Device push: command poll failed for device {Device}.", device.DeviceID);
            return "OK";
        }
    }

    /// <summary>The result lines of POST /iclock/devicecmd: Return = 0 is Done, anything else Failed (with the code). Only this device's commands change;
    /// a command that is already Done or was cancelled stays as it is. Returns how many commands changed.</summary>
    internal async Task<int> ApplyCommandResultsAsync(PushDevice device, string? body, DateTime now, CancellationToken ct, bool nonNegativeIsDone = false)
    {
        var results = C.ParseResults(body);
        if (results.Count == 0)
            return 0;
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await UserSyncReadyAsync(con, tx, ct))
                return 0;
            var changed = 0;
            var doneIds = new List<long>();
            foreach (var res in results)
            {
                await using var cmd = new SqlCommand("""
UPDATE dbo.Hybrid_DevicePush_Command
SET Status = CASE WHEN @Ret = 0 OR (@NonNeg = 1 AND @Ret > 0) THEN 'Done' ELSE 'Failed' END, ReturnCode = @Ret, Error = CASE WHEN @Ret = 0 OR (@NonNeg = 1 AND @Ret > 0) THEN NULL ELSE 'Device' END, DoneAt = @Now
WHERE CommandID = @Id AND DeviceID = @D AND (Status = 'Sent' OR (Status = 'Failed' AND Error = 'Timeout'))
""", con, tx);
                cmd.Parameters.Add("@Ret", SqlDbType.Int).Value = res.Return;
                cmd.Parameters.Add("@NonNeg", SqlDbType.Bit).Value = nonNegativeIsDone;
                cmd.Parameters.Add("@Now", SqlDbType.DateTime).Value = now;
                cmd.Parameters.Add("@Id", SqlDbType.BigInt).Value = res.Id;
                cmd.Parameters.Add("@D", SqlDbType.Int).Value = device.DeviceID;
                var n = await cmd.ExecuteNonQueryAsync(ct);
                changed += n;
                if (n > 0 && (res.Return == 0 || (nonNegativeIsDone && res.Return > 0)))
                    doneIds.Add(res.Id);
            }
            try
            {
                await ApplyDoneToDeviceListAsync(con, tx, device, doneIds, now, ct);   // the compare list follows our own Done commands
            }
            catch (SqlException ex)
            {
                _log.LogWarning(ex, "Device push: the compare list of device {Device} could not follow its command results.", device.DeviceID);
            }
            var failed = results.Count(r => !(r.Return == 0 || (nonNegativeIsDone && r.Return > 0)));
            _log.LogInformation("Device push: device {Device} reported {Count} command result(s), {Failed} failed, {Changed} applied.", device.DeviceID, results.Count, failed, changed);
            return changed;
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
            _log.LogWarning(ex, "Device push: command results of device {Device} could not be stored.", device.DeviceID);
            return 0;
        }
    }

    public const string KindAuth = "UserAuth";
    public const string KindAuthDelete = "UserAuthDel";

    /// <summary>
    /// Security PUSH (access control) devices only: every person on the device needs an access authorization (userauthorize, timezone 1 = 24 hours,
    /// door 1), otherwise the device says "Invalid Time Period". Queues, as their own commands with their own IDs (so each result is tracked by its
    /// own ID on /iclock/devicecmd):
    ///  - "DATA UPDATE USERAUTHORIZE PIN=n" after the person's newest user update, when no authorization command was made since that update
    ///    (covers the people sent before this feature, and people sent again after a rename / new card);
    ///  - "DATA DELETE USERAUTHORIZE PIN=n" after the person's newest user delete, when the person is not on the device any more and no such
    ///    command was made since that delete.
    /// Idempotent: a command already queued (whatever its status, except Cancelled) is not queued again. Never throws for a database problem.
    /// </summary>
    private async Task QueueAccessAuthorizationsAsync(SqlConnection con, SqlTransaction? tx, PushDevice device, DateTime now, CancellationToken ct)
    {
        try
        {
            await using var cmd = new SqlCommand("""
INSERT INTO dbo.Hybrid_DevicePush_Command (SchoolID, DeviceID, SerialNumber, Pin, Kind, CommandText, Status, Attempts, Source, CreatedAt, CreatedBy)
SELECT @School, s.DeviceID, @Sn, s.Pin, 'UserAuth', N'DATA UPDATE USERAUTHORIZE PIN=' + CONVERT(nvarchar(12), s.Pin), 'Pending', 0, 'Auto', @Now, N'Auto'
FROM dbo.Hybrid_DevicePush_UserState AS s
WHERE s.DeviceID = @D AND s.Excluded = 0
  AND NOT EXISTS (SELECT 1 FROM dbo.Hybrid_DevicePush_Command AS a
                  WHERE a.DeviceID = s.DeviceID AND a.Pin = s.Pin AND a.Kind = 'UserAuth' AND a.Status <> 'Cancelled'
                    AND a.CommandID > ISNULL((SELECT MAX(u.CommandID) FROM dbo.Hybrid_DevicePush_Command AS u
                                              WHERE u.DeviceID = s.DeviceID AND u.Pin = s.Pin AND u.Kind = 'UserUpdate' AND u.Status <> 'Cancelled'), 0))
ORDER BY s.Pin;

;WITH del AS (
    SELECT c.Pin, MAX(c.CommandID) AS LastDelete
    FROM dbo.Hybrid_DevicePush_Command AS c
    WHERE c.DeviceID = @D AND c.Kind = 'UserDelete' AND c.Pin IS NOT NULL AND c.Status <> 'Cancelled'
    GROUP BY c.Pin)
INSERT INTO dbo.Hybrid_DevicePush_Command (SchoolID, DeviceID, SerialNumber, Pin, Kind, CommandText, Status, Attempts, Source, CreatedAt, CreatedBy)
SELECT @School, @D, @Sn, d.Pin, 'UserAuthDel', N'DATA DELETE USERAUTHORIZE PIN=' + CONVERT(nvarchar(12), d.Pin), 'Pending', 0, 'Auto', @Now, N'Auto'
FROM del AS d
WHERE NOT EXISTS (SELECT 1 FROM dbo.Hybrid_DevicePush_UserState AS s WHERE s.DeviceID = @D AND s.Pin = d.Pin AND s.Excluded = 0)
  AND NOT EXISTS (SELECT 1 FROM dbo.Hybrid_DevicePush_Command AS u WHERE u.DeviceID = @D AND u.Pin = d.Pin AND u.Kind = 'UserUpdate' AND u.Status <> 'Cancelled' AND u.CommandID > d.LastDelete)
  AND NOT EXISTS (SELECT 1 FROM dbo.Hybrid_DevicePush_Command AS a WHERE a.DeviceID = @D AND a.Pin = d.Pin AND a.Kind = 'UserAuthDel' AND a.Status <> 'Cancelled' AND a.CommandID > d.LastDelete)
ORDER BY d.Pin;
""", con, tx);
            {
                cmd.Parameters.Add("@School", SqlDbType.Int).Value = device.SchoolID;
                cmd.Parameters.Add("@D", SqlDbType.Int).Value = device.DeviceID;
                cmd.Parameters.Add("@Sn", SqlDbType.NVarChar, 50).Value = device.Serial;
                cmd.Parameters.Add("@Now", SqlDbType.DateTime).Value = now;
                var n = await cmd.ExecuteNonQueryAsync(ct);
                if (n > 0)
                    _log.LogInformation("Device push: {Count} access authorization command(s) queued for device {Device}.", n, device.DeviceID);
            }
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
            _log.LogWarning(ex, "Device push: access authorization commands of device {Device} could not be queued.", device.DeviceID);
        }
    }

    private async Task AutoSyncIfDueAsync(SqlConnection con, SqlTransaction? tx, PushDevice device, DateTime now, CancellationToken ct)
    {
        if (Options.UserSyncSeconds > 0 && _lastReconcile.TryGetValue(device.DeviceID, out var last) && (now - last).TotalSeconds < Options.UserSyncSeconds && now >= last)
            return;
        if (!_reconciling.TryAdd(device.DeviceID, 0))
            return;
        try
        {
            _lastReconcile[device.DeviceID] = now;
            await using (var on = new SqlCommand("SELECT AutoSyncUsers FROM dbo.Hybrid_DevicePush_Device WHERE DeviceID = @D", con, tx))
            {
                on.Parameters.Add("@D", SqlDbType.Int).Value = device.DeviceID;
                if (await on.ExecuteScalarAsync(ct) is not bool enabled || !enabled)
                    return;
            }
            var (queued, held) = await ReconcileAsync(con, tx, device.SchoolID, device.DeviceID, device.Serial, now, ct);
            if (queued > 0 || held > 0)
                _log.LogInformation("Device push: auto user sync queued {Queued} command(s) for device {Device}; {Held} removal(s) held back.", queued, device.DeviceID, held);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Device push: auto user sync failed for device {Device}.", device.DeviceID);   // the poll still hands out what is queued
        }
        finally
        {
            _reconciling.TryRemove(device.DeviceID, out _);
        }
    }

    /// <summary>Queues the difference between the school's active people and what this device was last sent. Returns (queued, removals held back).</summary>
    internal async Task<(int Queued, int Held)> ReconcileAsync(SqlConnection con, SqlTransaction? tx, int schoolId, int deviceId, string serial, DateTime now, CancellationToken ct)
    {
        var rows = await LoadPeopleAsync(con, tx, schoolId, DevicePushUserScope.All, 0, 0, null, ct);
        var dupes = await DuplicatePinsAsync(con, tx, schoolId, ct);
        var desired = BuildUsers(rows, dupes, new DevicePushUserSendResult());
        var plan = C.Plan(desired, await SentStateAsync(con, tx, deviceId, ct), Options.AutoDeleteMax);
        var items = new List<QueueItem>();
        foreach (var u in plan.Updates)
            items.Add(new QueueItem(deviceId, serial, u.Pin, C.KindUpdate, C.UserUpdate(u.Pin, u.Name, u.Card, plan.ClearCard.Contains(u.Pin)), u.UserType, u.PersonId, u.Name, u.Card, "set"));
        foreach (var pin in plan.Deletes)
            items.Add(new QueueItem(deviceId, serial, pin, C.KindDelete, C.UserDelete(pin), null, null, null, null, "drop"));
        foreach (var pin in plan.DropState)
            items.Add(new QueueItem(deviceId, serial, pin, "", "", null, null, null, null, "drop"));
        var queued = items.Count == 0 ? 0 : await QueueAsync(con, tx, schoolId, items, "auto", "Auto", now, ct);
        return (queued, plan.HeldDeletes);
    }

    // ------------------------------------------------------------------ people

    /// <summary>
    /// Active people of the school for a scope. Students: Status Active with a class in the current or an active education year (the desktop software's
    /// user list); class scope: that class (and section) in the current year. Staff: Job_Status Active. People without a Device ID come back with Pin null.
    /// </summary>
    internal static async Task<List<PersonRow>> LoadPeopleAsync(
        SqlConnection con, SqlTransaction? tx, int schoolId, string scope, int classId, int sectionId, IReadOnlyCollection<string>? keys, CancellationToken ct)
    {
        var rows = new List<PersonRow>();
        var studentIds = new List<int>();
        var staffIds = new List<int>();
        if (scope == DevicePushUserScope.People)
        {
            foreach (var k in keys ?? [])
            {
                if (k is null || k.Length < 3 || k[1] != ':' || !int.TryParse(k.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
                    continue;
                if (k[0] is 'S' or 's') studentIds.Add(id);
                else if (k[0] is 'E' or 'e') staffIds.Add(id);
            }
            studentIds = studentIds.Distinct().Take(10000).ToList();
            staffIds = staffIds.Distinct().Take(10000).ToList();
        }
        var wantStudents = scope is DevicePushUserScope.All or DevicePushUserScope.Students or DevicePushUserScope.Class || studentIds.Count > 0;
        var wantStaff = scope is DevicePushUserScope.All or DevicePushUserScope.Staff || staffIds.Count > 0;
        var year = await FaceAttendanceService.CurrentYearAsync(con, tx, schoolId, ct);

        if (wantStudents)
        {
            var filter = scope switch
            {
                DevicePushUserScope.Class => """
AND EXISTS (SELECT 1 FROM dbo.StudentsClass AS f WHERE f.StudentID = s.StudentID AND f.SchoolID = s.SchoolID AND f.EducationYearID = @Year AND f.ClassID = @Class
            AND (@Section = 0 OR TRY_CONVERT(int, f.SectionID) = @Section))
""",
                DevicePushUserScope.People => $"AND s.StudentID IN ({string.Join(",", studentIds)})",   // ints only
                _ => ""
            };
            await using var cmd = new SqlCommand($"""
SELECT s.StudentID, s.DeviceID, s.ID, s.StudentsName, s.RFID, cls.ClassName
FROM dbo.Student AS s
OUTER APPLY (SELECT TOP (1) c.Class AS ClassName FROM dbo.StudentsClass AS sc LEFT JOIN dbo.CreateClass AS c ON c.ClassID = sc.ClassID
             WHERE sc.StudentID = s.StudentID AND sc.SchoolID = s.SchoolID ORDER BY CASE WHEN sc.EducationYearID = @Year THEN 0 ELSE 1 END, sc.StudentClassID DESC) AS cls
WHERE s.SchoolID = @School AND s.Status = N'Active'
  AND EXISTS (SELECT 1 FROM dbo.StudentsClass AS a LEFT JOIN dbo.Education_Year AS y ON y.EducationYearID = a.EducationYearID
              WHERE a.StudentID = s.StudentID AND a.SchoolID = s.SchoolID AND (a.EducationYearID = @Year OR y.IsActive = 1))
  {filter}
ORDER BY s.StudentID
""", con, tx);
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = schoolId;
            cmd.Parameters.Add("@Year", SqlDbType.Int).Value = year;
            cmd.Parameters.Add("@Class", SqlDbType.Int).Value = classId;
            cmd.Parameters.Add("@Section", SqlDbType.Int).Value = sectionId;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                rows.Add(new PersonRow("S", r.GetInt32(0), r.IsDBNull(1) ? null : r.GetInt32(1), r.IsDBNull(2) ? "" : r.GetString(2).Trim(),
                    r.IsDBNull(3) ? "" : r.GetString(3).Trim(), r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5)));
            }
        }
        if (wantStaff)
        {
            var filter = scope == DevicePushUserScope.People ? $"AND e.EmployeeID IN ({string.Join(",", staffIds)})" : "";   // ints only
            await using var cmd = new SqlCommand($"""
SELECT e.EmployeeID, e.DeviceID, ISNULL(v.ID, e.ID), LTRIM(RTRIM(ISNULL(v.FirstName, N'') + N' ' + ISNULL(v.LastName, N''))), e.RFID, v.Designation
FROM dbo.Employee_Info AS e
OUTER APPLY (SELECT TOP (1) x.ID, x.FirstName, x.LastName, x.Designation FROM dbo.VW_Emp_Info AS x WHERE x.EmployeeID = e.EmployeeID AND x.SchoolID = e.SchoolID) AS v
WHERE e.SchoolID = @School AND e.Job_Status = N'Active' {filter}
ORDER BY e.EmployeeID
""", con, tx);
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = schoolId;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                rows.Add(new PersonRow("E", r.GetInt32(0), r.IsDBNull(1) ? null : r.GetInt32(1), r.IsDBNull(2) ? "" : r.GetString(2).Trim(),
                    r.IsDBNull(3) ? "" : r.GetString(3).Trim(), r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5)));
            }
        }
        return rows;
    }

    /// <summary>Device IDs held by more than one person of the school (any status): a punch of such an ID is refused as Ambiguous, so it is not sent either.</summary>
    internal static async Task<HashSet<int>> DuplicatePinsAsync(SqlConnection con, SqlTransaction? tx, int schoolId, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("""
SELECT p.DeviceID FROM (
    SELECT DeviceID FROM dbo.Student WHERE SchoolID = @School AND DeviceID IS NOT NULL
    UNION ALL
    SELECT DeviceID FROM dbo.Employee_Info WHERE SchoolID = @School AND DeviceID IS NOT NULL) AS p
GROUP BY p.DeviceID HAVING COUNT(*) > 1
""", con, tx);
        cmd.Parameters.Add("@School", SqlDbType.Int).Value = schoolId;
        var set = new HashSet<int>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            set.Add(r.GetInt32(0));
        return set;
    }

    /// <summary>The rows as device users (name / card cleaned); counts what cannot be sent into <paramref name="stats"/>.</summary>
    internal static List<DeviceUser> BuildUsers(IEnumerable<PersonRow> rows, HashSet<int> duplicatePins, DevicePushUserSendResult stats)
    {
        var users = new List<DeviceUser>();
        var seen = new HashSet<int>();
        foreach (var p in rows)
        {
            if (p.Pin is not int pin || pin <= 0 || pin > MaxPin)
            {
                stats.NoPin++;
                if (stats.NoPinPeople.Count < 100)
                    stats.NoPinPeople.Add(new DevicePushUserPersonDto
                    {
                        Key = p.Type + ":" + p.PersonId.ToString(CultureInfo.InvariantCulture),
                        Type = p.Type,
                        PersonId = p.PersonId,
                        Pin = p.Pin,
                        Code = p.Code,
                        Name = p.Name,
                        DeviceName = C.DeviceName(p.Name, p.Type == "E" ? "E" + p.Code : p.Code),
                        Card = string.IsNullOrWhiteSpace(p.Rfid) ? null : p.Rfid.Trim(),
                        CardOk = C.DeviceCard(p.Rfid) is not null,
                        ClassName = p.ClassName
                    });
                continue;
            }
            if (duplicatePins.Contains(pin) || !seen.Add(pin))
            {
                stats.DuplicatePins++;
                continue;
            }
            var fallback = p.Type == "E" ? "E" + p.Code : p.Code;
            var name = C.DeviceName(p.Name, fallback);
            if (!p.Name.Any(char.IsAsciiLetter))
                stats.NameFallback++;
            var card = C.DeviceCard(p.Rfid);
            if (card is not null) stats.WithCard++;
            else if (!string.IsNullOrWhiteSpace(p.Rfid) && p.Rfid.Trim().TrimStart('0').Length > 0) stats.BadCard++;
            if (p.Type == "S") stats.Students++; else stats.Staff++;
            users.Add(new DeviceUser(p.Type, p.PersonId, pin, name, card, p.Name, p.Rfid, p.Code));
        }
        return users;
    }

    private static async Task<List<SentState>> SentStateAsync(SqlConnection con, SqlTransaction? tx, int deviceId, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("SELECT Pin, Name, Card, Excluded FROM dbo.Hybrid_DevicePush_UserState WHERE DeviceID = @D", con, tx);
        cmd.Parameters.Add("@D", SqlDbType.Int).Value = deviceId;
        var list = new List<SentState>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new SentState(r.GetInt32(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetBoolean(3)));
        return list;
    }

    // ------------------------------------------------------------------ the queue

    /// <summary>
    /// Queues commands (in their order) and records what was sent, in one transaction. A Pending user command of the same device + PIN is cancelled first
    /// (only the newest state of a person goes to the device); a Pending fingerprint restore is cancelled only by a removal.
    /// StateOp: set = name / card sent; exclude = removed by the office; drop = forget the PIN.
    /// Items with an empty Kind only change the state. Returns the number of commands queued.
    /// </summary>
    private static async Task<int> QueueAsync(SqlConnection con, SqlTransaction? outer, int schoolId, List<QueueItem> items, string? createdBy, string source, DateTime now, CancellationToken ct)
    {
        if (items.Count == 0)
            return 0;
        var tx = outer ?? (SqlTransaction)await con.BeginTransactionAsync(ct);
        try
        {
            await using (var make = new SqlCommand("""
IF OBJECT_ID(N'tempdb..#dpq') IS NOT NULL DROP TABLE #dpq;
CREATE TABLE #dpq (Seq int NOT NULL PRIMARY KEY, DeviceID int NOT NULL, Serial nvarchar(50) NOT NULL, Pin int NOT NULL, Kind varchar(12) NOT NULL,
                   CommandText nvarchar(400) NOT NULL, UserType char(1) NULL, PersonID int NULL, Name nvarchar(24) NULL, Card nvarchar(20) NULL, StateOp varchar(8) NOT NULL);
""", con, tx))
                await make.ExecuteNonQueryAsync(ct);

            const int chunk = 150;   // 11 parameters a row, under the 2100 limit
            for (var start = 0; start < items.Count; start += chunk)
            {
                var part = items.Skip(start).Take(chunk).ToList();
                var sql = new StringBuilder("INSERT INTO #dpq (Seq, DeviceID, Serial, Pin, Kind, CommandText, UserType, PersonID, Name, Card, StateOp) VALUES ");
                await using var ins = new SqlCommand { Connection = con, Transaction = tx };
                for (var i = 0; i < part.Count; i++)
                {
                    var it = part[i];
                    var n = start + i;
                    if (i > 0) sql.Append(',');
                    sql.Append($"(@s{i},@d{i},@sn{i},@p{i},@k{i},@t{i},@u{i},@pe{i},@n{i},@c{i},@o{i})");
                    ins.Parameters.Add($"@s{i}", SqlDbType.Int).Value = n;
                    ins.Parameters.Add($"@d{i}", SqlDbType.Int).Value = it.DeviceId;
                    ins.Parameters.Add($"@sn{i}", SqlDbType.NVarChar, 50).Value = it.Serial;
                    ins.Parameters.Add($"@p{i}", SqlDbType.Int).Value = it.Pin;
                    ins.Parameters.Add($"@k{i}", SqlDbType.VarChar, 12).Value = it.Kind;
                    ins.Parameters.Add($"@t{i}", SqlDbType.NVarChar, 400).Value = it.Text.Length > 400 ? it.Text[..400] : it.Text;
                    ins.Parameters.Add($"@u{i}", SqlDbType.Char, 1).Value = (object?)it.UserType ?? DBNull.Value;
                    ins.Parameters.Add($"@pe{i}", SqlDbType.Int).Value = (object?)it.PersonId ?? DBNull.Value;
                    ins.Parameters.Add($"@n{i}", SqlDbType.NVarChar, 24).Value = (object?)it.Name ?? DBNull.Value;
                    ins.Parameters.Add($"@c{i}", SqlDbType.NVarChar, 20).Value = (object?)it.Card ?? DBNull.Value;
                    ins.Parameters.Add($"@o{i}", SqlDbType.VarChar, 8).Value = it.StateOp;
                }
                ins.CommandText = sql.ToString();
                await ins.ExecuteNonQueryAsync(ct);
            }

            int queued;
            await using (var apply = new SqlCommand("""
UPDATE c SET Status = 'Cancelled', DoneAt = @Now
FROM dbo.Hybrid_DevicePush_Command AS c INNER JOIN #dpq AS q ON q.DeviceID = c.DeviceID AND q.Pin = c.Pin
WHERE c.Status = 'Pending' AND q.Kind <> '' AND (c.Kind IN ('UserUpdate', 'UserDelete') OR q.Kind = 'UserDelete'   -- a fingerprint restore waits unless the user goes
       OR (q.Kind = 'UserUpdate' AND c.Kind = 'UserAuthDel'));   -- a person sent again keeps no waiting removal of the access authorization

INSERT INTO dbo.Hybrid_DevicePush_Command (SchoolID, DeviceID, SerialNumber, Pin, Kind, CommandText, Status, Attempts, Source, CreatedAt, CreatedBy)
SELECT @School, q.DeviceID, q.Serial, q.Pin, q.Kind, q.CommandText, 'Pending', 0, @Source, @Now, @By FROM #dpq AS q WHERE q.Kind <> '' ORDER BY q.Seq;
DECLARE @Queued int = @@ROWCOUNT;

DELETE st FROM dbo.Hybrid_DevicePush_UserState AS st INNER JOIN #dpq AS q ON q.DeviceID = st.DeviceID AND q.Pin = st.Pin WHERE q.StateOp = 'drop';

;WITH last AS (SELECT *, ROW_NUMBER() OVER (PARTITION BY DeviceID, Pin ORDER BY Seq DESC) AS rn FROM #dpq WHERE StateOp IN ('set', 'exclude'))
MERGE dbo.Hybrid_DevicePush_UserState AS st
USING (SELECT * FROM last WHERE rn = 1) AS q ON st.DeviceID = q.DeviceID AND st.Pin = q.Pin
WHEN MATCHED THEN UPDATE SET SchoolID = @School, UserType = q.UserType, PersonID = q.PersonID,
     Name = CASE WHEN q.StateOp = 'set' THEN q.Name ELSE NULL END, Card = CASE WHEN q.StateOp = 'set' THEN q.Card ELSE NULL END,
     Excluded = CASE WHEN q.StateOp = 'exclude' THEN 1 ELSE 0 END, UpdatedAt = @Now
WHEN NOT MATCHED THEN INSERT (DeviceID, Pin, SchoolID, UserType, PersonID, Name, Card, Excluded, UpdatedAt)
     VALUES (q.DeviceID, q.Pin, @School, q.UserType, q.PersonID, CASE WHEN q.StateOp = 'set' THEN q.Name END, CASE WHEN q.StateOp = 'set' THEN q.Card END,
             CASE WHEN q.StateOp = 'exclude' THEN 1 ELSE 0 END, @Now);

DROP TABLE #dpq;
SELECT @Queued;
""", con, tx))
            {
                apply.Parameters.Add("@Now", SqlDbType.DateTime).Value = now;
                apply.Parameters.Add("@School", SqlDbType.Int).Value = schoolId;
                apply.Parameters.Add("@Source", SqlDbType.VarChar, 8).Value = source;
                apply.Parameters.Add("@By", SqlDbType.NVarChar, 100).Value = (object?)Truncate(createdBy, 100) ?? DBNull.Value;
                queued = Convert.ToInt32(await apply.ExecuteScalarAsync(ct));
            }
            if (outer is null)
                await tx.CommitAsync(ct);
            return queued;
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

    // ------------------------------------------------------------------ office side (DevicePushController, page access checked there)

    private static readonly DevicePushUserSendResult NotReady = new() { Error = "dp.users.err.notReady" };

    private async Task<List<(int Id, string Serial)>> SchoolDevicesAsync(SqlConnection con, SqlTransaction? tx, int schoolId, IEnumerable<int> ids, CancellationToken ct)
    {
        var wanted = ids.Where(i => i > 0).Distinct().Take(50).ToList();
        var list = new List<(int, string)>();
        if (wanted.Count == 0)
            return list;
        await using var cmd = new SqlCommand($"SELECT DeviceID, SerialNumber FROM dbo.Hybrid_DevicePush_Device WHERE SchoolID = @School AND DeviceID IN ({string.Join(",", wanted)}) ORDER BY DeviceID", con, tx);   // ints only
        cmd.Parameters.Add("@School", SqlDbType.Int).Value = schoolId;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add((r.GetInt32(0), r.GetString(1)));
        return list;
    }

    /// <summary>The "Device users" window: devices with their queue counts and switch, classes and sections for the class scope.</summary>
    public async Task<DevicePushUserOptionsDto> UserOptionsAsync(SessionSnapshot session, CancellationToken ct, DateTime? now = null)
    {
        var page = new DevicePushUserOptionsDto();
        var serverNow = now ?? DateTime.Now;
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await SchemaReadyAsync(con, tx, ct) || !await UserSyncReadyAsync(con, tx, ct))
            {
                page.Ready = false;
                return page;
            }
            await using (var cmd = new SqlCommand("""
SELECT d.DeviceID, d.Name, d.SerialNumber, d.IsActive, d.LastSeenAt, d.AutoSyncUsers,
       (SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command AS c WHERE c.DeviceID = d.DeviceID AND c.Status = 'Pending'),
       (SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command AS c WHERE c.DeviceID = d.DeviceID AND c.Status = 'Sent'),
       (SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command AS c WHERE c.DeviceID = d.DeviceID AND c.Status = 'Done'),
       (SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command AS c WHERE c.DeviceID = d.DeviceID AND c.Status = 'Failed'),
       (SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_UserState AS s WHERE s.DeviceID = d.DeviceID AND s.Excluded = 0),
       (SELECT MAX(c.DoneAt) FROM dbo.Hybrid_DevicePush_Command AS c WHERE c.DeviceID = d.DeviceID AND c.Status = 'Done')
FROM dbo.Hybrid_DevicePush_Device AS d WHERE d.SchoolID = @School ORDER BY d.IsActive DESC, d.Name, d.DeviceID
""", con, tx))
            {
                cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    page.Devices.Add(new DevicePushUserDeviceDto
                    {
                        DeviceID = r.GetInt32(0),
                        Name = r.GetString(1),
                        SerialNumber = r.GetString(2),
                        IsActive = r.GetBoolean(3),
                        IsOnline = !r.IsDBNull(4) && DevicePushOnline.IsOnline(r.GetDateTime(4), serverNow),
                        AutoSync = r.GetBoolean(5),
                        Pending = r.GetInt32(6),
                        Sent = r.GetInt32(7),
                        Done = r.GetInt32(8),
                        Failed = r.GetInt32(9),
                        OnDevice = r.GetInt32(10),
                        LastDoneAt = r.IsDBNull(11) ? null : r.GetDateTime(11)
                    });
                }
            }
            if (page.Devices.Any(d => d.AutoSync))
            {
                var desired = BuildUsers(await LoadPeopleAsync(con, tx, session.SchoolID, DevicePushUserScope.All, 0, 0, null, ct),
                    await DuplicatePinsAsync(con, tx, session.SchoolID, ct), new DevicePushUserSendResult());
                foreach (var d in page.Devices.Where(d => d.AutoSync))
                    d.HeldDeletes = C.Plan(desired, await SentStateAsync(con, tx, d.DeviceID, ct), Options.AutoDeleteMax).HeldDeletes;
            }
            await using (var cmd = new SqlCommand("""
SELECT ClassID, ISNULL(Class, N'') FROM dbo.CreateClass WHERE SchoolID = @School ORDER BY ISNULL(SN, 2147483647), Class, ClassID;
SELECT SectionID, ISNULL(ClassID, 0), ISNULL(Section, N'') FROM dbo.CreateSection WHERE SchoolID = @School ORDER BY Section, SectionID;
""", con, tx))
            {
                cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                    page.Classes.Add(new DevicePushOptionDto { Id = r.GetInt32(0), Name = r.GetString(1) });
                await r.NextResultAsync(ct);
                while (await r.ReadAsync(ct))
                    page.Sections.Add(new DevicePushOptionDto { Id = r.GetInt32(0), ParentId = r.GetInt32(1), Name = r.GetString(2) });
            }
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: user sync options failed for school {School}.", session.SchoolID);
            page.LoadError = "dp.err.dbError";
        }
        return page;
    }

    /// <summary>People of a scope for the picker (search in name, ID, Device ID, card). At most 300 rows; Total = all matches.</summary>
    public async Task<DevicePushUserPeopleDto> UserPeopleAsync(SessionSnapshot session, string? type, int classId, int sectionId, string? search, CancellationToken ct)
    {
        var page = new DevicePushUserPeopleDto();
        try
        {
            await using var lease = await LeaseAsync(ct);
            var scope = type == "E" ? DevicePushUserScope.Staff : classId > 0 ? DevicePushUserScope.Class : type == "S" ? DevicePushUserScope.Students : DevicePushUserScope.All;
            var rows = await LoadPeopleAsync(lease.Con, lease.Tx, session.SchoolID, scope, classId, sectionId, null, ct);
            var q = (search ?? "").Trim();
            if (q.Length > 0)
                rows = rows.Where(p => p.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || p.Code.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || (p.Pin?.ToString(CultureInfo.InvariantCulture).Contains(q, StringComparison.Ordinal) ?? false) || (p.Rfid?.Contains(q, StringComparison.Ordinal) ?? false)).ToList();
            page.Total = rows.Count;
            foreach (var p in rows.Take(300))
            {
                var card = C.DeviceCard(p.Rfid);
                page.Items.Add(new DevicePushUserPersonDto
                {
                    Key = p.Type + ":" + p.PersonId.ToString(CultureInfo.InvariantCulture),
                    Type = p.Type,
                    PersonId = p.PersonId,
                    Pin = p.Pin is > 0 ? p.Pin : null,
                    Code = p.Code,
                    Name = p.Name,
                    DeviceName = C.DeviceName(p.Name, p.Type == "E" ? "E" + p.Code : p.Code),
                    Card = string.IsNullOrWhiteSpace(p.Rfid) ? null : p.Rfid.Trim(),
                    CardOk = card is not null,
                    ClassName = p.ClassName
                });
            }
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: user list failed for school {School}.", session.SchoolID);
            page.LoadError = "dp.err.dbError";
        }
        return page;
    }

    /// <summary>"Send users to device" / "Remove from device": counts (PreviewOnly) or queues the commands for the chosen devices of the school.</summary>
    public async Task<DevicePushUserSendResult> SendUsersAsync(SessionSnapshot session, DevicePushUserSendRequest? request, CancellationToken ct, DateTime? now = null)
    {
        if (request is null || !DevicePushUserScope.IsKnown(request.Scope))
            return new DevicePushUserSendResult { Error = "dp.users.err.scope" };
        if (request.Scope == DevicePushUserScope.Class && request.ClassId <= 0)
            return new DevicePushUserSendResult { Error = "dp.users.err.class" };
        if (request.Scope == DevicePushUserScope.People && request.People.Count == 0)
            return new DevicePushUserSendResult { Error = "dp.users.err.people" };
        if (request.Remove && request.Scope != DevicePushUserScope.People)
            return new DevicePushUserSendResult { Error = "dp.users.err.removeScope" };
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await SchemaReadyAsync(con, tx, ct) || !await UserSyncReadyAsync(con, tx, ct))
                return NotReady;
            var devices = await SchoolDevicesAsync(con, tx, session.SchoolID, request.DeviceIds, ct);
            if (devices.Count == 0)
                return new DevicePushUserSendResult { Error = "dp.users.err.device" };
            var rows = await LoadPeopleAsync(con, tx, session.SchoolID, request.Scope, request.ClassId, request.SectionId, request.People, ct);
            var result = new DevicePushUserSendResult { Devices = devices.Count };
            var users = BuildUsers(rows, await DuplicatePinsAsync(con, tx, session.SchoolID, ct), result);
            if (request.PreviewOnly || users.Count == 0)
            {
                result.Succeeded = users.Count > 0 || request.PreviewOnly;
                if (!result.Succeeded) result.Error = "dp.users.err.nobody";
                return result;
            }
            var items = new List<QueueItem>();
            foreach (var (deviceId, serial) in devices)
            {
                var sent = request.Remove ? new Dictionary<int, SentState>() : (await SentStateAsync(con, tx, deviceId, ct)).GroupBy(x => x.Pin).ToDictionary(g => g.Key, g => g.First());
                foreach (var u in users)
                {
                    if (request.Remove)
                        items.Add(new QueueItem(deviceId, serial, u.Pin, C.KindDelete, C.UserDelete(u.Pin), u.UserType, u.PersonId, null, null, "exclude"));
                    else
                    {
                        var clear = u.Card is null && sent.TryGetValue(u.Pin, out var s) && !string.IsNullOrEmpty(s.Card);
                        items.Add(new QueueItem(deviceId, serial, u.Pin, C.KindUpdate, C.UserUpdate(u.Pin, u.Name, u.Card, clear), u.UserType, u.PersonId, u.Name, u.Card, "set"));
                    }
                }
            }
            result.Queued = await QueueAsync(con, tx, session.SchoolID, items, session.UserName, "Manual", now ?? DateTime.Now, ct);
            result.Succeeded = true;
            _log.LogInformation("Device push: {User} queued {Count} user command(s) ({Kind}) for {Devices} device(s) of school {School}.",
                session.UserName, result.Queued, request.Remove ? "remove" : "update", devices.Count, session.SchoolID);
            return result;
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: queueing users failed for school {School}.", session.SchoolID);
            return new DevicePushUserSendResult { Error = "dp.err.dbError" };
        }
    }

    /// <summary>The command list of one device of the school (newest first). status: empty = all, or one <see cref="DevicePushCommandStatus"/>.</summary>
    public async Task<DevicePushCommandPageDto> CommandsAsync(SessionSnapshot session, int deviceId, string? status, int take, CancellationToken ct)
    {
        var page = new DevicePushCommandPageDto();
        var filter = status is C.Pending or C.Sent or C.Done or C.Failed or C.Cancelled ? status : null;
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx;
            if (!await SchemaReadyAsync(con, tx, ct) || !await UserSyncReadyAsync(con, tx, ct))
            {
                page.Ready = false;
                return page;
            }
            await using var cmd = new SqlCommand("""
SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE SchoolID = @School AND DeviceID = @D AND (@St IS NULL OR Status = @St);
SELECT TOP (@Take) CommandID, DeviceID, Pin, Kind, CASE WHEN Kind = 'BioRestore' THEN N'' ELSE LEFT(CommandText, 400) END, Status,   -- fingerprint data never leaves the server
       ReturnCode, Error, Attempts, Source, CreatedAt, SentAt, DoneAt, CreatedBy
FROM dbo.Hybrid_DevicePush_Command WHERE SchoolID = @School AND DeviceID = @D AND (@St IS NULL OR Status = @St)
ORDER BY CommandID DESC;
""", con, tx);
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
            cmd.Parameters.Add("@D", SqlDbType.Int).Value = deviceId;
            cmd.Parameters.Add("@St", SqlDbType.VarChar, 10).Value = (object?)filter ?? DBNull.Value;
            cmd.Parameters.Add("@Take", SqlDbType.Int).Value = Math.Clamp(take, 1, 500);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
                page.Total = r.GetInt32(0);
            await r.NextResultAsync(ct);
            while (await r.ReadAsync(ct))
            {
                page.Items.Add(new DevicePushCommandDto
                {
                    Id = r.GetInt64(0),
                    DeviceId = r.GetInt32(1),
                    Pin = r.IsDBNull(2) ? null : r.GetInt32(2),
                    Kind = r.GetString(3),
                    Name = C.NameOf(r.GetString(4)),
                    Status = r.GetString(5),
                    ReturnCode = r.IsDBNull(6) ? null : r.GetInt32(6),
                    Error = r.IsDBNull(7) ? null : r.GetString(7),
                    Attempts = r.GetByte(8),
                    Source = r.GetString(9),
                    CreatedAt = r.GetDateTime(10),
                    SentAt = r.IsDBNull(11) ? null : r.GetDateTime(11),
                    DoneAt = r.IsDBNull(12) ? null : r.GetDateTime(12),
                    CreatedBy = r.IsDBNull(13) ? null : r.GetString(13)
                });
            }
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: command list failed for device {Device}.", deviceId);
            page.LoadError = "dp.err.dbError";
        }
        return page;
    }

    /// <summary>retry: Failed -> Pending (attempts reset). cancel: Pending / Sent -> Cancelled. clear: delete Done / Failed / Cancelled rows. Only the school's device.</summary>
    public async Task<DevicePushResult> CommandActionAsync(SessionSnapshot session, DevicePushCommandActionRequest? request, CancellationToken ct, DateTime? now = null)
    {
        if (request is null || request.DeviceId <= 0)
            return Fail("dp.err.notFound");
        var where = request.Action switch
        {
            "retry" => "Status = 'Failed'",
            "cancel" => "Status IN ('Pending', 'Sent')",
            "clear" => "Status IN ('Done', 'Failed', 'Cancelled')",
            _ => null
        };
        if (where is null)
            return Fail("dp.users.err.action");
        var ids = request.CommandIds.Where(i => i > 0).Distinct().Take(1000).ToList();
        var idFilter = ids.Count == 0 ? "" : $" AND CommandID IN ({string.Join(",", ids)})";   // longs only
        var sql = request.Action switch
        {
            "retry" => "UPDATE dbo.Hybrid_DevicePush_Command SET Status = 'Pending', Attempts = 0, ReturnCode = NULL, Error = NULL, SentAt = NULL, DoneAt = NULL",
            "cancel" => "UPDATE dbo.Hybrid_DevicePush_Command SET Status = 'Cancelled', DoneAt = @Now",
            _ => "DELETE FROM dbo.Hybrid_DevicePush_Command"
        } + " WHERE SchoolID = @School AND DeviceID = @D AND " + where + idFilter;
        try
        {
            await using var lease = await LeaseAsync(ct);
            if (!await UserSyncReadyAsync(lease.Con, lease.Tx, ct))
                return Fail("dp.users.err.notReady");
            await using var cmd = new SqlCommand(sql, lease.Con, lease.Tx);
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
            cmd.Parameters.Add("@D", SqlDbType.Int).Value = request.DeviceId;
            cmd.Parameters.Add("@Now", SqlDbType.DateTime).Value = now ?? DateTime.Now;
            var count = await cmd.ExecuteNonQueryAsync(ct);
            return new DevicePushResult { Succeeded = true, Count = count };
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: command action {Action} failed for device {Device}.", request.Action, request.DeviceId);
            return Fail("dp.err.dbError");
        }
    }

    /// <summary>Switches the automatic user sync of one device of the school. Switched on, the next poll compares and queues what the device misses.</summary>
    public async Task<DevicePushResult> SetAutoSyncAsync(SessionSnapshot session, DevicePushAutoSyncRequest? request, CancellationToken ct)
    {
        if (request is null || request.DeviceId <= 0)
            return Fail("dp.err.notFound");
        try
        {
            await using var lease = await LeaseAsync(ct);
            if (!await UserSyncReadyAsync(lease.Con, lease.Tx, ct))
                return Fail("dp.users.err.notReady");
            await using var cmd = new SqlCommand("UPDATE dbo.Hybrid_DevicePush_Device SET AutoSyncUsers = @On WHERE DeviceID = @D AND SchoolID = @School", lease.Con, lease.Tx);
            cmd.Parameters.Add("@On", SqlDbType.Bit).Value = request.On;
            cmd.Parameters.Add("@D", SqlDbType.Int).Value = request.DeviceId;
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
            if (await cmd.ExecuteNonQueryAsync(ct) == 0)
                return Fail("dp.err.notFound");
            _lastReconcile.TryRemove(request.DeviceId, out _);
            return new DevicePushResult { Succeeded = true };
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: auto sync switch failed for device {Device}.", request.DeviceId);
            return Fail("dp.err.dbError");
        }
    }

    /// <summary>
    /// Gives one active-or-not student / staff of the school that has no Device ID a Device ID. Sikkhaloy's own rule (triggers Tr_Student_DeviceID /
    /// Tr_Employee_DeviceID on insert): SchoolInfo.Device_SN + 1, then Device_SN = that number; one counter per school shared by students and staff.
    /// Pin null = that next number (also past the highest Device ID already used, in case the counter is behind); a typed Pin must be 1..999999999 and
    /// unused by any student or staff of the school. Device_SN is raised to the number given, so a later admission never gets the same number.
    /// A person that already has a Device ID is not changed (changing it would break the match with the device's punches).
    /// </summary>
    public async Task<DevicePushAssignPinResult> AssignPinAsync(SessionSnapshot session, DevicePushAssignPinRequest? request, CancellationToken ct)
    {
        var key = (request?.Key ?? "").Trim();
        var result = new DevicePushAssignPinResult { Key = key };
        if (key.Length < 3 || key[1] != ':' || key[0] is not ('S' or 'E')
            || !int.TryParse(key.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var personId) || personId <= 0)
        {
            result.Error = "dp.users.err.pinPerson";
            return result;
        }
        if (request!.Pin is int typed && (typed <= 0 || typed > MaxPin))
        {
            result.Error = "dp.users.err.pinRange";
            return result;
        }
        var student = key[0] == 'S';
        try
        {
            await using var lease = await LeaseAsync(ct);
            var con = lease.Con;
            var tx = lease.Tx ?? (SqlTransaction)await con.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
            try
            {
                // The school row is the lock: the insert triggers update it too, so they wait for this transaction.
                await using var cmd = new SqlCommand($"""
SET NOCOUNT ON;
DECLARE @Sn int, @Has int, @Found bit = 0, @Pin int;
SELECT @Sn = ISNULL(Device_SN, 0) FROM dbo.SchoolInfo WITH (UPDLOCK, HOLDLOCK) WHERE SchoolID = @School;
IF @@ROWCOUNT = 0 BEGIN SELECT 'pinPerson', 0; RETURN; END;
SELECT @Found = 1, @Has = DeviceID FROM {(student ? "dbo.Student" : "dbo.Employee_Info")} WITH (UPDLOCK, HOLDLOCK)
WHERE SchoolID = @School AND {(student ? "StudentID" : "EmployeeID")} = @Person;
IF @Found = 0 BEGIN SELECT 'pinPerson', 0; RETURN; END;
IF @Has > 0 BEGIN SELECT 'pinHas', @Has; RETURN; END;
IF @Want IS NULL
    SELECT @Pin = 1 + (SELECT MAX(v) FROM (VALUES (@Sn),
        ((SELECT MAX(DeviceID) FROM dbo.Student WITH (HOLDLOCK) WHERE SchoolID = @School AND DeviceID <= {MaxPin})),
        ((SELECT MAX(DeviceID) FROM dbo.Employee_Info WITH (HOLDLOCK) WHERE SchoolID = @School AND DeviceID <= {MaxPin}))) AS x(v));
ELSE
BEGIN
    IF EXISTS (SELECT 1 FROM dbo.Student WITH (HOLDLOCK) WHERE SchoolID = @School AND DeviceID = @Want)
       OR EXISTS (SELECT 1 FROM dbo.Employee_Info WITH (HOLDLOCK) WHERE SchoolID = @School AND DeviceID = @Want)
    BEGIN SELECT 'pinTaken', @Want; RETURN; END;
    SET @Pin = @Want;
END;
IF @Pin IS NULL OR @Pin > {MaxPin} BEGIN SELECT 'pinRange', 0; RETURN; END;
UPDATE {(student ? "dbo.Student" : "dbo.Employee_Info")} SET DeviceID = @Pin WHERE SchoolID = @School AND {(student ? "StudentID" : "EmployeeID")} = @Person;
IF @Pin > @Sn UPDATE dbo.SchoolInfo SET Device_SN = @Pin WHERE SchoolID = @School;
SELECT 'ok', @Pin;
""", con, tx);
                cmd.Parameters.Add("@School", SqlDbType.Int).Value = session.SchoolID;
                cmd.Parameters.Add("@Person", SqlDbType.Int).Value = personId;
                cmd.Parameters.Add("@Want", SqlDbType.Int).Value = (object?)request.Pin ?? DBNull.Value;
                string code;
                int pin;
                await using (var r = await cmd.ExecuteReaderAsync(ct))
                {
                    if (!await r.ReadAsync(ct))
                        throw new InvalidOperationException("Device ID assignment returned nothing.");
                    code = r.GetString(0);
                    pin = r.IsDBNull(1) ? 0 : r.GetInt32(1);
                }
                if (code != "ok")
                {
                    if (lease.Tx is null) await tx.RollbackAsync(ct);
                    result.Error = "dp.users.err." + code;
                    result.Pin = pin;
                    return result;
                }
                if (lease.Tx is null) await tx.CommitAsync(ct);
                result.Succeeded = true;
                result.Pin = pin;
                _log.LogInformation("Device push: {User} gave {Key} of school {School} Device ID {Pin}.", session.UserName, key, session.SchoolID, pin);
                return result;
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
        catch (SqlException ex)
        {
            _log.LogError(ex, "Device push: giving {Key} a Device ID failed for school {School}.", key, session.SchoolID);
            result.Error = "dp.err.dbError";
            return result;
        }
    }
}
