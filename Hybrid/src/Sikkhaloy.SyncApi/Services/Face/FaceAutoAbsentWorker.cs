namespace Sikkhaloy.SyncApi.Services.Face;

/// <summary>
/// Hosted loop behind <see cref="FaceAttendanceService.RunAutoAbsentAsync"/>: once a minute it marks the people of every school
/// with face attendance who missed the late-entry time of a schedule as absent. It does not need a kiosk page to be open and it
/// is restart safe (every run looks at what is in the database, nothing is remembered in memory).
/// Config (all optional): FaceAutoAbsent:Enabled (default true), FaceAutoAbsent:IntervalSeconds (60, at least 15),
/// FaceAutoAbsent:GraceSeconds (60, wait after the late time so a punch still in transit is not marked absent).
/// Per school (Hybrid_Face_Setting.AutoAbsent, Face_AutoAbsent_Migration.sql adds the nullable column): 0 = always off, 1 = always on, NULL or no column = AUTO:
/// on for a tablet-only school, off while the school has desktop / hardware device activity (checked every 30 minutes). FaceAutoAbsent:DefaultForFaceSchools
/// (default true) is the AUTO switch: false = AUTO means off (only AutoAbsent = 1 schools run). A forced-on school that also runs desktop devices waits
/// FaceAutoAbsent:MixedGraceSeconds (600) instead of the normal grace, because the desktop software creates the same absent rows and uploads late punches with a delay.
/// FaceAutoAbsent:DesktopLookbackDays (7) is how far back desktop activity is looked for.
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
        var policy = new AutoAbsentPolicy(
            _config.GetValue("FaceAutoAbsent:DefaultForFaceSchools", true),
            TimeSpan.FromSeconds(Math.Clamp(_config.GetValue("FaceAutoAbsent:MixedGraceSeconds", 600), 0, 1800)),
            Math.Clamp(_config.GetValue("FaceAutoAbsent:DesktopLookbackDays", 7), 1, 60));
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await _face.RunAutoAbsentAsync(DateTime.Now, grace, stoppingToken, policy);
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
