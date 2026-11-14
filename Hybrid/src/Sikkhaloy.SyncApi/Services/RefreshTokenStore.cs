using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sikkhaloy.SyncApi.Services;

/// <summary>
/// Long-lived refresh tokens for Student and Teacher, kept as hashed files under App_Data/auth-refresh.
/// Logout and a password change delete them, so a stolen refresh token cannot be used afterwards.
/// No database table is required.
/// </summary>
public sealed class RefreshTokenStore
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly string _directory;
    private readonly ILogger<RefreshTokenStore> _log;

    public RefreshTokenStore(IWebHostEnvironment env, ILogger<RefreshTokenStore> log)
    {
        _directory = Path.Combine(env.ContentRootPath, "App_Data", "auth-refresh");
        _log = log;
    }

    public async Task<string?> IssueAsync(string userName, string? deviceId, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(userName))
            return null;

        try
        {
            Directory.CreateDirectory(_directory);
            var raw = "rt_" + ToBase64Url(RandomNumberGenerator.GetBytes(32));
            var record = new RefreshRecord
            {
                UserName = userName.Trim(),
                DeviceId = (deviceId ?? "").Trim(),
                ExpiresAt = DateTimeOffset.UtcNow.Add(lifetime),
                CreatedAt = DateTimeOffset.UtcNow
            };
            var path = PathFor(raw);
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(record, Json), cancellationToken);
            return raw;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Could not persist a refresh token for {UserName} under {Directory}", userName, _directory);
            return null;
        }
    }

    public async Task<RefreshRecord?> TryReadAsync(string? raw, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(raw) || !raw.StartsWith("rt_", StringComparison.Ordinal))
            return null;

        var path = PathFor(raw);
        if (!File.Exists(path))
            return null;

        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken);
            var record = JsonSerializer.Deserialize<RefreshRecord>(json, Json);
            if (record is null || string.IsNullOrWhiteSpace(record.UserName))
                return null;
            if (record.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                TryDelete(path);
                return null;
            }
            return record;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not read a refresh token file.");
            return null;
        }
    }

    public void Revoke(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return;
        TryDelete(PathFor(raw));
    }

    public void RevokeUser(string? userName)
    {
        var name = (userName ?? "").Trim();
        if (name.Length == 0 || !Directory.Exists(_directory))
            return;

        foreach (var path in Directory.EnumerateFiles(_directory, "*.json"))
        {
            try
            {
                var record = JsonSerializer.Deserialize<RefreshRecord>(File.ReadAllText(path), Json);
                if (record is not null && string.Equals(record.UserName, name, StringComparison.OrdinalIgnoreCase))
                    TryDelete(path);
            }
            catch
            {
                // leave an unreadable file; a later issue/redeem will not use it
            }
        }
    }

    private string PathFor(string raw) =>
        Path.Combine(_directory, Hash(raw) + ".json");

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
        }
    }

    private static string Hash(string raw)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(raw.Trim()));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string ToBase64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

public sealed class RefreshRecord
{
    public string UserName { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
