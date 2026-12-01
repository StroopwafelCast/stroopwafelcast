namespace StroopwafelCast.Core.Activity;

/// <summary>
/// One turn at a time for the background jobs that read the media heavily (seek previews, intros and credits): side by
/// side they keep pulling a disk's head, or a share, away from each other. A turn is one video or one season; waiting
/// jobs get them in the order they asked, so they alternate. What someone is playing doesn't wait for a turn.
/// </summary>
public sealed class MediaWorkGate
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMilliseconds(250);

    private readonly Lock _lock = new();
    private readonly LinkedList<TaskCompletionSource> _waiting = new();
    private bool _taken;

    /// <summary>
    /// Waits for a turn; dispose it to pass it on. Null when <paramref name="giveUp"/> became true while waiting.
    /// <paramref name="waiting"/> is called once when it has to wait.
    /// </summary>
    public async Task<IDisposable?> EnterAsync(Func<bool> giveUp, Action? waiting, CancellationToken ct)
    {
        LinkedListNode<TaskCompletionSource> node;
        lock (_lock)
        {
            if (!_taken)
            {
                _taken = true;
                return new Turn(this);
            }
            node = _waiting.AddLast(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        }
        waiting?.Invoke();
        while (true)
        {
            await Task.WhenAny(node.Value.Task, Task.Delay(CheckEvery, ct));
            if (!ct.IsCancellationRequested && node.Value.Task.IsCompleted) return new Turn(this);
            if (!ct.IsCancellationRequested && !giveUp()) continue;
            bool granted;
            lock (_lock)
            {
                granted = node.Value.Task.IsCompleted;
                if (!granted) _waiting.Remove(node);
            }
            if (granted) Release(); // it came just now: pass it on
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    private void Release()
    {
        lock (_lock)
        {
            if (_waiting.First is { } next)
            {
                _waiting.RemoveFirst();
                next.Value.SetResult(); // stays taken, now theirs
            }
            else _taken = false;
        }
    }

    private sealed class Turn(MediaWorkGate gate) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) gate.Release();
        }
    }
}
