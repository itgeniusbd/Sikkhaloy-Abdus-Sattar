using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Push;
using Sikkhaloy.SyncApi.Services.Push;

namespace Sikkhaloy.SyncApi.Services.NetCall;

public enum NetCallRole { None, Caller, Callee }

/// <summary>
/// নেট কল: an in-app internet voice call (WebRTC) from the office web page to the guardian's school app.
/// Flow: office "নেট কল" -> <see cref="StartAsync"/> (FCM data "net_call" to the student's app devices) ->
/// the app's incoming-call screen -> accept opens /net-call/answer in a WebView -> offer/answer through
/// the polling endpoints below -> audio goes peer to peer or through the school's own coturn (TURN).
/// Live call state (SDP) is kept in memory (one SyncApi process); dbo.Hybrid_Net_Call keeps the log when it exists.
/// Each side proves itself with its own 128-bit key; the guardian side needs no login.
/// </summary>
public sealed class NetCallService : IDisposable
{
    public const string StatusRinging = "ringing";
    public const string StatusAccepted = "accepted";
    public const string StatusEnded = "ended";
    public const string StatusRejected = "rejected";
    public const string StatusMissed = "missed";
    public const string StatusCancelled = "cancelled";
    public const string StatusFailed = "failed";
    private const int MaxSdpLength = 40_000;
    private static readonly TimeSpan LostWhileRinging = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan LostInCall = TimeSpan.FromSeconds(40);

    private readonly ConcurrentDictionary<string, NetCallSession> _calls = new(StringComparer.Ordinal);
    private readonly NetCallOptions _options;
    private readonly EduConnectionFactory _connections;
    private readonly PushStore _store;
    private readonly FcmSender _fcm;
    private readonly ILogger<NetCallService> _log;
    private readonly Timer _sweeper;
    private bool? _tableReady;
    private DateTime _tableCheckedUtc;

    public NetCallService(NetCallOptions options, EduConnectionFactory connections, PushStore store, FcmSender fcm,
        ILogger<NetCallService> log)
    {
        _options = options;
        _connections = connections;
        _store = store;
        _fcm = fcm;
        _log = log;
        _sweeper = new Timer(_ => Sweep(), null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
    }

    public NetCallOptions Options => _options;

    public bool Enabled => _options.Enabled && _fcm.IsConfigured;

    // ------------------------------------------------------------------ office side (JWT)

    /// <summary>Which of these students (own school) have an active app device.</summary>
    public async Task<NetCallDevicesDto> DevicesAsync(SessionSnapshot session, IReadOnlyList<int> studentIds, CancellationToken ct)
    {
        var dto = new NetCallDevicesDto { Enabled = Enabled };
        var ids = studentIds.Where(x => x > 0).Distinct().Take(300).ToList();
        if (!dto.Enabled || session.SchoolID <= 0 || ids.Count == 0)
            return dto;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand { Connection = con };
            cmd.Parameters.AddWithValue("@S", session.SchoolID);
            var names = ids.Select((id, i) => { cmd.Parameters.AddWithValue("@I" + i, id); return "@I" + i; });
            cmd.CommandText = $"""
IF OBJECT_ID(N'dbo.Hybrid_Push_Fcm', N'U') IS NOT NULL
    SELECT DISTINCT f.StudentID FROM dbo.Hybrid_Push_Fcm AS f
    WHERE f.SchoolID = @S AND f.UserType = N'Student' AND f.IsActive = 1 AND f.StudentID IN ({string.Join(",", names)});
""";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                dto.StudentIds.Add(reader.GetInt32(0));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "NetCall: could not read app devices.");
            dto.Error = "netcall.failed";
        }
        return dto;
    }

    public async Task<NetCallStartResult> StartAsync(SessionSnapshot session, int studentId, CancellationToken ct)
    {
        if (!_options.Enabled)
            return new NetCallStartResult { Error = "netcall.off" };
        if (!_fcm.IsConfigured)
            return new NetCallStartResult { Error = "netcall.notConfigured" };
        if (session.SchoolID <= 0 || studentId <= 0)
            return new NetCallStartResult { Error = "netcall.noStudent" };

        var callerUser = session.SchoolID + ":" + (session.UserName ?? "").Trim().ToLowerInvariant();
        foreach (var old in _calls.Values.Where(c => c.Active && c.CallerUser == callerUser).ToList())
            Finish(old, StatusCancelled, "replaced");
        if (_calls.Values.Any(c => c.Active && c.SchoolID == session.SchoolID && c.StudentID == studentId))
            return new NetCallStartResult { Error = "netcall.busy" };

        string studentName, schoolName;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("""
SELECT LTRIM(RTRIM(ISNULL(st.StudentsName, N''))) AS StudentsName,
       (SELECT TOP 1 LTRIM(RTRIM(ISNULL(si.SchoolName, N''))) FROM dbo.SchoolInfo AS si WHERE si.SchoolID = @S) AS SchoolName
FROM dbo.Student AS st
WHERE st.StudentID = @St AND st.SchoolID = @S AND st.Status = N'Active';
""", con);
            cmd.Parameters.AddWithValue("@S", session.SchoolID);
            cmd.Parameters.AddWithValue("@St", studentId);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
                return new NetCallStartResult { Error = "netcall.noStudent" };
            studentName = reader["StudentsName"]?.ToString() ?? "";
            schoolName = reader["SchoolName"] is DBNull ? "" : reader["SchoolName"]?.ToString() ?? "";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "NetCall: student lookup failed.");
            return new NetCallStartResult { Error = "netcall.failed" };
        }
        if (string.IsNullOrWhiteSpace(schoolName))
            schoolName = session.SchoolName ?? "";

        var devices = await _store.LoadFcmAsync(new PushAudienceSpec
        {
            SchoolID = session.SchoolID,
            EducationYearID = session.EducationYearID,
            StudentIds = [studentId]
        }, ct);
        var tokens = devices.Where(d => d.StudentID == studentId && !string.IsNullOrWhiteSpace(d.Token))
            .GroupBy(d => d.Token).Select(g => g.First()).Take(10).ToList();
        if (tokens.Count == 0)
            return new NetCallStartResult { Error = "netcall.noDevice" };

        var callerName = FirstText(session.DisplayName, session.UserName, "অফিস");
        var call = new NetCallSession
        {
            Id = NewId(),
            SchoolID = session.SchoolID,
            StudentID = studentId,
            CallerUser = callerUser,
            CallerRole = session.Role ?? "",
            CallerName = callerName,
            StudentName = studentName,
            SchoolName = schoolName,
            LogoUrl = $"api/public/institutes/{session.SchoolID}/logo",
            PhotoUrl = $"api/public/website/{session.SchoolID}/students/{studentId}/photo",
            Tokens = tokens.Select(t => (t.Id, t.Token)).ToList(),
            CreatedUtc = DateTime.UtcNow
        };
        var callerKey = NewKey();
        var calleeKey = NewKey();
        call.CallerHash = Hash(callerKey);
        call.CalleeHash = Hash(calleeKey);
        call.CallerSeenUtc = call.CalleeSeenUtc = call.CreatedUtc;
        _calls[call.Id] = call;

        var answerUrl = _options.AnswerPageUrl + "#c=" + call.Id + "&k=" + calleeKey;
        // ring screen: photo, student name (title), school name (big), then this one small line
        var body = string.IsNullOrWhiteSpace(schoolName)
            ? $"{callerName} কল করেছেন"
            : $"{schoolName} থেকে {callerName} কল করেছেন";
        var sent = 0;
        var gone = new List<long>();
        foreach (var (id, token) in call.Tokens)
        {
            var outcome = await _fcm.SendAsync(token, new FcmSender.FcmMessage
            {
                Title = FirstText(studentName, schoolName, "নেট কল"),
                Body = body,
                Url = answerUrl,
                Type = "net_call",
                LogId = "net-" + call.Id,
                SchoolName = schoolName,
                LogoUrl = call.LogoUrl,
                PhotoUrl = call.PhotoUrl,   // the app falls back to the logo when there is no photo
                TtlSeconds = _options.RingSeconds
            }, ct);
            if (outcome.Status == PushSendStatus.Sent) sent++;
            else if (outcome.Status == PushSendStatus.Gone) gone.Add(id);
        }
        if (gone.Count > 0)
            await _store.DeactivateFcmAsync(gone, CancellationToken.None);
        if (sent == 0)
        {
            _calls.TryRemove(call.Id, out _);
            return new NetCallStartResult { Error = gone.Count > 0 ? "netcall.noDevice" : "netcall.sendFailed" };
        }

        call.DbId = await InsertLogAsync(call, sent);
        return new NetCallStartResult
        {
            CallId = call.Id,
            CallerKey = callerKey,
            IceServers = _options.IceServers("s" + session.SchoolID),
            TurnConfigured = _options.TurnConfigured,
            RingSeconds = _options.RingSeconds,
            StudentName = studentName,
            Devices = sent
        };
    }

    // ------------------------------------------------------------------ signaling (call id + per-side key)

    public NetCallSession? Find(string? id, string? key, out NetCallRole role)
    {
        role = NetCallRole.None;
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(key) || !_calls.TryGetValue(id, out var call))
            return null;
        var hash = Hash(key.Trim());
        if (CryptographicOperations.FixedTimeEquals(hash, call.CallerHash)) role = NetCallRole.Caller;
        else if (CryptographicOperations.FixedTimeEquals(hash, call.CalleeHash)) role = NetCallRole.Callee;
        else return null;
        Touch(call, role);
        return call;
    }

    public object Join(NetCallSession call) => new
    {
        status = call.Status,
        iceServers = _options.IceServers("s" + call.SchoolID),
        schoolName = call.SchoolName,
        callerName = call.CallerName,
        studentName = call.StudentName,
        logoUrl = _options.PublicUrl(call.LogoUrl),
        photoUrl = _options.PublicUrl(call.PhotoUrl),
        ringSeconds = _options.RingSeconds
    };

    public object State(NetCallSession call, NetCallRole role)
    {
        CheckTimeouts(call);
        lock (call.Gate)
        {
            return new
            {
                status = call.Status,
                endReason = call.EndReason,
                offer = role == NetCallRole.Callee ? call.Offer : null,
                answer = role == NetCallRole.Caller ? call.Answer : null,
                talkSeconds = call.AnsweredUtc is { } at ? (int)((call.EndedUtc ?? DateTime.UtcNow) - at).TotalSeconds : 0
            };
        }
    }

    public string? SetOffer(NetCallSession call, NetCallRole role, string? sdp)
    {
        if (role != NetCallRole.Caller) return "netcall.forbidden";
        if (!ValidSdp(sdp)) return "netcall.badSdp";
        lock (call.Gate)
        {
            if (!call.Active) return "netcall.ended";
            call.Offer = sdp;
        }
        return null;
    }

    public string? SetAnswer(NetCallSession call, NetCallRole role, string? sdp)
    {
        if (role != NetCallRole.Callee) return "netcall.forbidden";
        if (!ValidSdp(sdp)) return "netcall.badSdp";
        lock (call.Gate)
        {
            if (!call.Active) return "netcall.ended";
            call.Answer = sdp;
        }
        return null;
    }

    public string? Accept(NetCallSession call, NetCallRole role)
    {
        if (role != NetCallRole.Callee) return "netcall.forbidden";
        CheckTimeouts(call);
        lock (call.Gate)
        {
            if (call.Status == StatusAccepted) return null;   // the page reloaded
            if (call.Status != StatusRinging) return "netcall.ended";
            call.Status = StatusAccepted;
            call.AnsweredUtc = DateTime.UtcNow;
        }
        // other phones of the same guardian stop ringing
        _ = Task.Run(() => SendEndAsync(call, "answered"));
        _ = Task.Run(() => UpdateLogAsync(call));
        return null;
    }

    public void Reject(NetCallSession call, NetCallRole role)
    {
        if (role == NetCallRole.Callee) Finish(call, StatusRejected, "rejected");
    }

    public void End(NetCallSession call, NetCallRole role, string? reason)
    {
        var why = (reason ?? "").Trim().ToLowerInvariant();
        if (why.Length > 30 || why.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))) why = "";
        string status;
        lock (call.Gate)
        {
            status = call.Status == StatusAccepted
                ? StatusEnded
                : role == NetCallRole.Callee ? StatusRejected
                : why == "missed" ? StatusMissed : StatusCancelled;
        }
        if (why.Length == 0) why = role == NetCallRole.Caller ? "caller" : "guardian";
        Finish(call, status, why);
    }

    // ------------------------------------------------------------------ internals

    private void Touch(NetCallSession call, NetCallRole role)
    {
        var now = DateTime.UtcNow;
        if (role == NetCallRole.Caller) call.CallerSeenUtc = now;
        else if (role == NetCallRole.Callee) { call.CalleeSeenUtc = now; call.CalleeJoined = true; }
    }

    private void CheckTimeouts(NetCallSession call)
    {
        var now = DateTime.UtcNow;
        string? status = null, reason = null;
        lock (call.Gate)
        {
            if (call.Status == StatusRinging)
            {
                if (now - call.CreatedUtc > TimeSpan.FromSeconds(_options.RingSeconds + 5)) { status = StatusMissed; reason = "timeout"; }
                else if (now - call.CallerSeenUtc > LostWhileRinging) { status = StatusCancelled; reason = "caller-lost"; }
            }
            else if (call.Status == StatusAccepted)
            {
                if (now - call.CallerSeenUtc > LostInCall) { status = StatusEnded; reason = "caller-lost"; }
                else if (now - call.CalleeSeenUtc > LostInCall) { status = StatusEnded; reason = "guardian-lost"; }
            }
        }
        if (status is not null)
            Finish(call, status, reason);
    }

    private void Finish(NetCallSession call, string status, string? reason)
    {
        bool wasRinging;
        lock (call.Gate)
        {
            if (!call.Active) return;
            wasRinging = call.Status == StatusRinging;
            call.Status = status;
            call.EndReason = reason;
            call.EndedUtc = DateTime.UtcNow;
        }
        if (wasRinging)
            _ = Task.Run(() => SendEndAsync(call, status));
        _ = Task.Run(() => UpdateLogAsync(call));
    }

    /// <summary>Stop the ring on the guardian's phones (data "net_call_end", same logId as the ring).</summary>
    private async Task SendEndAsync(NetCallSession call, string why)
    {
        var body = why switch
        {
            "answered" => "অন্য ফোনে কলটি ধরা হয়েছে",
            StatusRejected => "নেট কল কেটে দেওয়া হয়েছে",
            _ => $"মিসড নেট কল: {call.CallerName}"
        };
        foreach (var (_, token) in call.Tokens)
        {
            try
            {
                await _fcm.SendAsync(token, new FcmSender.FcmMessage
                {
                    Title = string.IsNullOrWhiteSpace(call.SchoolName) ? "নেট কল" : call.SchoolName,
                    Body = body,
                    Url = "",
                    Type = "net_call_end",
                    LogId = "net-" + call.Id,
                    SchoolName = call.SchoolName,
                    TtlSeconds = 120
                }, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "NetCall: end push failed.");
            }
        }
    }

    private void Sweep()
    {
        try
        {
            var now = DateTime.UtcNow;
            foreach (var call in _calls.Values)
            {
                if (call.Active)
                    CheckTimeouts(call);
                else if (call.EndedUtc is { } ended && now - ended > TimeSpan.FromMinutes(5))
                    _calls.TryRemove(call.Id, out _);
                if (now - call.CreatedUtc > TimeSpan.FromHours(6))
                {
                    if (call.Active) Finish(call, StatusEnded, "too-long");
                    _calls.TryRemove(call.Id, out _);
                }
            }
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "NetCall: sweep failed.");
        }
    }

    private async Task<bool> TableReadyAsync()
    {
        if (_tableReady is { } known && DateTime.UtcNow - _tableCheckedUtc < TimeSpan.FromMinutes(10))
            return known;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync();
            await using var cmd = new SqlCommand("SELECT CASE WHEN OBJECT_ID(N'dbo.Hybrid_Net_Call', N'U') IS NULL THEN 0 ELSE 1 END", con);
            _tableReady = Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 1;
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "NetCall: log table check failed.");
            _tableReady = false;
        }
        _tableCheckedUtc = DateTime.UtcNow;
        if (_tableReady == false)
            _log.LogInformation("NetCall: dbo.Hybrid_Net_Call is missing (run Hybrid_Net_Call.sql); calls work but are not logged.");
        return _tableReady == true;
    }

    private async Task<long> InsertLogAsync(NetCallSession call, int devices)
    {
        if (!await TableReadyAsync())
            return 0;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync();
            await using var cmd = new SqlCommand("""
INSERT INTO dbo.Hybrid_Net_Call (CallKey, SchoolID, StudentID, CallerUserName, CallerRole, CallerName, Status, DeviceCount)
OUTPUT INSERTED.NetCallID
VALUES (@K, @S, @St, @U, @R, @N, @Status, @D);
""", con);
            cmd.Parameters.AddWithValue("@K", call.Id);
            cmd.Parameters.AddWithValue("@S", call.SchoolID);
            cmd.Parameters.AddWithValue("@St", call.StudentID);
            cmd.Parameters.AddWithValue("@U", Cut(call.CallerUser[(call.CallerUser.IndexOf(':') + 1)..], 100));
            cmd.Parameters.AddWithValue("@R", Cut(call.CallerRole, 20));
            cmd.Parameters.AddWithValue("@N", Cut(call.CallerName, 150));
            cmd.Parameters.AddWithValue("@Status", call.Status);
            cmd.Parameters.AddWithValue("@D", devices);
            return Convert.ToInt64(await cmd.ExecuteScalarAsync());
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "NetCall: could not log a call.");
            return 0;
        }
    }

    private async Task UpdateLogAsync(NetCallSession call)
    {
        if (call.DbId <= 0)
            return;
        string status; string? reason; DateTime? answered, ended;
        lock (call.Gate)
        {
            status = call.Status; reason = call.EndReason; answered = call.AnsweredUtc; ended = call.EndedUtc;
        }
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync();
            // times are stored in server local time like the other Hybrid tables (GETDATE())
            await using var cmd = new SqlCommand("""
UPDATE dbo.Hybrid_Net_Call
SET Status = @Status,
    EndReason = @Reason,
    AnsweredAt = CASE WHEN @Answered = 1 AND AnsweredAt IS NULL THEN GETDATE() ELSE AnsweredAt END,
    EndedAt = CASE WHEN @Ended = 1 AND EndedAt IS NULL THEN GETDATE() ELSE EndedAt END,
    DurationSec = @Duration
WHERE NetCallID = @Id;
""", con);
            cmd.Parameters.AddWithValue("@Status", status);
            cmd.Parameters.AddWithValue("@Reason", (object?)reason ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Answered", answered is null ? 0 : 1);
            cmd.Parameters.AddWithValue("@Ended", ended is null ? 0 : 1);
            cmd.Parameters.AddWithValue("@Duration", answered is { } a && ended is { } e ? (object)(int)Math.Max(0, (e - a).TotalSeconds) : DBNull.Value);
            cmd.Parameters.AddWithValue("@Id", call.DbId);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "NetCall: could not update the call log.");
        }
    }

    private static bool ValidSdp(string? sdp) =>
        !string.IsNullOrWhiteSpace(sdp) && sdp.Length <= MaxSdpLength && sdp.StartsWith("v=0", StringComparison.Ordinal);

    private static string NewId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    private static string NewKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    private static byte[] Hash(string key) => SHA256.HashData(Encoding.UTF8.GetBytes(key));

    private static string Cut(string? text, int max)
    {
        var value = (text ?? "").Trim();
        return value.Length > max ? value[..max] : value;
    }

    private static string FirstText(params string?[] values)
    {
        foreach (var value in values)
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        return "";
    }

    public void Dispose() => _sweeper.Dispose();
}

public sealed class NetCallSession
{
    public readonly object Gate = new();
    public required string Id { get; init; }
    public long DbId { get; set; }
    public int SchoolID { get; init; }
    public int StudentID { get; init; }
    public string CallerUser { get; init; } = "";
    public string CallerRole { get; init; } = "";
    public string CallerName { get; init; } = "";
    public string StudentName { get; init; } = "";
    public string SchoolName { get; init; } = "";
    public string LogoUrl { get; init; } = "";
    public string PhotoUrl { get; init; } = "";
    public List<(long Id, string Token)> Tokens { get; init; } = [];
    public byte[] CallerHash { get; set; } = [];
    public byte[] CalleeHash { get; set; } = [];
    public string Status { get; set; } = NetCallService.StatusRinging;
    public string? EndReason { get; set; }
    public string? Offer { get; set; }
    public string? Answer { get; set; }
    public DateTime CreatedUtc { get; init; }
    public DateTime? AnsweredUtc { get; set; }
    public DateTime? EndedUtc { get; set; }
    public DateTime CallerSeenUtc { get; set; }
    public DateTime CalleeSeenUtc { get; set; }
    public bool CalleeJoined { get; set; }

    public bool Active => Status is NetCallService.StatusRinging or NetCallService.StatusAccepted;
}
