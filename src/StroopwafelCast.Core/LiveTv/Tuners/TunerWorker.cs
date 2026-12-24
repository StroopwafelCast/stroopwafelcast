using System.Collections.Concurrent;
using System.Threading.Channels;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv.Tuners.Si;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.LiveTv.Tuners;

public enum TunerJobKind
{
    Scan,
    Grab,
}

public sealed record TunerJob(TunerJobKind Kind, Guid SourceId);

/// <summary>Tuner jobs (scans, guide grabs), one at a time, each queued at most once; progress of a running scan.</summary>
public sealed class TunerQueue(TunerFinds finds, ILogger<TunerQueue> logger)
{
    private readonly Channel<TunerJob> _channel = Channel.CreateUnbounded<TunerJob>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Lock _lock = new();
    private readonly HashSet<TunerJob> _queued = [];
    private readonly ConcurrentDictionary<Guid, ChannelScanProgress> _progress = new();
    private (TunerJob Job, CancellationTokenSource Cts, TaskCompletionSource Done)? _running;

    public bool Enqueue(TunerJob job)
    {
        lock (_lock)
            if (!_queued.Add(job))
                return false;
        if (job.Kind == TunerJobKind.Scan) finds.Start(job.SourceId);
        _channel.Writer.TryWrite(job);
        return true;
    }

    public bool IsScanning(Guid sourceId)
    {
        lock (_lock)
            return _running?.Job is { Kind: TunerJobKind.Scan } j && j.SourceId == sourceId
                   || _queued.Contains(new TunerJob(TunerJobKind.Scan, sourceId));
    }

    public bool IsGrabbing(Guid sourceId)
    {
        lock (_lock)
            return _running?.Job is { Kind: TunerJobKind.Grab } j && j.SourceId == sourceId
                   || _queued.Contains(new TunerJob(TunerJobKind.Grab, sourceId));
    }

    public ChannelScanProgress? Progress(Guid sourceId) => _progress.GetValueOrDefault(sourceId);

    internal void Report(Guid sourceId, ChannelScanProgress? progress)
    {
        if (progress is null) _progress.TryRemove(sourceId, out _);
        else _progress[sourceId] = progress;
    }

    /// <summary>Drops queued jobs of the source and stops a running one (before it's deleted).</summary>
    public async Task CancelAsync(Guid sourceId)
    {
        TaskCompletionSource? done = null;
        lock (_lock)
        {
            _queued.RemoveWhere(j => j.SourceId == sourceId);
            if (_running is { } r && r.Job.SourceId == sourceId)
            {
                r.Cts.Cancel();
                done = r.Done;
            }
        }
        if (done is not null) await done.Task;
    }

    /// <summary>Stops a running scan of the source: the channels it found so far can still be picked.</summary>
    public void StopScan(Guid sourceId)
    {
        lock (_lock)
        {
            _queued.Remove(new TunerJob(TunerJobKind.Scan, sourceId));
            if (_running is { } r && r.Job.SourceId == sourceId && r.Job.Kind == TunerJobKind.Scan) r.Cts.Cancel();
        }
    }

    public async Task WaitForIdleAsync(TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(60));
        while (true)
        {
            lock (_lock)
                if (_queued.Count == 0 && _running is null)
                    return;
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Tuner jobs did not finish in time.");
            await Task.Delay(25);
        }
    }

    public async Task RunAsync(Func<TunerJob, CancellationToken, Task> run, CancellationToken stoppingToken)
    {
        await foreach (var job in _channel.Reader.ReadAllAsync(stoppingToken))
        {
            CancellationTokenSource cts;
            TaskCompletionSource done;
            lock (_lock)
            {
                if (!_queued.Remove(job)) continue;
                cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _running = (job, cts, done);
            }
            try
            {
                await run(job, cts.Token);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Tuner job {Kind} {Source} failed", job.Kind, job.SourceId);
            }
            finally
            {
                lock (_lock) _running = null;
                cts.Dispose();
                done.TrySetResult();
            }
        }
    }
}

/// <summary>
/// Runs tuner jobs: a scan takes the tuners nobody watches, lists what it finds in <see cref="TunerFinds"/> for an admin to pick
/// from, and hands its result to a <see cref="LiveTvQueue"/> job that updates the channels the tuner has; a guide grab visits each multiplex with channels on a free tuner (giving it up to any viewer) until the
/// EIT carousel only repeats (10 s without a new section, at most 90 s), and hands the events over the same way.
/// </summary>
public sealed class TunerWorker(
    TunerPool pool,
    TunerScanner scanner,
    TunerQueue queue,
    TunerInbox inbox,
    TunerFinds finds,
    LiveTvQueue liveQueue,
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    ILogger<TunerWorker> logger)
{
    public static TimeSpan GrabQuiet { get; set; } = TimeSpan.FromSeconds(10);
    public static TimeSpan GrabMax { get; set; } = TimeSpan.FromSeconds(90);

    public Task RunAsync(TunerJob job, CancellationToken ct) => job.Kind switch
    {
        TunerJobKind.Scan => ScanAsync(job.SourceId, ct),
        _ => GrabAsync(job.SourceId, ct),
    };

    private async Task ScanAsync(Guid sourceId, CancellationToken ct)
    {
        string deviceKey;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var source = await db.TunerSources.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sourceId, ct);
            if (source is null) return;
            deviceKey = source.DeviceKey;
        }
        var device = pool.Device(deviceKey);
        if (device is null)
        {
            await FailAsync(sourceId, "The TV stick isn't connected.", ct);
            return;
        }
        queue.Report(sourceId, new ChannelScanProgress(0, 0, "Getting the tuners ready…", []));
        try
        {
            TunerScanResult result;
            using (var tuners = await pool.TakeForScanAsync(deviceKey, ct))
            {
                logger.LogInformation("Scanning {Device} with {Count} tuners", device.Name, tuners.Tuners.Count);
                try
                {
                    result = await scanner.ScanAsync(tuners.Tuners, device.Systems, p => queue.Report(sourceId, p), ct,
                        muxes => finds.Update(sourceId, new TunerFound(new TunerScanResult(muxes, 0, false), false, null)));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    result = new TunerScanResult([], 0, Cancelled: true);
                }
            }
            if (finds.Look(sourceId, scanning: true) is null) return; // its list was closed
            finds.Update(sourceId, new TunerFound(result, true, result.Muxes.Count > 0 || result.Cancelled ? null : TunerStore.NoChannelsMessage));
            inbox.PutScan(sourceId, result);
            liveQueue.Enqueue(new LiveTvJob(LiveTvJobKind.ApplyTunerScan, sourceId));
            // Wait for the write (the dialog shows "scanning" until the channels are there), then fetch the guide.
            var waitUntil = DateTime.UtcNow.AddMinutes(2);
            while ((inbox.HasScan(sourceId) || liveQueue.IsBusy(sourceId)) && !ct.IsCancellationRequested && DateTime.UtcNow < waitUntil)
                await Task.Delay(100, CancellationToken.None);
            if (!result.Cancelled && result.Muxes.Count > 0) queue.Enqueue(new TunerJob(TunerJobKind.Grab, sourceId));
        }
        catch (TunerBusyException ex)
        {
            await FailAsync(sourceId, ex.Message, CancellationToken.None);
        }
        catch (TunerException ex)
        {
            await FailAsync(sourceId, ex.Message, CancellationToken.None);
        }
        finally
        {
            queue.Report(sourceId, null);
        }
    }

    private async Task FailAsync(Guid sourceId, string message, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.TunerSources.Where(s => s.Id == sourceId).ExecuteUpdateAsync(u => u.SetProperty(s => s.LastError, message), ct);
        finds.Update(sourceId, new TunerFound(new TunerScanResult([], 0, false), true, message));
        logger.LogWarning("Tuner scan: {Message}", message);
    }

    private async Task GrabAsync(Guid sourceId, CancellationToken ct)
    {
        string deviceKey;
        List<TunerMux> muxes;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var source = await db.TunerSources.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sourceId, ct);
            if (source is null) return;
            deviceKey = source.DeviceKey;
            muxes = await db.TunerMuxes.AsNoTracking()
                .Where(m => m.TunerSourceId == sourceId && db.TvChannels.Any(c => c.TunerMuxId == m.Id))
                .OrderBy(m => m.FrequencyHz).ToListAsync(ct);
        }
        if (pool.Device(deviceKey) is null) return;
        var received = 0;
        foreach (var mux in muxes)
        {
            // A multiplex someone watches already feeds the guide (see TunerGuideFeed).
            if (pool.Sessions(deviceKey).Any(s => s.Tuning.Key == mux.Tuning.Key && s.WatchLeases > 0)) continue;
            MuxLease lease;
            try
            {
                lease = await pool.AcquireAsync(deviceKey, mux.Tuning, MuxUse.Guide, ct);
            }
            catch (Exception ex) when (ex is TunerBusyException or NoSignalException or TunerException)
            {
                logger.LogInformation("Guide from the air: skipped {Frequency}: {Message}", mux.Tuning.Label, ex.Message);
                continue;
            }
            using (lease)
            {
                var collector = new EitCollector(mux.Tuning.FrequencyHz);
                using var subscription = lease.Session.Subscribe([SiIds.EitPid], collector.Push);
                var started = DateTime.UtcNow;
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, lease.Ended);
                try
                {
                    while (DateTime.UtcNow - started < GrabMax && !(DateTime.UtcNow - collector.LastNew > GrabQuiet && collector.Sections > 0))
                    {
                        await Task.Delay(250, stop.Token);
                        if (collector.Sections == 0 && DateTime.UtcNow - started > GrabQuiet) break; // no EIT on this multiplex
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    logger.LogInformation("Guide from the air: {Frequency} handed to a viewer", mux.Tuning.Label);
                }
                var events = collector.TakeChanged();
                received += events.Sum(e => e.Events.Count);
                inbox.PutGuide(sourceId, events);
                logger.LogInformation("Guide from the air: {Frequency}: {Events} events for {Services} services in {Seconds:0} s",
                    mux.Tuning.Label, events.Sum(e => e.Events.Count), events.Count, (DateTime.UtcNow - started).TotalSeconds);
            }
        }
        // Always written (also with nothing new), so the guide's last attempt moves on.
        liveQueue.Enqueue(new LiveTvJob(LiveTvJobKind.WriteTunerGuide, sourceId));
    }
}

/// <summary>
/// Feeds the guide while people watch: every multiplex session of a device that belongs to a tuner source has an
/// <see cref="EitCollector"/>, flushed into the inbox (and a write job) every minute.
/// </summary>
public sealed class TunerGuideFeed(TunerInbox inbox, LiveTvQueue liveQueue)
{
    private readonly ConcurrentDictionary<MuxSession, (Guid SourceId, EitCollector Collector, IDisposable Subscription)> _feeds = new();

    /// <summary>Attaches to new sessions and detaches from ended ones; flushes what was collected.</summary>
    public void Update(IReadOnlyDictionary<string, Guid> sourcesByDevice, IEnumerable<MuxSession> sessions)
    {
        foreach (var session in sessions)
        {
            if (session.IsEnded || session.WatchLeases == 0 || _feeds.ContainsKey(session)) continue;
            if (!sourcesByDevice.TryGetValue(session.Device.Key, out var sourceId)) continue;
            var collector = new EitCollector(session.Tuning.FrequencyHz);
            _feeds[session] = (sourceId, collector, session.Subscribe([SiIds.EitPid], collector.Push));
        }
        var flushed = new HashSet<Guid>();
        foreach (var (session, feed) in _feeds)
        {
            var events = feed.Collector.TakeChanged();
            if (events.Count > 0)
            {
                inbox.PutGuide(feed.SourceId, events);
                flushed.Add(feed.SourceId);
            }
            if (session.IsEnded && _feeds.TryRemove(session, out var gone)) gone.Subscription.Dispose();
        }
        foreach (var sourceId in flushed) liveQueue.Enqueue(new LiveTvJob(LiveTvJobKind.WriteTunerGuide, sourceId));
    }
}
