using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.LiveTv;

public enum LiveTvJobKind
{
    RefreshPlaylist,
    RefreshGuide,
    Remap,

    /// <summary>Writes a tuner's finished scan (waiting in <see cref="Tuners.TunerInbox"/>): channels, multiplexes, its guide's channels.</summary>
    ApplyTunerScan,

    /// <summary>Writes guide events a tuner received (waiting in <see cref="Tuners.TunerInbox"/>).</summary>
    WriteTunerGuide,

    /// <summary>Writes a radio tuner's finished scan (waiting in <see cref="Radio.RadioInbox"/>): stations and receptions.</summary>
    ApplyRadioScan,

    /// <summary>Writes DAB+ station logos the slideshow brought (waiting in <see cref="Radio.RadioLogos"/>).</summary>
    ApplyRadioLogos,

    /// <summary>Stores what the sticks learned while listening (<see cref="Radio.RadioPool"/>): their frequency correction, and where they were.</summary>
    SaveRadioSticks,

    /// <summary>Recordings follow the guide (<see cref="Recordings.RecordingScheduler"/>): after every guide import, and hourly.</summary>
    PlanRecordings,
}

/// <summary>A refresh of one source, or a remap of every channel to the guides (SourceId null).</summary>
public sealed record LiveTvJob(LiveTvJobKind Kind, Guid? SourceId = null);

/// <summary>
/// Playlist and guide refreshes, one at a time, each queued at most once. Unlike scans, every exception a job throws
/// is caught here and logged: a broken guide must never stop the host.
/// </summary>
public sealed class LiveTvQueue(ILogger<LiveTvQueue> logger)
{
    private readonly Channel<LiveTvJob> _channel = Channel.CreateUnbounded<LiveTvJob>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Lock _lock = new();
    private readonly HashSet<LiveTvJob> _queued = [];
    private Running? _running;

    private sealed record Running(LiveTvJob Job, CancellationTokenSource Cts, TaskCompletionSource Done);

    public bool Enqueue(LiveTvJob job)
    {
        lock (_lock)
        {
            if (!_queued.Add(job)) return false;
        }
        _channel.Writer.TryWrite(job);
        return true;
    }

    /// <summary>Whether this job is waiting or running.</summary>
    public bool IsBusy(LiveTvJob job)
    {
        lock (_lock)
            return _running?.Job == job || _queued.Contains(job);
    }

    /// <summary>Whether this source is waiting or being refreshed.</summary>
    public bool IsBusy(Guid sourceId)
    {
        lock (_lock)
            return _running?.Job.SourceId == sourceId || _queued.Any(j => j.SourceId == sourceId);
    }

    /// <summary>Drops queued jobs for the source and cancels a running one, waiting until it has stopped (before a delete).</summary>
    public async Task CancelAsync(Guid sourceId)
    {
        Running? running;
        lock (_lock)
        {
            _queued.RemoveWhere(j => j.SourceId == sourceId);
            running = _running?.Job.SourceId == sourceId ? _running : null;
        }
        if (running is null) return;
        await running.Cts.CancelAsync();
        await running.Done.Task;
    }

    /// <summary>Waits until nothing is queued or running (tests).</summary>
    public async Task WaitForIdleAsync(TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(60));
        while (true)
        {
            lock (_lock)
            {
                if (_queued.Count == 0 && _running is null) return;
            }
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Live TV refreshes did not finish in time.");
            await Task.Delay(25);
        }
    }

    public async Task RunAsync(Func<LiveTvJob, CancellationToken, Task> run, CancellationToken stoppingToken)
    {
        await foreach (var job in _channel.Reader.ReadAllAsync(stoppingToken))
        {
            Running running;
            lock (_lock)
            {
                if (!_queued.Remove(job)) continue; // cancelled while queued
                running = new Running(job, CancellationTokenSource.CreateLinkedTokenSource(stoppingToken), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
                _running = running;
            }
            try
            {
                await run(job, running.Cts.Token);
            }
            catch (OperationCanceledException) when (running.Cts.IsCancellationRequested)
            {
                // Deleted or shutting down.
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Live TV job {Kind} {Source} failed", job.Kind, job.SourceId);
            }
            finally
            {
                lock (_lock) _running = null;
                running.Cts.Dispose();
                running.Done.TrySetResult();
            }
        }
    }
}
