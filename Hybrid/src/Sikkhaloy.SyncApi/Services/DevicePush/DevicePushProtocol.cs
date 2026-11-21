using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Sikkhaloy.SyncApi.Services.DevicePush;

/// <summary>One attendance line a device pushed (ATTLOG): PIN, the device's own clock time, key state, verify type.</summary>
internal readonly record struct PushLine(int Pin, DateTime DeviceTime, int? InOut, int? Verify);

internal sealed record ParsedBatch(List<PushLine> Lines, int Bad, bool TooManyLines);

/// <summary>
/// The ZKTeco PUSH / ADMS ("iclock") text protocol as far as attendance needs it. Pure functions, no database.
/// ATTLOG line (tab separated):  PIN \t Time \t State \t Verify \t WorkCode \t ...   e.g. "1001\t2025-12-10 17:10:56\t0\t1\t0\t0\t0".
/// Unlike V2's PushAPI a line whose time cannot be read is NOT given the server time: it is counted as bad and skipped.
/// </summary>
internal static class DevicePushProtocol
{
    private static readonly string[] TimeFormats =
    [
        "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "yyyy/MM/dd HH:mm:ss", "yyyy-MM-dd H:mm:ss", "yyyy-MM-dd HH:mm"
    ];

    internal static bool TryParseTime(string? text, out DateTime time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        if (!DateTime.TryParseExact(text.Trim(), TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
            return false;
        return time.Year is >= 2000 and <= 2100;
    }

    /// <summary>The serial number a device sends: letters, digits, '-', '_' and '.', 3 to 50 characters.</summary>
    internal static bool IsValidSerial(string? sn)
    {
        if (sn is null || sn.Length is < 3 or > 50)
            return false;
        foreach (var c in sn)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
                return false;
        }
        return true;
    }

    internal static ParsedBatch ParseAttLog(string? body, int maxLines)
    {
        var lines = new List<PushLine>();
        var bad = 0;
        if (string.IsNullOrWhiteSpace(body))
            return new ParsedBatch(lines, 0, false);
        var count = 0;
        foreach (var raw in body.Split('\n'))
        {
            var line = raw.Trim('\r', ' ', '\0');
            if (line.Length == 0)
                continue;
            if (++count > maxLines)
                return new ParsedBatch(lines, bad, true);
            if (TryParseLine(line, out var parsed))
                lines.Add(parsed);
            else
                bad++;
        }
        return new ParsedBatch(lines, bad, false);
    }

    internal static bool TryParseLine(string line, out PushLine parsed)
    {
        parsed = default;
        string pin, time, state = "", verify = "";
        var parts = line.Split('\t');
        if (parts.Length >= 2)
        {
            pin = parts[0].Trim();
            time = parts[1].Trim();
            state = parts.Length > 2 ? parts[2].Trim() : "";
            verify = parts.Length > 3 ? parts[3].Trim() : "";
        }
        else
        {
            // some firmware separates with spaces: "1001 2025-12-10 17:10:56 0 1"
            var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 3)
                return false;
            pin = tokens[0];
            time = tokens[1] + " " + tokens[2];
            state = tokens.Length > 3 ? tokens[3] : "";
            verify = tokens.Length > 4 ? tokens[4] : "";
        }
        if (pin.Length is 0 or > 9 || !pin.All(char.IsAsciiDigit) || !int.TryParse(pin, NumberStyles.None, CultureInfo.InvariantCulture, out var pinNo) || pinNo <= 0)
            return false;
        if (!TryParseTime(time, out var when))
            return false;
        parsed = new PushLine(pinNo, when, SmallInt(state), SmallInt(verify));
        return true;
    }

    private static int? SmallInt(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 0 and <= 255 ? n : null;

    /// <summary>
    /// The handshake answer (GET /iclock/cdata?SN=...). Asks the device for attendance logs only (no operation log, no user / fingerprint data:
    /// those carry personal data this server does not want). ATTLOGStamp tells the device which logs the server already has.
    /// </summary>
    internal static string HandshakeText(string serial, string? attStamp, int timeZoneMinutes = DefaultTimeZoneMinutes, string? timeZoneUnit = null, string? pushVer = null,
        bool enrolments = false)
    {
        var sb = new StringBuilder();
        sb.Append("GET OPTION FROM:").Append(serial).Append('\n');
        sb.Append("ATTLOGStamp=").Append(string.IsNullOrWhiteSpace(attStamp) ? "None" : attStamp).Append('\n');
        sb.Append("OPERLOGStamp=9999\n");
        sb.Append("ErrorDelay=60\n");
        sb.Append("Delay=30\n");
        sb.Append("TransInterval=1\n");
        // enrolments (the device's AutoBackupBio switch): the device also uploads new / changed users and fingerprints (OPERLOG), so the server
        // backup stays current. Without it only punches are sent, as before.
        sb.Append(enrolments ? "TransFlag=TransData AttLog\tOpLog\tEnrollUser\tChgUser\tEnrollFP\tChgFP\n" : "TransFlag=TransData AttLog\n");
        // The device sets its clock from the HTTP Date header (GMT) PLUS this zone. Without the line some firmware (iclock9000-G, pushver 2.4.1,
        // no time zone menu) falls back to its factory zone (+8) and the clock jumps ahead.
        sb.Append("TimeZone=").Append(TimeZoneValue(timeZoneMinutes, timeZoneUnit, pushVer)).Append('\n');
        sb.Append("Realtime=1\n");
        sb.Append("Encrypt=None\n");
        return sb.ToString();
    }

    internal const int DefaultTimeZoneMinutes = 360;   // Bangladesh, UTC+6

    /// <summary>
    /// The TimeZone option text. ZKTeco Push protocol 2.4.1 (doc v3.7, "Initialization Information Exchange"): an integer; -12 &lt; value &lt; 12 is a whole
    /// zone in HOURS (TimeZone=4 is East 4), value &gt; 60 or &lt; -60 is in MINUTES (TimeZone=330 is East 5:30). A whole-hour zone is therefore valid as
    /// hours for every firmware ("6"), and that is what "auto" sends. Only a zone that is not a whole hour (e.g. Nepal 345) needs minutes, and only
    /// firmware that speaks push protocol 2.4.0 or newer (pushver in the handshake request) is given minutes; older or unknown firmware gets the nearest
    /// whole hour. <paramref name="unit"/>: "hours" always sends hours, "minutes" sends minutes when the value is outside the hour range (|minutes| &gt; 60).
    /// </summary>
    internal static string TimeZoneValue(int minutes, string? unit, string? pushVer)
    {
        minutes = Math.Clamp(minutes, -720, 840);
        var whole = minutes % 60 == 0;
        var mode = (unit ?? "").Trim().ToLowerInvariant();
        var asMinutes = mode switch
        {
            "hours" => false,
            "minutes" => Math.Abs(minutes) > 60,
            _ => !whole && PushVersionAtLeast(pushVer, new Version(2, 4, 0))
        };
        if (asMinutes)
            return minutes.ToString(CultureInfo.InvariantCulture);
        var hours = (int)Math.Round(minutes / 60.0, MidpointRounding.AwayFromZero);
        return hours.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>pushver from the handshake request ("2.4.1"); anything that is not digits and dots counts as unknown.</summary>
    internal static bool PushVersionAtLeast(string? pushVer, Version minimum)
    {
        var s = (pushVer ?? "").Trim();
        return s.Length is > 0 and <= 20 && s.All(c => char.IsAsciiDigit(c) || c == '.') && Version.TryParse(s, out var v) && v >= minimum;
    }

    /// <summary>A device Stamp value kept as is when it is a plain number (not text from the network).</summary>
    internal static string? CleanStamp(string? stamp)
    {
        var s = (stamp ?? "").Trim();
        return s.Length is > 0 and <= 40 && s.All(char.IsAsciiDigit) ? s : null;
    }

    internal static byte[] HashToken(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    internal static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Short device code alphabet: digits 2-9 and letters without I, L, O (31 symbols; no 0 / 1 / O / I / l to mix up on a keypad). Case does not matter.</summary>
    internal const string ShortAlphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";

    internal const int ShortLength = 10;

    /// <summary>A short code for typing on a device keypad: 10 symbols from <see cref="ShortAlphabet"/> by the CSPRNG (31^10 = about 50 bits), no modulo bias.</summary>
    internal static string NewShortCode()
    {
        var chars = new char[ShortLength];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = ShortAlphabet[RandomNumberGenerator.GetInt32(ShortAlphabet.Length)];
        return new string(chars);
    }

    /// <summary>What the device sent as upper-case short code, or null when it cannot be one (wrong length / symbol). Letters of any case are accepted.</summary>
    internal static string? NormalizeShortCode(string? presented)
    {
        var code = presented?.Trim().ToUpperInvariant();
        if (code is null || code.Length != ShortLength)
            return null;
        foreach (var c in code)
            if (!ShortAlphabet.Contains(c))
                return null;
        return code;
    }

    /// <summary>SHA-256 of the code salted with the device serial number (the same code on two devices gives two hashes). Only this is stored.</summary>
    internal static byte[] HashShortCode(string serial, string code) =>
        SHA256.HashData(Encoding.UTF8.GetBytes("dpshort|" + serial.ToUpperInvariant() + "|" + code));

    internal static bool ShortCodeMatches(byte[]? stored, string serial, string? presented)
    {
        var code = NormalizeShortCode(presented);
        if (stored is null || stored.Length != 32 || code is null)
            return false;
        return CryptographicOperations.FixedTimeEquals(stored, HashShortCode(serial, code));
    }

    internal static bool TokenMatches(byte[]? stored, string? presented)
    {
        if (stored is null || stored.Length != 32 || string.IsNullOrEmpty(presented) || presented.Length is < 20 or > 100)
            return false;
        return CryptographicOperations.FixedTimeEquals(stored, HashToken(presented));
    }

    /// <summary>Empty list = any address. Entries are exact IPv4 / IPv6 addresses, comma or space separated.</summary>
    internal static bool IpAllowed(string? allowed, IPAddress? remote)
    {
        if (string.IsNullOrWhiteSpace(allowed))
            return true;
        if (remote is null)
            return false;
        if (remote.IsIPv4MappedToIPv6)
            remote = remote.MapToIPv4();
        foreach (var item in allowed.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (IPAddress.TryParse(item, out var ip) && ip.Equals(remote))
                return true;
        }
        return false;
    }

    /// <summary>True when every entry of an AllowedIps text is a valid address (checked when the office saves it).</summary>
    internal static bool IpListValid(string? allowed) =>
        string.IsNullOrWhiteSpace(allowed)
        || allowed.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries).All(i => IPAddress.TryParse(i, out _));
}

/// <summary>Fixed window counters per key (in memory, per server instance). Keys are never written to a log.</summary>
internal sealed class DevicePushLimiter
{
    private readonly ConcurrentDictionary<string, (DateTime Start, int Count)> _windows = new();
    private readonly Func<DateTime> _clock;

    internal DevicePushLimiter(Func<DateTime>? clock = null) => _clock = clock ?? (() => DateTime.UtcNow);

    /// <summary>Counts one hit; false when the key has been hit more than <paramref name="limit"/> times in the current minute.</summary>
    internal bool Hit(string key, int limit)
    {
        var now = _clock();
        if (_windows.Count > 20000)
        {
            foreach (var pair in _windows)
            {
                if (now - pair.Value.Start > TimeSpan.FromMinutes(2))
                    _windows.TryRemove(pair.Key, out _);
            }
        }
        var entry = _windows.AddOrUpdate(key, _ => (now, 1),
            (_, old) => now - old.Start >= TimeSpan.FromMinutes(1) ? (now, 1) : (old.Start, old.Count + 1));
        return entry.Count <= limit;
    }

    /// <summary>How many hits the key has in the current minute without counting a new one.</summary>
    internal int Peek(string key)
    {
        if (!_windows.TryGetValue(key, out var entry) || _clock() - entry.Start >= TimeSpan.FromMinutes(1))
            return 0;
        return entry.Count;
    }
}