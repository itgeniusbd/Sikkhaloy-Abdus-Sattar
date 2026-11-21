using System.Globalization;
using System.Text;

namespace Sikkhaloy.SyncApi.Services.DevicePush;

/// <summary>One person as the device should know them: PIN (= Student.DeviceID / Employee_Info.DeviceID, the number ATTLOG punches are matched by),
/// the name text for the device screen and the card number (both already cleaned for the device).</summary>
internal sealed record DeviceUser(string UserType, int PersonId, int Pin, string Name, string? Card, string SourceName, string? SourceCard, string Code);

/// <summary>What one device's user list needs: updates (new / changed), deletes, deletes held back by the safety limit.</summary>
internal sealed record SyncPlan(List<DeviceUser> Updates, List<int> Deletes, List<int> DropState, int HeldDeletes, HashSet<int> ClearCard);

/// <summary>The last thing the server sent a device for one PIN (Hybrid_DevicePush_UserState).</summary>
internal sealed record SentState(int Pin, string? Name, string? Card, bool Excluded);

/// <summary>One command result line of POST /iclock/devicecmd: "ID=12&amp;Return=0&amp;CMD=DATA".</summary>
internal readonly record struct CommandResult(long Id, int Return, string Cmd);

/// <summary>
/// The server-to-device side of the ZKTeco PUSH / ADMS protocol, as far as user sync needs it. Pure functions, no database.
///   poll answer (GET /iclock/getrequest):  one line per command  "C:&lt;id&gt;:DATA UPDATE USERINFO PIN=1001\tName=Rahim\tCard=1234567"   (\n separated)
///   result      (POST /iclock/devicecmd):  one line per command  "ID=&lt;id&gt;&amp;Return=0&amp;CMD=DATA"
/// Name / Privilege / Password / fingerprints that are not sent stay as they are on the device: the server sends PIN, Name and (when known) Card only,
/// so a device administrator keeps its privilege and enrolled fingerprints / faces are untouched.
/// </summary>
internal static class DevicePushCommandText
{
    public const string KindUpdate = "UserUpdate";
    public const string KindDelete = "UserDelete";

    public const string Pending = "Pending";
    public const string Sent = "Sent";
    public const string Done = "Done";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";

    /// <summary>Most ZKTeco firmware shows at most 24 characters (many models store 24 bytes).</summary>
    public const int NameMax = 24;

    /// <summary>
    /// The device name text: ASCII only (most attendance devices have no Bangla font and some read the text in a legacy code page), accents removed,
    /// tabs / line breaks / control characters dropped, spaces collapsed, at most <see cref="NameMax"/> characters. A name with no Latin letters at all
    /// (a Bangla-only name) becomes <paramref name="fallback"/> (the student / staff ID), so the device never shows an empty or garbled name.
    /// </summary>
    public static string DeviceName(string? name, string? fallback)
    {
        var clean = Ascii(name);
        if (!clean.Any(char.IsAsciiLetter))
            clean = Ascii(fallback);
        if (clean.Length > NameMax)
            clean = clean[..NameMax].TrimEnd();
        return clean;
    }

    private static string Ascii(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var space = false;
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            if (c is >= '!' and <= '~')
            {
                if (space && sb.Length > 0)
                    sb.Append(' ');
                sb.Append(c);
                space = false;
            }
            else if (char.IsWhiteSpace(c) || c == '\0' || char.IsControl(c))
                space = true;
            // any other (non-ASCII) character is dropped; it does not split a word
        }
        return sb.ToString().Trim();
    }

    /// <summary>The card number for the device: the RFID field exactly as stored when it is a plain decimal number (1 to 20 digits). Anything else
    /// (empty, hex, letters) is null: no card is sent, so a card that is already on the device stays.</summary>
    public static string? DeviceCard(string? rfid)
    {
        var s = (rfid ?? "").Trim();
        if (s.Length is 0 or > 20 || !s.All(char.IsAsciiDigit))
            return null;
        return s.TrimStart('0').Length == 0 ? null : s;   // "0" / "000" = no card
    }

    /// <summary>DATA UPDATE USERINFO: adds the user or changes it. <paramref name="clearCard"/> sends "Card=" (empty) to take a card off the device.</summary>
    public static string UserUpdate(int pin, string name, string? card, bool clearCard = false)
    {
        var sb = new StringBuilder("DATA UPDATE USERINFO PIN=").Append(pin.ToString(CultureInfo.InvariantCulture));
        sb.Append("\tName=").Append(name);
        if (card is not null)
            sb.Append("\tCard=").Append(card);
        else if (clearCard)
            sb.Append("\tCard=");
        return sb.ToString();
    }

    public static string UserDelete(int pin) => "DATA DELETE USERINFO PIN=" + pin.ToString(CultureInfo.InvariantCulture);

    /// <summary>The poll answer for the commands handed out now ("OK" when there are none, as before).</summary>
    public static string PollText(IEnumerable<(long Id, string Text)> commands)
    {
        var sb = new StringBuilder();
        foreach (var (id, text) in commands)
            sb.Append("C:").Append(id.ToString(CultureInfo.InvariantCulture)).Append(':').Append(text).Append('\n');
        return sb.Length == 0 ? "OK" : sb.ToString();
    }

    /// <summary>The Name= value inside a command text (for the office list); null when there is none.</summary>
    public static string? NameOf(string commandText)
    {
        foreach (var part in commandText.Split('\t'))
        {
            var p = part.StartsWith("DATA UPDATE USERINFO ", StringComparison.Ordinal) ? part["DATA UPDATE USERINFO ".Length..] : part;
            if (p.StartsWith("Name=", StringComparison.Ordinal))
                return p[5..];
        }
        return null;
    }

    /// <summary>
    /// The body of POST /iclock/devicecmd. One result per line; the fields are '&amp;' separated (ID, Return, CMD in any order, names case-insensitive).
    /// Lines without a numeric ID or Return are skipped. At most <paramref name="max"/> results.
    /// </summary>
    public static List<CommandResult> ParseResults(string? body, int max = 500)
    {
        var list = new List<CommandResult>();
        if (string.IsNullOrWhiteSpace(body))
            return list;
        foreach (var raw in body.Split('\n'))
        {
            var line = raw.Trim('\r', ' ', '\0');
            if (line.Length == 0)
                continue;
            long? id = null;
            int? ret = null;
            var cmd = "";
            foreach (var field in line.Split('&'))
            {
                var eq = field.IndexOf('=');
                if (eq <= 0)
                    continue;
                var key = field[..eq].Trim();
                var value = field[(eq + 1)..].Trim();
                if (key.Equals("ID", StringComparison.OrdinalIgnoreCase) && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0)
                    id = n;
                else if (key.Equals("Return", StringComparison.OrdinalIgnoreCase) && int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var r))
                    ret = r;
                else if (key.Equals("CMD", StringComparison.OrdinalIgnoreCase))
                    cmd = value.Length > 40 ? value[..40] : value;
            }
            if (id is null || ret is null)
                continue;
            list.Add(new CommandResult(id.Value, ret.Value, cmd));
            if (list.Count >= max)
                break;
        }
        return list;
    }

    /// <summary>
    /// What to send one device so it holds exactly <paramref name="desired"/> (the school's active people with a device ID), given what was sent before.
    ///  - a PIN never sent, or whose name / card changed: update (a card that was sent and is now gone is cleared with "Card=")
    ///  - a PIN removed on purpose by the office (Excluded): left alone while the person is active; its state row is dropped once the person is not
    ///  - a PIN that was sent and is no longer active: delete; more than <paramref name="maxDeletes"/> deletes at once (or no active person at all)
    ///    are held back (a new education year before promotion, a wrong query, ...): the office can still remove people by hand.
    /// PINs the server never sent (enrolled by the desktop software) are never deleted automatically.
    /// </summary>
    public static SyncPlan Plan(IReadOnlyCollection<DeviceUser> desired, IReadOnlyCollection<SentState> sent, int maxDeletes)
    {
        var state = sent.GroupBy(s => s.Pin).ToDictionary(g => g.Key, g => g.First());
        var want = desired.GroupBy(d => d.Pin).ToDictionary(g => g.Key, g => g.First());
        var updates = new List<DeviceUser>();
        var clear = new HashSet<int>();
        foreach (var d in want.Values.OrderBy(d => d.Pin))
        {
            if (!state.TryGetValue(d.Pin, out var s))
            {
                updates.Add(d);
                continue;
            }
            if (s.Excluded)
                continue;
            if (!string.Equals(s.Name ?? "", d.Name, StringComparison.Ordinal) || !string.Equals(s.Card ?? "", d.Card ?? "", StringComparison.Ordinal))
            {
                updates.Add(d);
                if (d.Card is null && !string.IsNullOrEmpty(s.Card))
                    clear.Add(d.Pin);
            }
        }
        var gone = state.Values.Where(s => !want.ContainsKey(s.Pin)).OrderBy(s => s.Pin).ToList();
        var drop = gone.Where(s => s.Excluded).Select(s => s.Pin).ToList();
        var deletes = gone.Where(s => !s.Excluded).Select(s => s.Pin).ToList();
        var held = 0;
        if (deletes.Count > 0 && (want.Count == 0 || deletes.Count > Math.Max(0, maxDeletes)))
        {
            held = deletes.Count;
            deletes = [];
        }
        return new SyncPlan(updates, deletes, drop, held, clear);
    }
}
