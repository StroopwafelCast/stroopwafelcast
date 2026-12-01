using System.Globalization;

namespace StroopwafelCast.Core.Recordings;

/// <summary>A finished segment of a live conversion, and the wall-clock time it covers.</summary>
public sealed record FollowedSegment(string Path, DateTime StartUtc, double Seconds)
{
    public DateTime EndUtc => StartUtc.AddSeconds(Seconds);
}

/// <summary>
/// Follows a live conversion's HLS (<c>index.m3u8</c> and its segments, <see cref="LiveTv.Hls.LiveConversion"/>) from
/// a wall-clock time to another, by <c>#EXT-X-PROGRAM-DATE-TIME</c>: segment names change with every conversion (a
/// new prefix after the stream had to start again), dates don't. So a recording can start in the past (up to the
/// conversion's 30-minute window, when someone was already watching) and carries on across restarts. A segment that
/// exists is complete (ffmpeg writes under a temporary name and renames). Gaps (a restart, a lost signal, segments
/// already gone) are counted.
/// </summary>
public sealed class HlsSegmentFollower(DateTime fromUtc, DateTime untilUtc) : IRecordingProgress
{
    /// <summary>Time between segments that counts as a gap (segments are 2 s; their dates drift a little).</summary>
    private static readonly TimeSpan GapTolerance = TimeSpan.FromSeconds(1.5);

    private readonly HashSet<string> _taken = new(StringComparer.Ordinal);
    private DateTime _next = fromUtc;
    private DateTime _until = untilUtc;

    /// <summary>Up to where the recording has its segments (wall clock).</summary>
    public DateTime Cursor => _next;

    /// <summary>Time missing between segments taken so far (and before the first, after <c>fromUtc</c>).</summary>
    public TimeSpan Missed { get; private set; }

    /// <summary>The longest single gap.</summary>
    public TimeSpan LongestGap { get; private set; }

    /// <summary>When the first segment taken starts (null before one).</summary>
    public DateTime? FirstUtc { get; private set; }

    /// <summary>The segments are in up to the end.</summary>
    public bool Finished => _next >= _until;

    /// <summary>The guide moved the programme, or someone stopped it early: the end changes.</summary>
    public void SetUntil(DateTime untilUtc) => _until = untilUtc;

    /// <summary>The segments in <paramref name="playlistText"/> (of <paramref name="folder"/>) not taken yet that reach past the cursor and start before the end, in order.</summary>
    public IReadOnlyList<FollowedSegment> Next(string folder, string playlistText)
    {
        var found = new List<FollowedSegment>();
        foreach (var segment in Parse(folder, playlistText))
        {
            if (_taken.Contains(segment.Path)) continue;
            if (segment.EndUtc <= _next + TimeSpan.FromMilliseconds(250)) continue; // before what we have (or before the start)
            if (segment.StartUtc >= _until) break;
            found.Add(segment);
        }
        return found;
    }

    /// <summary>The segment is in the recording: the cursor moves past it, and a gap before it is counted.</summary>
    public void Took(FollowedSegment segment)
    {
        _taken.Add(segment.Path);
        var gap = segment.StartUtc - _next;
        if (gap > GapTolerance)
        {
            Missed += gap;
            if (gap > LongestGap) LongestGap = gap;
        }
        FirstUtc ??= segment.StartUtc;
        if (segment.EndUtc > _next) _next = segment.EndUtc;
    }

    /// <summary>
    /// A segment listed but gone by the time it was read (the window moved on): skipped, and counted when the next one
    /// is taken.
    /// </summary>
    public void Lost(FollowedSegment segment) => _taken.Add(segment.Path);

    /// <summary>The playlist's segments with the wall-clock time each covers (segments before the first date are left out).</summary>
    public static IEnumerable<FollowedSegment> Parse(string folder, string text)
    {
        DateTime? date = null;
        double duration = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("#EXT-X-PROGRAM-DATE-TIME:", StringComparison.Ordinal))
            {
                if (DateTimeOffset.TryParse(line[25..], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) date = at.UtcDateTime;
            }
            else if (line.StartsWith("#EXTINF:", StringComparison.Ordinal))
            {
                var value = line[8..];
                var comma = value.IndexOf(',');
                double.TryParse(comma >= 0 ? value[..comma] : value, NumberStyles.Float, CultureInfo.InvariantCulture, out duration);
            }
            else if (line.Length > 0 && line[0] != '#')
            {
                // Only plain segment names of the folder (what ffmpeg writes); a line cut short by a read mid-write has no date yet.
                if (date is { } start && duration > 0 && line.IndexOfAny(['/', '\\']) < 0 && line.EndsWith(".ts", StringComparison.Ordinal))
                    yield return new FollowedSegment(System.IO.Path.Combine(folder, line), start, duration);
                if (date is not null) date = date.Value.AddSeconds(duration);
                duration = 0;
            }
        }
    }
}

/// <summary>How far a recording got: its first and last moment recorded, and what's missing in between.</summary>
public interface IRecordingProgress
{
    DateTime? FirstUtc { get; }
    DateTime Cursor { get; }
    TimeSpan Missed { get; }
}
