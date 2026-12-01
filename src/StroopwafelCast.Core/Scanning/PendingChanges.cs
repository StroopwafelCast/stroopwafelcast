namespace StroopwafelCast.Core.Scanning;

/// <summary>When a watched library's changes count as settled (see <see cref="PendingChanges"/>).</summary>
public sealed record WatchTiming(TimeSpan Quiet, TimeSpan Settle, TimeSpan MaxWait)
{
    /// <summary>How often <see cref="LibraryWatcher"/> checks: often enough that Settle is measured to a quarter.</summary>
    public TimeSpan Tick => TimeSpan.FromMilliseconds(Math.Clamp(Math.Min(Quiet.TotalMilliseconds, Settle.TotalMilliseconds) / 4, 20, 1000));
}

/// <summary>What a path looked like at one check: a file's size and time, or the totals of the files under a folder.</summary>
public readonly record struct Fingerprint(long Size, long ModifiedTicks, int Files)
{
    /// <summary>Folders are summed over at most this many files (a whole library moved in is complete anyway).</summary>
    public const int MaxFiles = 2000;

    private static readonly EnumerationOptions Recursive = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
    };

    /// <summary>Null when the path is gone (deleted, or renamed away: the new name has its own event) or can't be read.</summary>
    public static Fingerprint? Of(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (file.Exists) return new(file.Length, file.LastWriteTimeUtc.Ticks, 1);
            var dir = new DirectoryInfo(path);
            if (!dir.Exists) return null;
            long size = 0, modified = dir.LastWriteTimeUtc.Ticks;
            var files = 0;
            foreach (var f in dir.EnumerateFiles("*", Recursive))
            {
                size += f.Length;
                modified = Math.Max(modified, f.LastWriteTimeUtc.Ticks);
                if (++files >= MaxFiles) break;
            }
            return new(size, modified, files);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>
/// The changes one watched library has seen since its last scan by the watcher, and whether they've settled: no file
/// event for <see cref="WatchTiming.Quiet"/>, and none of the files and folders that were added or written to changed
/// size or time between checks for <see cref="WatchTiming.Settle"/> (a copy that's still running, also when its writes
/// don't reach us as events). Each check samples every tracked path, so a file that was complete when it arrived (a
/// move) has been stable all along once the quiet time is over. After <see cref="WatchTiming.MaxWait"/> it's ready
/// regardless. Thread-safe: events come in on the watchers' threads, checks on the watcher's loop, and the sampling
/// happens outside the lock.
/// </summary>
public sealed class PendingChanges(DateTime now)
{
    /// <summary>Paths beyond this many are left to the quiet time alone (a whole season is a few dozen).</summary>
    public const int MaxTrackedPaths = 256;

    private sealed class Tracked
    {
        public Fingerprint? Last;
        public DateTime ChangedAt;
        public bool Sampled;
    }

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Tracked> _paths = new(StringComparer.Ordinal);
    private DateTime _lastEventAt = now;
    private int _changing;

    public DateTime FirstAt { get; } = now;

    public DateTime LastEventAt
    {
        get
        {
            lock (_lock) return _lastEventAt;
        }
    }

    /// <summary>Files and folders that weren't stable at the last check (Administration shows "Copying in…").</summary>
    public int Changing
    {
        get
        {
            lock (_lock) return _changing;
        }
    }

    /// <summary>
    /// An event: <paramref name="path"/> was added or written to (null for a deletion or lost events),
    /// <paramref name="oldPath"/> was renamed away.
    /// </summary>
    public void Seen(DateTime at, string? path = null, string? oldPath = null)
    {
        lock (_lock)
        {
            if (at > _lastEventAt) _lastEventAt = at;
            if (oldPath is not null) _paths.Remove(oldPath);
            if (path is not null && _paths.Count < MaxTrackedPaths) _paths.TryAdd(path, new Tracked());
        }
    }

    /// <summary>Samples every tracked path and says whether the library can be scanned now.</summary>
    public bool Check(DateTime now, Func<string, Fingerprint?> fingerprint, WatchTiming timing)
    {
        string[] paths;
        lock (_lock) paths = [.. _paths.Keys];
        var sampled = paths.Select(p => (Path: p, Fingerprint: fingerprint(p))).ToList();

        lock (_lock)
        {
            foreach (var (path, current) in sampled)
            {
                if (!_paths.TryGetValue(path, out var tracked)) continue; // renamed away meanwhile
                if (current is null)
                {
                    _paths.Remove(path);
                    continue;
                }
                if (!tracked.Sampled || tracked.Last != current)
                {
                    tracked.Last = current;
                    tracked.ChangedAt = now;
                    tracked.Sampled = true;
                }
            }
            // A path added after the snapshot hasn't been sampled yet: it isn't stable.
            _changing = _paths.Values.Count(t => !t.Sampled || now - t.ChangedAt < timing.Settle);
            if (now - FirstAt >= timing.MaxWait) return true;
            return now - _lastEventAt >= timing.Quiet && _changing == 0;
        }
    }
}
