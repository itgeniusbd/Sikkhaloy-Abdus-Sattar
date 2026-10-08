using Sikkhaloy.LocalData.Background;

namespace Sikkhaloy.App.Services;

/// <summary>
/// Desktop only (registered by Sikkhaloy.Client): background auto-sync settings and status for the header badge /
/// settings panel. Not registered on the web host, so pages ask for it with GetService and hide the UI when null.
/// </summary>
public interface IBackgroundSyncControl
{
    /// <summary>SikkhaloyHybrid.SyncAgent.exe is next to the app.</summary>
    bool AgentInstalled { get; }

    /// <summary>Running from a build folder (bin\): no start-at-logon entry is written, the agent ends with the app.</summary>
    bool IsDevBuild { get; }

    /// <summary>This Windows user's start-at-logon entry exists.</summary>
    bool StartsWithWindows { get; }

    bool IsAgentRunning { get; }

    BackgroundSyncSettings LoadSettings();

    BackgroundSyncStatus? LoadStatus();

    /// <summary>Saves the settings, adds / removes the start-at-logon entry and starts / stops the agent.</summary>
    Task ApplyAsync(BackgroundSyncSettings settings);
}
