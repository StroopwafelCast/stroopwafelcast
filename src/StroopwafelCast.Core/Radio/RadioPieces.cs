using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using StroopwafelCast.Core.IO;
using StroopwafelCast.Core.LiveTv.Hls;

namespace StroopwafelCast.Core.Radio;

/// <summary>
/// How much sound a player has when it starts. The rest comes in real time, so that is all it has against a bad network,
/// until a gap gives it more. Normal: 4 s. Small: 1.5 s, for who has a good network and wants the station sooner.
/// </summary>
public enum RadioBuffer
{
    Normal,
    Small,
}

/// <summary>
/// The pieces of a station's stream and its two playlists. ffmpeg writes half-second TS files and says when one is complete
/// (<see cref="Add"/>). Small lists them as they are; Normal lists four together as one segment of 2 s, joined when it is
/// fetched. The playlists exist only in memory: on disk they would be written again for every piece.
/// </summary>
public sealed partial class RadioPieces(string folder, string prefix, TimeSpan window)
{
    public const string SmallPlaylistName = "small.m3u8";
    public const double PieceSeconds = 0.5;
    public const int PiecesPerSegment = 4;
    private const int SkipSeconds = 12; // of the newest a player always gets
    private static readonly TimeSpan Shortest = TimeSpan.FromSeconds(0.1);
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(3);

    /// <summary>Something a playlist lists: <paramref name="Count"/> files from <paramref name="First"/> on.</summary>
    private sealed record Part(int Number, int First, int Count, double Seconds, DateTime StartUtc, bool AfterBreak);

    /// <summary>One playlist's parts, with a few that it doesn't list any more: a player may just be fetching them.</summary>
    private sealed class Listing(RadioBuffer buffer, int listed, int first)
    {
        public const int Extra = 8;
        public readonly List<Part> Parts = [];
        public readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Next;
        public int BreaksGone; // discontinuities before the oldest part listed
        public int Target = buffer == RadioBuffer.Small ? 1 : 2;

        public IEnumerable<Part> Listed => Parts.Skip(Math.Max(0, Parts.Count - listed));

        public void Add(int firstPiece, int count, double seconds, DateTime start, bool afterBreak)
        {
            Parts.Add(new Part(Next++, firstPiece, count, seconds, start, afterBreak));
            Target = Math.Max(Target, (int)Math.Round(seconds, MidpointRounding.AwayFromZero));
            if (Parts.Count > listed && Parts[^(listed + 1)].AfterBreak) BreaksGone++;
            if (Parts.Count > listed + Extra) Parts.RemoveAt(0);
            if (Next >= first) Ready.TrySetResult();
        }
    }

    private readonly Lock _gate = new();
    private readonly Listing _small = new(RadioBuffer.Small, (int)Math.Max(120, window.TotalSeconds / PieceSeconds), 3);
    private readonly Listing _normal = new(RadioBuffer.Normal, (int)Math.Max(30, window.TotalSeconds / PieceSeconds / PiecesPerSegment), 2);
    private readonly List<Part> _open = []; // pieces of the segment that isn't full yet
    private TaskCompletionSource _added = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private object? _run;
    private DateTime _nextStart;
    private bool _break;
    private int _nextFile;
    private int _oldestFile;

    [GeneratedRegex(@"^([0-9a-f]{8})-(s?)(\d{1,9})\.ts$")]
    private static partial Regex SegmentName();

    /// <summary>What ffmpeg calls its files.</summary>
    public string FilePattern => Path.Combine(folder, prefix + "-%d.ts");

    /// <summary>The number of ffmpeg's next file.</summary>
    public int NextFile
    {
        get
        {
            lock (_gate) return _nextFile;
        }
    }

    /// <summary>Done once a player with this buffer can start; fails with the stream.</summary>
    public Task Ready(RadioBuffer buffer) => Of(buffer).Ready.Task;

    /// <summary>The playlist this name stands for; null for anything else.</summary>
    public static RadioBuffer? PlaylistOf(string name) => name switch
    {
        HlsFfmpeg.PlaylistName => RadioBuffer.Normal,
        SmallPlaylistName => RadioBuffer.Small,
        _ => null,
    };

    public static string PlaylistName(RadioBuffer buffer) => buffer == RadioBuffer.Small ? SmallPlaylistName : HlsFfmpeg.PlaylistName;

    private Listing Of(RadioBuffer buffer) => buffer == RadioBuffer.Small ? _small : _normal;

    /// <summary>ffmpeg starts, or starts again: gives what takes the lines of its segment list (<c>name,start,end</c>).</summary>
    public Action<string> Begin(DateTime now)
    {
        lock (_gate)
        {
            CloseSegment();
            _break = _nextFile > 0;
            _nextStart = now;
            var run = _run = new object();
            return line => Add(run, line);
        }
    }

    private void Add(object run, string line)
    {
        var fields = line.Split(',');
        if (fields.Length != 3 || SegmentName().Match(fields[0]) is not { Success: true } name
            || !double.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var from)
            || !double.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var to)) return;
        TaskCompletionSource added;
        lock (_gate)
        {
            if (run != _run) return; // of an ffmpeg that was stopped
            var number = int.Parse(name.Groups[3].Value, CultureInfo.InvariantCulture);
            _nextFile = number + 1;
            var seconds = to - from;
            if (seconds < Shortest.TotalSeconds) return; // the crumb at the end of a run
            _small.Add(number, 1, seconds, _nextStart, _break);
            _open.Add(_small.Parts[^1]);
            _nextStart = _nextStart.AddSeconds(seconds);
            _break = false;
            if (_open.Count == PiecesPerSegment) CloseSegment();
            RemoveOld();
            (added, _added) = (_added, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        }
        added.TrySetResult();
    }

    private void CloseSegment()
    {
        if (_open.Count == 0) return;
        _normal.Add(_open[0].First, _open[^1].First - _open[0].First + 1, _open.Sum(p => p.Seconds), _open[0].StartUtc, _open[0].AfterBreak);
        _open.Clear();
    }

    private void RemoveOld()
    {
        var oldest = Math.Min(_small.Parts[0].First, _normal.Parts.Count > 0 ? _normal.Parts[0].First : 0);
        for (; _oldestFile < oldest; _oldestFile++)
        {
            try
            {
                File.Delete(FileOf(_oldestFile));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Being read (Windows): it goes with the folder.
            }
        }
    }

    private string FileOf(int number) => Path.Combine(folder, FormattableString.Invariant($"{prefix}-{number}.ts"));

    /// <summary>The stream stopped, or couldn't start: whoever waits for it hears why.</summary>
    public void Fail(Exception reason)
    {
        foreach (var listing in new[] { _small, _normal })
            if (listing.Ready.TrySetException(reason))
                _ = listing.Ready.Task.Exception; // nobody may be waiting
        TaskCompletionSource added;
        lock (_gate)
        {
            _run = null;
            added = _added;
        }
        added.TrySetResult();
    }

    /// <summary>Waits until the small playlist has this part, a few seconds at most: a player hears of it at once, not at its next look.</summary>
    public async Task WaitForAsync(int number, CancellationToken ct)
    {
        using var enough = CancellationTokenSource.CreateLinkedTokenSource(ct);
        enough.CancelAfter(LongestWait);
        while (true)
        {
            Task added;
            lock (_gate)
            {
                // Only the next one or two: a player that asks for more is lost.
                if (_run is null || _small.Next > number || number > _small.Next + 2) return;
                added = _added.Task;
            }
            try
            {
                await added.WaitAsync(enough.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return;
            }
        }
    }

    /// <summary>
    /// A playlist as it is now, with <paramref name="query"/> after each segment's name. With <paramref name="skip"/>, only what's new to a
    /// player that had it a moment ago (Small lists 3600 pieces).
    /// </summary>
    public string Playlist(RadioBuffer buffer, string query = "", bool skip = false)
    {
        var small = buffer == RadioBuffer.Small;
        var text = new StringBuilder("#EXTM3U\n");
        lock (_gate)
        {
            var listing = Of(buffer);
            var parts = listing.Listed.ToList();
            text.Append(CultureInfo.InvariantCulture, $"#EXT-X-VERSION:{(small ? 9 : 6)}\n#EXT-X-TARGETDURATION:{listing.Target}\n");
            if (small) text.Append(CultureInfo.InvariantCulture, $"#EXT-X-SERVER-CONTROL:CAN-BLOCK-RELOAD=YES,CAN-SKIP-UNTIL={SkipSeconds}.0\n");
            text.Append(CultureInfo.InvariantCulture, $"#EXT-X-MEDIA-SEQUENCE:{(parts.Count > 0 ? parts[0].Number : 0)}\n");
            if (listing.BreaksGone > 0) text.Append(CultureInfo.InvariantCulture, $"#EXT-X-DISCONTINUITY-SEQUENCE:{listing.BreaksGone}\n");
            text.Append("#EXT-X-INDEPENDENT-SEGMENTS\n");
            var skipped = small && skip ? Math.Max(0, parts.Count - (int)(SkipSeconds / PieceSeconds) - 1) : 0;
            if (skipped > 0) text.Append(CultureInfo.InvariantCulture, $"#EXT-X-SKIP:SKIPPED-SEGMENTS={skipped}\n");
            foreach (var part in parts.Skip(skipped))
            {
                if (part.AfterBreak) text.Append("#EXT-X-DISCONTINUITY\n");
                text.Append(CultureInfo.InvariantCulture, $"#EXTINF:{part.Seconds:0.000000},\n#EXT-X-PROGRAM-DATE-TIME:{part.StartUtc:yyyy-MM-ddTHH:mm:ss.fffZ}\n");
                text.Append(CultureInfo.InvariantCulture, $"{prefix}-{(small ? "s" : "")}{part.Number}.ts{query}\n");
            }
        }
        return text.ToString();
    }

    /// <summary>A segment's bytes by the name in a playlist; null for anything else, or when it's gone.</summary>
    public async Task<byte[]?> ReadAsync(string name, CancellationToken ct)
    {
        if (SegmentName().Match(name) is not { Success: true } match || match.Groups[1].Value != prefix) return null;
        var number = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        Part? part;
        lock (_gate)
        {
            var parts = (match.Groups[2].Length > 0 ? _small : _normal).Parts;
            part = parts.Count > 0 ? parts.ElementAtOrDefault(number - parts[0].Number) : null;
        }
        if (part is null) return null;
        try
        {
            var files = new List<byte[]>(part.Count);
            for (var n = part.First; n < part.First + part.Count; n++) files.Add(await SharedFile.ReadAllBytesAsync(FileOf(n), ct));
            return files.Count == 1 ? files[0] : [.. files.SelectMany(f => f)];
        }
        catch (IOException)
        {
            return null;
        }
    }
}
