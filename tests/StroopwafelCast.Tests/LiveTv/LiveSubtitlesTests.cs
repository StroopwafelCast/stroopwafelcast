using StroopwafelCast.Core.LiveTv.Hls;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Tests.LiveTv.Teletext;
using static StroopwafelCast.Tests.LiveTv.Teletext.TeletextWriter;

namespace StroopwafelCast.Tests.LiveTv;

/// <summary>The subtitle track of a conversion, from made-up teletext and segments that only have a picture's first packet.</summary>
public sealed class LiveSubtitlesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "swc-subtitles-" + Guid.NewGuid().ToString("N"));
    private readonly LiveSubtitles _subtitles = new("dut", maxCues: 100);

    public LiveSubtitlesTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static byte[] Text(string text) => Payload(Header(0x888), Row(0x888, 22, Box + text + Unbox));
    private static readonly byte[] Nothing = Payload(Header(0x888));

    private Task Read(int firstSegment, params (double At, byte[] Payload)[] pages) =>
        _subtitles.StartRun(firstSegment)(new MemoryStream(TeletextWriter.Stream(pages)));

    /// <summary>Segments whose first picture is at these times.</summary>
    private void Segments(int first, params double[] starts)
    {
        foreach (var at in starts)
        {
            var pts = (long)Math.Round(at * 90_000) & ((1L << 33) - 1);
            var packet = new byte[188];
            byte[] start =
            [
                0x47, 0x41, 0x00, 0x10, 0, 0, 1, 0xE0, 0, 0, 0x80, 0x80, 5,
                (byte)(0x21 | ((pts >> 29) & 0x0E)), (byte)(pts >> 22), (byte)(0x01 | ((pts >> 14) & 0xFE)), (byte)(pts >> 7), (byte)(0x01 | (pts << 1)),
            ];
            start.CopyTo(packet, 0);
            File.WriteAllBytes(Path.Combine(_dir, $"0a1b2c3d-{first++}.ts"), packet);
        }
    }

    private void Playlist(params (int Number, double Seconds)[] segments) => File.WriteAllText(Path.Combine(_dir, "index.m3u8"),
        "#EXTM3U\n#EXT-X-TARGETDURATION:2\n#EXT-X-MEDIA-SEQUENCE:0\n"
        + string.Concat(segments.Select(s => FormattableString.Invariant($"#EXTINF:{s.Seconds:0.000000},\n0a1b2c3d-{s.Number}.ts\n"))));

    private async Task<string[]> Cues(int number)
    {
        var vtt = await _subtitles.SegmentAsync(_dir, $"0a1b2c3d-{number}.vtt", Ct);
        Assert.NotNull(vtt);
        Assert.StartsWith("WEBVTT\nX-TIMESTAMP-MAP=MPEGTS:", vtt);
        return vtt.Split("\n\n")[1..].Select(c => c.Trim()).ToArray();
    }

    [Fact]
    public async Task Each_segment_has_the_part_of_a_cue_that_shows_in_it()
    {
        await Read(0, (1.4, Nothing), (2.4, Text("Hallo")), (6.0, Text("Dag")), (6.5, Nothing), (9, Nothing));
        Segments(0, 1.4, 3.4, 5.4, 7.4);
        Assert.Equal(["00:00:01.000 --> 00:00:02.000\nHallo"], await Cues(0));
        Assert.Equal(["00:00:00.000 --> 00:00:02.000\nHallo"], await Cues(1));
        Assert.Equal(["00:00:00.000 --> 00:00:00.600\nHallo", "00:00:00.600 --> 00:00:01.100\nDag"], await Cues(2));
        Assert.Contains("MPEGTS:126000,LOCAL:00:00:00.000", await _subtitles.SegmentAsync(_dir, "0a1b2c3d-0.vtt", Ct));
        Assert.True(_subtitles.Seen);
    }

    [Fact]
    public async Task A_page_sent_again_is_one_cue()
    {
        await Read(0, (2, Text("Nog eens")), (2.5, Text("Nog eens")), (3, Nothing), (3.04, Nothing));
        Segments(0, 1.4, 3.4);
        Assert.Equal(["00:00:00.600 --> 00:00:01.600\nNog eens"], await Cues(0));
    }

    [Fact]
    public async Task The_newest_segment_waits_for_its_subtitles()
    {
        var stdout = new System.IO.Pipelines.Pipe();
        var reading = _subtitles.StartRun(0)(stdout.Reader.AsStream());
        Segments(0, 1.4);
        Playlist((0, 2));
        await stdout.Writer.WriteAsync(TeletextWriter.Stream([(1.4, Nothing)]), Ct);
        var asked = Cues(0);
        await Task.Delay(250, Ct);
        Assert.False(asked.IsCompleted); // the picture is there, but the text for its last second isn't yet
        await stdout.Writer.WriteAsync(TeletextWriter.Stream([(3, Text("Op tijd")), (4, Nothing)]), Ct);
        Assert.Equal(["00:00:01.600 --> 00:00:02.000\nOp tijd"], await asked);
        await stdout.Writer.CompleteAsync();
        await reading;
    }

    [Fact]
    public async Task After_a_restart_the_clock_starts_again_and_the_segments_go_on()
    {
        await Read(0, (1.4, Nothing), (3, Text("Voor")), (3.6, Text("Voor"))); // stopped while it showed
        Playlist((0, 2), (1, 2));
        Assert.Equal(2, LiveSubtitles.NextSegment(await File.ReadAllTextAsync(Path.Combine(_dir, "index.m3u8"), Ct)));
        await Read(2, (1.4, Nothing), (1.9, Text("Na")), (8, Nothing));
        Segments(0, 1.4, 3.4);
        Segments(2, 1.4, 3.4);
        Assert.Equal(["00:00:01.600 --> 00:00:02.000\nVoor"], await Cues(0));
        Assert.Equal(["00:00:00.000 --> 00:00:00.200\nVoor"], await Cues(1));
        Assert.Equal(["00:00:00.500 --> 00:00:02.000\nNa"], await Cues(2));
    }

    [Fact]
    public async Task The_clock_starts_again_after_26_hours_without_a_gap()
    {
        const double wrap = (1L << 33) / 90_000d;
        await Read(0, (wrap - 3, Nothing), (wrap - 1, Text("Rond middernacht")), (wrap + 1, Nothing), (wrap + 4, Nothing));
        Segments(0, wrap - 2, wrap, wrap + 2);
        Assert.Equal(["00:00:01.000 --> 00:00:02.000\nRond middernacht"], await Cues(0));
        Assert.Equal(["00:00:00.000 --> 00:00:01.000\nRond middernacht"], await Cues(1));
    }

    [Fact]
    public async Task Page_888_wins_when_a_channel_flags_more_pages()
    {
        await Read(0, (1.4, Payload(Header(0x199), Row(0x199, 22, Box + "Andere" + Unbox))), (1.5, Text("Gewone")), (5, Nothing));
        Segments(0, 1.4, 3.4);
        Assert.Equal(["00:00:00.100 --> 00:00:02.000\nGewone"], await Cues(0));
    }

    [Theory]
    [InlineData(0.07, true)] // a broadcast
    [InlineData(0.8, true)] // muxed again
    [InlineData(-0.05, true)]
    [InlineData(400, false)]
    [InlineData(-400, false)]
    public void Teletext_times_are_used_when_they_are_near_the_clock(double ahead, bool good)
    {
        var clock = 90_000L * 1000;
        byte[] pcr = [0x47, 0x01, 0x00, 0x20, 183, 0x10, (byte)(clock >> 25), (byte)(clock >> 17), (byte)(clock >> 9), (byte)(clock >> 1), 0x7E, 0, .. Enumerable.Repeat((byte)0xFF, 176)];
        var counter = 0;
        byte[] sample = [0x12, 0x34, .. pcr, .. Packets(Nothing, 0x102, clock + (long)(ahead * 90_000), ref counter)]; // it starts inside a packet
        Assert.Equal(good, LiveSubtitles.HasGoodTimes(sample));
        Assert.True(LiveSubtitles.HasGoodTimes(pcr)); // nothing to judge
    }

    [Fact]
    public async Task Files_that_arent_there_are_not_found_and_old_cues_go()
    {
        var few = new LiveSubtitles(null, maxCues: 2);
        await few.StartRun(0)(new MemoryStream(TeletextWriter.Stream([(1.5, Text("Een")), (2, Text("Twee")), (2.5, Text("Drie")), (3, Nothing)])));
        Segments(0, 1.4, 3.4);
        var vtt = await few.SegmentAsync(_dir, "0a1b2c3d-0.vtt", Ct);
        Assert.DoesNotContain("Een", vtt);
        Assert.Contains("Drie", vtt);
        foreach (var name in new[] { "0a1b2c3d-9.vtt", "0a1b2c3d-0.ts", "../0a1b2c3d-0.vtt", "x.vtt" }) Assert.Null(await few.SegmentAsync(_dir, name, Ct));
    }

    [Fact]
    public void The_track_is_named_after_its_language_and_its_playlist_follows_the_streams()
    {
        var output = new TranscodeOutput(1920, 1080, 6000, true, TranscodeEncoder.Cpu, "");
        var master = _subtitles.Master(output);
        Assert.Contains("NAME=\"Dutch\",LANGUAGE=\"nld\",DEFAULT=NO", master);
        Assert.EndsWith("#EXT-X-STREAM-INF:BANDWIDTH=6000000,RESOLUTION=1920x1080,SUBTITLES=\"subtitles\"\nindex.m3u8\n", master);
        Assert.Contains("NAME=\"Subtitles\",DEFAULT=NO", new LiveSubtitles("und", 1).Master(output));

        var stream = "#EXTM3U\n#EXT-X-MEDIA-SEQUENCE:7\n#EXTINF:2.000000,\n#EXT-X-PROGRAM-DATE-TIME:2026-01-01T00:00:00.000+0000\n0a1b2c3d-7.ts\n#EXT-X-DISCONTINUITY\n#EXTINF:2.000000,\n0a1b2c3d-8.ts\n";
        Assert.Equal(stream.Replace(".ts", ".vtt"), LiveSubtitles.Playlist(stream));
        Assert.Equal(9, LiveSubtitles.NextSegment(stream));
        Assert.Equal(0, LiveSubtitles.NextSegment("#EXTM3U\n"));
    }
}
