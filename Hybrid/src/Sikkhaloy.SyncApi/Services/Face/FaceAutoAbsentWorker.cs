namespace Sikkhaloy.SyncApi.Services.Face;

/// <summary>
/// Hosted loop behind <see cref="FaceAttendanceService.RunAutoAbsentAsync"/>: once a minute it marks the people of every school
/// with face attendance who missed the late-entry time of a schedule as absent. It does not need a kiosk page to be open and it
/// is restart safe (every run looks at what is in the database, nothing is remembered in memory).
/// Config (all optional): FaceAutoAbsent:Enabled (default true), FaceAutoAbsent:IntervalSeconds (60, at least 15),
/// FaceAutoAbsent:GraceSeconds (60, wait after the late time so a punch still in transit is not marked absent).
/// A school can opt out with Hybrid_Face_Setting.AutoAbsent = 0 (Face_AutoAbsent_Migration.sql adds the column, default on).
/// </summary>
public sealed class FaceAutoAbsentWorker : BackgroundService
{
    private readonly FaceAttendanceService _face;
    private readonly IConfiguration _config;
    private readonly ILogger<FaceAutoAbsentWorker> _log;

    public FaceAutoAbsentWorker(FaceAttendanceService face, IConfiguration config, ILogger<FaceAutoAbsentWorker> log)
    {
        _face = face;
        _config = config;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_config.GetValue("FaceAutoAbsent:Enabled", true))
        {
            _log.LogInformation("Face auto-absent is switched off (FaceAutoAbsent:Enabled = false)");
            return;
        }
        var interval = TimeSpan.FromSeconds(Math.Max(15, _config.GetValue("FaceAutoAbsent:IntervalSeconds", 60)));
        var grace = TimeSpan.FromSeconds(Math.Clamp(_config.GetValue("FaceAutoAbsent:GraceSeconds", 60), 0, 900));
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await _face.RunAutoAbsentAsync(DateTime.Now, grace, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _log.LogWarning("Face auto-absent cycle failed: {Type}", ex.GetType().Name);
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
