namespace StroopwafelCast.Core.LiveTv.Hls;

/// <summary>
/// Who fetches a live HLS stream we make (TV tuner channels, radio stations), and when it should end. Players tell
/// themselves apart by their own id (<c>?viewer=</c>). A stream that has served a segment lingers <c>linger</c> after
/// its last request (paused players keep reloading the playlist, but Chrome's throttled background tabs only once a
/// minute); one nobody fetched stops after <c>unusedLinger</c>, and so does one whose last viewer said it left.
/// </summary>
public sealed class HlsViewers(TimeSpan linger, TimeSpan unusedLinger)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (DateTime Fetch, DateTime Segment)> _viewers = new();
    private readonly HashSet<string> _holders = [];
    private DateTime _lastFetch, _lastSegment;
    private DateTime? _allLeftAt;
    private bool _servedSegment;

    public void Started(DateTime now)
    {
        lock (_gate) _lastFetch = _lastSegment = now;
    }

    /// <summary>A request from this viewer: the playlist, or a segment (<paramref name="segment"/>).</summary>
    public void Touch(string viewer, bool segment, DateTime now)
    {
        lock (_gate)
        {
            var lastSegment = _viewers.TryGetValue(viewer, out var seen) ? seen.Segment : now;
            _viewers[viewer] = (now, segment ? now : lastSegment);
            _lastFetch = now;
            _allLeftAt = null;
            if (!segment) return;
            _servedSegment = true;
            _lastSegment = now;
        }
    }

    public void Leave(string viewer, DateTime now)
    {
        lock (_gate)
        {
            _viewers.Remove(viewer);
            if (_viewers.Count == 0) _allLeftAt = now;
        }
    }

    /// <summary>
    /// A recording keeps the stream: while anyone holds it, it's never abandoned or stopped for lack of viewers (it
    /// still stops when its input ends, or for a recording that needs its tuner more).
    /// </summary>
    public void Hold(string holder)
    {
        lock (_gate) _holders.Add(holder);
    }

    /// <summary>The recording is done with the stream: it lingers like one whose viewers all left (unless someone watches).</summary>
    public void Release(string holder, DateTime now)
    {
        lock (_gate)
        {
            if (!_holders.Remove(holder) || _holders.Count > 0) return;
            _lastFetch = now; // viewers still here keep it going as before
            if (_viewers.Count == 0) _allLeftAt = now;
        }
    }

    public bool IsHeld
    {
        get
        {
            lock (_gate) return _holders.Count > 0;
        }
    }

    /// <summary>
    /// Everyone left; or this viewer was the only one and hasn't fetched for a few seconds (a player, even paused,
    /// reloads the playlist every 2 s: it went elsewhere); or nobody fetched for 10 s (a closed tab whose leave got lost).
    /// </summary>
    public bool IsAbandoned(string viewer, DateTime now)
    {
        lock (_gate)
        {
            if (_holders.Count > 0) return false;
            if (_allLeftAt is not null || now - _lastFetch > TimeSpan.FromSeconds(10)) return true;
            return _viewers.Count == 1 && _viewers.TryGetValue(viewer, out var seen) && now - seen.Fetch > TimeSpan.FromSeconds(3);
        }
    }

    /// <summary>
    /// Everyone still here only reloads the playlist (no segment for <paramref name="after"/>): the players are
    /// paused. Their stream keeps its buffer, but may give its tuner to someone who wants to listen now.
    /// </summary>
    public bool IsPaused(DateTime now, TimeSpan after)
    {
        lock (_gate) return _servedSegment && now - _lastSegment >= after;
    }

    /// <summary>How long nobody fetched a segment (zero before the first).</summary>
    public TimeSpan SinceSegment(DateTime now)
    {
        lock (_gate) return _servedSegment ? now - _lastSegment : TimeSpan.Zero;
    }

    public string? ShouldStop(DateTime now, bool started)
    {
        lock (_gate)
        {
            if (_holders.Count > 0) return null;
            if (_allLeftAt is { } left && now - left >= unusedLinger) return "everyone left";
            if (!_servedSegment && started && now - _lastFetch >= unusedLinger) return "nobody watched";
            if (_servedSegment && now - _lastFetch >= linger) return "nobody watched";
            return null;
        }
    }

    /// <summary>Viewers that fetched something within <paramref name="window"/>.</summary>
    public int Count(DateTime now, TimeSpan window)
    {
        lock (_gate) return _viewers.Values.Count(v => now - v.Fetch <= window);
    }
}
