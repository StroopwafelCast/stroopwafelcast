using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using StroopwafelCast.Core.LiveTv.Hls;
using StroopwafelCast.Core.LiveTv.Tuners.Si;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Tests.LiveTv.Teletext;
using StroopwafelCast.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using static StroopwafelCast.Tests.LiveTv.Teletext.TeletextWriter;

namespace StroopwafelCast.Tests.LiveTv;

/// <summary>
/// A made-up channel through a real conversion with the portable ffmpeg (<c>npm run get-ffmpeg</c>): the picture is
/// black and turns white while a subtitle shows, so the two can be compared. ffmpeg muxed it, so its teletext is well
/// ahead of its clock.
/// </summary>
[Trait("Category", "Media")]
public sealed partial class LiveSubtitlesStreamTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "swc-live-" + Guid.NewGuid().ToString("N"));
    private readonly FfmpegLocator _tools = new(FindFfmpeg());

    public LiveSubtitlesStreamTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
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

    /// <summary>A channel that sends a stream and then another one, after a lost signal or right away.</summary>
    private sealed class MadeUpChannel(string folder, ConversionHost host, byte[] first, byte[] second, bool lost)
        : LiveConversion(folder, "Made up", host, new ConversionSettings(30, 8000, TimeSpan.FromSeconds(20)), queueItems: 256)
    {
        protected override string Origin => "from a test";

        protected override Task<ConversionInput> OpenAsync(CancellationToken ct)
        {
            _ = SendAsync();
            return Task.FromResult<ConversionInput>(new ConversionInput.Piped(() => new InvalidOperationException("Nothing came.")));
        }

        private async Task SendAsync()
        {
            await SendAsync(first);
            if (lost)
            {
                await Task.Delay(1500);
                InputLost();
                await Task.Delay(600);
                InputBack();
                await Task.Delay(600);
            }
            else await FirstSegment; // the server has looked at the start by then
            await SendAsync(second);
        }

        private async Task SendAsync(byte[] stream)
        {
            foreach (var chunk in stream.Chunk(188 * 50))
            {
                await WriteAsync(chunk, CancellationToken.None);
                await Task.Delay(2);
            }
        }

        protected override ValueTask CloseAsync() => ValueTask.CompletedTask;
    }

    [GeneratedRegex(@"black_start:(\S+) black_end:(\S+)")]
    private static partial Regex Black();

    [GeneratedRegex(@"MPEGTS:(\d+),")]
    private static partial Regex MpegTs();

    private async Task<string> FfmpegAsync(params string[] args)
    {
        var psi = new ProcessStartInfo(_tools.FfmpegPath!) { RedirectStandardError = true };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi)!;
        var errors = await process.StandardError.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        Assert.True(process.ExitCode == 0, errors);
        return errors;
    }

    private async Task<byte[]> ChannelAsync(bool teletext, int clock)
    {
        // Text from 5 to 7 s; an empty page every second besides.
        var pages = Enumerable.Range(0, 16).Where(s => s != 6)
            .Select(s => ((double)s, s == 5 ? Payload(Header(0x888), Row(0x888, 22, Yellow + Box + "Licht!" + Unbox)) : Payload(Header(0x888))));
        var text = Path.Combine(_dir, "text.ts");
        await File.WriteAllBytesAsync(text, TeletextWriter.Stream(pages), Ct);
        var path = Path.Combine(_dir, "channel.ts");
        await FfmpegAsync(["-nostdin", "-v", "error", "-y", "-f", "lavfi", "-i", "color=black:size=320x180:rate=25:d=16,drawbox=color=white:t=fill:enable='between(t,5,6.97)',format=yuv420p",
            "-f", "lavfi", "-i", "sine=f=440:r=48000:d=16", "-fix_teletext_pts", "0", "-i", text, "-map", "0:v", "-map", "1:a", .. teletext ? new[] { "-map", "2:s", "-c:s", "copy" } : [],
            "-c:v", "libx264", "-preset", "veryfast", "-g", "25", "-c:a", "mp2", "-output_ts_offset", $"{clock}", "-f", "mpegts", path]);
        return await File.ReadAllBytesAsync(path, Ct);
    }

    /// <summary>
    /// The first two teletext packets before all picture and sound: ffmpeg only corrects the clock from those on, so
    /// after a jump these still have the wrong time. (It drops the first one: its packet counter doesn't go on.)
    /// </summary>
    private static byte[] TeletextFirst(byte[] stream)
    {
        List<byte[]> ahead = [], rest = [];
        var started = 0;
        foreach (var packet in stream.Chunk(TsPacket.Size))
        {
            var teletext = TsPacket.Pid(packet) == 0x102;
            if (teletext && TsPacket.PayloadUnitStart(packet)) started++;
            (teletext && started <= 2 ? ahead : rest).Add(packet);
        }
        Assert.True(started > 2);
        return [.. ahead.Concat(rest).SelectMany(p => p)];
    }

    /// <param name="jump">How far the broadcast's clock jumps halfway (s), without a lost signal; null: the signal is lost instead.</param>
    private async Task<MadeUpChannel> StartAsync(bool teletext, int? jump = null)
    {
        if (_tools.FfmpegPath is null || FindFfmpeg() is null)
        {
            if (TestEnvironment.ToolsRequired) Assert.Fail("ffmpeg is missing (.tools/ffmpeg).");
            Assert.Skip("ffmpeg is missing (npm run get-ffmpeg).");
        }
        var first = await ChannelAsync(teletext, 80_000);
        var second = jump is { } seconds ? TeletextFirst(await ChannelAsync(teletext, 80_016 + seconds)) : first;
        var channel = new MadeUpChannel(Path.Combine(_dir, "live"),
            new ConversionHost(_tools, null!, new TranscodeSlots(), TimeProvider.System, NullLogger.Instance), first, second, lost: jump is null);
        channel.Start();
        await channel.FirstSegment.WaitAsync(Ct);
        return channel;
    }

    [Fact]
    public async Task A_subtitle_shows_with_its_picture_also_after_the_signal_was_lost()
    {
        var channel = await StartAsync(teletext: true);
        try
        {
            Assert.True(channel.HasTeletext);
            Assert.Contains("NAME=\"Dutch\"", await channel.TextAsync(LiveSubtitles.MasterName, Ct));

            // Both runs of the channel: the playlist has a break between them.
            var runs = await RunsAsync(channel, r => r.Length == 2 && r[1].Length >= 6);
            Assert.Equal(2, runs.Length);
            Assert.True(channel.HasSubtitles);
            foreach (var run in runs) await CompareAsync(channel, run, subtitles: 1);
        }
        finally
        {
            await channel.StopAsync("the test is done");
        }
    }

    [Theory]
    [InlineData(30)]
    [InlineData(-60)]
    public async Task A_subtitle_shows_with_its_picture_after_the_clock_jumped(int jump)
    {
        var channel = await StartAsync(teletext: true, jump);
        try
        {
            var runs = await RunsAsync(channel, r => r[0].Length >= 14);
            await CompareAsync(channel, Assert.Single(runs), subtitles: 2);
        }
        finally
        {
            await channel.StopAsync("the test is done");
        }
    }

    [Fact]
    public async Task A_channel_without_teletext_has_no_subtitle_track()
    {
        var channel = await StartAsync(teletext: false);
        Assert.False(channel.HasTeletext);
        Assert.Null(await channel.TextAsync(LiveSubtitles.MasterName, Ct));
        await channel.StopAsync("the test is done");
    }

    /// <summary>The names of the subtitle files in the playlist, for each ffmpeg, once there are enough.</summary>
    private static async Task<string[][]> RunsAsync(MadeUpChannel channel, Func<string[][], bool> enough)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            await Task.Delay(200, Ct);
            var playlist = await channel.TextAsync(LiveSubtitles.PlaylistName, Ct);
            var runs = playlist!.Split("#EXT-X-DISCONTINUITY\n").Select(r => r.Split('\n').Where(l => l.EndsWith(".vtt")).ToArray()).ToArray();
            if (enough(runs) || clock.Elapsed > TimeSpan.FromSeconds(30)) return runs;
        }
    }

    private async Task CompareAsync(MadeUpChannel channel, string[] run, int subtitles)
    {
        // Where the picture is white, on the segments' own clock.
        var whole = Path.Combine(_dir, "run.ts");
        await using (var file = File.Create(whole))
            foreach (var name in run) await file.WriteAsync(await File.ReadAllBytesAsync(Path.Combine(channel.Folder, Path.ChangeExtension(name, ".ts")), Ct), Ct);
        var found = await FfmpegAsync("-nostdin", "-v", "info", "-copyts", "-i", whole, "-an", "-vf", "blackdetect=d=0.2:pix_th=0.5", "-f", "null", "-");
        var black = Black().Matches(found);
        Assert.True(black.Count == subtitles + 1, $"{run.Length} segments: {found}");

        // Where the subtitles are, from the WebVTT files as a player reads them.
        var cues = new List<(double Start, double End, string Text)>();
        foreach (var name in run)
        {
            var vtt = await channel.TextAsync(name, Ct);
            var offset = long.Parse(MpegTs().Match(vtt!).Groups[1].Value, CultureInfo.InvariantCulture) / 90_000d;
            foreach (var cue in vtt!.Split("\n\n")[1..])
            {
                var lines = cue.Trim().Split('\n');
                var times = lines[0].Split(" --> ").Select(t => offset + TimeSpan.Parse(t, CultureInfo.InvariantCulture).TotalSeconds).ToArray();
                cues.Add((times[0], times[1], lines[1]));
            }
        }
        Assert.All(cues, c => Assert.Equal("<c.yellow>Licht!</c>", c.Text));

        for (var i = 0; i < subtitles; i++)
        {
            var (from, until) = (Seconds(black[i].Groups[2].Value), Seconds(black[i + 1].Groups[1].Value));
            Assert.Equal(2, until - from, 0.05);
            var here = cues.Where(c => c.End > from - 3 && c.Start < until + 3).ToList();
            Assert.True(here.Count > 0, $"No cues from {from} to {until}, only {string.Join(' ', cues)}.");
            Assert.Equal(from, here[0].Start, 0.05);
            Assert.Equal(until, here[^1].End, 0.05);
            foreach (var (one, next) in here.Zip(here.Skip(1))) Assert.Equal(one.End, next.Start, 0.002); // cut at a segment, without a gap
        }
    }

    private static double Seconds(string value) => double.Parse(value, CultureInfo.InvariantCulture);
}
