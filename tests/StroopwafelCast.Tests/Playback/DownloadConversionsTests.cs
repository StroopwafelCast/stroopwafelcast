using System.Diagnostics;
using System.Text.Json;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Discs;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Tests.Support;

namespace StroopwafelCast.Tests.Playback;

public sealed class DownloadArgumentsTests
{
    private static readonly ProbeStream Video =
        new(0, "video", "h264", "High", null, null, true, false, null, null, 1920, 1080, 8, "yuv420p", null, FieldOrder: "progressive");
    private static readonly ProbeStream Ac3 = new(1, "audio", "ac3", null, "eng", null, true, false, 6, "5.1", null, null, null, null, null);
    private static readonly ProbeStream Aac = new(2, "audio", "aac", "LC", "nld", null, false, false, 2, "stereo", null, null, null, null, null);

    private static RemuxRequest Whole(string container, bool convertFirst, TranscodeRequest? transcode = null)
    {
        var source = new PlaybackSource(new MediaFile { RelativePath = $"film.{container}", Container = container }, $"/media/film.{container}", [Video, Ac3, Aac]);
        return new RemuxRequest(source, 0, Ac3, false, transcode,
            Whole: new WholeFile([new WholeFileTrack(Ac3, convertFirst), new WholeFileTrack(Aac, false)], "/data/cache/downloads/x.part"));
    }

    [Fact]
    public void A_copy_keeps_every_audio_track_and_writes_a_fragmented_mp4()
    {
        var args = Remuxer.Arguments(Whole("mkv", convertFirst: true));
        Assert.Equal(["-map", "0:0", "-map", "0:1", "-map", "0:2", "-c:v", "copy"], args.Skip(args.IndexOf("-map")).Take(8));
        Assert.Equal(["-c:a:0", "aac", "-b:a:0", "192k", "-ac:a:0", "2", "-c:a:1", "copy"], args.Skip(args.IndexOf("-c:a:0")).Take(8));
        // Fragments that start on keyframes, written as ffmpeg goes (the app downloads the file while it grows).
        // The header waits for the first fragment, which tells it copied AC-3's settings.
        Assert.Equal("frag_keyframe+empty_moov+default_base_moof+delay_moov", args[args.IndexOf("-movflags") + 1]);
        Assert.DoesNotContain("-frag_duration", args); // a fragment cut between keyframes would break the app's index
        Assert.Equal("-1", args[args.IndexOf("-map_chapters") + 1]); // a chapter text track stops Media3 seeking
        Assert.Contains("-map_metadata:g", args); // the tracks' languages stay
        Assert.Equal("file:/data/cache/downloads/x.part", args[^1]);
        Assert.DoesNotContain("pipe:1", args);
        Assert.DoesNotContain("-bsf:a:1", args);
    }

    [Fact]
    public void Aac_copied_from_mpeg_ts_is_turned_into_mp4_audio_per_track()
    {
        var args = Remuxer.Arguments(Whole("ts", convertFirst: true));
        Assert.Equal("aac_adtstoasc", args[args.IndexOf("-bsf:a:1") + 1]);
        Assert.DoesNotContain("-bsf:a:0", args); // converted
    }

    [Fact]
    public void A_transcode_maps_every_audio_track_and_copies_what_the_phone_plays()
    {
        var args = TranscodePlan.Arguments(Whole("mkv", convertFirst: false, new TranscodeRequest(1280, 720, 720, null)),
            new TranscodeCapability(TranscodeEncoder.Cpu, null, 2), out var output);
        Assert.Equal(["-map", "[v]", "-map", "0:1", "-map", "0:2"], args.Skip(args.IndexOf("-filter_complex") + 2).Take(6));
        Assert.Equal(["-c:a:0", "copy", "-c:a:1", "copy"], args.Skip(args.IndexOf("-c:a:0")).Take(4));
        Assert.Equal((1280, 720), (output.Width, output.Height));
        Assert.Equal("5000k", args[args.IndexOf("-maxrate") + 1]);
    }

    [Fact]
    public void A_file_changed_on_disk_has_another_version_and_a_conversion_says_its_own()
    {
        var id = Guid.Parse("0c0ffee0-0000-4000-8000-000000000001");
        var when = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        var version = FileVersion.Of(id, 1000, when);
        Assert.NotEqual(version, FileVersion.Of(id, 1000, when.AddSeconds(1))); // touched
        Assert.NotEqual(version, FileVersion.Of(id, 1001, when)); // replaced
        Assert.Equal(version, DownloadConversions.VersionOf(DownloadConversions.IdOf(new MediaFileState(id, 1000, when), new DownloadTarget(720, [1, 2]))));
    }

    [Fact]
    public void Ids_name_the_file_state_and_the_target_and_nothing_else_passes()
    {
        var file = new MediaFileState(Guid.Parse("0f0e0d0c-0b0a-0908-0706-050403020100"), 0x1234, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        var id = DownloadConversions.IdOf(file, new DownloadTarget(720, [3, 1, 3]));
        Assert.EndsWith("-720-a1.3", id);
        Assert.True(DownloadConversions.IsId(id));
        Assert.True(DownloadConversions.IsId(DownloadConversions.IdOf(file, new DownloadTarget(null, []))));
        Assert.EndsWith("-copy", DownloadConversions.IdOf(file, new DownloadTarget(null, [])));
        Assert.False(DownloadConversions.IsId("../../etc/passwd"));
        Assert.False(DownloadConversions.IsId(id + "/x"));
        Assert.False(DownloadConversions.IsId(""));
    }

    [Fact]
    public void Mp4_holds_dolby_digital_but_not_dts_or_truehd()
    {
        Assert.True(DownloadTarget.CanCopy("eac3"));
        Assert.True(DownloadTarget.CanCopy("aac"));
        Assert.False(DownloadTarget.CanCopy("dts"));
        Assert.False(DownloadTarget.CanCopy("truehd"));
        Assert.False(DownloadTarget.CanCopy("pcm_s16le"));
    }
}

/// <summary>Real conversions of a generated file with the portable ffmpeg (<c>npm run get-ffmpeg</c>).</summary>
[Trait("Category", "Media")]
public sealed class DownloadConversionsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "swc-downloads-" + Guid.NewGuid().ToString("N"));
    private readonly string? _ffmpegDir = FindFfmpeg();

    public DownloadConversionsTests() => Directory.CreateDirectory(_dir);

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

    private DownloadConversions Conversions(TranscodeSlots? slots = null, int maxTranscodes = 2) => new(
        new FfmpegLocator(_ffmpegDir), _ => Task.FromResult(new TranscodeCapability(TranscodeEncoder.Cpu, null, maxTranscodes)),
        slots ?? new TranscodeSlots(), new StroopwafelCastPaths(Path.Combine(_dir, "data")), new CapturingLogger<DownloadConversions>())
    {
        SlotPoll = TimeSpan.FromMilliseconds(100),
    };

    /// <summary>A 1080p film of 3 s with Dolby Digital and MP2 sound, as the scan would describe it.</summary>
    private async Task<PlaybackSource> FilmAsync()
    {
        var path = Path.Combine(_dir, "Made Up Film (2001).mkv");
        // Two chapters: a download leaves them out (an MP4 chapter track stops Media3 seeking), so no third kind of stream.
        var chapters = Path.Combine(_dir, "chapters.txt");
        await File.WriteAllTextAsync(chapters,
            ";FFMETADATA1\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=1500\ntitle=One\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=1500\nEND=3000\ntitle=Two\n");
        await RunAsync("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=25", "-f", "lavfi", "-i", "sine=f=440",
            "-f", "lavfi", "-i", "sine=f=660", "-i", chapters, "-t", "3", "-map", "0", "-map", "1", "-map", "2", "-map_chapters", "3",
            "-c:v", "libx264", "-preset", "ultrafast",
            "-c:a:0", "ac3", "-c:a:1", "mp2", "-metadata:s:a:0", "language=eng", "-metadata:s:a:1", "language=nld", path);
        var info = new FileInfo(path);
        var file = new MediaFile
        {
            RelativePath = Path.GetFileName(path), Container = "mkv", Size = info.Length, ModifiedAt = info.LastWriteTimeUtc,
            DurationTicks = TimeSpan.FromSeconds(3).Ticks,
        };
        return new PlaybackSource(file, path, [
            new(0, "video", "h264", "High", null, null, true, false, null, null, 1920, 1080, 8, "yuv420p", null, FrameRate: 25, FieldOrder: "progressive"),
            new(1, "audio", "ac3", null, "eng", null, true, false, 1, "mono", null, null, null, null, null),
            new(2, "audio", "mp2", null, "nld", null, false, false, 1, "mono", null, null, null, null, null),
        ]);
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

    private static async Task<DownloadStatus> ReadyAsync(DownloadConversions conversions, string id)
    {
        for (var i = 0; i < 600; i++)
        {
            var status = conversions.Status(id);
            Assert.NotNull(status);
            Assert.True(status.State != DownloadState.Failed, status.Message);
            if (status.State is DownloadState.Ready) return status;
            await Task.Delay(100);
        }
        throw new TimeoutException("The conversion didn't finish in a minute.");
    }

    [Fact]
    public async Task A_smaller_size_is_a_fragmented_mp4_with_every_audio_track_its_attempt_and_version()
    {
        NeedFfmpeg();
        await using var conversions = Conversions();
        var source = await FilmAsync();
        var first = conversions.Request(source, new DownloadTarget(720, []));
        Assert.Equal(first.Id, conversions.Request(source, new DownloadTarget(720, [])).Id); // asked twice: one conversion

        var done = await ReadyAsync(conversions, first.Id);
        Assert.Equal(DownloadState.Ready, done.State);
        var path = conversions.ReadyPath(first.Id)!;
        Assert.Equal(new FileInfo(path).Length, done.Bytes);
        Assert.Matches("^[0-9a-f]{12}$", done.Attempt);
        Assert.Equal($"{first.Id}.{done.Attempt}.mp4", Path.GetFileName(path));
        Assert.Equal(FileVersion.Of(source.File.Id, source.File.Size, source.File.ModifiedAt), done.Version);
        Assert.StartsWith(done.Version + "-", first.Id);

        using var probe = JsonDocument.Parse(await RunAsync("ffprobe", "-v", "error", "-show_streams", "-of", "json", path));
        var streams = probe.RootElement.GetProperty("streams").EnumerateArray().ToList();
        Assert.Equal(720, streams[0].GetProperty("height").GetInt32());
        Assert.Equal(["h264", "ac3", "aac"], streams.Select(s => s.GetProperty("codec_name").GetString()));
        Assert.Equal("nld", streams[2].GetProperty("tags").GetProperty("language").GetString());
        var boxes = Boxes(path);
        Assert.Equal(["ftyp", "moov", "moof", "mdat"], boxes.Take(4)); // the header, then fragments: readable while it grows
        Assert.True(boxes.Count(b => b == "moof") >= 2);

        // After a restart the file is found again, with its attempt, and removing it takes it away.
        await using var restarted = Conversions();
        var again = restarted.Request(source, new DownloadTarget(720, []));
        Assert.Equal((DownloadState.Ready, done.Attempt), (again.State, again.Attempt));
        Assert.Equal(path, restarted.File(first.Id)!.Path);
        Assert.True(await restarted.RemoveAsync(first.Id));
        Assert.False(File.Exists(path));
        Assert.Null(restarted.Status(first.Id));
        Assert.Null(restarted.File(first.Id));

        // Made again, it's another attempt: the app drops what it had of the first.
        var remade = await ReadyAsync(restarted, restarted.Request(source, new DownloadTarget(720, [])).Id);
        Assert.Equal(DownloadState.Ready, remade.State);
        Assert.NotEqual(done.Attempt, remade.Attempt);
    }

    /// <summary>
    /// The made-up test DVD (scripts/make-test-dvd.sh): its main title of 12 s with English and German sound (AC-3), as
    /// the server reads it for playback.
    /// </summary>
    private async Task<PlaybackSource> DiscAsync()
    {
        foreach (var tool in new[] { "dvdauthor", "spumux", "genisoimage" })
            if (!ToolOnPath(tool))
            {
                if (TestEnvironment.ToolsRequired) Assert.Fail($"{tool} is missing (apt install dvdauthor genisoimage).");
                Assert.Skip($"{tool} is missing (apt install dvdauthor genisoimage).");
            }
        var root = new DirectoryInfo(_ffmpegDir!).Parent!.Parent!.FullName;
        var psi = new ProcessStartInfo("bash") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { Path.Combine(root, "scripts", "make-test-dvd.sh"), Path.Combine(_dir, "dvd") }) psi.ArgumentList.Add(arg);
        using (var process = Process.Start(psi)!)
        {
            var errors = process.StandardError.ReadToEndAsync();
            _ = process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, await errors);
        }
        var path = Path.Combine(_dir, "dvd", "Test Disc.iso");
        var info = new FileInfo(path);
        var (source, disc) = new DvdCatalog().Get(path, info.Length, info.LastWriteTimeUtc);
        var main = DvdProbe.MainTitle(disc)!.Value;
        var probe = DvdProbe.ForTitle(disc, main);
        var duration = (probe.DurationTicks ?? 0) / (double)TimeSpan.TicksPerSecond;
        var file = new MediaFile
        {
            RelativePath = "Test Disc.iso", Container = "dvd", Size = info.Length, ModifiedAt = info.LastWriteTimeUtc,
            DurationTicks = probe.DurationTicks,
        };
        return new PlaybackSource(file, path, probe.Streams, new DiscTitle(source, disc, main, true, duration, []));
    }

    private static bool ToolOnPath(string tool) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Any(d => File.Exists(Path.Combine(d, tool)));

    [Fact]
    public async Task A_disc_is_its_main_title_transcoded_with_every_audio_track_and_its_languages()
    {
        NeedFfmpeg();
        var source = await DiscAsync();
        await using var conversions = Conversions();
        Assert.Throws<RemuxException>(() => conversions.Request(source, new DownloadTarget(null, [])));

        var done = await ReadyAsync(conversions, conversions.Request(source, new DownloadTarget(480, [])).Id);
        var path = conversions.ReadyPath(done.Id)!;
        using var probe = JsonDocument.Parse(await RunAsync("ffprobe", "-v", "error", "-show_streams", "-show_format", "-of", "json", path));
        var streams = probe.RootElement.GetProperty("streams").EnumerateArray().ToList();
        // AC-3 is copied (an MP4 holds it), each track in the disc's order with its language.
        Assert.Equal(["h264", "ac3", "ac3"], streams.Select(s => s.GetProperty("codec_name").GetString()));
        Assert.Equal(["eng", "deu"], streams.Skip(1).Select(s =>
            s.TryGetProperty("tags", out var tags) && tags.TryGetProperty("language", out var language) ? language.GetString() : null));
        var seconds = double.Parse(probe.RootElement.GetProperty("format").GetProperty("duration").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(seconds, source.Duration - 1, source.Duration + 1);
    }

    [Fact]
    public async Task A_disc_title_without_the_sound_track_asked_for_streams_one_it_has()
    {
        NeedFfmpeg();
        var disc = (await DiscAsync()).Disc!;
        var vts = disc.Disc.TitleSet(disc.Title.Vts);
        // The extra's program chain lists German too (dvdauthor gives every title the title set's tracks), but its
        // video carries English only: German (logical 1) is asked for, English (AC-3 substream 0x80) comes.
        Assert.NotNull(vts.Pgcs[2].AudioStreams[1]);
        using var stream = new DvdTitleStream(disc.Source, vts, 3, 1, 0);
        var substreams = new HashSet<int>();
        var sector = new byte[DvdSource.SectorSize];
        while (stream.ReadAtLeast(sector, sector.Length, throwOnEndOfStream: false) == sector.Length)
            foreach (var p in ProgramStream.Packets(sector))
                if (p.IsPrivate1) substreams.Add(p.SubstreamId);
        Assert.Equal([0x80], substreams);

        // The film has both: what's asked for is what comes.
        using var film = new DvdTitleStream(disc.Source, vts, disc.Title.Pgcn, 1, 0);
        substreams.Clear();
        while (film.ReadAtLeast(sector, sector.Length, throwOnEndOfStream: false) == sector.Length)
            foreach (var p in ProgramStream.Packets(sector))
                if (p.IsPrivate1) substreams.Add(p.SubstreamId);
        Assert.Equal([0x81], substreams);
    }

    [Fact]
    public async Task A_ready_conversion_with_two_tracks_converted_is_found_again()
    {
        NeedFfmpeg();
        await using var conversions = Conversions();
        var source = await FilmAsync();
        // Its id holds a dot ("…-720-a1.2"): the attempt is still read from the file's name.
        var first = conversions.Request(source, new DownloadTarget(720, [1, 2]));
        Assert.EndsWith("-720-a1.2", first.Id);
        var done = await ReadyAsync(conversions, first.Id);
        var again = conversions.Request(source, new DownloadTarget(720, [1, 2]));
        Assert.Equal((DownloadState.Ready, done.Attempt), (again.State, again.Attempt));
        Assert.Matches("^[0-9a-f]{12}$", again.Attempt);
    }

    [Fact]
    public async Task A_conversion_that_stops_short_of_the_end_is_not_ready()
    {
        // ffmpeg stopped by a signal closes the file and can exit 0: that mustn't pass for the whole film.
        NeedFfmpeg();
        await using var conversions = Conversions();
        var source = await FilmAsync();
        source.File.DurationTicks = TimeSpan.FromSeconds(30).Ticks; // the library says 30 s; the file has 3
        var id = conversions.Request(source, new DownloadTarget(720, [])).Id;
        DownloadStatus? status = null;
        for (var i = 0; i < 600 && status?.State is not (DownloadState.Failed or DownloadState.Ready); i++)
        {
            await Task.Delay(100);
            status = conversions.Status(id);
        }
        Assert.Equal(DownloadState.Failed, status!.State);
        Assert.Matches("ffmpeg stopped at 0:00:0[0-3] of 0:00:30", status.Message);
        Assert.Null(conversions.ReadyPath(id));
    }

    [Fact]
    public async Task A_copy_converts_only_the_tracks_asked_for()
    {
        NeedFfmpeg();
        await using var conversions = Conversions();
        var source = await FilmAsync();
        var status = await ReadyAsync(conversions, conversions.Request(source, new DownloadTarget(null, [1])).Id);
        Assert.Equal(DownloadState.Ready, status.State);
        using var probe = JsonDocument.Parse(await RunAsync("ffprobe", "-v", "error", "-show_streams", "-of", "json", conversions.ReadyPath(status.Id)!));
        var streams = probe.RootElement.GetProperty("streams").EnumerateArray().ToList();
        Assert.Equal(1080, streams[0].GetProperty("height").GetInt32());
        Assert.Equal(["h264", "aac", "aac"], streams.Select(s => s.GetProperty("codec_name").GetString())); // ac3 asked, mp2 can't stay
    }

    [Fact]
    public async Task A_transcode_waits_while_only_one_slot_is_free_for_people_watching()
    {
        NeedFfmpeg();
        var slots = new TranscodeSlots();
        await using var conversions = Conversions(slots, maxTranscodes: 2);
        var source = await FilmAsync();
        var watching = slots.TryTake(2);
        Assert.NotNull(watching);
        var id = conversions.Request(source, new DownloadTarget(480, [])).Id;
        await Task.Delay(500);
        Assert.Equal(DownloadState.Queued, conversions.Status(id)!.State);
        Assert.Null(conversions.Status(id)!.Attempt); // no run yet
        Assert.Null(conversions.File(id)!.Path);
        watching.Dispose();
        Assert.Equal(DownloadState.Ready, (await ReadyAsync(conversions, id)).State);
        Assert.Equal(0, slots.Running);
    }

    [Fact]
    public async Task Ready_files_go_after_three_days()
    {
        NeedFfmpeg();
        await using var conversions = Conversions();
        var source = await FilmAsync();
        var id = (await ReadyAsync(conversions, conversions.Request(source, new DownloadTarget(null, [])).Id)).Id;
        conversions.Trim();
        var path = conversions.ReadyPath(id)!;
        Assert.True(File.Exists(path));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow - TimeSpan.FromDays(4));
        conversions.Trim();
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Whole_mp4s_from_before_fragments_go_on_first_use()
    {
        NeedFfmpeg();
        var dir = Path.Combine(_dir, "data", "cache", "downloads");
        Directory.CreateDirectory(dir);
        var old = Path.Combine(dir, $"{new string('a', 32)}-1f-2e-720.mp4");
        await File.WriteAllTextAsync(old, "a faststart MP4 the app can't take");
        var dotted = Path.Combine(dir, $"{new string('a', 32)}-1f-2e-720-a1.2.mp4");
        await File.WriteAllTextAsync(dotted, "another, its id with a dot");
        await using var conversions = Conversions();
        conversions.Request(await FilmAsync(), new DownloadTarget(null, []));
        Assert.False(File.Exists(old));
        Assert.False(File.Exists(dotted));
    }

    /// <summary>The top-level boxes of an MP4, in order.</summary>
    private static List<string> Boxes(string path)
    {
        using var file = File.OpenRead(path);
        var types = new List<string>();
        var head = new byte[16];
        while (file.Position < file.Length)
        {
            var start = file.Position;
            file.ReadExactly(head, 0, 8);
            long size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(head);
            if (size == 1)
            {
                file.ReadExactly(head, 8, 8);
                size = (long)System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(head.AsSpan(8));
            }
            types.Add(System.Text.Encoding.ASCII.GetString(head, 4, 4));
            file.Position = start + size;
        }
        return types;
    }
}
