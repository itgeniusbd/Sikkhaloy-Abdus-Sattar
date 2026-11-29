using System.Security.Cryptography;
using System.Text;

namespace Sikkhaloy.SyncApi.Services.Push;

/// <summary>
/// Short-lived, tokenless URL that marks a voice call as heard (same store write as POST api/push/inbox/{id}/read).
/// The school app can POST/GET this from the lock screen, where no login cookie is available.
/// The HMAC key lives in App_Data/push-heard-key.txt and is created on first use — never commit that file.
/// If the file cannot be written, an in-memory key is used so the voice push itself still goes out.
/// </summary>
public sealed class PushHeardLink
{
    public const string KeyFileName = "push-heard-key.txt";
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    private readonly IConfiguration _config;
    private readonly IWebHostEnvironment _env;
    private readonly ILogger<PushHeardLink> _log;
    private readonly object _gate = new();
    private byte[]? _key;

    public PushHeardLink(IConfiguration config, IWebHostEnvironment env, ILogger<PushHeardLink> log)
    {
        _config = config;
        _env = env;
        _log = log;
    }

    public string? Create(PushUser user, long logId)
    {
        try
        {
            if (user is null || logId <= 0 || user.SchoolID <= 0)
                return null;
            var key = LoadKey();
            if (key is null || key.Length < 16)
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
            var sig = ToUrl(Hmac(key, Encoding.UTF8.GetBytes(payload)));
            var root = (_config["Firebase:PublicApiBaseUrl"] ?? "").Trim().TrimEnd('/');
            if (root.Length == 0)
                return null;
            return root + "/api/push/call/heard?p=" + pack + "&s=" + sig;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Push heard URL could not be built; the voice push will still be sent.");
            return null;
        }
    }

    public bool TryOpen(string? pack, string? sig, out PushUser user, out long logId)
    {
        user = new PushUser(0, "", 0, 0, 0);
        logId = 0;
        if (string.IsNullOrWhiteSpace(pack) || string.IsNullOrWhiteSpace(sig))
            return false;
        try
        {
            var key = LoadKey();
            if (key is null || key.Length < 16)
                return false;
            var payloadBytes = FromUrl(pack);
            var given = FromUrl(sig);
            var expect = Hmac(key, payloadBytes);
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
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Push heard URL could not be opened.");
            return false;
        }
    }

    private static byte[] Hmac(byte[] key, byte[] data)
    {
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(data);
    }

    private byte[]? LoadKey()
    {
        if (_key is not null)
            return _key;
        lock (_gate)
        {
            if (_key is not null)
                return _key;
            try
            {
                var path = Path.Combine(_env.ContentRootPath, "App_Data", KeyFileName);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path))
                {
                    var hex = File.ReadAllText(path).Trim();
                    if (hex.Length >= 32)
                    {
                        var loaded = Convert.FromHexString(hex.Length % 2 == 0 ? hex : hex + "0");
                        if (loaded.Length >= 16)
                        {
                            _key = loaded;
                            return _key;
                        }
                    }
                }
                var bytes = RandomNumberGenerator.GetBytes(32);
                File.WriteAllText(path, Convert.ToHexString(bytes));
                _key = bytes;
                return _key;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex,
                    "App_Data/{File} could not be read or written. Using an in-memory key so voice pushes still send.",
                    KeyFileName);
                _key = RandomNumberGenerator.GetBytes(32);
                return _key;
            }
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
