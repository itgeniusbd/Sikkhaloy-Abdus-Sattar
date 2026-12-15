using System.Globalization;
using System.Text;

namespace Sikkhaloy.SyncApi.Services.DevicePush;

/// <summary>
/// Command texts for Security PUSH (3.x, access control firmware) devices. Their data commands name the table in lower case and use the
/// table's own field names: "DATA UPDATE user CardNo=..\tPin=..\tPassword=..\tGroup=..\tStartTime=0\tEndTime=0\tName=..\tPrivilege=..",
/// "DATA DELETE user Pin=..", "DATA QUERY tablename=user,fielddesc=*,filter=*". Commands are stored in the attendance form
/// ("DATA UPDATE USERINFO PIN=...") and translated only when they are handed to such a device, so attendance devices get the stored text unchanged.
/// </summary>
internal static class DevicePushSecurityText
{
    public static string Translate(string text)
    {
        var t = text ?? "";
        if (t.StartsWith("DATA UPDATE USERINFO ", StringComparison.Ordinal))
        {
            var f = Fields(t["DATA UPDATE USERINFO ".Length..]);
            if (!f.TryGetValue("PIN", out var pin))
                return t;
            var sb = new StringBuilder("DATA UPDATE user ");
            sb.Append("CardNo=").Append(f.TryGetValue("Card", out var card) ? card : "");
            sb.Append("\tPin=").Append(pin);
            sb.Append("\tPassword=");
            sb.Append("\tGroup=1");
            sb.Append("\tStartTime=0\tEndTime=0");
            sb.Append("\tName=").Append(f.TryGetValue("Name", out var name) ? name : "");
            sb.Append("\tPrivilege=").Append(f.TryGetValue("Pri", out var pri) ? pri : "0");
            return sb.ToString();
        }
        if (t.StartsWith("DATA DELETE USERINFO ", StringComparison.Ordinal))
        {
            var f = Fields(t["DATA DELETE USERINFO ".Length..]);
            return f.TryGetValue("PIN", out var pin) ? "DATA DELETE user Pin=" + pin : t;
        }
        if (t.StartsWith("DATA UPDATE USERAUTHORIZE ", StringComparison.Ordinal))
        {
            var f = Fields(t["DATA UPDATE USERAUTHORIZE ".Length..]);
            // timezone 1 = the built-in 24-hour timezone, door 1 (bit mask 1): the person may open the door at any time
            return f.TryGetValue("PIN", out var pin) ? "DATA UPDATE userauthorize Pin=" + pin + "\tAuthorizeTimezoneId=1\tAuthorizeDoorId=1" : t;
        }
        if (t.StartsWith("DATA DELETE USERAUTHORIZE ", StringComparison.Ordinal))
        {
            var f = Fields(t["DATA DELETE USERAUTHORIZE ".Length..]);
            return f.TryGetValue("PIN", out var pin) ? "DATA DELETE userauthorize Pin=" + pin : t;
        }
        if (t.Trim().Equals("DATA QUERY USERINFO", StringComparison.Ordinal))
            return "DATA QUERY tablename=user,fielddesc=*,filter=*";
        return t;
    }

    private static Dictionary<string, string> Fields(string s)
    {
        var f = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in s.Split('	'))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0)
                continue;
            var key = part[..eq];
            if (!f.ContainsKey(key))
                f[key] = part[(eq + 1)..];
        }
        return f;
    }

    /// <summary>
    /// Access control events (POST /iclock/cdata?table=rtlog), one per line: "time=..\tpin=..\tcardno=..\teventaddr=..\tevent=..\tinoutstatus=..\tverifytype=..".
    /// Turned into ATTLOG lines (PIN, time, in/out, verify) so the normal punch processing applies. Events without a user (pin 0 / empty) are skipped.
    /// </summary>
    public static string RtlogToAttLog(string? body)
    {
        var sb = new StringBuilder();
        if (string.IsNullOrWhiteSpace(body))
            return "";
        foreach (var raw in body.Split('\n'))
        {
            var line = raw.Trim('\r', ' ', '\0');
            if (line.Length == 0)
                continue;
            string? pin = null, time = null, inout = null, verify = null;
            foreach (var part in line.Split('\t'))
            {
                var eq = part.IndexOf('=');
                if (eq <= 0)
                    continue;
                var key = part[..eq].Trim();
                var value = part[(eq + 1)..].Trim();
                if (key.Equals("pin", StringComparison.OrdinalIgnoreCase)) pin = value;
                else if (key.Equals("time", StringComparison.OrdinalIgnoreCase)) time = value;
                else if (key.Equals("inoutstatus", StringComparison.OrdinalIgnoreCase)) inout = value;
                else if (key.Equals("verifytype", StringComparison.OrdinalIgnoreCase)) verify = value;
            }
            if (pin is null || time is null || !int.TryParse(pin, NumberStyles.None, CultureInfo.InvariantCulture, out var p) || p <= 0)
                continue;
            sb.Append(p.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(time).Append('\t').Append(inout ?? "0").Append('\t').Append(verify ?? "").Append('\n');
        }
        return sb.ToString();
    }
}
