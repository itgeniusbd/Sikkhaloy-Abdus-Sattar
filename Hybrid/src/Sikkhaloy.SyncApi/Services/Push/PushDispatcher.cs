using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;

namespace Sikkhaloy.SyncApi.Services.Push;

/// <summary>What the service worker shows (sw.js reads title / body / url / tag / icon / badge).</summary>
public sealed class PushPayload
{
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";
    /// <summary>Hybrid route opened on tap ("/student/notice"); the service worker keeps it on its own origin.</summary>
    public string Url { get; init; } = "/";
    /// <summary>Same tag = a newer notification replaces the older one on the phone.</summary>
    public string? Tag { get; init; }
    public int TtlSeconds { get; init; } = 3 * 24 * 3600;
    public bool Urgent { get; init; }
    public string? Topic { get; init; }

    public string ToJson() => JsonSerializer.Serialize(new
    {
        title = Title,
        body = Body,
        url = string.IsNullOrWhiteSpace(Url) ? "/" : Url,
        tag = Tag,
        icon = "/pwa/icon-192.png",
        badge = "/pwa/badge-72.png",
        ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
    });
}

public sealed record PushJobResult(int Targets, int Sent, int Failed, int Expired, bool Skipped = false)
{
    public static readonly PushJobResult None = new(0, 0, 0, 0, true);
}

public sealed class PushJob
{
    public long LogId { get; init; }
    public string Kind { get; init; } = "";
    public PushAudienceSpec Audience { get; init; } = new();
    public PushPayload Payload { get; init; } = new();
}

/// <summary>
/// Background push queue (requests never wait for the push services). Two workers take jobs from a bounded channel,
/// resolve the audience to devices, send with up to 8 parallel requests, switch off gone devices (404/410) and write
/// the counts to dbo.Hybrid_Push_Log. <see cref="RunAsync"/> is also used directly when the caller needs the outcome
/// (the "skip the SMS when the push arrived" rule).
/// </summary>
public sealed class PushDispatcher : BackgroundService
{
    private const int Workers = 2;
    private const int ParallelSends = 8;

    private readonly Channel<PushJob> _queue = Channel.CreateBounded<PushJob>(new BoundedChannelOptions(5000)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = false,
        SingleWriter = false
    });

    private readonly PushStore _store;
    private readonly WebPushSender _sender;
    private readonly ILogger<PushDispatcher> _log;
    private readonly ConcurrentDictionary<long, byte> _running = new();

    public PushDispatcher(PushStore store, WebPushSender sender, ILogger<PushDispatcher> log)
    {
        _store = store;
        _sender = sender;
        _log = log;
    }

    public bool Enqueue(PushJob job)
    {
        if (_queue.Writer.TryWrite(job))
            return true;
        _log.LogWarning("Push queue full: job {Kind} for school {SchoolID} dropped.", job.Kind, job.Audience.SchoolID);
        return false;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Enumerable.Range(0, Workers).Select(_ => WorkerAsync(stoppingToken)));

    private async Task WorkerAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var job in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await RunAsync(job, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Push job {Kind} (log {LogId}) failed.", job.Kind, job.LogId);
                    await _store.UpdateLogAsync(job.LogId, 0, 0, 0, 0, "error", true, CancellationToken.None);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Sends one job now and returns the counts (one device = one endpoint, whatever users share it).</summary>
    public async Task<PushJobResult> RunAsync(PushJob job, CancellationToken ct)
    {
        if (!_sender.IsConfigured)
        {
            await _store.UpdateLogAsync(job.LogId, 0, 0, 0, 0, "skipped", true, CancellationToken.None);
            return PushJobResult.None;
        }
        if (job.LogId > 0 && !_running.TryAdd(job.LogId, 0))
            return PushJobResult.None;
        try
        {
            var rows = await _store.LoadTargetsAsync(job.Audience, ct);
            var devices = rows
                .GroupBy(t => t.Endpoint.Trim(), StringComparer.Ordinal)
                .Select(g => (Target: g.First(), Ids: g.Select(x => x.Id).Distinct().ToList()))
                .ToList();
            if (devices.Count == 0)
            {
                await _store.UpdateLogAsync(job.LogId, 0, 0, 0, 0, "done", true, CancellationToken.None);
                return new PushJobResult(0, 0, 0, 0);
            }
            await _store.UpdateLogAsync(job.LogId, devices.Count, 0, 0, 0, "sending", false, CancellationToken.None);

            var json = job.Payload.ToJson();
            var sentIds = new ConcurrentBag<long>();
            var gone = new ConcurrentBag<string>();
            var failed = new ConcurrentBag<(long, string)>();
            var sentDevices = 0;
            await Parallel.ForEachAsync(devices, new ParallelOptions { MaxDegreeOfParallelism = ParallelSends, CancellationToken = ct },
                async (device, token) =>
                {
                    var outcome = await _sender.SendAsync(device.Target, json, job.Payload.TtlSeconds, job.Payload.Urgent,
                        job.Payload.Topic, token);
                    switch (outcome.Status)
                    {
                        case PushSendStatus.Sent:
                            Interlocked.Increment(ref sentDevices);
                            foreach (var id in device.Ids)
                                sentIds.Add(id);
                            break;
                        case PushSendStatus.Gone:
                            gone.Add(device.Target.Endpoint);
                            break;
                        default:
                            foreach (var id in device.Ids)
                                failed.Add((id, outcome.Error ?? outcome.Status.ToString()));
                            break;
                    }
                });

            var goneDevices = gone.Count;
            var failedDevices = devices.Count - sentDevices - goneDevices;
            await _store.SaveOutcomesAsync(sentIds.ToList(), gone.ToList(), failed.ToList(), CancellationToken.None);
            await _store.UpdateLogAsync(job.LogId, devices.Count, sentDevices, failedDevices, goneDevices, "done", true,
                CancellationToken.None);
            if (failedDevices > 0)
                _log.LogInformation("Push {Kind} school {SchoolID}: {Sent}/{Total} sent, {Failed} failed, {Gone} gone.",
                    job.Kind, job.Audience.SchoolID, sentDevices, devices.Count, failedDevices, goneDevices);
            return new PushJobResult(devices.Count, sentDevices, failedDevices, goneDevices);
        }
        finally
        {
            if (job.LogId > 0)
                _running.TryRemove(job.LogId, out _);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _queue.Writer.TryComplete();
        await base.StopAsync(cancellationToken);
    }
}
