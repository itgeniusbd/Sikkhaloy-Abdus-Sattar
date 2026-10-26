namespace Sikkhaloy.SyncApi.Services.Face;

/// <summary>
/// Hosted loop that keeps the proof pictures (App_Data\face-proof) from growing for ever: every few hours it deletes the pictures older than the
/// retention and clears their ImagePath (the punch rows, scores and review decisions stay). Pending reviews keep their picture 3 times longer.
/// Config (all optional): FaceProof:RetentionDays (default 30, 0 = keep for ever), FaceProof:CleanupIntervalHours (default 6, at least 1).
/// Restart safe: every run looks at what is on disk and in the database, nothing is remembered in memory.
/// </summary>
public sealed class FaceProofCleanupWorker : BackgroundService
{
    private readonly FaceAttendanceService _face;
    private readonly IConfiguration _config;
    private readonly ILogger<FaceProofCleanupWorker> _log;

    public FaceProofCleanupWorker(FaceAttendanceService face, IConfiguration config, ILogger<FaceProofCleanupWorker> log)
    {
        _face = face;
        _config = config;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var days = _config.GetValue("FaceProof:RetentionDays", FaceStorage.DefaultRetentionDays);
        if (days <= 0)
        {
            _log.LogInformation("Face proof pictures are kept for ever (FaceProof:RetentionDays = {Days})", days);
            return;
        }
        var interval = TimeSpan.FromHours(Math.Max(1, _config.GetValue("FaceProof:CleanupIntervalHours", 6)));
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var result = await _face.CleanProofsAsync(DateTime.Now, days, stoppingToken);
                    if (result.FilesDeleted + result.RowsCleared + result.OrphanFilesDeleted + result.Failed > 0)
                        _log.LogInformation("Face proof clean-up: {Files} files ({Kb} KB) deleted, {Rows} rows cleared, {Orphans} orphan files, {Failed} failed",
                            result.FilesDeleted, result.BytesFreed / 1024, result.RowsCleared, result.OrphanFilesDeleted, result.Failed);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _log.LogWarning("Face proof clean-up failed: {Type}", ex.GetType().Name);
                }
                await Task.Delay(interval, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }
}