using System.Diagnostics;
using System.Text.Json;
using StroopwafelCast.Core.Configuration;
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
    public void A_copy_keeps_every_audio_track_and_writes_an_mp4_with_its_index_in_front()
    {
        var args = Remuxer.Arguments(Whole("mkv", convertFirst: true));
        Assert.Equal(["-map", "0:0", "-map", "0:1", "-map", "0:2", "-c:v", "copy"], args.Skip(args.IndexOf("-map")).Take(8));
        Assert.Equal(["-c:a:0", "aac", "-b:a:0", "192k", "-ac:a:0", "2", "-c:a:1", "copy"], args.Skip(args.IndexOf("-c:a:0")).Take(8));
        Assert.Equal("+faststart", args[args.IndexOf("-movflags") + 1]);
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
            if (status.State is DownloadState.Ready or DownloadState.Failed) return status;
            await Task.Delay(100);
        }
        throw new TimeoutException("The conversion didn't finish in a minute.");
    }

    [Fact]
    public async Task A_smaller_size_is_a_whole_mp4_with_every_audio_track_and_its_index_in_front()
    {
        NeedFfmpeg();
        await using var conversions = Conversions();
        var source = await FilmAsync();
        var first = conversions.Request(source, new DownloadTarget(720, []));
        Assert.Equal(first.Id, conversions.Request(source, new DownloadTarget(720, [])).Id); // asked twice: one conversion

        var done = await ReadyAsync(conversions, first.Id);
        Assert.Equal(DownloadState.Ready, done.State);
        var path = conversions.PathOf(first.Id);
        Assert.Equal(new FileInfo(path).Length, done.Bytes);

        using var probe = JsonDocument.Parse(await RunAsync("ffprobe", "-v", "error", "-show_streams", "-of", "json", path));
        var streams = probe.RootElement.GetProperty("streams").EnumerateArray().ToList();
        Assert.Equal(720, streams[0].GetProperty("height").GetInt32());
        Assert.Equal(["h264", "ac3", "aac"], streams.Select(s => s.GetProperty("codec_name").GetString()));
        Assert.Equal("nld", streams[2].GetProperty("tags").GetProperty("language").GetString());
        var head = new byte[64];
        await using (var file = File.OpenRead(path)) await file.ReadExactlyAsync(head);
        Assert.Contains("moov", System.Text.Encoding.ASCII.GetString(head)); // the index right after ftyp

        // After a restart the file is found again, and removing it takes it away.
        await using var restarted = Conversions();
        Assert.Equal(DownloadState.Ready, restarted.Request(source, new DownloadTarget(720, [])).State);
        Assert.True(await restarted.RemoveAsync(first.Id));
        Assert.False(File.Exists(path));
        Assert.Null(restarted.Status(first.Id));
    }

    [Fact]
    public async Task A_copy_converts_only_the_tracks_asked_for()
    {
        NeedFfmpeg();
        await using var conversions = Conversions();
        var source = await FilmAsync();
        var status = await ReadyAsync(conversions, conversions.Request(source, new DownloadTarget(null, [1])).Id);
        Assert.Equal(DownloadState.Ready, status.State);
        using var probe = JsonDocument.Parse(await RunAsync("ffprobe", "-v", "error", "-show_streams", "-of", "json", conversions.PathOf(status.Id)));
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
        Assert.True(File.Exists(conversions.PathOf(id)));
        File.SetLastWriteTimeUtc(conversions.PathOf(id), DateTime.UtcNow - TimeSpan.FromDays(4));
        conversions.Trim();
        Assert.False(File.Exists(conversions.PathOf(id)));
    }
}
