using System.Collections.Concurrent;
using System.Threading.Channels;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.Radio.Dab;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Radio;

/// <summary>
/// Radio tuner scans, one at a time (its own queue: a radio scan never waits for TV guide grabs). What a scan finds goes to
/// <see cref="RadioFinds"/>, for an admin to pick from. A finished scan goes to the database writer (<see cref="LiveTvQueue"/>)
/// through <see cref="RadioInbox"/>, for the stations the tuner has.
/// </summary>
public sealed class RadioQueue(
    RadioPool pool,
    RadioScanner scanner,
    AntennaMeter meter,
    RadioInbox inbox,
    RadioFinds finds,
    LiveTvQueue writer,
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    ILogger<RadioQueue> logger)
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<Guid, byte> _queued = new();
    private readonly ConcurrentDictionary<Guid, RadioScanProgress> _progress = new();
    private readonly Lock _gate = new();
    private (Guid Id, CancellationTokenSource Stop)? _running;
    private TaskCompletionSource _idle = Done();

    private static TaskCompletionSource Done()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tcs.SetResult();
        return tcs;
    }

    public bool Enqueue(Guid sourceId)
    {
        if (!_queued.TryAdd(sourceId, 0)) return false;
        lock (_gate)
            if (_idle.Task.IsCompleted)
                _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _progress[sourceId] = new RadioScanProgress(0, 0, "Waiting", 0);
        finds.Start(sourceId);
        _channel.Writer.TryWrite(sourceId);
        return true;
    }

    public bool IsScanning(Guid sourceId) => _queued.ContainsKey(sourceId);
    public RadioScanProgress? Progress(Guid sourceId) => _progress.GetValueOrDefault(sourceId);

    /// <summary>Stops a running scan: the stations it found so far can still be picked.</summary>
    public void Stop(Guid sourceId)
    {
        lock (_gate)
            if (_running is { } running && running.Id == sourceId)
                running.Stop.Cancel();
    }

    /// <summary>Removes the source's scan (it's being deleted) and waits until a running one stopped.</summary>
    public async Task CancelAsync(Guid sourceId)
    {
        _queued.TryRemove(sourceId, out _);
        Stop(sourceId);
        for (var i = 0; i < 100 && IsRunning(sourceId); i++) await Task.Delay(100);
        _progress.TryRemove(sourceId, out _);
    }

    /// <summary>Stops the tuner's scan, if one runs, and waits until its list is final.</summary>
    public async Task FinishAsync(Guid sourceId, CancellationToken ct)
    {
        Stop(sourceId);
        for (var i = 0; i < 300 && IsScanning(sourceId); i++) await Task.Delay(100, ct);
    }

    private bool IsRunning(Guid sourceId)
    {
        lock (_gate) return _running?.Id == sourceId;
    }

    public async Task WaitForIdleAsync(TimeSpan? timeout = null)
    {
        Task idle;
        lock (_gate) idle = _idle.Task;
        await idle.WaitAsync(timeout ?? TimeSpan.FromMinutes(5));
    }

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        await foreach (var sourceId in _channel.Reader.ReadAllAsync(stoppingToken))
        {
            if (!_queued.ContainsKey(sourceId)) continue;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            lock (_gate) _running = (sourceId, stop);
            try
            {
                await ScanAsync(sourceId, stop.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Radio scan failed");
            }
            finally
            {
                lock (_gate) _running = null;
                _queued.TryRemove(sourceId, out _);
                _progress.TryRemove(sourceId, out _);
                lock (_gate)
                    if (_queued.IsEmpty)
                        _idle.TrySetResult();
            }
        }
    }

    private async Task ScanAsync(Guid sourceId, CancellationToken ct)
    {
        string deviceKey;
        bool fm, dab;
        HashSet<int> haveLogos;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var source = await db.RadioTunerSources.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sourceId, ct);
            if (source is null) return;
            (deviceKey, fm, dab) = (source.DeviceKey, source.ScanFm, source.ScanDab);
            pool.Known(deviceKey, source.FrequencyCorrectionPpm);
            haveLogos = (await db.RadioStations.AsNoTracking()
                .Where(s => s.RadioTunerSourceId == sourceId && s.LogoImageId != null && s.ServiceId != null)
                .Select(s => s.ServiceId!.Value).ToListAsync(ct)).ToHashSet();
        }
        RadioScanResult result;
        try
        {
            // Someone may still have the antenna step open: the scan goes first.
            using var hold = await meter.HoldAsync(deviceKey);
            await using var tuner = await pool.TakeForScanAsync(deviceKey, ct);
            if (dab && DabSound.Problem is { } problem)
            {
                logger.LogWarning("Radio scan: {Problem}", problem);
                dab = false;
            }
            result = await scanner.ScanAsync(tuner, fm, dab, haveLogos, p => _progress[sourceId] = p, ct,
                (soFar, complete) => finds.Update(sourceId, new RadioFound(FoundStation.Of(soFar), complete, null)));
            if (DabSound.Problem is { } dabProblem && result.Problem is null && !result.Fm.Any()) result = result with { Problem = dabProblem };
        }
        catch (Exception ex) when (ex is StationUnavailableException or RadioTunerBusyException or Sdr.RadioTunerException)
        {
            logger.LogWarning("Radio scan: {Message}", ex.Message);
            result = new RadioScanResult([], [], false, ex.Message);
        }
        if (!_queued.ContainsKey(sourceId)) return; // removed meanwhile
        inbox.Put(sourceId, result with { CorrectionPpm = pool.CorrectionOf(deviceKey) });
        writer.Enqueue(new LiveTvJob(LiveTvJobKind.ApplyRadioScan, sourceId));
        await writer.WaitForIdleAsync(TimeSpan.FromMinutes(1));
    }
}
