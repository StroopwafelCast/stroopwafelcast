using System.Diagnostics;
using System.Globalization;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Discs;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Tests.Playback;
using StroopwafelCast.Tests.Support;

namespace StroopwafelCast.Tests.Discs;

public sealed class BlurayTablesTests
{
    private static readonly BlurayTrack Video = new(0, "video", 0x1011, 0x1B, null);
    private static readonly BlurayTrack English = new(1, "audio", 0x1100, 0x81, "eng");
    private static readonly BlurayTrack Dutch = new(2, "audio", 0x1101, 0x83, "nld");
    private static readonly BlurayTrack Subtitles = new(3, "subtitle", 0x1200, 0x90, "nld");
    private const long Minute = 60 * BlurayDisc.Clock;

    private static BlurayPlaylist Parse(int number, IReadOnlyList<TestBluray.Item> items, params BlurayTrack[] tracks) =>
        BlurayPlaylist.Parse(number, TestBluray.Playlist(items, tracks))!;

    [Fact]
    public void A_playlist_gives_the_parts_tracks_and_chapters()
    {
        var playlist = BlurayPlaylist.Parse(800, TestBluray.Playlist(
            [new("00001", Minute, 3 * Minute), new("00002", 10 * Minute, 15 * Minute)], [Video, English, Dutch, Subtitles], (0, 0), (0, 90), (1, 30)))!;

        Assert.Equal([new BlurayItem("00001", Minute, 3 * Minute, 0), new BlurayItem("00002", 10 * Minute, 15 * Minute, 0)], playlist.Items);
        Assert.Equal([Video, English, Dutch, Subtitles], playlist.Tracks);
        Assert.Equal([0, 90, 150], playlist.ChapterTimes());
        Assert.Equal(7 * Minute, playlist.Length);
    }

    [Fact]
    public void A_damaged_playlist_is_left_out()
    {
        var whole = TestBluray.Playlist([new("00001", 0, Minute)], [Video, English]);
        Assert.Null(BlurayPlaylist.Parse(1, whole.AsSpan(0, 90)));
        Assert.Null(BlurayPlaylist.Parse(1, "Not a playlist, but long enough to be one."u8));
    }

    [Fact]
    public void The_film_is_the_longest_playlist_that_is_not_a_loop_and_has_the_most_tracks()
    {
        var loop = Parse(1, [.. Enumerable.Repeat(new TestBluray.Item("00009", 0, 30 * Minute), 20)], Video);
        var extra = Parse(2, [new("00003", 0, 20 * Minute)], Video, English, Dutch, Subtitles);
        var fewer = Parse(100, [new("00001", 0, 90 * Minute)], Video, English);
        var film = Parse(101, [new("00001", 0, 90 * Minute)], Video, English, Dutch);
        var same = Parse(102, [new("00001", 0, 90 * Minute)], Video, English, Dutch);

        Assert.Equal(101, BlurayDisc.MainOf([loop, extra, same, fewer, film])!.Number);
        Assert.Null(BlurayDisc.MainOf([loop]));
    }

    [Fact]
    public void The_seek_table_gives_times_and_packets_past_their_short_fields()
    {
        // Two hours at a second each: the fine fields (11 bits of time, 17 of packets) start over many times.
        var keys = Enumerable.Range(0, 7200).Select(i => (Pts: 4198 * BlurayDisc.Clock + i * 90_112L, Packet: i * 60_001L)).ToList();
        var read = BlurayClipInfo.Keys(TestBluray.ClipInfo(keys), 0x1011, 0);

        Assert.Equal(keys.Select(k => k.Packet), read.Select(k => k.Packet));
        Assert.All(keys.Zip(read), k => Assert.InRange(k.First.Pts - k.Second.Pts, 0, 511));
        Assert.Throws<DvdException>(() => BlurayClipInfo.Keys(TestBluray.ClipInfo(keys), 0x1012, 0));
    }

    [Fact]
    public void Subtitles_are_read_from_where_someone_watches_then_the_rest()
    {
        var ranges = new BluraySubtitles.Ranges(100);
        Assert.Equal((60, 100), ranges.Next(60));
        ranges.Add(60, 80); // a seek back to 20 stopped it
        Assert.Equal((20, 60), ranges.Next(20));
        ranges.Add(20, 60);
        Assert.True(ranges.Contains(79));
        Assert.False(ranges.Contains(80));
        Assert.Equal((80, 100), ranges.Next(30));
        ranges.Add(80, 100);
        Assert.Equal((0, 20), ranges.Next(90));
        ranges.Add(0, 20);
        Assert.Null(ranges.Next(90));
    }

    [Fact]
    public void Extras_are_the_other_videos_with_sound_once_each()
    {
        var film = Parse(100, [new("00001", 0, 100 * Minute)], Video, English, Dutch);
        var trailer = Parse(121, [new("00031", 0, 2 * Minute), new("00032", 0, Minute)], Video, English);
        BlurayPlaylist[] playlists =
        [
            film,
            Parse(101, [new("00001", 0, 100 * Minute)], Video, English), // the film again
            Parse(102, [new("00001", 0, 90 * Minute), new("00030", 0, 5 * Minute)], Video, English), // another cut
            Parse(7, [new("00040", 0, 5 * Minute)], Video), // no sound: a menu's background
            Parse(8, [.. Enumerable.Repeat(new TestBluray.Item("00041", 0, Minute), 20)], Video, English), // a loop
            Parse(9, [new("00042", 0, Minute / 4)], Video, English), // too short
            Parse(130, [new("00031", 0, 2 * Minute), new("00032", 0, Minute)], Video, English), // the trailer again
            trailer,
            Parse(50, [new("00050", 0, Minute)], Video, English),
        ];
        Assert.Equal([50, 121], BlurayDisc.ExtrasOf(playlists, film, 30).Select(p => p.Number));
    }

    [Fact]
    public void A_title_is_a_dvd_s_or_a_playlist()
    {
        Assert.True(DvdTitleRef.TryParse("0:121", out var title));
        Assert.Equal((121, "0:121"), (title.Playlist, title.ToString()));
        Assert.True(DvdTitleRef.TryParse("1:3", out title));
        Assert.Null(title.Playlist);
        Assert.All(["0:-1", "0:100000", "1:0", "-1:3", "100:1", "121", ""], t => Assert.False(DvdTitleRef.TryParse(t, out _)));
    }
}

/// <summary>A generated film of two clips with the portable ffmpeg (<c>npm run get-ffmpeg</c>): 8 s of each, on their own clocks.</summary>
[Trait("Category", "Media")]
public sealed class BlurayFilmTests : IAsyncDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "swc-bluray-" + Guid.NewGuid().ToString("N"));
    private readonly string? _ffmpegDir = FindFfmpeg();
    private SubtitleService? _subtitles;

    public BlurayFilmTests() => Directory.CreateDirectory(_dir);

    public async ValueTask DisposeAsync()
    {
        if (_subtitles is not null) await _subtitles.DisposeAsync();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string? FindFfmpeg()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "StroopwafelCast.slnx")))
            {
                var tools = Path.Combine(dir.FullName, ".tools", "ffmpeg");
                return File.Exists(Path.Combine(tools, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg")) ? tools : null;
            }
        return null;
    }

    private void NeedFfmpeg()
    {
        if (_ffmpegDir is not null) return;
        if (TestEnvironment.ToolsRequired) Assert.Fail("ffmpeg is missing (.tools/ffmpeg).");
        Assert.Skip("ffmpeg is missing (npm run get-ffmpeg).");
    }

    private async Task<string> RunAsync(string tool, params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(_ffmpegDir!, tool)) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi)!;
        var output = process.StandardOutput.ReadToEndAsync(Ct);
        var errors = process.StandardError.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        Assert.True(process.ExitCode == 0, await errors);
        return await output;
    }

    /// <summary>10 s of picture (25 a second, a key every second, B-frames), two sound tracks and a subtitle at 2–4 s.</summary>
    private async Task<TestBluray.Clip> ClipAsync(string name, int clock)
    {
        var sup = Path.Combine(_dir, name + ".sup");
        await File.WriteAllBytesAsync(sup, [.. PgsWriter.Show(2, 0, 760, 950, PgsWriter.Bars(400, 60)), .. PgsWriter.Clear(4, 1)], Ct);
        var path = Path.Combine(_dir, name + ".m2ts");
        await RunAsync("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=25", "-f", "lavfi", "-i", "sine=f=440", "-f", "lavfi", "-i", "sine=f=880",
            "-copyts", "-i", sup, "-t", "10", "-map", "0:v", "-map", "1:a", "-map", "2:a", "-map", "3:s", "-c:v", "libx264", "-preset", "veryfast",
            "-g", "25", "-sc_threshold", "0", "-c:a", "ac3", "-c:s", "copy", "-output_ts_offset", clock.ToString(CultureInfo.InvariantCulture),
            "-pes_payload_size", "0", "-mpegts_m2ts_mode", "1", "-f", "mpegts", path); // a sound frame per packet, as on a disc
        return new TestBluray.Clip(name, await File.ReadAllBytesAsync(path, Ct));
    }

    private async Task<(string Path, BlurayDisc Disc)> DiscAsync(Action<byte[]>? damage = null)
    {
        NeedFfmpeg();
        var (one, two) = (await ClipAsync("00001", 600), await ClipAsync("00002", 4198));
        BlurayTrack[] tracks =
        [
            new(0, "video", 0x1011, 0x1B, null), new(1, "audio", 0x1100, 0x81, "eng"), new(2, "audio", 0x1101, 0x81, "nld"),
            new(3, "subtitle", 0x1200, 0x90, "nld"),
        ];
        var files = new Dictionary<string, byte[]>
        {
            ["PLAYLIST/00100.mpls"] = TestBluray.Playlist(
                [new("00001", one.Start, one.Start + 8 * BlurayDisc.Clock), new("00002", two.Start, two.Start + 8 * BlurayDisc.Clock)], tracks, (0, 0), (0, 5), (1, 2)),
            ["PLAYLIST/00007.mpls"] = TestBluray.Playlist([new("00002", two.Start, two.Start + 3 * BlurayDisc.Clock)], tracks[..2]),
            // An extra of 2 s: the end of the first clip, which the film leaves out.
            ["PLAYLIST/00120.mpls"] = TestBluray.Playlist([new("00001", one.Start + 8 * BlurayDisc.Clock, one.Start + 10 * BlurayDisc.Clock)], [tracks[0], tracks[2]]),
        };
        foreach (var clip in new[] { one, two })
        {
            damage?.Invoke(clip.Data);
            files[$"STREAM/{clip.Name}.m2ts"] = clip.Data;
            files[$"CLIPINF/{clip.Name}.clpi"] = TestBluray.ClipInfo(clip.Keys);
        }
        var path = Path.Combine(_dir, "Made Up Film (2004).iso");
        await File.WriteAllBytesAsync(path, TestBluray.Image(files), Ct);
        return (path, BlurayDisc.Open(path));
    }

    private async Task<List<double>> PacketsAsync(string path, string stream) =>
    [
        .. (await RunAsync("ffprobe", "-v", "error", "-select_streams", stream, "-show_entries", "packet=pts_time", "-of", "csv=p=0", path))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => double.Parse(l.Trim().TrimEnd(','), CultureInfo.InvariantCulture)).Order(),
    ];

    private async Task<PlaybackSource> SourceAsync(string path, BlurayDisc disc)
    {
        var probe = await disc.ProbeAsync(new FfprobeService(new FfmpegLocator(_ffmpegDir)), Ct);
        var info = new FileInfo(path);
        var file = new MediaFile { Id = Guid.NewGuid(), RelativePath = Path.GetFileName(path), Size = info.Length, ModifiedAt = info.LastWriteTimeUtc };
        ProbeResults.Apply(file, file.RelativePath, probe);
        return new PlaybackSource(file, path, probe.Streams, Bluray: disc);
    }

    [Fact]
    public async Task The_main_film_is_read_as_a_file_would_be()
    {
        var (path, disc) = await DiscAsync();
        Assert.Equal(100, disc.Playlist);
        Assert.Throws<BlurayImageException>(() => DvdSource.Open(path));

        var source = await SourceAsync(path, disc);
        Assert.Equal(("bluray", 16.0), (source.File.Container, source.Duration));
        Assert.Equal(["h264", "ac3", "ac3", "hdmv_pgs_subtitle"], source.Streams.Select(s => s.Codec));
        Assert.Equal([0, 1, 2, 3], source.Streams.Select(s => s.Index));
        Assert.Equal([null, "eng", "nld", "nld"], source.Streams.Select(s => s.Language));
        Assert.Equal((320, 180, 25.0), (source.Video!.Width, source.Video.Height, source.Video.FrameRate));
        Assert.Equal(1, source.DefaultAudio!.Index);
        Assert.Equal([0, 5, 10], source.Chapters.Select(c => c.Start));
    }

    [Fact]
    public async Task An_extra_plays_by_itself_and_has_a_picture()
    {
        var (path, film) = await DiscAsync();
        Assert.True(film.IsMain);
        Assert.Equal([120], film.Extras(1).Select(p => p.Number));
        Assert.Throws<DvdException>(() => BlurayDisc.Open(path, 999));

        var disc = BlurayDisc.Open(path, 120);
        var source = await SourceAsync(path, disc);
        Assert.Equal((false, "0:120", 2.0), (disc.IsMain, source.BlurayExtra.ToString(), source.Duration));
        Assert.Equal(["video", "audio"], source.Streams.Select(s => s.Type));
        Assert.Equal("nld", source.DefaultAudio!.Language);
        Assert.Equal(1, disc.KeyframeAt(1.5), 0.01);

        var picture = Path.Combine(_dir, "extra.jpg");
        var frames = new VideoFrames(new FfmpegLocator(_ffmpegDir), new CapturingLogger<VideoFrames>());
        Assert.True(await frames.SaveDiscAsync(path, at => new BlurayStream(disc, [disc.Tracks[0]], at, onePicture: true), "mpegts", source.Video!, 2, 160, picture, Ct));
        using var bitmap = SkiaSharp.SKBitmap.Decode(picture);
        Assert.Equal((160, 90), (bitmap.Width, bitmap.Height));
    }

    [Fact]
    public async Task The_clips_play_as_one_film_with_one_clock()
    {
        var (_, disc) = await DiscAsync();
        var path = Path.Combine(_dir, "film.ts");
        await using (var film = new BlurayStream(disc, [disc.Tracks[0], disc.Tracks[2]], 0))
        await using (var file = File.Create(path))
            await film.CopyToAsync(file, Ct);

        // 8 s of each clip: every picture once, 0.04 s apart, across the cut too.
        var pictures = await PacketsAsync(path, "v:0");
        Assert.Equal(400, pictures.Count);
        Assert.All(pictures.Select((time, i) => (time, i)), p => Assert.Equal(BlurayStream.Base + p.i * 0.04, p.time, 0.002));
        var sound = await PacketsAsync(path, "a:0");
        Assert.InRange(sound[0], BlurayStream.Base, BlurayStream.Base + 0.04);
        Assert.All(sound.Zip(sound.Skip(1)), p => Assert.InRange(p.Second - p.First, 0.001, 0.07));
        Assert.Empty(await PacketsAsync(path, "a:1"));
    }

    [Theory]
    [InlineData(3.7, 3)]
    [InlineData(8.0, 8)]
    [InlineData(12.99, 12)]
    [InlineData(15.9, 15)]
    public async Task A_copy_starts_at_the_key_picture_before(double at, double key)
    {
        var (path, disc) = await DiscAsync();
        Assert.Equal(key, disc.KeyframeAt(at), 0.01);
        Assert.Equal(disc.KeyframeAt(at), disc.KeyframeAt(disc.KeyframeAt(at))); // asking with the answer gives it again

        var source = await SourceAsync(path, disc);
        var request = new RemuxRequest(source, disc.KeyframeAt(at), source.Audio.Last(), ConvertAudio: false);
        var args = Remuxer.Arguments(request);
        var output = Path.Combine(_dir, $"copy-{key}.mp4");
        args[^1] = output;
        var psi = new ProcessStartInfo(Path.Combine(_ffmpegDir!, "ffmpeg")) { RedirectStandardInput = true, RedirectStandardError = true };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi)!;
        var errors = process.StandardError.ReadToEndAsync(Ct);
        await Remuxer.PipeAsync(process, request, new CapturingLogger<Remuxer>());
        await process.WaitForExitAsync(Ct);
        Assert.True(process.ExitCode == 0, await errors);

        var pictures = await PacketsAsync(output, "v:0");
        Assert.Equal((16 - key) * 25, pictures.Count);
        Assert.Equal(pictures[0], (await PacketsAsync(output, "a:0"))[0], 0.04); // picture and sound start together
    }

    [Fact]
    public async Task A_seek_preview_gets_one_picture()
    {
        var (_, disc) = await DiscAsync();
        var path = Path.Combine(_dir, "one.ts");
        await using (var film = new BlurayStream(disc, [disc.Tracks[0]], 10.5, onePicture: true))
        await using (var file = File.Create(path))
            await film.CopyToAsync(file, Ct);
        Assert.Equal(BlurayStream.Base + 10, Assert.Single(await PacketsAsync(path, "v:0")), 0.002);
    }

    [Theory]
    [InlineData(0, new double[] { 2, 10 })]
    [InlineData(13, new double[] { 10, 2, 10 })] // watched near the end: from 5 s before it, then the start (and a little twice)
    public async Task Subtitles_have_the_film_s_times(double watching, double[] order)
    {
        var (path, disc) = await DiscAsync();
        disc.Watching = watching;
        var source = await SourceAsync(path, disc);
        var (track, units) = await ReadSubtitlesAsync(source, 0);
        Assert.Equal("e3", track.Key);
        Assert.Equal(order, units.Select(u => Math.Round(u.Start, 1)));
        Assert.All(units, u => Assert.Equal(2, u.End!.Value - u.Start, 0.05));
        Assert.Equal((760, 950), (units[0].X, units[0].Y));
    }

    [Fact]
    public async Task Reading_subtitles_waits_for_a_film_that_plays()
    {
        var (_, disc) = await DiscAsync();
        var files = new Dictionary<int, string> { [disc.Tracks.First(t => t.Type == "subtitle").Index] = Path.Combine(_dir, "paced.sup") };
        BluraySubtitles.Settle = TimeSpan.FromSeconds(1);
        async Task<double> SecondsAsync()
        {
            disc.Watching = 0;
            var clock = Stopwatch.StartNew();
            await Task.Run(() => BluraySubtitles.Write(disc, files, 0, Ct), Ct);
            return clock.Elapsed.TotalSeconds;
        }

        await using (new BlurayStream(disc, [disc.Tracks[0]], 0))
        {
            Assert.True(disc.Playing);
            Assert.InRange(await SecondsAsync(), 0.95, 10);
        }
        Assert.False(disc.Playing);
        Assert.InRange(await SecondsAsync(), 0, 0.9); // nobody plays it (a download's subtitles): at full speed
    }

    [Fact]
    public async Task A_stopped_pass_leaves_nothing_for_the_next()
    {
        var (path, disc) = await DiscAsync();
        var source = await SourceAsync(path, disc);
        var dir = Path.Combine(_dir, "data", "cache", "subtitles", SubtitleService.DirName(source.File.Id, source.File.Size, source.File.ModifiedAt));
        Directory.CreateDirectory(dir);
        await File.WriteAllBytesAsync(Path.Combine(dir, "e3.sup.part"), new byte[3_000_000], Ct);
        // A player that had read into the old pass starts over with the new one.
        var (_, units) = await ReadSubtitlesAsync(source, 100);
        Assert.Equal([2, 10], units.Select(u => Math.Round(u.Start, 1)));
    }

    /// <summary>The film's one subtitle track as a player reads it, page by page from <paramref name="offset"/>.</summary>
    private async Task<(SubtitleTrack Track, List<PictureUnit> Units)> ReadSubtitlesAsync(PlaybackSource source, long offset)
    {
        _subtitles = new SubtitleService(new StroopwafelCastPaths(Path.Combine(_dir, "data")), new FfmpegLocator(_ffmpegDir), TimeProvider.System,
            new CapturingLogger<SubtitleService>());
        var track = Assert.Single(await _subtitles.ListAsync(source, Ct));
        var units = new List<PictureUnit>();
        PictureSubtitlePage page;
        var deadline = DateTime.UtcNow.AddSeconds(30);
        do
        {
            page = await _subtitles.PicturesAsync(source, track, offset, Ct);
            units.AddRange(page.Units);
            offset = page.Next;
            if (!page.Complete) await Task.Delay(100, Ct);
        } while (!page.Complete && DateTime.UtcNow < deadline);
        Assert.True(page.Complete);
        return (track, units);
    }

    [Fact]
    public async Task An_encrypted_copy_says_so()
    {
        // As AACS leaves a clip: the first 16 bytes of every 32 packets readable, the rest noise.
        var noise = new Random(7);
        var error = await Assert.ThrowsAsync<DvdException>(() => DiscAsync(clip =>
        {
            for (var at = 0; at < clip.Length; at += 6144) noise.NextBytes(clip.AsSpan()[Math.Min(clip.Length, at + 16)..Math.Min(clip.Length, at + 6144)]);
        }));
        Assert.Contains("Encrypted", error.Message, StringComparison.Ordinal);
    }
}
