using System.Threading.Channels;

namespace StroopwafelCast.Core.Scanning;

/// <summary>
/// Library scans, one at a time. A library is never queued twice; asking to scan a library that is already running
/// queues it once more (its folders may have changed). The reader is <see cref="RunAsync"/>, driven by a hosted service.
/// </summary>
public sealed class ScanQueue(ScanProgress progress)
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Lock _lock = new();
    private readonly HashSet<Guid> _queued = [];
    private Running? _running;

    private sealed record Running(Guid LibraryId, CancellationTokenSource Cts, TaskCompletionSource Done);

    public Guid? RunningLibraryId
    {
        get
        {
            lock (_lock) return _running?.LibraryId;
        }
    }

    /// <summary>Queues a scan. Returns false when the library is already waiting in the queue.</summary>
    public bool Enqueue(Guid libraryId)
    {
        lock (_lock)
        {
            if (!_queued.Add(libraryId)) return false;
        }
        progress.Queued(libraryId);
        _channel.Writer.TryWrite(libraryId);
        return true;
    }

    /// <summary>Removes a queued scan and cancels a running one, waiting until it has really stopped.</summary>
    public async Task CancelAsync(Guid libraryId)
    {
        Running? running;
        lock (_lock)
        {
            if (_queued.Remove(libraryId) && _running?.LibraryId != libraryId)
                progress.Dequeued(libraryId);
            running = _running?.LibraryId == libraryId ? _running : null;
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
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Scans did not finish in time.");
            await Task.Delay(25);
        }
    }

    /// <summary>Processes the queue until <paramref name="stoppingToken"/> fires.</summary>
    public async Task RunAsync(Func<Guid, CancellationToken, Task> scan, CancellationToken stoppingToken)
    {
        await foreach (var libraryId in _channel.Reader.ReadAllAsync(stoppingToken))
        {
            Running running;
            lock (_lock)
            {
                if (!_queued.Remove(libraryId)) continue; // cancelled while queued
                running = new Running(libraryId, CancellationTokenSource.CreateLinkedTokenSource(stoppingToken), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
                _running = running;
            }
            try
            {
                await scan(libraryId, running.Cts.Token);
            }
            catch (OperationCanceledException)
            {
                // Cancelled by the user, a library edit/delete, or shutdown.
            }
            finally
            {
                progress.Finished(libraryId);
                if (IsQueued(libraryId)) progress.Queued(libraryId); // asked again while it ran
                lock (_lock) _running = null;
                running.Cts.Dispose();
                running.Done.TrySetResult();
            }
        }
    }

    private bool IsQueued(Guid libraryId)
    {
        lock (_lock) return _queued.Contains(libraryId);
    }
}
