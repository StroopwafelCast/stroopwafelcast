using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using StroopwafelCast.Core.IO;
using StroopwafelCast.Core.LiveTv.Teletext;
using StroopwafelCast.Core.LiveTv.Tuners.Si;
using StroopwafelCast.Core.Playback;

namespace StroopwafelCast.Core.LiveTv.Hls;

/// <summary>
/// The teletext subtitles of a live conversion, as an HLS subtitle track next to its segments. ffmpeg copies the
/// teletext to its stdout as MPEG-TS, on the clock of the segments it writes, so nothing has to be converted: a cue
/// belongs to the segment its time is in. <see cref="PlaylistName"/> lists a WebVTT file for each segment, made when a
/// player asks for it.
/// </summary>
/// <param name="maxCues">Older cues are forgotten: about what the window can hold.</param>
public sealed partial class LiveSubtitles(string? language, int maxCues)
{
    /// <summary>The playlist that names the stream and its subtitle track.</summary>
    public const string MasterName = "master.m3u8";
    public const string PlaylistName = "subtitles.m3u8";

    /// <summary>The page most channels use for subtitles: preferred when a channel flags more than one.</summary>
    private const int UsualPage = 0x888;
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(5);

    /// <summary>A page's rows can come a moment after its header (0.2 s at 90 kHz).</summary>
    private const long Margin = 18_000;

    /// <summary>One ffmpeg: its clock starts again with every restart, and its segments follow on from the last one's.</summary>
    private sealed class Run(int firstSegment)
    {
        public int FirstSegment { get; } = firstSegment;
        public long? Clock;
        public bool Ended;
        public readonly Dictionary<int, Cue> Last = [];
    }

    /// <summary>A page's text from its start until something else shows (90 kHz, counting on past the 33 bits of a PTS).</summary>
    private sealed class Cue(Run run, int page, long start, string text)
    {
        public Run Run { get; } = run;
        public int Page { get; } = page;
        public long Start { get; } = start;
        public long? End;
        public string Text = text;
    }

    private readonly Lock _gate = new();
    private readonly List<Run> _runs = [];
    private readonly List<Cue> _cues = [];
    private int? _page;

    [GeneratedRegex(@"^([0-9a-f]{8})-(\d{1,9})\.vtt$")]
    private static partial Regex SegmentName();

    [GeneratedRegex(@"-(\d{1,9})\.ts$", RegexOptions.Multiline)]
    private static partial Regex Listed();

    /// <summary>A subtitle page came: many channels have teletext without subtitles, so only this says there are any.</summary>
    public bool Seen
    {
        get
        {
            lock (_gate) return _page is not null;
        }
    }

    // ---- Reading -------------------------------------------------------------------------------------------------------

    /// <summary>A new ffmpeg writes from this segment on; the result reads its stdout until it ends.</summary>
    public Func<Stream, Task> StartRun(int firstSegment)
    {
        var run = new Run(firstSegment);
        lock (_gate) _runs.Add(run);
        return stdout => ReadAsync(stdout, run);
    }

    /// <summary>The number after the last segment a playlist lists: where ffmpeg goes on when it's started again.</summary>
    public static int NextSegment(string playlist) =>
        Listed().Matches(playlist) is { Count: > 0 } all ? int.Parse(all[^1].Groups[1].ValueSpan, CultureInfo.InvariantCulture) + 1 : 0;

    private async Task ReadAsync(Stream stdout, Run run)
    {
        var decoder = new TeletextDecoder((page, time, text) => Show(run, page, time, text));
        var pes = new PesAssembler();
        var packets = new TsPacketizer();
        var buffer = new byte[64 * 1024];
        try
        {
            while (await stdout.ReadAsync(buffer) is var n and > 0)
                packets.Push(buffer.AsSpan(0, n), packet => pes.Push(packet, (payload, pts) =>
                {
                    long time;
                    lock (_gate) run.Clock = time = Unwrap(pts, run.Clock ?? pts);
                    decoder.Push(payload, time);
                }));
        }
        finally
        {
            lock (_gate)
            {
                run.Ended = true;
                foreach (var cue in run.Last.Values) cue.End ??= run.Clock;
            }
        }
    }

    /// <summary>
    /// The teletext's own times are usable: near the stream's clock. ffmpeg replaces times more than 140 ms ahead of
    /// it by default, because some broadcasters send nonsense; but a stream muxed again by another program is up to a
    /// second ahead, like its picture, and its subtitles would come early. True when the sample has no teletext.
    /// </summary>
    public static bool HasGoodTimes(ReadOnlySpan<byte> sample)
    {
        long? clock = null;
        var good = true;
        new TsPacketizer().Push(sample, packet =>
        {
            if (TsPacket.TryPcr(packet, out var pcr)) clock = pcr / 300;
            var pes = TsPacket.Payload(packet);
            if (clock is not { } now || !TsPacket.PayloadUnitStart(packet) || pes.Length < 14 || pes[0] != 0 || pes[1] != 0 || pes[2] != 1 || pes[3] != 0xBD) return;
            var data = 9 + pes[8]; // teletext: an EBU data identifier, then a unit of 44 bytes
            if (data + 2 >= pes.Length || pes[data] is < 0x10 or > 0x1F || pes[data + 2] != 0x2C) return;
            if (!PesHeader.TryPts(pes, out var pts) || Unwrap(pts, now) - now is < -90_000 or > 5 * 90_000) good = false;
        });
        return good;
    }

    private void Show(Run run, int page, long time, string text)
    {
        lock (_gate)
        {
            if (_page is null || page == UsualPage) _page = page;
            if (run.Last.TryGetValue(page, out var last))
            {
                if (last.Start == time)
                {
                    last.Text = text; // the rest of the same page came
                    return;
                }
                if (last.End is null && last.Text == text) return; // sent again
                last.End ??= time;
                if (last.End == time && last.Text == text)
                {
                    last.End = null; // sent again, its rows a moment after its header
                    return;
                }
            }
            if (text.Length == 0) return;
            _cues.Add(run.Last[page] = new Cue(run, page, time, text));
            if (_cues.Count > maxCues) _cues.RemoveRange(0, _cues.Count - maxCues);
        }
    }

    /// <summary>A 33-bit time (it starts again every 26.5 hours) as the one closest to <paramref name="near"/>.</summary>
    public static long Unwrap(long pts, long near)
    {
        const long wrap = 1L << 33;
        var difference = (pts - near) % wrap;
        if (difference < -wrap / 2) difference += wrap;
        else if (difference >= wrap / 2) difference -= wrap;
        return near + difference;
    }

    // ---- What players fetch --------------------------------------------------------------------------------------------

    /// <summary>The master playlist: the stream as it is, with the subtitle track (off until someone turns it on).</summary>
    public string Master(TranscodeOutput output)
    {
        var known = Languages.FromCode(language);
        var bandwidth = (output.MaxrateKbps > 0 ? output.MaxrateKbps : 8000) * 1000;
        return "#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-INDEPENDENT-SEGMENTS\n"
               + $"#EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID=\"subtitles\",NAME=\"{known?.Name ?? "Subtitles"}\""
               + (known is null ? "" : $",LANGUAGE=\"{known.Code}\"")
               + $",DEFAULT=NO,AUTOSELECT=YES,FORCED=NO,URI=\"{PlaylistName}\"\n"
               + $"#EXT-X-STREAM-INF:BANDWIDTH={bandwidth.ToString(CultureInfo.InvariantCulture)},RESOLUTION={output.Width}x{output.Height},SUBTITLES=\"subtitles\"\n"
               + HlsFfmpeg.PlaylistName + "\n";
    }

    /// <summary>The subtitle track's playlist: the stream's own, with a WebVTT file for each segment (the same numbers, dates and breaks).</summary>
    public static string Playlist(string playlist) => Listed().Replace(playlist, "-$1.vtt");

    /// <summary>
    /// The WebVTT file of a segment, or null when the segment isn't there. The subtitles for a moment are sent up to a
    /// second or so after its picture, so for the newest segment this waits until they're in. A cue that goes on past the
    /// segment is cut there (nobody knows its end yet) and goes on in the next file.
    /// </summary>
    public async Task<string?> SegmentAsync(string folder, string name, CancellationToken ct)
    {
        if (SegmentName().Match(name) is not { Success: true } match) return null;
        var prefix = match.Groups[1].Value;
        var number = int.Parse(match.Groups[2].ValueSpan, CultureInfo.InvariantCulture);
        string Segment(int n) => Path.Combine(folder, $"{prefix}-{n.ToString(CultureInfo.InvariantCulture)}.ts");

        if (FirstPts(Segment(number)) is not { } startPts) return null;
        Run? run;
        lock (_gate) run = _runs.LastOrDefault(r => r.FirstSegment <= number);
        if (run is null) return null;

        long? next = null;
        long duration;
        for (var waited = TimeSpan.Zero; ; waited += TimeSpan.FromMilliseconds(100))
        {
            bool lastOfRun; // the next segment is a restarted ffmpeg's, on another clock
            lock (_gate) lastOfRun = _runs.Any(r => r.FirstSegment == number + 1);
            if (!lastOfRun) next ??= FirstPts(Segment(number + 1));
            duration = next is { } following ? Unwrap(following, startPts) - startPts : await DurationAsync(folder, $"{prefix}-{number.ToString(CultureInfo.InvariantCulture)}.ts", ct);
            if (next is not null || lastOfRun || waited >= Longest) break;
            lock (_gate)
                if (run.Ended || (run.Clock is { } clock && clock >= Unwrap(startPts, clock) + duration + Margin))
                    break;
            await Task.Delay(100, ct);
        }

        var vtt = new StringBuilder("WEBVTT\nX-TIMESTAMP-MAP=MPEGTS:").Append(startPts.ToString(CultureInfo.InvariantCulture)).Append(",LOCAL:00:00:00.000\n");
        lock (_gate)
        {
            var start = Unwrap(startPts, run.Clock ?? startPts);
            foreach (var cue in _cues)
            {
                if (cue.Run != run || cue.Page != _page || cue.Text.Length == 0) continue;
                var from = Math.Max(cue.Start - start, 0);
                var until = Math.Min((cue.End ?? long.MaxValue) - start, duration);
                if (until - from < 90) continue; // less than a millisecond of it
                vtt.Append('\n').Append(Time(from)).Append(" --> ").Append(Time(until)).Append('\n').Append(cue.Text).Append('\n');
            }
        }
        return vtt.ToString();
    }

    private static string Time(long ticks) => TimeSpan.FromMilliseconds(ticks / 90).ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture);

    /// <summary>The length the playlist gives a segment (90 kHz); 2 s when it isn't listed any more.</summary>
    private static async Task<long> DurationAsync(string folder, string segment, CancellationToken ct)
    {
        try
        {
            var length = "";
            foreach (var line in (await SharedFile.ReadAllTextAsync(Path.Combine(folder, HlsFfmpeg.PlaylistName), ct)).Split('\n'))
            {
                if (line.StartsWith("#EXTINF:", StringComparison.Ordinal)) length = line[8..].TrimEnd('\r', ',');
                else if (line.TrimEnd('\r') == segment && double.TryParse(length, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
                    return (long)Math.Round(seconds * 90_000);
            }
        }
        catch (IOException)
        {
        }
        return Tuners.LiveTranscode.SegmentSeconds * 90_000;
    }

    /// <summary>The time of a segment's first picture (every segment starts with one), or null when there's no such file.</summary>
    private static long? FirstPts(string path)
    {
        try
        {
            using var file = SharedFile.OpenRead(path);
            var packet = new byte[TsPacket.Size];
            for (var i = 0; i < 2000 && file.ReadAtLeast(packet, packet.Length, throwOnEndOfStream: false) == packet.Length; i++)
            {
                if (!TsPacket.PayloadUnitStart(packet)) continue;
                var payload = TsPacket.Payload(packet);
                if (payload.Length > 3 && payload[3] is >= 0xE0 and <= 0xEF && PesHeader.TryPts(payload, out var pts)) return pts;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }
}
