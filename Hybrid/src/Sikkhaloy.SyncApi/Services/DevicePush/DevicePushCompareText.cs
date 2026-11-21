using System.Globalization;
using System.Text;

namespace Sikkhaloy.SyncApi.Services.DevicePush;

/// <summary>One user the device reported (only what the comparison needs: no fingerprint, face, photo or password).</summary>
internal sealed record DeviceListUser(int Pin, string? Name, string? Card, int? Pri);

/// <summary>
/// The device's own user list for "Compare with device": the query commands, reading the device's answer, and the matching rules.
/// The device answers in one of two ways, depending on its firmware:
///   push 2.x: POST /iclock/cdata?table=OPERLOG (or USERINFO) with lines "USER PIN=1\tName=..\tPri=0\tPasswd=..\tCard=..\tGrp=1\tTZ=.."
///   push 3.x: POST /iclock/querydata?type=tabledata&amp;tablename=user with lines "user uid=1\tcardno=..\tpin=1\tpassword=..\tname=..\tprivilege=0"
/// so both commands are queued (a firmware that does not know one answers it with an error code; the other one brings the list).
/// </summary>
internal static class DevicePushCompareText
{
    public const string KindQuery = "UserQuery";

    /// <summary>Default user-list queries (config DevicePush:UserQueryCommands, '|' separated): push 2.x, then push 3.x.</summary>
    public static readonly string[] DefaultQueries = ["DATA QUERY USERINFO", "DATA QUERY tablename=user,fielddesc=*,filter=*"];

    private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
    {
        "OPLOG", "FP", "FACE", "BIOPHOTO", "BIODATA", "USERPIC", "ATTPHOTO", "FVEIN", "PALM", "TEMPLATEV10", "WORKCODE", "SMS", "USER_SMS", "IDCARD", "ERRORLOG"
    };

    /// <summary>
    /// The user lines of a device upload. A line with a leading word ("USER", "user") is a user only when that word is USER; other records
    /// (operation log, fingerprint / face templates, photos ...) are dropped without being kept. Lines without a numeric PIN (1..999999999) are skipped.
    /// Fields are tab separated (a space-only line is read by key=value words); keys are case-insensitive: PIN / pin, Name / name, Card / cardno, Pri / privilege.
    /// </summary>
    public static List<DeviceListUser> ParseUsers(string? body, int max = 20000)
    {
        var list = new List<DeviceListUser>();
        if (string.IsNullOrEmpty(body))
            return list;
        foreach (var raw in body.Split('\n'))
        {
            if (list.Count >= max)
                break;
            var line = raw.TrimEnd('\r').Trim();
            if (line.Length == 0)
                continue;
            var cut = line.IndexOfAny([' ', '\t']);
            if (cut > 0 && !line.AsSpan(0, cut).Contains('='))
            {
                var word = line[..cut];
                if (!word.Equals("USER", StringComparison.OrdinalIgnoreCase))
                    continue;                                   // OPLOG / FP / FACE / BIOPHOTO ...: not kept
                line = line[(cut + 1)..].TrimStart();
            }
            else if (cut < 0 && !line.Contains('='))
                continue;
            var kv = Fields(line);
            if (!kv.TryGetValue("pin", out var pinText) || !int.TryParse(pinText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var pin) || pin <= 0 || pin > 999_999_999)
                continue;
            kv.TryGetValue("name", out var name);
            string? card = null;
            if (kv.TryGetValue("card", out var c1)) card = c1;
            else if (kv.TryGetValue("cardno", out var c2)) card = c2;
            int? pri = null;
            if ((kv.TryGetValue("pri", out var p1) || kv.TryGetValue("privilege", out p1)) && int.TryParse(p1.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var pv))
                pri = pv;
            list.Add(new DeviceListUser(pin, CleanName(name), CleanCard(card), pri));
        }
        return list;
    }

    private static Dictionary<string, string> Fields(string line)
    {
        var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var parts = line.Contains('\t') ? line.Split('\t') : line.Split(' ');
        foreach (var part in parts)
        {
            var eq = part.IndexOf('=');
            if (eq <= 0)
                continue;
            var key = part[..eq].Trim();
            if (key.Length > 0 && !kv.ContainsKey(key))
                kv[key] = part[(eq + 1)..];
        }
        return kv;
    }

    private static string? CleanName(string? name)
    {
        if (name is null)
            return null;
        var sb = new StringBuilder();
        foreach (var ch in name.Trim())
            if (!char.IsControl(ch))
                sb.Append(ch);
        var s = sb.ToString().Trim();
        return s.Length == 0 ? null : s.Length > 40 ? s[..40] : s;
    }

    /// <summary>A card as the device reported it: digits only, "0" / empty = none.</summary>
    public static string? CleanCard(string? card)
    {
        var s = string.Concat((card ?? "").Where(ch => !char.IsWhiteSpace(ch)));   // "0012 3456" / tabs / non-breaking spaces
        if (s.Length is 0 or > 20 || !s.All(char.IsAsciiDigit) || s.TrimStart('0').Length == 0)
            return null;
        return s;
    }

    /// <summary>Same card: none = none, else equal without spaces and leading zeros (a device may drop them).</summary>
    public static bool SameCard(string? online, string? device) => string.Equals(CardKey(online), CardKey(device), StringComparison.Ordinal);

    /// <summary>The comparable form of a card number: digits only, no leading zeros; null = no (usable) card.</summary>
    public static string? CardKey(string? card) => CleanCard(card)?.TrimStart('0');

    /// <summary>
    /// How the cards of one person differ: noOnline = only the device has a card (sending Sikkhaloy's data would take it off the device),
    /// noDevice = only Sikkhaloy has one, diff = both have different cards, null = the same.
    /// </summary>
    public static string? CardCase(string? online, string? device)
    {
        var a = CardKey(online);
        var b = CardKey(device);
        if (string.Equals(a, b, StringComparison.Ordinal)) return null;
        return a is null ? "noOnline" : b is null ? "noDevice" : "diff";
    }

    /// <summary>Same name: equal ignoring case and repeated spaces, or the device kept only the start of it (models that store fewer characters).</summary>
    public static bool SameName(string? online, string? device)
    {
        var a = Squash(online);
        var b = Squash(device);
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase))
            return true;
        return b.Length >= 8 && a.StartsWith(b, StringComparison.OrdinalIgnoreCase);
    }

    private static string Squash(string? s) => string.Join(' ', (s ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>Name= and Card= of one of our own DATA UPDATE USERINFO texts (to keep the device list current after a Done command).</summary>
    public static (string? Name, string? Card, bool HasCard) ParseUpdate(string commandText)
    {
        const string head = "DATA UPDATE USERINFO ";
        var line = commandText.StartsWith(head, StringComparison.Ordinal) ? commandText[head.Length..] : commandText;
        var kv = Fields(line);
        kv.TryGetValue("Name", out var name);
        var hasCard = kv.TryGetValue("Card", out var card);
        return (name, CleanCard(card), hasCard);
    }
}
