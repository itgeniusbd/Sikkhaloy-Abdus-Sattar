using System.Diagnostics;
using Microsoft.Win32;

namespace Sikkhaloy.LocalData.Background;

/// <summary>
/// Start-at-logon entry and start / stop of the background agent (SikkhaloyHybrid.SyncAgent.exe, installed next to
/// SikkhaloyHybrid.exe). Uses the per-user Run key (HKCU\Software\Microsoft\Windows\CurrentVersion\Run), so no admin
/// rights are needed and the agent runs as the same Windows user that owns the local database and the saved login.
/// </summary>
public static class BackgroundAgentStartup
{
    public const string AgentExeName = "SikkhaloyHybrid.SyncAgent.exe";
    public const string AgentProcessName = "SikkhaloyHybrid.SyncAgent";
    public const string RunValueName = "SikkhaloyHybridSync";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>The agent next to the running app / agent (null when it is not installed there, e.g. a dev build).</summary>
    public static string? FindAgentExe(string? folder = null)
    {
        var path = Path.Combine(folder ?? AppContext.BaseDirectory, AgentExeName);
        return File.Exists(path) ? path : null;
    }

    public static string RunCommand(string agentExe) => "\"" + agentExe + "\" --background";

    /// <summary>The command in this user's Run key (null when there is none).</summary>
    public static string? ReadStartupCommand()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(RunValueName) as string;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Adds (enabled) or removes (disabled) the start-at-logon entry for this Windows user.</summary>
    public static bool SetStartup(bool enabled, string? agentExe)
    {
        if (!OperatingSystem.IsWindows())
            return false;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (enabled && !string.IsNullOrWhiteSpace(agentExe))
            {
                var command = RunCommand(agentExe);
                if (!string.Equals(key.GetValue(RunValueName) as string, command, StringComparison.OrdinalIgnoreCase))
                    key.SetValue(RunValueName, command, RegistryValueKind.String);
            }
            else if (key.GetValue(RunValueName) is not null)
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Starts the agent in the background when it is not running yet (true when running afterwards).</summary>
    public static bool StartAgent(string? agentExe, int delaySeconds = 15, int? parentProcessId = null)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(agentExe) || !File.Exists(agentExe))
            return false;
        if (SyncCoordinator.IsAgentRunning())
            return true;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = agentExe,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(agentExe)!
            };
            psi.ArgumentList.Add("--background");
            psi.ArgumentList.Add("--delay");
            psi.ArgumentList.Add(Math.Max(0, delaySeconds).ToString());
            if (parentProcessId is > 0)
            {
                psi.ArgumentList.Add("--parent");
                psi.ArgumentList.Add(parentProcessId.Value.ToString());
            }
            using var process = Process.Start(psi);
            return process is not null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Asks the agent of this logon session to exit and waits for it (it finishes the write in progress first).
    /// True when no agent is left running in this session.
    /// </summary>
    public static bool StopAgent(TimeSpan wait)
    {
        if (!OperatingSystem.IsWindows())
            return true;
        SyncCoordinator.Signal(SyncCoordinator.ExitEventName);
        var session = Process.GetCurrentProcess().SessionId;
        var until = DateTime.UtcNow + wait;
        while (true)
        {
            var left = Process.GetProcessesByName(AgentProcessName)
                .Where(p => SafeSession(p) == session && p.Id != Environment.ProcessId)
                .ToList();
            var running = left.Count > 0;
            foreach (var process in left)
                process.Dispose();
            if (!running)
                return true;
            if (DateTime.UtcNow >= until)
                return false;
            SyncCoordinator.Signal(SyncCoordinator.ExitEventName);
            Thread.Sleep(250);
        }
    }

    private static int SafeSession(Process process)
    {
        try
        {
            return process.SessionId;
        }
        catch
        {
            return -1;
        }
    }
}
