using System.Text;
using Sikkhaloy.LocalData.Background;

namespace Sikkhaloy.SyncAgent;

/// <summary>
/// Rolling text log: %LOCALAPPDATA%\SIKKHALOY\Hybrid\logs\background-sync.log (1 MB, then moved to
/// background-sync.1.log). Never contains tokens or passwords.
/// </summary>
internal static class AgentLog
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly object Gate = new();

    private static string PathNow => System.IO.Path.Combine(HybridPaths.LogFolder, "background-sync.log");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                var path = PathNow;
                var info = new FileInfo(path);
                if (info.Exists && info.Length > MaxBytes)
                {
                    var old = System.IO.Path.Combine(info.DirectoryName!, "background-sync.1.log");
                    File.Move(path, old, overwrite: true);
                }
                File.AppendAllText(path,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{Environment.ProcessId}] {message}{Environment.NewLine}",
                    new UTF8Encoding(false));
            }
        }
        catch
        {
        }
    }
}
