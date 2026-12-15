using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sikkhaloy.SyncApi.Services.DevicePush;

/// <summary>What is known about one device's push dialect. Security = the ZKTeco "Security PUSH" protocol (3.x, access control firmware such as the
/// SenseFace series in access control mode): the device registers (POST /iclock/registry), downloads its settings (POST /iclock/push) and expects
/// "DATA UPDATE user" table commands instead of "DATA UPDATE USERINFO".</summary>
internal sealed class SecurityDeviceState
{
    public bool Security { get; set; }
    public string? Reason { get; set; }
    public bool Registered { get; set; }
    public string? RegistryCode { get; set; }
    public string? SessionId { get; set; }
    public string? PushVer { get; set; }
    public string? DeviceType { get; set; }
    public string? DeviceName { get; set; }
    public string? FirmVer { get; set; }
    public DateTime? LastHandshakeAt { get; set; }
    public DateTime? LastRegistryAt { get; set; }
    public DateTime? LastPushAt { get; set; }
    public DateTime? LastPollAt { get; set; }
    public int Polls { get; set; }
}

/// <summary>
/// Per-serial detection of the Security PUSH (3.x) dialect, kept in memory and in App_Data/device-push/security-devices.json so it survives a restart.
/// A device is treated as Security PUSH only when it shows it: it calls /iclock/registry or /iclock/push, its handshake carries DeviceType=acc, or its
/// pushver is 3.x. Attendance devices (9000-G, pushver 2.x) never match, so their handshake and commands stay exactly as before.
/// Config (optional): DevicePush:SecuritySerials = serials always treated as Security PUSH (',' separated),
/// DevicePush:AttendanceSerials = serials never treated as Security PUSH (wins over everything).
/// </summary>
public sealed class DevicePushSecurity
{
    private readonly ConcurrentDictionary<string, SecurityDeviceState> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _forceSecurity;
    private readonly HashSet<string> _forceAttendance;
    private readonly string _file;
    private readonly object _saveLock = new();
    private readonly ILogger<DevicePushSecurity> _log;

    public DevicePushSecurity(IConfiguration config, IWebHostEnvironment env, ILogger<DevicePushSecurity> log)
    {
        _log = log;
        _forceSecurity = Split(config["DevicePush:SecuritySerials"]);
        _forceAttendance = Split(config["DevicePush:AttendanceSerials"]);
        _file = Path.Combine(env.ContentRootPath, "App_Data", "device-push", "security-devices.json");
        Load();
    }

    private static HashSet<string> Split(string? text) =>
        new((text ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase);

    private void Load()
    {
        try
        {
            if (!File.Exists(_file))
                return;
            var data = JsonSerializer.Deserialize<Dictionary<string, SecurityDeviceState>>(File.ReadAllText(_file));
            if (data is null)
                return;
            foreach (var (sn, st) in data)
                _states[sn] = st;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Device push: the Security PUSH device list could not be read.");
        }
    }

    private void Save()
    {
        lock (_saveLock)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                var snapshot = _states.ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
                File.WriteAllText(_file, JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "Device push: the Security PUSH device list could not be saved.");
            }
        }
    }

    private SecurityDeviceState State(string serial) => _states.GetOrAdd(serial, _ => new SecurityDeviceState());

    public bool IsSecurity(string? serial)
    {
        if (string.IsNullOrEmpty(serial))
            return false;
        if (_forceAttendance.Contains(serial))
            return false;
        if (_forceSecurity.Contains(serial))
            return true;
        return _states.TryGetValue(serial, out var st) && st.Security;
    }

    /// <summary>Marks the device as Security PUSH (first time only recorded with its reason).</summary>
    public void MarkSecurity(string serial, string reason)
    {
        var st = State(serial);
        lock (st)
        {
            if (st.Security)
                return;
            st.Security = true;
            st.Reason = reason;
        }
        _log.LogInformation("Device push: device SN {Serial} speaks the Security PUSH protocol ({Reason}).", serial, reason);
        Save();
    }

    /// <summary>GET /iclock/cdata handshake: remembers pushver / DeviceType and detects Security PUSH from them.</summary>
    public void NoteHandshake(string serial, string? pushVer, string? deviceType, DateTime now)
    {
        var st = State(serial);
        var changed = false;
        lock (st)
        {
            st.LastHandshakeAt = now;
            if (!string.IsNullOrWhiteSpace(pushVer) && pushVer.Length <= 20 && st.PushVer != pushVer) { st.PushVer = pushVer.Trim(); changed = true; }
            if (!string.IsNullOrWhiteSpace(deviceType) && deviceType.Length <= 20 && st.DeviceType != deviceType) { st.DeviceType = deviceType.Trim(); changed = true; }
        }
        var dt = (deviceType ?? "").Trim();
        if (dt.Equals("acc", StringComparison.OrdinalIgnoreCase))
            MarkSecurity(serial, "DeviceType=acc");
        else if (DevicePushProtocol.PushVersionAtLeast(pushVer, new Version(3, 0)))
            MarkSecurity(serial, "pushver " + pushVer!.Trim());
        else if (changed)
            Save();
    }

    public void NotePoll(string serial, DateTime now)
    {
        if (!_states.TryGetValue(serial, out var st) && !IsSecurity(serial))
            return;   // ordinary attendance device: nothing kept
        st = State(serial);
        lock (st)
        {
            st.LastPollAt = now;
            if (st.Polls < int.MaxValue) st.Polls++;
        }
    }

    /// <summary>POST /iclock/registry: the device is Security PUSH. Returns its RegistryCode (stable per device).</summary>
    public string Register(string serial, string? body, DateTime now)
    {
        MarkSecurity(serial, "registry");
        var st = State(serial);
        string code;
        lock (st)
        {
            st.Registered = true;
            st.LastRegistryAt = now;
            st.RegistryCode ??= RandomToken(10);
            st.SessionId ??= RandomToken(16);
            code = st.RegistryCode;
            if (!string.IsNullOrEmpty(body))
            {
                var kv = ParseCommaList(body);
                if (kv.TryGetValue("DeviceType", out var dt)) st.DeviceType = Cut(dt, 20);
                if (kv.TryGetValue("DeviceName", out var dn)) st.DeviceName = Cut(dn, 60);
                if (kv.TryGetValue("FirmVer", out var fv)) st.FirmVer = Cut(fv, 60);
                if (kv.TryGetValue("PushVersion", out var pv) && string.IsNullOrEmpty(st.PushVer)) st.PushVer = Cut(pv, 40);
            }
        }
        Save();
        return code;
    }

    public void NotePushDownload(string serial, DateTime now)
    {
        MarkSecurity(serial, "push");
        var st = State(serial);
        lock (st)
        {
            st.Registered = true;
            st.LastPushAt = now;
            st.RegistryCode ??= RandomToken(10);
            st.SessionId ??= RandomToken(16);
        }
        Save();
    }

    /// <summary>True once the device has registered with us (or downloaded its settings).</summary>
    public bool IsRegistered(string serial)
    {
        if (!_states.TryGetValue(serial, out var st))
            return false;
        lock (st) return st.Registered;
    }

    private (string Code, string Session) Codes(string serial)
    {
        var st = State(serial);
        lock (st)
        {
            st.RegistryCode ??= RandomToken(10);
            st.SessionId ??= RandomToken(16);
            return (st.RegistryCode, st.SessionId);
        }
    }

    /// <summary>Handshake answer for a registered Security PUSH device (Security PUSH Communication Protocol 3.1.2, 7.1).</summary>
    public string RegisteredHandshakeText(string serial, int timeZoneMinutes)
    {
        var (code, session) = Codes(serial);
        var sb = new StringBuilder();
        sb.Append("registry=ok\n");
        sb.Append("RegistryCode=").Append(code).Append('\n');
        sb.Append("ServerVersion=3.0.1\n");
        sb.Append("ServerName=Sikkhaloy\n");
        sb.Append("PushProtVer=3.1.2\n");
        Options(sb, session, timeZoneMinutes);
        return sb.ToString();
    }

    /// <summary>Answer to POST /iclock/push: the server settings (Security PUSH 3.1.2, 7.5).</summary>
    public string PushConfigText(string serial, int timeZoneMinutes)
    {
        var (_, session) = Codes(serial);
        var sb = new StringBuilder();
        sb.Append("ServerVersion=3.0.1\n");
        sb.Append("ServerName=Sikkhaloy\n");
        sb.Append("PushProtVer=3.1.2\n");
        Options(sb, session, timeZoneMinutes);
        return sb.ToString();
    }

    private static void Options(StringBuilder sb, string session, int timeZoneMinutes)
    {
        sb.Append("ErrorDelay=60\n");
        sb.Append("RequestDelay=10\n");
        sb.Append("TransTimes=00:00;14:05\n");
        sb.Append("TransInterval=1\n");
        sb.Append("TransTables=User\tTransaction\n");
        sb.Append("Realtime=1\n");
        sb.Append("SessionID=").Append(session).Append('\n');
        sb.Append("TimeoutSec=10\n");
        // Not in the security list, but harmless: keeps the clock in the school zone like the attendance handshake does.
        sb.Append("TimeZone=").Append(DevicePushProtocol.TimeZoneValue(timeZoneMinutes, "hours", null)).Append('\n');
    }
    private static string RandomToken(int length)
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        var bytes = RandomNumberGenerator.GetBytes(length);
        var sb = new StringBuilder(length);
        foreach (var b in bytes)
            sb.Append(chars[b % chars.Length]);
        return sb.ToString();
    }

    /// <summary>Registry body: comma separated key=value, some keys start with '~'.</summary>
    internal static Dictionary<string, string> ParseCommaList(string body)
    {
        var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in body.Split([',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            var p = part.Trim().TrimStart('~');
            var eq = p.IndexOf('=');
            if (eq <= 0)
                continue;
            var key = p[..eq].Trim();
            if (!kv.ContainsKey(key))
                kv[key] = p[(eq + 1)..].Trim();
        }
        return kv;
    }

    private static string Cut(string s, int max) => s.Length > max ? s[..max] : s;
}
