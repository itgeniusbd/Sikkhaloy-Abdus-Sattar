using System.Security.Cryptography;
using System.Text;

namespace Sikkhaloy.SyncApi.Services.Push;

/// <summary>
/// Short-lived, tokenless URL that marks a voice call as heard (same store write as POST api/push/inbox/{id}/read).
/// The school app can POST/GET this from the lock screen, where no login cookie is available.
/// The HMAC key lives in App_Data/push-heard-key.txt and is created on first use — never commit that file.
/// </summary>
public sealed class PushHeardLink
{
    public const string KeyFileName = "push-heard-key.txt";
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    private readonly IConfiguration _config;
    private readonly IWebHostEnvironment _env;
    private readonly object _gate = new();
    private byte[]? _key;

    public PushHeardLink(IConfiguration config, IWebHostEnvironment env)
    {
        _config = config;
        _env = env;
    }

    public string? Create(PushUser user, long logId)
    {
        if (user is null || logId <= 0 || user.SchoolID <= 0)
            return null;
        var exp = DateTimeOffset.UtcNow.Add(Lifetime).ToUnixTimeSeconds();
        var payload = string.Join("|",
            logId.ToString(),
            user.SchoolID.ToString(),
            (user.UserType ?? "").Trim(),
            user.RegistrationID.ToString(),
            user.StudentID.ToString(),
            user.TeacherID.ToString(),
            exp.ToString());
        var pack = ToUrl(Encoding.UTF8.GetBytes(payload));
        var sig = ToUrl(Hmac(Encoding.UTF8.GetBytes(payload)));
        var root = (_config["Firebase:PublicApiBaseUrl"] ?? "").Trim().TrimEnd('/');
        if (root.Length == 0)
            return null;
        return root + "/api/push/call/heard?p=" + pack + "&s=" + sig;
    }

    public bool TryOpen(string? pack, string? sig, out PushUser user, out long logId)
    {
        user = new PushUser(0, "", 0, 0, 0);
        logId = 0;
        if (string.IsNullOrWhiteSpace(pack) || string.IsNullOrWhiteSpace(sig))
            return false;
        byte[] payloadBytes;
        byte[] given;
        try
        {
            payloadBytes = FromUrl(pack);
            given = FromUrl(sig);
        }
        catch
        {
            return false;
        }
        var expect = Hmac(payloadBytes);
        if (!CryptographicOperations.FixedTimeEquals(expect, given))
            return false;
        var text = Encoding.UTF8.GetString(payloadBytes);
        var parts = text.Split('|');
        if (parts.Length != 7)
            return false;
        if (!long.TryParse(parts[0], out logId) || logId <= 0)
            return false;
        if (!int.TryParse(parts[1], out var schoolId) || schoolId <= 0)
            return false;
        if (!int.TryParse(parts[3], out var registrationId)
            || !int.TryParse(parts[4], out var studentId)
            || !int.TryParse(parts[5], out var teacherId)
            || !long.TryParse(parts[6], out var exp))
            return false;
        if (exp < DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            return false;
        user = new PushUser(schoolId, parts[2], registrationId, studentId, teacherId);
        return true;
    }

    private byte[] Hmac(byte[] data)
    {
        var key = LoadKey();
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(data);
    }

    private byte[] LoadKey()
    {
        if (_key is not null)
            return _key;
        lock (_gate)
        {
            if (_key is not null)
                return _key;
            var path = Path.Combine(_env.ContentRootPath, "App_Data", KeyFileName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path))
            {
                var hex = File.ReadAllText(path).Trim();
                if (hex.Length >= 32)
                {
                    _key = Convert.FromHexString(hex.Length % 2 == 0 ? hex : hex + "0");
                    if (_key.Length >= 16)
                        return _key;
                }
            }
            var bytes = RandomNumberGenerator.GetBytes(32);
            File.WriteAllText(path, Convert.ToHexString(bytes));
            _key = bytes;
            return _key;
        }
    }

    private static string ToUrl(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromUrl(string text)
    {
        var s = text.Trim().Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
        }
        return Convert.FromBase64String(s);
    }
}
