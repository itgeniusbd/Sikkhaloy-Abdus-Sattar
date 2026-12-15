using System.Collections.Concurrent;
using System.Data;
using System.Net;
using System.Transactions;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.DevicePush;
using Sikkhaloy.Shared.Face;
using Sikkhaloy.SyncApi.Services.Face;

namespace Sikkhaloy.SyncApi.Services.DevicePush;

/// <summary>Config section "DevicePush": limits and the explicit HTTP switch. Nothing here is a secret.</summary>
public sealed class DevicePushOptions
{
    /// <summary>Plain HTTP from devices. Off by default: older devices that cannot do HTTPS need this switched on on purpose.</summary>
    public bool AllowHttp { get; init; }
    /// <summary>Believe X-Forwarded-Proto: https (only when a trusted reverse proxy sets it).</summary>
    public bool TrustForwardedProto { get; init; }
    public int MaxBodyBytes { get; init; } = 512 * 1024;
    public int MaxLinesPerPush { get; init; } = 5000;
    /// <summary>Punches older than this many days are kept in the log but not applied (the attendance year / SMS rules are about recent days).</summary>
    public int BackfillDays { get; init; } = 14;
    /// <summary>A punch this far ahead of the server clock (after the clock offset) is refused: a wrong device clock, not a real punch.</summary>
    public int FutureToleranceMinutes { get; init; } = 5;
    public int IpPerMinute { get; init; } = 600;
    public int FailedPerMinutePerIp { get; init; } = 30;
    public int DevicePerMinute { get; init; } = 180;
    /// <summary>Shown on the setup card, e.g. https://sync.example.com. Empty = the address the office page was opened through.</summary>
    public string PublicUrl { get; init; } = "";
    /// <summary>The school time zone sent to devices in the handshake (UTC offset in minutes, Bangladesh = 360). Config key DevicePush:TimeZoneOffsetMinutes.</summary>
    public int TimeZoneOffsetMinutes { get; init; } = DevicePushProtocol.DefaultTimeZoneMinutes;
    /// <summary>auto (default: hours for whole-hour zones, minutes only for odd zones on push protocol 2.4+), hours, or minutes. Config key DevicePush:TimeZoneUnit.</summary>
    public string TimeZoneUnit { get; init; } = "auto";
    /// <summary>User sync: most commands handed to a device in one poll (GET /iclock/getrequest). Firmware that runs only the first command of a poll: set 1.</summary>
    public int CommandsPerPoll { get; init; } = 20;
    /// <summary>User sync: a command handed out without a result after this many seconds is handed out again.</summary>
    public int CommandTimeoutSeconds { get; init; } = 300;
    /// <summary>User sync: after this many hand-outs without a result the command is Failed (Error = Timeout).</summary>
    public int CommandMaxAttempts { get; init; } = 3;
    /// <summary>User sync: a device with automatic user sync compares the school's people with its list at most this often (seconds, on its poll). 0 = every poll.</summary>
    public int UserSyncSeconds { get; init; } = 60;
    /// <summary>User sync: more automatic removals than this at once are held back (shown on the page) instead of queued, e.g. a new year before promotion.</summary>
    public int AutoDeleteMax { get; init; } = 50;
    /// <summary>Compare with device: the user-list queries queued when the office asks (config DevicePush:UserQueryCommands, '|' separated).</summary>
    public IReadOnlyList<string> UserQueryCommands { get; init; } = DevicePushCompareText.DefaultQueries;
    /// <summary>Compare with device: how long to wait for the device's list before saying it did not answer (seconds).</summary>
    public int UserQueryWaitSeconds { get; init; } = 180;
    /// <summary>Fingerprint backup: the queries queued when the office asks (config DevicePush:BioQueryCommands, '|' separated, each "DATA QUERY ...").</summary>
    public IReadOnlyList<string> BioQueryCommands { get; init; } = DevicePushBioText.DefaultQueries;
    /// <summary>Fingerprint restore: the record type for a device that has not sent fingerprints yet (config DevicePush:BioRestoreFormat FINGERTMP | BIODATA).</summary>
    public string BioRestoreFormat { get; init; } = DevicePushBioText.SrcFinger;
    /// <summary>Fingerprint backup: the largest upload read for fingerprint tables (config DevicePush:BioMaxBodyBytes; about 2 KB a finger).</summary>
    public int BioMaxBodyBytes { get; init; } = 8 * 1024 * 1024;

    public static DevicePushOptions FromConfig(IConfiguration? config)
    {
        var s = config?.GetSection("DevicePush");
        int Int(string key, int fallback, int min, int max) =>
            int.TryParse(s?[key], out var n) ? Math.Clamp(n, min, max) : fallback;
        bool Bool(string key) => bool.TryParse(s?[key], out var b) && b;
        static IReadOnlyList<string> Queries(string? text, IReadOnlyList<string> fallback)
        {
            var list = (text ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(q => q.StartsWith("DATA QUERY ", StringComparison.OrdinalIgnoreCase) && q.Length <= 200 && !q.Any(char.IsControl)).Take(4).ToList();
            return list.Count > 0 ? list : fallback;
        }
        return new DevicePushOptions
        {
            AllowHttp = Bool("AllowHttp"),
            TrustForwardedProto = Bool("TrustForwardedProto"),
            MaxBodyBytes = Int("MaxBodyBytes", 512 * 1024, 4096, 8 * 1024 * 1024),
            MaxLinesPerPush = Int("MaxLinesPerPush", 5000, 10, 50000),
            BackfillDays = Int("BackfillDays", 14, 1, 60),
            FutureToleranceMinutes = Int("FutureToleranceMinutes", 5, 0, 120),
            IpPerMinute = Int("IpPerMinute", 600, 10, 100000),
            FailedPerMinutePerIp = Int("FailedPerMinutePerIp", 30, 3, 10000),
            DevicePerMinute = Int("DevicePerMinute", 180, 10, 100000),
            PublicUrl = (s?["PublicUrl"] ?? "").Trim().TrimEnd('/'),
            TimeZoneOffsetMinutes = Int("TimeZoneOffsetMinutes", DevicePushProtocol.DefaultTimeZoneMinutes, -720, 840),
            TimeZoneUnit = (s?["TimeZoneUnit"] ?? "").Trim().ToLowerInvariant() is "hours" or "minutes" ? s!["TimeZoneUnit"]!.Trim().ToLowerInvariant() : "auto",
            CommandsPerPoll = Int("CommandsPerPoll", 20, 1, 100),
            CommandTimeoutSeconds = Int("CommandTimeoutSeconds", 300, 30, 86400),
            CommandMaxAttempts = Int("CommandMaxAttempts", 3, 1, 20),
            UserSyncSeconds = Int("UserSyncSeconds", 60, 0, 3600),
            AutoDeleteMax = Int("AutoDeleteMax", 50, 0, 100000),
            UserQueryCommands = Queries(s?["UserQueryCommands"], DevicePushCompareText.DefaultQueries),
            UserQueryWaitSeconds = Int("UserQueryWaitSeconds", 180, 30, 3600),
            BioQueryCommands = Queries(s?["BioQueryCommands"], DevicePushBioText.DefaultQueries),
            BioRestoreFormat = string.Equals((s?["BioRestoreFormat"] ?? "").Trim(), DevicePushBioText.SrcBio, StringComparison.OrdinalIgnoreCase)
                ? DevicePushBioText.SrcBio : DevicePushBioText.SrcFinger,
            BioMaxBodyBytes = Int("BioMaxBodyBytes", 8 * 1024 * 1024, 64 * 1024, 28 * 1024 * 1024)
        };
    }
}

/// <summary>A registered device as the push endpoints need it (resolved from its serial number).</summary>
internal sealed record PushDevice(
    int DeviceID, int SchoolID, string Serial, string Name, bool IsActive, bool TokenRequired, byte[]? TokenHash,
    string? AllowedIps, int ClockOffsetMinutes, string? AttStamp, bool TakeAttendance = true, byte[]? ShortCodeHash = null);

/// <summary>What happened to one pushed punch.</summary>
internal sealed record LineOutcome(string Result, string? Reason, string? UserType, int PersonId, int RecordId, FaceEvent? Notice);

internal sealed record PushBatchResult(int Received, int New, int Replays, int Bad, int Applied, int Unmapped, bool TooManyLines);

/// <summary>
/// The third way into the attendance tables: a device (ZKTeco ADMS push) sends its punches straight to this server.
/// It does only what is different about this path (who the device is, which person a PIN is, device clock to school clock, the raw log, replays) and
/// then hands the punch to the SAME decision / attendance rows / notification code the face kiosk and the teacher phone use
/// (<see cref="FaceAttendanceService.ApplyAttendanceAsync"/> with <see cref="FaceScheduleRules"/>, then <see cref="FaceAttendanceNotifier"/>:
/// push first, SMS only when no push arrived, only inside the school's SMS timeout window, once per person / day / status / schedule).
/// Files: this one = authentication + ingestion; .Admin = the office page (register, edit, unmapped list, reprocess).
/// </summary>
public sealed partial class DevicePushService
{
    private static volatile bool _schemaOk;
    private static volatile bool _takeColumnOk;
    private static volatile bool _shortColumnOk;

    private readonly EduConnectionFactory _connections;
    private readonly FaceAttendanceService _face;
    private readonly ILogger<DevicePushService> _log;
    private readonly DevicePushSecurity? _security;
    private readonly ConcurrentDictionary<int, DateTime> _lastTouch = new();

    public DevicePushOptions Options { get; }
    internal DevicePushLimiter Limiter { get; } = new();

    /// <summary>Where the family notice of an applied punch goes after the commit. Tests replace it; production: the face notifier.</summary>
    internal Action<FaceEvent?> NoticeSink { get; set; }

    /// <summary>Tests only: every database call of this service (device calls and office page) runs on this connection / transaction (rolled back).</summary>
    internal SqlConnection? TestConnection { get; set; }
    internal SqlTransaction? TestTransaction { get; set; }

    public DevicePushService(EduConnectionFactory connections, FaceAttendanceService face, ILogger<DevicePushService> log, IConfiguration? config = null, DevicePushSecurity? security = null)
    {
        _security = security;
        _connections = connections;
        _face = face;
        _log = log;
        Options = DevicePushOptions.FromConfig(config);
        NoticeSink = e => _face.Notifier.Enqueue(e);
    }

    private sealed class Lease(SqlConnection con, SqlTransaction? tx, bool owned) : IAsyncDisposable
    {
        public SqlConnection Con => con;
        public SqlTransaction? Tx => tx;
        public ValueTask DisposeAsync() => owned ? con.DisposeAsync() : ValueTask.CompletedTask;
    }

    private async Task<Lease> LeaseAsync(CancellationToken ct)
    {
        if (TestConnection is not null)
            return new Lease(TestConnection, TestTransaction, false);
        var con = _connections.Create();
        await con.OpenAsync(ct);
        return new Lease(con, null, true);
    }
    // ------------------------------------------------------------------ schema

    public async Task<bool> SchemaReadyAsync(CancellationToken ct)
    {
        if (TestConnection is not null)
            return await SchemaReadyAsync(TestConnection, TestTransaction, ct);
        if (_schemaOk)
            return true;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            return await SchemaReadyAsync(con, null, ct);
        }
        catch (SqlException)
        {
            return false;
        }
    }

    internal static async Task<bool> SchemaReadyAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct)
    {
        if (_schemaOk)
            return true;
        await using var cmd = new SqlCommand("""
SELECT CASE WHEN OBJECT_ID(N'dbo.Hybrid_DevicePush_Device', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.Hybrid_DevicePush_Log', N'U') IS NOT NULL THEN 1 ELSE 0 END
""", con, tx);
        var ok = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
        // cached only for a plain connection: a test creates the tables inside a transaction that is rolled back
        if (ok && tx is null && Transaction.Current is null)
            _schemaOk = true;
        return ok;
    }

    /// <summary>
    /// True when Hybrid_DevicePush_Device has the per-device TakeAttendance column (Device_Push_Migration.sql item 7). Without it every device takes
    /// attendance, so the server keeps working before the script is run. Cached only for a plain connection (a test adds the column in a rolled back transaction).
    /// </summary>
    internal static async Task<bool> TakeColumnReadyAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct)
    {
        if (_takeColumnOk)
            return true;
        await using var cmd = new SqlCommand("SELECT CASE WHEN COL_LENGTH(N'dbo.Hybrid_DevicePush_Device', N'TakeAttendance') IS NOT NULL THEN 1 ELSE 0 END", con, tx);
        var ok = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
        if (ok && tx is null && Transaction.Current is null)
            _takeColumnOk = true;
        return ok;
    }

    /// <summary>True when Hybrid_DevicePush_Device has the ShortCodeHash column (Device_Push_Migration.sql item 8). Without it the short device code is not offered; everything else works.</summary>
    internal static async Task<bool> ShortColumnReadyAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct)
    {
        if (_shortColumnOk)
            return true;
        await using var cmd = new SqlCommand("SELECT CASE WHEN COL_LENGTH(N'dbo.Hybrid_DevicePush_Device', N'ShortCodeHash') IS NOT NULL THEN 1 ELSE 0 END", con, tx);
        var ok = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
        if (ok && tx is null && Transaction.Current is null)
            _shortColumnOk = true;
        return ok;
    }

    // ------------------------------------------------------------------ who is calling

    internal enum AuthError { None, NoSchema, BadSerial, Unknown, Disabled, TokenRequired, IpNotAllowed }

    /// <summary>
    /// The registered, active device of <paramref name="serial"/>, when the caller may speak for it: the secret token matches (devices in token mode)
    /// and the address is on the device's allow list (when it has one). Every refusal looks the same to the caller (the endpoint answers 403).
    /// </summary>
    internal async Task<(PushDevice? Device, AuthError Error)> AuthenticateAsync(
        string? serial, string? token, IPAddress? remote, CancellationToken ct, SqlConnection? shared = null, SqlTransaction? tx = null)
    {
        shared ??= TestConnection;
        tx ??= TestTransaction;
        if (!DevicePushProtocol.IsValidSerial(serial))
            return (null, AuthError.BadSerial);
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
            if (!await SchemaReadyAsync(con, tx, ct))
                return (null, AuthError.NoSchema);
            var takeColumn = await TakeColumnReadyAsync(con, tx, ct);
            var shortColumn = await ShortColumnReadyAsync(con, tx, ct);
            await using var cmd = new SqlCommand($"""
SELECT DeviceID, SchoolID, SerialNumber, Name, IsActive, AuthMode, TokenHash, AllowedIps, ClockOffsetMin, AttStamp, {(takeColumn ? "TakeAttendance" : "CAST(1 AS bit)")},
       {(shortColumn ? "ShortCodeHash" : "CAST(NULL AS binary(32))")}
FROM dbo.Hybrid_DevicePush_Device WHERE SerialNumber = @Sn
""", con, tx);
            cmd.Parameters.Add("@Sn", SqlDbType.NVarChar, 50).Value = serial!;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
                return (null, AuthError.Unknown);
            var device = new PushDevice(
                reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3), reader.GetBoolean(4),
                TokenRequired: reader.GetByte(5) == 0,
                TokenHash: reader.IsDBNull(6) ? null : (byte[])reader[6],
                AllowedIps: reader.IsDBNull(7) ? null : reader.GetString(7),
                ClockOffsetMinutes: reader.GetInt16(8),
                AttStamp: reader.IsDBNull(9) ? null : reader.GetString(9),
                TakeAttendance: reader.GetBoolean(10),
                ShortCodeHash: reader.IsDBNull(11) ? null : (byte[])reader[11]);
            if (!device.IsActive)
                return (null, AuthError.Disabled);
            // the long secret or the short device code (both compared in constant time, both always evaluated); a wrong guess counts against the caller's address
            // in the gate (FailedPerMinutePerIp), the same as a wrong long secret. Nothing of the secret or the code is ever logged.
            if (device.TokenRequired && !(DevicePushProtocol.TokenMatches(device.TokenHash, token) | DevicePushProtocol.ShortCodeMatches(device.ShortCodeHash, device.Serial, token)))
                return (null, string.IsNullOrEmpty(token) ? AuthError.TokenRequired : AuthError.Unknown);
            if (!DevicePushProtocol.IpAllowed(device.AllowedIps, remote))
                return (null, AuthError.IpNotAllowed);
            return (device, AuthError.None);
        }
        finally
        {
            if (own is not null)
                await own.DisposeAsync();
        }
    }

    /// <summary>Marks the device as seen (handshake / poll). At most one write per device per 30 seconds.</summary>
    internal async Task TouchAsync(PushDevice device, string? ip, DateTime now, CancellationToken ct, SqlConnection? shared = null, SqlTransaction? tx = null)
    {
        shared ??= TestConnection;
        tx ??= TestTransaction;
        if (shared is null && _lastTouch.TryGetValue(device.DeviceID, out var last) && now - last < TimeSpan.FromSeconds(30))
            return;
        _lastTouch[device.DeviceID] = now;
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
            await using var cmd = new SqlCommand("UPDATE dbo.Hybrid_DevicePush_Device SET LastSeenAt = @Now, LastSeenIp = @Ip WHERE DeviceID = @Id", con, tx);
            cmd.Parameters.Add("@Now", SqlDbType.DateTime).Value = now;
            cmd.Parameters.Add("@Ip", SqlDbType.NVarChar, 45).Value = (object?)Truncate(ip, 45) ?? DBNull.Value;
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = device.DeviceID;
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Device push: could not mark device {Device} as seen.", device.DeviceID);
        }
        finally
        {
            if (own is not null)
                await own.DisposeAsync();
        }
    }

    private static string? Truncate(string? text, int max) =>
        string.IsNullOrEmpty(text) ? null : text.Length <= max ? text : text[..max];

    // ------------------------------------------------------------------ the punches

    /// <summary>
    /// Takes the body of one ATTLOG push. Every readable line lands in the raw log exactly once (the same device, PIN and time again is a replay and
    /// changes nothing), in time order, each in its own transaction: a failure part way leaves the earlier lines done and the device sends the batch again.
    /// <paramref name="shared"/> / <paramref name="tx"/> are for tests (everything inside one rolled-back transaction).
    /// </summary>
    internal async Task<PushBatchResult> IngestAsync(
        PushDevice device, string body, string? stamp, string? ip, DateTime now, CancellationToken ct,
        SqlConnection? shared = null, SqlTransaction? tx = null)
    {
        shared ??= TestConnection;
        tx ??= TestTransaction;
        var batch = DevicePushProtocol.ParseAttLog(body, Options.MaxLinesPerPush);
        if (batch.TooManyLines)
            return new PushBatchResult(batch.Lines.Count, 0, 0, batch.Bad, 0, 0, true);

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
            int fresh = 0, replays = 0, applied = 0, unmapped = 0;
            DateTime? newestSchool = null;
            foreach (var line in batch.Lines.OrderBy(l => l.DeviceTime).ThenBy(l => l.Pin))
            {
                var schoolTime = line.DeviceTime.AddMinutes(-device.ClockOffsetMinutes);
                var outcome = await IngestLineAsync(con, tx, device, line, schoolTime, now, ct);
                if (outcome is null)
                {
                    replays++;
                    continue;
                }
                fresh++;
                if (outcome.Result == DevicePushResults.Applied)
                    applied++;
                else if (outcome.Result == DevicePushResults.Unmapped)
                    unmapped++;
                if (newestSchool is null || schoolTime > newestSchool)
                    newestSchool = schoolTime;
                if (outcome.Notice is not null)
                    NoticeSink(outcome.Notice);
            }

            await using var upd = new SqlCommand("""
UPDATE dbo.Hybrid_DevicePush_Device
SET LastSeenAt = @Now, LastSeenIp = @Ip,
    LastPushAt = @Now, LastPushCount = CASE WHEN @Fresh > 0 THEN @Fresh ELSE LastPushCount END, TotalPushed = TotalPushed + @Fresh,
    ClockSkewSec = ISNULL(@Skew, ClockSkewSec), AttStamp = ISNULL(@Stamp, AttStamp)
WHERE DeviceID = @Id
""", con, tx);
            upd.Parameters.Add("@Now", SqlDbType.DateTime).Value = now;
            upd.Parameters.Add("@Ip", SqlDbType.NVarChar, 45).Value = (object?)Truncate(ip, 45) ?? DBNull.Value;
            upd.Parameters.Add("@Fresh", SqlDbType.Int).Value = fresh;
            upd.Parameters.Add("@Skew", SqlDbType.Int).Value = newestSchool is null ? DBNull.Value : (int)Math.Clamp((newestSchool.Value - now).TotalSeconds, int.MinValue, int.MaxValue);
            upd.Parameters.Add("@Stamp", SqlDbType.NVarChar, 40).Value = (object?)DevicePushProtocol.CleanStamp(stamp) ?? DBNull.Value;
            upd.Parameters.Add("@Id", SqlDbType.Int).Value = device.DeviceID;
            await upd.ExecuteNonQueryAsync(ct);
            _lastTouch[device.DeviceID] = now;
            return new PushBatchResult(batch.Lines.Count, fresh, replays, batch.Bad, applied, unmapped, false);
        }
        finally
        {
            if (own is not null)
                await own.DisposeAsync();
        }
    }

    /// <summary>One line: null = already in the log (replay); otherwise the outcome that was written.</summary>
    private async Task<LineOutcome?> IngestLineAsync(
        SqlConnection con, SqlTransaction? outer, PushDevice device, PushLine line, DateTime schoolTime, DateTime now, CancellationToken ct)
    {
        var tx = outer ?? (SqlTransaction)await con.BeginTransactionAsync(ct);
        try
        {
            await using (var exists = new SqlCommand(
                "SELECT 1 FROM dbo.Hybrid_DevicePush_Log WITH (UPDLOCK, HOLDLOCK) WHERE DeviceID = @D AND Pin = @P AND DeviceTime = @T", con, tx))
            {
                exists.Parameters.Add("@D", SqlDbType.Int).Value = device.DeviceID;
                exists.Parameters.Add("@P", SqlDbType.Int).Value = line.Pin;
                exists.Parameters.Add("@T", SqlDbType.DateTime).Value = line.DeviceTime;
                if (await exists.ExecuteScalarAsync(ct) is not null)
                {
                    if (outer is null)
                        await tx.RollbackAsync(ct);
                    return null;
                }
            }

            var outcome = await EvaluateAsync(con, tx, device.SchoolID, device.TakeAttendance, line.Pin, schoolTime, now, ct);
            await using (var insert = new SqlCommand("""
INSERT INTO dbo.Hybrid_DevicePush_Log
    (SchoolID, DeviceID, Pin, DeviceTime, SchoolTime, VerifyType, InOut, ReceivedAt, Result, Reason, UserType, PersonID, RecordID)
VALUES (@School, @D, @P, @T, @ST, @Verify, @InOut, @Now, @Result, @Reason, @UserType, @Person, @Record)
""", con, tx))
            {
                insert.Parameters.Add("@School", SqlDbType.Int).Value = device.SchoolID;
                insert.Parameters.Add("@D", SqlDbType.Int).Value = device.DeviceID;
                insert.Parameters.Add("@P", SqlDbType.Int).Value = line.Pin;
                insert.Parameters.Add("@T", SqlDbType.DateTime).Value = line.DeviceTime;
                insert.Parameters.Add("@ST", SqlDbType.DateTime).Value = schoolTime;
                insert.Parameters.Add("@Verify", SqlDbType.TinyInt).Value = line.Verify is null ? DBNull.Value : (byte)line.Verify.Value;
                insert.Parameters.Add("@InOut", SqlDbType.TinyInt).Value = line.InOut is null ? DBNull.Value : (byte)line.InOut.Value;
                insert.Parameters.Add("@Now", SqlDbType.DateTime).Value = now;
                insert.Parameters.Add("@Result", SqlDbType.VarChar, 16).Value = outcome.Result;
                insert.Parameters.Add("@Reason", SqlDbType.VarChar, 24).Value = (object?)Truncate(outcome.Reason, 24) ?? DBNull.Value;
                insert.Parameters.Add("@UserType", SqlDbType.Char, 1).Value = (object?)outcome.UserType ?? DBNull.Value;
                insert.Parameters.Add("@Person", SqlDbType.Int).Value = outcome.PersonId > 0 ? outcome.PersonId : DBNull.Value;
                insert.Parameters.Add("@Record", SqlDbType.Int).Value = outcome.RecordId > 0 ? outcome.RecordId : DBNull.Value;
                await insert.ExecuteNonQueryAsync(ct);
            }
            if (outer is null)
                await tx.CommitAsync(ct);
            return outcome;
        }
        catch (SqlException ex) when (outer is null && ex.Number is 2601 or 2627)
        {
            await tx.RollbackAsync(ct);      // another request of the same device wrote this very punch a moment ago: a replay
            return null;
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

    /// <summary>
    /// What a punch of <paramref name="pin"/> at <paramref name="schoolTime"/> (school clock) does. Runs inside <paramref name="tx"/>; the caller writes the log
    /// row and commits. Used for a new push and for reprocessing rows that could not be applied before (PIN not mapped yet, clock offset fixed, ...).
    /// <para>
    /// <paramref name="deviceTakesAttendance"/> is the push switch of the DEVICE (Hybrid_DevicePush_Device.TakeAttendance, default on). The desktop switch
    /// 'Is_Device_Attendance_Enable' of the attendance settings is about the desktop software and is NOT looked at here: a school can keep desktop
    /// attendance off (the desktop software only manages users / cards / fingerprints) and still take attendance from pushed punches.
    /// The student / employee switches still apply.
    /// </para>
    /// </summary>
    internal async Task<LineOutcome> EvaluateAsync(
        SqlConnection con, SqlTransaction tx, int schoolId, bool deviceTakesAttendance, int pin, DateTime schoolTime, DateTime now, CancellationToken ct)
    {
        if (schoolTime > now.AddMinutes(Options.FutureToleranceMinutes))
            return new LineOutcome(DevicePushResults.Future, "Future", null, 0, 0, null);
        if (schoolTime.Date < now.Date.AddDays(-Options.BackfillDays))
            return new LineOutcome(DevicePushResults.TooOld, "TooOld", null, 0, 0, null);

        bool studentOn = true, employeeOn = true;
        var timeoutMinutes = 0;
        await using (var cmd = new SqlCommand("""
SELECT TOP (1) ISNULL(Is_Student_Attendance_Enable, 1), ISNULL(Is_Employee_Attendance_Enable, 1), ISNULL(SMS_TimeOut_Minute, 0)
FROM dbo.Attendance_Device_Setting WHERE SchoolID = @School ORDER BY AttendanceSettingID DESC
""", con, tx))
        {
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = schoolId;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                studentOn = reader.GetBoolean(0);
                employeeOn = reader.GetBoolean(1);
                timeoutMinutes = reader.GetInt32(2);
            }
        }
        if (!deviceTakesAttendance)
            return new LineOutcome(DevicePushResults.Disabled, "DeviceOff", null, 0, 0, null);

        // the device user number is the person's "Device ID" (Student.DeviceID / Employee_Info.DeviceID), the same number the desktop software uses
        var students = new List<int>();
        var staff = new List<int>();
        await using (var cmd = new SqlCommand("""
SELECT TOP (2) StudentID FROM dbo.Student WHERE SchoolID = @School AND DeviceID = @Pin;
SELECT TOP (2) EmployeeID FROM dbo.Employee_Info WHERE SchoolID = @School AND DeviceID = @Pin;
""", con, tx))
        {
            cmd.Parameters.Add("@School", SqlDbType.Int).Value = schoolId;
            cmd.Parameters.Add("@Pin", SqlDbType.Int).Value = pin;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                students.Add(reader.GetInt32(0));
            await reader.NextResultAsync(ct);
            while (await reader.ReadAsync(ct))
                staff.Add(reader.GetInt32(0));
        }
        if (students.Count + staff.Count == 0)
            return new LineOutcome(DevicePushResults.Unmapped, "PinUnknown", null, 0, 0, null);
        if (students.Count + staff.Count > 1)
            return new LineOutcome(DevicePushResults.Rejected, "Ambiguous", null, 0, 0, null);

        var student = students.Count == 1;
        var personId = student ? students[0] : staff[0];
        if (student ? !studentOn : !employeeOn)
            return new LineOutcome(DevicePushResults.Disabled, student ? "StudentOff" : "EmployeeOff", student ? "S" : "E", personId, 0, null);

        var outcome = await _face.ApplyAttendanceAsync(con, tx, schoolId, student ? FaceKinds.Student : FaceKinds.Teacher, personId, schoolTime, ct, now);
        var kind = student ? "S" : "E";
        if (outcome.Reason == "Busy")
            throw new InvalidOperationException("attendance busy");   // the device sends the batch again
        // A punch that waited in the device (offline, backlog) is only announced while the school's SMS timeout window is still open (push AND SMS, the same
        // FaceSmsWindow rule the SMS uses); a punch that arrives within moments behaves exactly like a face punch (push first, SMS by the window).
        var notice = outcome.Notice;
        if (notice is not null && now - schoolTime > FaceAttendanceService.LateArrivedAfter
            && !FaceSmsWindow.IsWithin(schoolTime.Date, schoolTime.TimeOfDay, timeoutMinutes, now))
            notice = null;

        return outcome.Outcome switch
        {
            "Applied" => new LineOutcome(DevicePushResults.Applied, outcome.Reason, kind, personId, outcome.RecordId, notice),
            "Duplicate" => new LineOutcome(DevicePushResults.Duplicate, outcome.Reason, kind, personId, outcome.RecordId, null),
            // the ID matched a person, but that person cannot take attendance now: say exactly why (stored in the log, shown on the page)
            _ => new LineOutcome(DevicePushResults.Rejected,
                outcome.Reason == "PersonNotFound" ? await DiagnosePersonAsync(con, tx, schoolId, kind, personId, ct) : outcome.Reason,
                kind, personId, outcome.RecordId, null)
        };
    }

    /// <summary>
    /// Why a person that the device ID points at could not take attendance (the face / device flow answers only "PersonNotFound"). Student: the attendance needs
    /// Student.Status = Active AND a StudentsClass row in the school's current education year; staff: Employee_Info.Job_Status = Active.
    /// The desktop software's user list is wider (Student Active + a class in ANY year with Education_Year.IsActive = 1), so a person can be on the device and still be refused here.
    /// Codes (Reason, up to 24 characters): StuInactive | StuOtherYear | StuNoClass | EmpInactive | PersonGone | PersonNotFound (cause not found).
    /// </summary>
    internal static async Task<string> DiagnosePersonAsync(SqlConnection con, SqlTransaction? tx, int schoolId, string? userType, int personId, CancellationToken ct)
    {
        if (personId <= 0)
            return "PersonNotFound";
        if (userType == "E")
        {
            await using var emp = new SqlCommand("SELECT TOP (1) ISNULL(Job_Status, N'') FROM dbo.Employee_Info WHERE EmployeeID = @Id AND SchoolID = @School", con, tx);
            emp.Parameters.Add("@Id", SqlDbType.Int).Value = personId;
            emp.Parameters.Add("@School", SqlDbType.Int).Value = schoolId;
            var status = await emp.ExecuteScalarAsync(ct) as string;
            return status is null ? "PersonGone" : status != "Active" ? "EmpInactive" : "PersonNotFound";
        }
        var year = await FaceAttendanceService.CurrentYearAsync(con, tx, schoolId, ct);
        await using var cmd = new SqlCommand("""
SELECT s.Status,
       (SELECT COUNT(*) FROM dbo.StudentsClass AS c WHERE c.StudentID = s.StudentID AND c.SchoolID = s.SchoolID),
       (SELECT COUNT(*) FROM dbo.StudentsClass AS c WHERE c.StudentID = s.StudentID AND c.SchoolID = s.SchoolID AND c.EducationYearID = @Year)
FROM dbo.Student AS s WHERE s.StudentID = @Id AND s.SchoolID = @School
""", con, tx);
        cmd.Parameters.Add("@Year", SqlDbType.Int).Value = year;
        cmd.Parameters.Add("@Id", SqlDbType.Int).Value = personId;
        cmd.Parameters.Add("@School", SqlDbType.Int).Value = schoolId;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return "PersonGone";
        var stuStatus = reader.IsDBNull(0) ? "" : reader.GetString(0);
        if (stuStatus != "Active")
            return "StuInactive";
        if (reader.GetInt32(2) == 0)
            return reader.GetInt32(1) == 0 ? "StuNoClass" : "StuOtherYear";
        return "PersonNotFound";
    }
}