using System.Collections.Concurrent;

namespace StroopwafelCast.Tests.Support;

/// <summary>A clock tests set and move by hand. Timers don't run on it; see <see cref="InstantTimeProvider"/> for those.</summary>
public sealed class TestClock(DateTime utcNow) : TimeProvider
{
    private DateTimeOffset _now = new(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc));

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;

    public void Set(DateTime utcNow) => _now = new(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc));
}

/// <summary>Timers fire right away (on the thread pool), so Retry-After waits don't slow tests down. Records each wait.</summary>
public sealed class InstantTimeProvider : TimeProvider
{
    public ConcurrentQueue<TimeSpan> Waits { get; } = new();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Waits.Enqueue(dueTime);
        var timer = new InstantTimer();
        ThreadPool.QueueUserWorkItem(_ =>
        {
            if (!timer.Disposed) callback(state);
        });
        return timer;
    }

    private sealed class InstantTimer : ITimer
    {
        public volatile bool Disposed;

        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose() => Disposed = true;

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
