using Microsoft.Data.SqlClient;

namespace Sikkhaloy.SyncApi.Services.Push;

public sealed partial class PushStore
{
    /// <summary>A read guardian/teacher copy is removed after this many days.</summary>
    private const int ReadKeepDays = 7;
    /// <summary>Unread copies, send logs, and leftover voice files are removed after this many days.</summary>
    private const int HardKeepDays = 30;

    public readonly record struct PushPurgeCounts(int Inbox, int Audio, int Logs);

    /// <summary>
    /// Read voice and text copies go after 7 days. Unread copies and every send log go after 30 days.
    /// Saved button voices (Hybrid_Push_Preset) stay. One-off mp3 bytes are removed once nobody still needs them.
    /// </summary>
    public async Task<PushPurgeCounts> PurgeExpiredAsync(CancellationToken ct)
    {
        if (!await SchemaReadyAsync(ct))
            return default;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            var inboxReady = await InboxReadyAsync(ct);
            var inbox = inboxReady ? await DeleteBatchesAsync(con, $"""
DELETE TOP (2000) FROM dbo.Hybrid_Push_Inbox
WHERE (ReadAt IS NOT NULL AND CreatedAt < DATEADD(day, -{ReadKeepDays}, GETDATE()))
   OR CreatedAt < DATEADD(day, -{HardKeepDays}, GETDATE())
""", 80, ct) : 0;
            var audioSql = inboxReady
                ? $"""
DELETE TOP (40) FROM dbo.Hybrid_Push_Audio
WHERE AudioID IN (
    SELECT TOP (40) a.AudioID
    FROM dbo.Hybrid_Push_Audio AS a
    WHERE a.CreatedAt < DATEADD(day, -{ReadKeepDays}, GETDATE())
      AND NOT EXISTS (
          SELECT 1 FROM dbo.Hybrid_Push_Preset AS p
          WHERE p.SchoolID = a.SchoolID
            AND (CHARINDEX(a.FileName, ISNULL(p.AudioUrl, N'')) > 0
              OR CHARINDEX(a.FileName, ISNULL(p.RingtoneUrl, N'')) > 0))
      AND NOT EXISTS (
          SELECT 1 FROM dbo.Hybrid_Push_Inbox AS i
          WHERE i.SchoolID = a.SchoolID
            AND (CHARINDEX(a.FileName, ISNULL(i.AudioUrl, N'')) > 0
              OR CHARINDEX(a.FileName, ISNULL(i.RingtoneUrl, N'')) > 0))
)
"""
                : $"""
DELETE TOP (40) FROM dbo.Hybrid_Push_Audio
WHERE AudioID IN (
    SELECT TOP (40) a.AudioID
    FROM dbo.Hybrid_Push_Audio AS a
    WHERE a.CreatedAt < DATEADD(day, -{ReadKeepDays}, GETDATE())
      AND NOT EXISTS (
          SELECT 1 FROM dbo.Hybrid_Push_Preset AS p
          WHERE p.SchoolID = a.SchoolID
            AND (CHARINDEX(a.FileName, ISNULL(p.AudioUrl, N'')) > 0
              OR CHARINDEX(a.FileName, ISNULL(p.RingtoneUrl, N'')) > 0))
)
""";
            var audio = await AudioReadyAsync(ct) ? await DeleteBatchesAsync(con, audioSql, 200, ct) : 0;
            var logs = await DeleteBatchesAsync(con, $"""
DELETE TOP (2000) FROM dbo.Hybrid_Push_Log
WHERE CreatedAt < DATEADD(day, -{HardKeepDays}, GETDATE())
""", 80, ct);
            return new PushPurgeCounts(inbox, audio, logs);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Push: retention purge failed.");
            return default;
        }
    }

    private static async Task<int> DeleteBatchesAsync(SqlConnection con, string sql, int rounds, CancellationToken ct)
    {
        var total = 0;
        for (var i = 0; i < rounds; i++)
        {
            await using var cmd = new SqlCommand(sql, con) { CommandTimeout = 180 };
            var n = await cmd.ExecuteNonQueryAsync(ct);
            total += n;
            if (n <= 0)
                break;
        }
        return total;
    }
}
