using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sikkhaloy.LocalData.Background;

/// <summary>
/// Background sync settings for this Windows user (background-sync.json, written by the app, read by the agent).
/// </summary>
public sealed class BackgroundSyncSettings
{
    public const int DefaultIntervalMinutes = 30;
    public static readonly int[] IntervalChoices = [15, 20, 30, 45, 60];

    /// <summary>Run SikkhaloyHybrid.SyncAgent at Windows logon and keep the local data up to date.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Minutes between two background syncs (15 - 120).</summary>
    public int IntervalMinutes { get; set; } = DefaultIntervalMinutes;

    /// <summary>Also sync on a metered connection (mobile hotspot / limited data plan).</summary>
    public bool AllowMetered { get; set; }

    /// <summary>Show the small icon next to the clock (Open / Sync now / Last synced / Exit).</summary>
    public bool ShowTrayIcon { get; set; } = true;

    /// <summary>
    /// The user whose saved login the agent uses: set when someone logs in to the app on this PC, cleared on log out.
    /// While <see cref="ActiveUserRecorded"/> is false (app not yet opened since this feature), the most recent online
    /// login saved on this PC is used.
    /// </summary>
    public string? ActiveUser { get; set; }

    public bool ActiveUserRecorded { get; set; }

    public DateTime? ActiveUserChangedUtc { get; set; }

    [JsonIgnore]
    public TimeSpan Interval => TimeSpan.FromMinutes(ClampInterval(IntervalMinutes));

    public static int ClampInterval(int minutes) => minutes <= 0 ? DefaultIntervalMinutes : Math.Clamp(minutes, 15, 120);

    public BackgroundSyncSettings Clone() => (BackgroundSyncSettings)MemberwiseClone();

    public static BackgroundSyncSettings Load() => BackgroundSyncJson.Read<BackgroundSyncSettings>(HybridPaths.BackgroundSettingsPath) ?? new();

    public void Save()
    {
        IntervalMinutes = ClampInterval(IntervalMinutes);
        BackgroundSyncJson.Write(HybridPaths.BackgroundSettingsPath, this);
    }

    /// <summary>Records who is logged in to the app (null = logged out). Never throws.</summary>
    public static void RecordActiveUser(string? userName)
    {
        try
        {
            var settings = Load();
            var name = string.IsNullOrWhiteSpace(userName) ? null : userName.Trim();
            if (settings.ActiveUserRecorded && string.Equals(settings.ActiveUser, name, StringComparison.OrdinalIgnoreCase))
                return;
            settings.ActiveUser = name;
            settings.ActiveUserRecorded = true;
            settings.ActiveUserChangedUtc = DateTime.UtcNow;
            settings.Save();
        }
        catch
        {
        }
    }
}

/// <summary>What the background agent did last (background-sync-status.json, written by the agent, read by the app).</summary>
public sealed class BackgroundSyncStatus
{
    public const string ResultOk = "ok";
    public const string ResultFailed = "failed";
    public const string ResultOffline = "offline";
    public const string ResultMetered = "metered";
    public const string ResultAppOpen = "appOpen";
    public const string ResultLoggedOut = "loggedOut";
    public const string ResultLoginExpired = "loginExpired";
    public const string ResultNotApplicable = "notApplicable";
    public const string ResultDisabled = "disabled";
    public const string ResultStarting = "starting";

    public string? Result { get; set; }
    public string? Error { get; set; }
    public string? UserName { get; set; }
    public DateTime? LastAttemptUtc { get; set; }
    /// <summary>Last background sync that reached the server and finished without error.</summary>
    public DateTime? LastSuccessUtc { get; set; }
    /// <summary>Last full offline-cache refresh (dues, cash accounts, exams ...) done in the background.</summary>
    public DateTime? LastFullCacheUtc { get; set; }
    /// <summary>When the school's unpaid list (used by the offline fee guard) was last downloaded (UTC).</summary>
    public DateTime? FeeDataUtc { get; set; }
    public DateTime? NextRunUtc { get; set; }
    public DateTime? LastTokenRefreshUtc { get; set; }
    public int PendingCount { get; set; }
    public int ConflictCount { get; set; }
    public int ConsecutiveFailures { get; set; }
    public int AgentProcessId { get; set; }
    public string? AgentVersion { get; set; }
    public DateTime? AgentStartedUtc { get; set; }

    public static BackgroundSyncStatus? Load() => BackgroundSyncJson.Read<BackgroundSyncStatus>(HybridPaths.BackgroundStatusPath);

    public void Save() => BackgroundSyncJson.Write(HybridPaths.BackgroundStatusPath, this);
}

internal static class BackgroundSyncJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static T? Read<T>(string path) where T : class
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (!File.Exists(path))
                    return null;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return JsonSerializer.Deserialize<T>(stream, Options);
            }
            catch (IOException)
            {
                Thread.Sleep(50);
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    /// <summary>Writes to a temp file and swaps it in, so a reader never sees half a file.</summary>
    public static void Write<T>(string path, T value)
    {
        var temp = path + "." + Environment.ProcessId + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(value, Options), new UTF8Encoding(false));
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(temp, path, overwrite: true);
                    return;
                }
                catch (IOException) when (attempt < 5)
                {
                    Thread.Sleep(60);
                }
                catch (UnauthorizedAccessException) when (attempt < 5)
                {
                    Thread.Sleep(60);
                }
            }
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }
}
