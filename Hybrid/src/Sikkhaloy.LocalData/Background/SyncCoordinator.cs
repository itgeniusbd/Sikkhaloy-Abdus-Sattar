namespace Sikkhaloy.LocalData.Background;

/// <summary>
/// Keeps the desktop app and the background agent from syncing / writing the local database at the same time.
/// <list type="bullet">
/// <item>sync.lock (in the user's data folder) is held with FileShare.None by whoever syncs: the app for as long as it
/// is open, the agent only during one background pass. Windows releases it when the process ends, even on a crash.</item>
/// <item>Named events in the logon session (Local\): the app sets <see cref="YieldEventName"/> while it waits for the
/// lock (the agent stops at the next safe point); <see cref="SyncNowEventName"/> wakes the agent;
/// <see cref="ExitEventName"/> asks it to exit (update / uninstall / turned off).</item>
/// </list>
/// </summary>
public static class SyncCoordinator
{
    public const string AgentMutexName = @"Local\SIKKHALOY.Hybrid.SyncAgent";
    public const string YieldEventName = @"Local\SIKKHALOY.Hybrid.SyncAgent.Yield";
    public const string SyncNowEventName = @"Local\SIKKHALOY.Hybrid.SyncAgent.SyncNow";
    public const string ExitEventName = @"Local\SIKKHALOY.Hybrid.SyncAgent.Exit";

    /// <summary>Takes the sync lock without waiting; null when someone else holds it.</summary>
    public static IDisposable? TryAcquire()
    {
        try
        {
            return new FileStream(HybridPaths.SyncLockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                1, FileOptions.None);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The app: takes the sync lock, asking a running background pass to stop (it finishes the write in progress
    /// first). Null when it is still held after <paramref name="timeout"/> (the app then syncs anyway; SQLite itself
    /// still serialises the writes).
    /// </summary>
    public static async Task<IDisposable?> AcquireForAppAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var until = DateTime.UtcNow + timeout;
        while (true)
        {
            var held = TryAcquire();
            if (held is not null)
                return held;
            Signal(YieldEventName);
            if (DateTime.UtcNow >= until)
                return null;
            await Task.Delay(500, cancellationToken);
        }
    }

    /// <summary>Opens (or creates) one of the named events; null where named events are not supported.</summary>
    public static EventWaitHandle? OpenEvent(string name, EventResetMode mode = EventResetMode.AutoReset)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        try
        {
            return new EventWaitHandle(false, mode, name);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Sets a named event (true when it could be set).</summary>
    public static bool Signal(string name)
    {
        if (!OperatingSystem.IsWindows())
            return false;
        try
        {
            if (!EventWaitHandle.TryOpenExisting(name, out var handle))
                return false;
            using (handle)
                handle.Set();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>True while a background agent runs in this logon session.</summary>
    public static bool IsAgentRunning()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        try
        {
            if (!Mutex.TryOpenExisting(AgentMutexName, out var mutex))
                return false;
            mutex.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }
}
