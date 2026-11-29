using System.Globalization;
using System.Text;

namespace Sikkhaloy.SyncApi.Services.DevicePush;

/// <summary>
/// One fingerprint / face template a device uploaded. Tmp is the device's own text (base64) - the same string the desktop attendance software reads with
/// the ZK SDK (GetUserTmpExStr) and stores in Device_Finger_Print_Record.Temp_Data, so it is stored and sent back exactly as it is.
/// </summary>
internal sealed record BioTemplate(int Pin, string Source, int BioType, int No, int Idx, int? Valid, int? Duress, string? MajorVer, string? MinorVer, string? Format, int? Size, string Tmp);

/// <summary>
/// Fingerprint / face backup and restore over ADMS. Firmware differs, so three record types are read and written back as the same type:
///   FINGERTMP  push 2.x fingerprints: "FP PIN=1\tFID=6\tSize=1184\tValid=1\tTMP=..." (cdata OPERLOG / FINGERTMP), 3.x "templatev10 pin=..\tfingerid=..\ttemplate=.."
///   FACE       push 2.x infrared faces: "FACE PIN=1\tFID=0\tSIZE=..\tVALID=1\tTMP=..." (one record per face part, FID 0..11)
///   BIODATA    unified templates (newer firmware): "BIODATA Pin=1\tNo=0\tIndex=0\tValid=1\tDuress=0\tType=1\tMajorVer=10\tMinorVer=0\tFormat=0\tTmp=..."
///              (3.x querydata tablename=biodata: "biodata pin=..\tno=..\tindex=..\ttype=..\tmajorver=..\ttmp=..")
/// BIODATA Type: 1 fingerprint, 2 face, 3 voice, 4 iris, 5 retina, 6 palm print, 7 finger vein, 8 palm, 9 visible-light face.
/// </summary>
internal static class DevicePushBioText
{
    public const string KindBio = "BioRestore";
    public const string KindBioQuery = "BioQuery";
    public const string SrcFinger = "FINGERTMP";
    public const string SrcFace = "FACE";
    public const string SrcBio = "BIODATA";

    /// <summary>Default backup queries (config DevicePush:BioQueryCommands, '|' separated): 2.x fingerprints, BIODATA, 3.x biodata (faces are not backed up: see DevicePushService.Bio).</summary>
    public static readonly string[] DefaultQueries =
        ["DATA QUERY FINGERTMP", "DATA QUERY BIODATA", "DATA QUERY tablename=biodata,fielddesc=*,filter=*"];

    /// <summary>Per-person fallback queries for firmware that answers only one PIN at a time.</summary>
    public static IEnumerable<string> PinQueries(int pin)
    {
        var p = pin.ToString(CultureInfo.InvariantCulture);
        yield return "DATA QUERY FINGERTMP PIN=" + p;
        yield return "DATA QUERY BIODATA Pin=" + p;
    }

    public static bool IsFace(int bioType) => bioType is 2 or 9;

    /// <summary>
    /// The template lines of a device upload (cdata OPERLOG / FINGERTMP / FACE / BIODATA, querydata). <paramref name="tableHint"/> names the record type
    /// for lines that have no leading word (table=BIODATA etc.). Other lines (USER, OPLOG, ATTLOG, photos) are ignored. Templates without PIN or data skipped.
    /// </summary>
    public static List<BioTemplate> Parse(string? body, string? tableHint = null, int max = 20000)
    {
        var list = new List<BioTemplate>();
        if (string.IsNullOrEmpty(body))
            return list;
        foreach (var raw in body.Split('\n'))
        {
            if (list.Count >= max)
                break;
            var line = raw.TrimEnd('\r').Trim();
            if (line.Length == 0)
                continue;
            var word = tableHint ?? "";
            var cut = line.IndexOfAny([' ', '\t']);
            if (cut > 0 && !line.AsSpan(0, cut).Contains('='))
            {
                word = line[..cut];
                line = line[(cut + 1)..].TrimStart();
            }
            var src = word.ToUpperInvariant() switch
            {
                "FP" or "FINGERTMP" or "TEMPLATEV10" or "TEMPLATE" => SrcFinger,
                "FACE" => SrcFace,
                "BIODATA" => SrcBio,
                _ => null
            };
            if (src is null)
                continue;
            var kv = Fields(line);
            if (!Int(kv, "pin", out var pin) || pin <= 0 || pin > 999_999_999)
                continue;
            var tmp = (Get(kv, "tmp") ?? Get(kv, "template") ?? "").Trim();
            if (tmp.Length is < 8 or > 200_000 || !tmp.All(IsBase64Char))
                continue;
            int? Opt(string key) => Int(kv, key, out var v) ? v : null;
            string? Ver(string key) => Clean(Get(kv, key));
            if (src == SrcBio)
            {
                var type = Opt("type") ?? 1;
                list.Add(new BioTemplate(pin, SrcBio, type, Opt("no") ?? 0, Opt("index") ?? 0, Opt("valid"), Opt("duress"), Ver("majorver"), Ver("minorver"), Ver("format"), Opt("size") ?? tmp.Length, tmp));
            }
            else
            {
                var fid = Opt("fid") ?? Opt("fingerid") ?? 0;
                list.Add(new BioTemplate(pin, src, src == SrcFace ? 2 : 1, fid, 0, Opt("valid"), null, null, null, null, Opt("size") ?? tmp.Length, tmp));
            }
        }
        return list;
    }

    private static bool IsBase64Char(char c) => char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=' or '-' or '_';

    private static string? Clean(string? s)
    {
        var t = (s ?? "").Trim();
        return t.Length is 0 or > 10 || !t.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '.') ? null : t;
    }

    private static string? Get(Dictionary<string, string> kv, string key) => kv.TryGetValue(key, out var v) ? v : null;

    private static bool Int(Dictionary<string, string> kv, string key, out int value)
    {
        value = 0;
        return kv.TryGetValue(key, out var s) && int.TryParse(s.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    private static Dictionary<string, string> Fields(string line)
    {
        var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in line.Contains('\t') ? line.Split('\t') : line.Split(' '))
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

    /// <summary>The restore command for one stored template (written back in the record type it came in).</summary>
    public static string UpdateCommand(BioTemplate t)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        switch (t.Source)
        {
            case SrcBio:
                sb.Append("DATA UPDATE BIODATA Pin=").Append(t.Pin.ToString(inv))
                  .Append("\tNo=").Append(t.No.ToString(inv)).Append("\tIndex=").Append(t.Idx.ToString(inv))
                  .Append("\tValid=").Append((t.Valid ?? 1).ToString(inv)).Append("\tDuress=").Append((t.Duress ?? 0).ToString(inv))
                  .Append("\tType=").Append(t.BioType.ToString(inv)).Append("\tMajorVer=").Append(t.MajorVer ?? "0").Append("\tMinorVer=").Append(t.MinorVer ?? "0")
                  .Append("\tFormat=").Append(t.Format ?? "0").Append("\tTmp=").Append(t.Tmp);
                break;
            case SrcFace:
                sb.Append("DATA UPDATE FACE PIN=").Append(t.Pin.ToString(inv)).Append("\tFID=").Append(t.No.ToString(inv))
                  .Append("\tSIZE=").Append((t.Size ?? t.Tmp.Length).ToString(inv)).Append("\tVALID=").Append((t.Valid ?? 1).ToString(inv)).Append("\tTMP=").Append(t.Tmp);
                break;
            default:
                sb.Append("DATA UPDATE FINGERTMP PIN=").Append(t.Pin.ToString(inv)).Append("\tFID=").Append(t.No.ToString(inv))
                  .Append("\tSize=").Append((t.Size ?? t.Tmp.Length).ToString(inv)).Append("\tValid=").Append((t.Valid ?? 1).ToString(inv)).Append("\tTMP=").Append(t.Tmp);
                break;
        }
        return sb.ToString();
    }

    /// <summary>
    /// The fingerprint algorithm of a stored template from its own header: ZKFinger 10 templates carry "SS21" after their first 2 bytes (base64 "THFTUzIx..." =
    /// "LqSS21": the Temp_Data the desktop software stores from GetUserTmpExStr is the same). Null = not known (e.g. a ZKFinger 9 template, which has no signature).
    /// </summary>
    public static string? TemplateVersion(string? tmp)
    {
        if (string.IsNullOrEmpty(tmp) || tmp.Length < 12)
            return null;
        try
        {
            var head = Convert.FromBase64String(tmp[..12]);
            return head.Length >= 6 && head[2] == (byte)'S' && head[3] == (byte)'S' && head[4] == (byte)'2' && head[5] == (byte)'1' ? "10" : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Desktop Flag (ZK SDK GetUserTmpExStr flag: 0 invalid, 1 valid, 3 duress) from an ADMS upload (Valid 1 / 3, BIODATA Duress=1).</summary>
    public static int FlagOf(BioTemplate t) => t.Duress is 1 ? 3 : t.Valid is int v and >= 0 and <= 3 ? v : 1;

    /// <summary>
    /// The fingerprint / face algorithm versions in a device's INFO (getrequest ?INFO=Ver x,users,fps,logs,ip,FPVersion,FaceVersion,...)
    /// or options upload (~ZKFPVersion=10, FPVersion=10, FaceVersion=7, ~FaceVersion=7).
    /// </summary>
    public static (string? Fp, string? Face) Versions(string? info, string? options)
    {
        string? fp = null, face = null;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var parts = info.Split(',');
            if (parts.Length > 5) fp = Clean(parts[5]);
            if (parts.Length > 6) face = Clean(parts[6]);
        }
        if (!string.IsNullOrWhiteSpace(options))
        {
            foreach (var part in options.Split(['\n', '\t', ',', '&']))
            {
                var eq = part.IndexOf('=');
                if (eq <= 0)
                    continue;
                var key = part[..eq].Trim().TrimStart('~');
                var val = Clean(part[(eq + 1)..]);
                if (val is null) continue;
                if (key.Equals("ZKFPVersion", StringComparison.OrdinalIgnoreCase) || key.Equals("FPVersion", StringComparison.OrdinalIgnoreCase)) fp = val;
                else if (key.Equals("FaceVersion", StringComparison.OrdinalIgnoreCase) || key.Equals("ZKFaceVersion", StringComparison.OrdinalIgnoreCase)) face = val;
            }
        }
        return (fp is "0" ? null : fp, face is "0" ? null : face);
    }

    /// <summary>
    /// A fingerprint goes to a device only when the algorithm matches: the template's own version (header) against the device's fingerprint version
    /// (ZKFinger 9 and 10 templates do not work on each other). Unknown on either side = sent, and counted as "not checked".
    /// </summary>
    public static bool Compatible(string? templateVersion, string? deviceFpVersion, out bool unknown)
    {
        unknown = string.IsNullOrEmpty(templateVersion) || string.IsNullOrEmpty(deviceFpVersion);
        if (unknown)
            return true;
        return templateVersion!.Split('.')[0] == deviceFpVersion!.Split('.')[0];
    }

    /// <summary>The restore command for one stored fingerprint, in the record type the device uses (FINGERTMP for push 2.x, BIODATA for newer firmware).</summary>
    public static string FingerCommand(int pin, int fingerIndex, int flag, string tmp, string format, string? version)
    {
        var inv = CultureInfo.InvariantCulture;
        return format == SrcBio
            ? UpdateCommand(new BioTemplate(pin, SrcBio, 1, fingerIndex, 0, flag == 0 ? 0 : 1, flag == 3 ? 1 : 0, version ?? "10", "0", "0", tmp.Length, tmp))
            : "DATA UPDATE FINGERTMP PIN=" + pin.ToString(inv) + "\tFID=" + fingerIndex.ToString(inv) + "\tSize=" + tmp.Length.ToString(inv)
              + "\tValid=" + flag.ToString(inv) + "\tTMP=" + tmp;
    }
}
