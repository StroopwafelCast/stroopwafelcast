namespace StroopwafelCast.Core.Playback;

/// <summary>
/// The server's transcode slots, shared by films (<see cref="Remuxer"/>) and live TV channels from a tuner, so
/// together they never run more than <see cref="TranscodeCapability.MaxTranscodes"/> at once.
/// </summary>
public sealed class TranscodeSlots
{
    private static readonly TimeSpan SlotWait = TimeSpan.FromSeconds(2);
    public const string BusyMessage = "Too many videos are being converted right now. Try again in a moment.";

    private readonly Lock _gate = new();
    private int _running;

    public int Running => Volatile.Read(ref _running);

    /// <summary>Takes a slot, waiting a moment for one to free up; disposing the result gives it back (once).</summary>
    public async Task<IDisposable> TakeAsync(int max, CancellationToken ct)
    {
        var waitUntil = DateTime.UtcNow + SlotWait;
        while (true)
        {
            lock (_gate)
            {
                if (_running < max)
                {
                    _running++;
                    return new Slot(this);
                }
            }
            if (DateTime.UtcNow > waitUntil) throw new RemuxException(BusyMessage, busy: true);
            await Task.Delay(100, ct);
        }
    }

    /// <summary>A slot if fewer than <paramref name="max"/> run now, else null: for work that waits its turn (downloads).</summary>
    public IDisposable? TryTake(int max)
    {
        lock (_gate)
        {
            if (_running >= max) return null;
            _running++;
            return new Slot(this);
        }
    }

    private sealed class Slot(TranscodeSlots owner) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) Interlocked.Decrement(ref owner._running);
        }
    }
}
