using System.Diagnostics;
using System.Globalization;
using StroopwafelCast.Core.Activity;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Playback.Hls;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Tests.Support;

namespace StroopwafelCast.Tests.Playback;

public sealed class HlsPlaylistTests
{
    private static RemuxRequest Film(string? transfer)
    {
        var video = new ProbeStream(0, "video", "hevc", "Main 10", null, null, true, false, null, null, 3840, 1600, 10, "yuv420p10le", transfer);
        var audio = new ProbeStream(1, "audio", "aac", "LC", "eng", null, true, false, 2, "stereo", null, null, null, null, null);
        var file = new MediaFile { RelativePath = "film.mkv", Container = "mkv", Size = 10_000_000, DurationTicks = TimeSpan.FromSeconds(100).Ticks };
        return new RemuxRequest(new PlaybackSource(file, "/media/film.mkv", [video, audio]), 0, audio, false);
    }

    [Fact]
    public void A_growing_playlist_starts_at_its_first_segment_and_says_when_it_ends()
    {
        var text = HlsPlaylist.MediaOf([4.004, 5], ended: false);
        Assert.Contains("#EXT-X-PLAYLIST-TYPE:EVENT\n", text);
        Assert.Contains("#EXT-X-START:TIME-OFFSET=0,PRECISE=YES\n", text);
        Assert.Contains("#EXT-X-MAP:URI=\"init.mp4\"\n#EXTINF:4.004,\n0.m4s\n#EXTINF:5,\n1.m4s\n", text);
        Assert.DoesNotContain("ENDLIST", text);
        Assert.EndsWith("1.m4s\n#EXT-X-ENDLIST\n", HlsPlaylist.MediaOf([4.004, 5], ended: true));
    }

    [Theory]
    [InlineData(new[] { 6.0, 6, 6, 6 }, 3)]
    [InlineData(new[] { 4.0, 4, 4, 4, 4, 4 }, 4)]
    [InlineData(new[] { 6.4, 6.4 }, 2)]
    [InlineData(new double[0], 0)]
    public void A_player_first_sees_no_more_than_it_would_skip(double[] durations, int count)
    {
        Assert.Equal(count, HlsPlaylist.StartCount(durations));
    }

    [Theory]
    [InlineData("smpte2084", ",VIDEO-RANGE=PQ")]
    [InlineData("arib-std-b67", ",VIDEO-RANGE=HLG")]
    [InlineData("bt709", "")]
    [InlineData(null, "")]
    public void A_copy_has_the_film_s_size_and_says_its_hdr(string? transfer, string range)
    {
        Assert.Contains($"#EXT-X-STREAM-INF:BANDWIDTH=1200000,RESOLUTION=3840x1600{range}\nindex.m3u8\n", HlsPlaylist.MasterOf(Film(transfer), null));
    }

    [Fact]
    public void A_transcode_has_its_own_size_and_is_never_hdr()
    {
        var output = new TranscodeOutput(1280, 534, 5000, false, TranscodeEncoder.Cpu, "");
        Assert.Contains("BANDWIDTH=5192000,RESOLUTION=1280x534\n", HlsPlaylist.MasterOf(Film("smpte2084"), output));
    }
}

/// <summary>Real streams of a generated film with the portable ffmpeg (<c>npm run get-ffmpeg</c>).</summary>
[Trait("Category", "Media")]
public sealed class FilmStreamsTests : IDisposable
{
    private const int FilmSeconds = 240;
    private static readonly Guid User = Guid.Parse("0c0ffee0-0000-4000-8000-000000000001");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "swc-hls-" + Guid.NewGuid().ToString("N"));
    private readonly string? _ffmpegDir = FindFfmpeg();
    private readonly ActivityTracker _activity = new(TimeProvider.System);

    public FilmStreamsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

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

    // Only copies here: those never ask what the GPU can do.
    private FilmStreams Streams(out Remuxer remuxer)
    {
        remuxer = new Remuxer(new FfmpegLocator(_ffmpegDir), null!, new TranscodeSlots(), _activity, new CapturingLogger<Remuxer>());
        return new FilmStreams(remuxer, new StroopwafelCastPaths(Path.Combine(_dir, "data")), new CapturingLogger<FilmStreams>());
    }

    /// <summary>A small film with B-frames, a keyframe every <paramref name="gop"/> frames (25 a second) and Dolby Digital sound.</summary>
    private async Task<RemuxRequest> FilmAsync(int gop)
    {
        var path = Path.Combine(_dir, "Made Up Film (2001).mkv");
        await RunAsync("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=25", "-f", "lavfi", "-i", "sine=f=440",
            "-t", FilmSeconds.ToString(CultureInfo.InvariantCulture), "-c:v", "libx264", "-preset", "veryfast", "-g", $"{gop}", "-sc_threshold", "0",
            "-c:a", "ac3", path);
        var file = new MediaFile
        {
            RelativePath = Path.GetFileName(path), Container = "mkv", Size = new FileInfo(path).Length, DurationTicks = TimeSpan.FromSeconds(FilmSeconds).Ticks,
        };
        var audio = new ProbeStream(1, "audio", "ac3", null, "eng", null, true, false, 1, "mono", null, null, null, null, null);
        return new RemuxRequest(new PlaybackSource(file, path, [
            new(0, "video", "h264", "High", null, null, true, false, null, null, 320, 180, 8, "yuv420p", null, FrameRate: 25, VideoDelay: 2), audio,
        ]), 0, audio, ConvertAudio: true);
    }

    private async Task<string> RunAsync(string tool, params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(_ffmpegDir!, tool)) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, await errors);
        return await output;
    }

    private static double[] Durations(FilmStream stream) =>
    [
        .. stream.Playlist(HlsPlaylist.Media)!.Split('\n').Where(l => l.StartsWith("#EXTINF:", StringComparison.Ordinal))
            .Select(l => double.Parse(l[8..^1], CultureInfo.InvariantCulture)),
    ];

    private static bool Ended(FilmStream stream) => stream.Playlist(HlsPlaylist.Media)!.Contains("#EXT-X-ENDLIST", StringComparison.Ordinal);

    /// <summary>Waits until the stream makes nothing more (it's as far ahead as it may be, or at the end).</summary>
    private static async Task<double[]> SettledAsync(FilmStream stream)
    {
        for (var before = -1; ; await Task.Delay(500))
        {
            var now = Durations(stream);
            if (now.Length == before) return now;
            before = now.Length;
        }
    }

    [Theory]
    [InlineData(50)] // a keyframe every 2 s
    [InlineData(500)] // every 20 s: longer than a segment may be
    public async Task A_film_plays_to_its_end_from_segments_made_as_the_player_asks_for_them(int gop)
    {
        NeedFfmpeg();
        await using var streams = Streams(out var remuxer);
        await using var _ = remuxer;
        var stream = await streams.StartAsync(await FilmAsync(gop), User, "s1", null, TestContext.Current.CancellationToken);

        // The playlist stays short until the player asks for a segment, so that it starts at the first one.
        var first = await SettledAsync(stream);
        Assert.InRange(first.Length, 2, 6);
        Assert.InRange(first.Sum(), 6, 18);
        Assert.False(Ended(stream));
        Assert.NotNull(stream.FileFor(HlsPlaylist.SegmentName(0)));

        // A copy runs at many times real time: it waits about a minute ahead of the player.
        var ahead = await SettledAsync(stream);
        Assert.InRange(ahead.Sum(), 54, 70);
        Assert.False(Ended(stream));
        Assert.Null(stream.FileFor(HlsPlaylist.SegmentName(ahead.Length))); // not made yet
        Assert.Equal(1, remuxer.Running);

        var film = Path.Combine(_dir, "played.mp4");
        await using (var played = File.Create(film))
        {
            await played.WriteAsync(await File.ReadAllBytesAsync(stream.FileFor(HlsPlaylist.Init)!, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
            for (var n = 0; ; n++)
            {
                while (n >= Durations(stream).Length && !Ended(stream)) await Task.Delay(50, TestContext.Current.CancellationToken);
                if (n >= Durations(stream).Length) break;
                await played.WriteAsync(await File.ReadAllBytesAsync(stream.FileFor(HlsPlaylist.SegmentName(n))!, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
            }
        }

        var durations = Durations(stream);
        Assert.All(durations, d => Assert.True(Math.Round(d) <= HlsPlaylist.TargetDuration, $"a segment of {d} s"));
        Assert.Equal(FilmSeconds, durations.Sum(), 0.1);
        Assert.Equal(0, remuxer.Running); // ffmpeg is done, and the segments are still served
        Assert.NotNull(stream.FileFor(HlsPlaylist.SegmentName(durations.Length - 1)));
        Assert.Null(stream.FileFor(HlsPlaylist.SegmentName(0))); // played long ago
        Assert.False(File.Exists(Path.Combine(_dir, "data", "cache", "films", stream.Id, "0.m4s")));

        var probe = await RunAsync("ffprobe", "-v", "error", "-count_packets", "-show_entries", "stream=codec_name,nb_read_packets", "-of", "csv=p=0", film);
        Assert.StartsWith($"h264,{FilmSeconds * 25}", probe); // every picture, once
        Assert.Contains("aac,", probe);
    }

    [Fact]
    public async Task A_seek_ends_the_stream_before_it_and_its_files()
    {
        NeedFfmpeg();
        await using var streams = Streams(out var remuxer);
        await using var _ = remuxer;
        var request = await FilmAsync(50);
        var first = await streams.StartAsync(request, User, "s1", null, TestContext.Current.CancellationToken);
        var second = await streams.StartAsync(request with { Start = 100 }, User, "s1", null, TestContext.Current.CancellationToken);

        Assert.Null(streams.Find(User, first.Id));
        Assert.False(Directory.Exists(Path.Combine(_dir, "data", "cache", "films", first.Id)));
        Assert.Same(second, streams.Find(User, second.Id));
        Assert.Null(streams.Find(Guid.Parse("0c0ffee0-0000-4000-8000-000000000002"), second.Id)); // another user's
        Assert.Equal(1, remuxer.Running);

        await second.DisposeAsync();
        Assert.Equal(0, remuxer.Running);
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(_dir, "data", "cache", "films")));
    }

    [Fact]
    public async Task An_app_that_starts_again_ends_the_stream_it_left()
    {
        NeedFfmpeg();
        await using var streams = Streams(out var remuxer);
        await using var _ = remuxer;
        var ct = TestContext.Current.CancellationToken;
        var request = await FilmAsync(50);
        await remuxer.StartAsync(request, User, "tab", null, ct);
        var left = await remuxer.StartAsync(request, User, "app-1", "phone", ct);
        var now = await remuxer.StartAsync(request, User, "app-2", "phone", ct); // a third, were the first still there

        Assert.Null(remuxer.Find(User, left.Id));
        Assert.Same(now, remuxer.Of(User, "app-2"));
        Assert.NotNull(remuxer.Of(User, "tab"));
    }

    [Fact]
    public async Task A_player_that_went_silent_gives_up_its_place()
    {
        NeedFfmpeg();
        await using var streams = Streams(out var remuxer);
        await using var _ = remuxer;
        var ct = TestContext.Current.CancellationToken;
        var request = await FilmAsync(50);
        await remuxer.StartAsync(request, User, "silent", null, ct);
        await remuxer.StartAsync(request, User, "open", null, ct);
        Assert.True((await Assert.ThrowsAsync<RemuxException>(() => remuxer.StartAsync(request, User, "third", null, ct))).Busy);

        var before = Remuxer.SilentAfter;
        try
        {
            Remuxer.SilentAfter = TimeSpan.FromSeconds(1); // the wait above was longer
            _activity.Report(new ActivitySession(User, "open", Core.Activity.ActivityKind.Video, null, null, null, null, false, null, null, null, default, default));
            await remuxer.StartAsync(request, User, "third", null, ct);
        }
        finally
        {
            Remuxer.SilentAfter = before;
        }
        Assert.Null(remuxer.Of(User, "silent"));
        Assert.NotNull(remuxer.Of(User, "open"));
    }

    [Fact]
    public async Task A_stream_that_ffmpeg_s_end_cut_short_is_gone_rather_than_ended()
    {
        NeedFfmpeg();
        await using var streams = Streams(out var remuxer);
        await using var _ = remuxer;
        var stream = await streams.StartAsync(await FilmAsync(50), User, "s1", null, TestContext.Current.CancellationToken);
        await remuxer.Of(User, "s1")!.DisposeAsync(); // the same session started another kind of stream
        for (var i = 0; i < 100 && streams.Find(User, stream.Id) is not null; i++)
        {
            Assert.False(Ended(stream));
            stream.FileFor(HlsPlaylist.SegmentName(i));
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        Assert.Null(streams.Find(User, stream.Id));
    }
}
