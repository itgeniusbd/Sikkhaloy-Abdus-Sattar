using System.Security.Cryptography;
using System.Text;
using Sikkhaloy.Shared.Push;

namespace Sikkhaloy.SyncApi.Services.NetCall;

/// <summary>
/// নেট কল settings, section "NetCall" (put the secret only in appsettings.Secrets.json, never in tracked files):
///   NetCall:TurnUrls              "turn:turn.example.com:3478?transport=udp,turn:turn.example.com:3478?transport=tcp" (string or array)
///   NetCall:TurnSecret            coturn static-auth-secret (use-auth-secret / TURN REST API)
///   NetCall:StunUrls              optional; default stun on the TURN host + stun:stun.l.google.com:19302
///   NetCall:CredentialTtlMinutes  default 180 (a TURN login is only valid this long)
///   NetCall:RingSeconds           default 45
///   NetCall:AnswerPageUrl         default https://hybrid.sikkhaloy.com/net-call/answer
///   NetCall:Enabled               default true
/// Without TurnUrls/TurnSecret calls still work on STUN only (same Wi-Fi / simple NAT), but often fail on mobile data.
/// </summary>
public sealed class NetCallOptions
{
    private readonly IConfiguration _config;

    public NetCallOptions(IConfiguration config) => _config = config;

    public bool Enabled => !string.Equals(_config["NetCall:Enabled"], "false", StringComparison.OrdinalIgnoreCase);

    public int RingSeconds => Clamp(_config["NetCall:RingSeconds"], 45, 15, 120);

    public int CredentialTtlMinutes => Clamp(_config["NetCall:CredentialTtlMinutes"], 180, 10, 24 * 60);

    public string AnswerPageUrl
    {
        get
        {
            var url = (_config["NetCall:AnswerPageUrl"] ?? "").Trim();
            return url.Length > 0 ? url : "https://hybrid.sikkhaloy.com/net-call/answer";
        }
    }

    /// <summary>Absolute URL for a SyncApi-relative path (school logo on the guardian's call page).</summary>
    public string PublicUrl(string path)
    {
        if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return path;
        var root = (_config["Firebase:PublicApiBaseUrl"] ?? "").Trim().TrimEnd('/');
        if (root.Length == 0)
            root = "https://hybridapi.sikkhaloy.com";
        return root + "/" + path.TrimStart('/');
    }

    public List<string> TurnUrls => List("NetCall:TurnUrls")
        .Where(u => u.StartsWith("turn:", StringComparison.OrdinalIgnoreCase) || u.StartsWith("turns:", StringComparison.OrdinalIgnoreCase))
        .ToList();

    private string Secret => (_config["NetCall:TurnSecret"] ?? "").Trim();

    public bool TurnConfigured => TurnUrls.Count > 0 && Secret.Length >= 8;

    public List<string> StunUrls
    {
        get
        {
            var list = List("NetCall:StunUrls").Where(u => u.StartsWith("stun:", StringComparison.OrdinalIgnoreCase)).ToList();
            if (list.Count > 0)
                return list;
            foreach (var turn in TurnUrls)
            {
                var host = TurnHost(turn);
                if (host is not null && !list.Contains("stun:" + host))
                    list.Add("stun:" + host);
            }
            list.Add("stun:stun.l.google.com:19302");
            return list;
        }
    }

    /// <summary>
    /// ICE servers for one call. TURN uses coturn's time-limited credentials (use-auth-secret):
    /// username = "expiryUnix:label", password = base64(HMAC-SHA1(static-auth-secret, username)).
    /// </summary>
    public List<NetCallIceServerDto> IceServers(string label)
    {
        var list = new List<NetCallIceServerDto> { new() { Urls = StunUrls } };
        if (!TurnConfigured)
            return list;
        var expiry = DateTimeOffset.UtcNow.AddMinutes(CredentialTtlMinutes).ToUnixTimeSeconds();
        var safe = new string((label ?? "").Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').Take(40).ToArray());
        var username = safe.Length > 0 ? $"{expiry}:{safe}" : expiry.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var hmac = new HMACSHA1(Encoding.UTF8.GetBytes(Secret));
        var password = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(username)));
        list.Add(new NetCallIceServerDto { Urls = TurnUrls, Username = username, Credential = password });
        return list;
    }

    private List<string> List(string key)
    {
        var section = _config.GetSection(key);
        IEnumerable<string?> raw = section.GetChildren().Any()
            ? section.GetChildren().Select(c => c.Value)
            : (section.Value ?? "").Split(new[] { ',', ';', ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        return raw.Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? TurnHost(string url)
    {
        // turn:host:port?transport=udp  /  turns:host:5349?transport=tcp  ->  host:port for plain STUN (TLS port -> 3478)
        var tls = url.StartsWith("turns:", StringComparison.OrdinalIgnoreCase);
        var rest = url[(url.IndexOf(':') + 1)..];
        var q = rest.IndexOf('?');
        if (q >= 0) rest = rest[..q];
        var parts = rest.Split(':');
        var host = parts[0].Trim();
        if (host.Length == 0) return null;
        var port = !tls && parts.Length > 1 && int.TryParse(parts[1], out var p) ? p : 3478;
        return host + ":" + port;
    }

    private static int Clamp(string? value, int fallback, int min, int max) =>
        int.TryParse(value, out var n) ? Math.Clamp(n, min, max) : fallback;
}
