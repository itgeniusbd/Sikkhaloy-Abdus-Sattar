namespace Sikkhaloy.LocalData.Background;

/// <summary>
/// Where the desktop keeps its per-Windows-user data: %LOCALAPPDATA%\SIKKHALOY\Hybrid (database, background sync
/// settings / status / lock, logs). <see cref="DataFolderVariable"/> points everything at another folder (tests only).
/// </summary>
public static class HybridPaths
{
    public const string DataFolderVariable = "SIKKHALOY_HYBRID_DATA_DIR";

    public static string DataFolder
    {
        get
        {
            var overridden = Environment.GetEnvironmentVariable(DataFolderVariable);
            var folder = !string.IsNullOrWhiteSpace(overridden)
                ? overridden.Trim()
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIKKHALOY", "Hybrid");
            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    public static string DatabasePath => Path.Combine(DataFolder, "sikkhaloy.db");
    public static string BackgroundSettingsPath => Path.Combine(DataFolder, "background-sync.json");
    public static string BackgroundStatusPath => Path.Combine(DataFolder, "background-sync-status.json");
    public static string SyncLockPath => Path.Combine(DataFolder, "sync.lock");

    public static string LogFolder
    {
        get
        {
            var folder = Path.Combine(DataFolder, "logs");
            Directory.CreateDirectory(folder);
            return folder;
        }
    }
}
