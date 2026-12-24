using System.Diagnostics;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Tests.Support;
using Xunit;

namespace StroopwafelCast.Tests.Playback;

/// <summary>Where a copied stream can start: the packet the index points to is the keyframe that a window of packets gives.</summary>
public sealed class KeyframeLookupTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("keyframes").FullName;
    private readonly string? _ffmpegDir = FindFfmpeg();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Only_a_keyframe_at_or_before_the_time_counts()
    {
        Assert.Equal(4, PlaybackService.LastKeyframe("2.000000,K__\n4.000000,K__\n5.000000,___\n6.000000,K__\n", 5.5));
        Assert.Null(PlaybackService.LastKeyframe("6.000000,K__\n", 5.5));
        Assert.Null(PlaybackService.LastKeyframe("5.000000,___\n", 5.5));
        Assert.Null(PlaybackService.LastKeyframe("N/A,K__\n", 5.5));
        Assert.Null(PlaybackService.LastKeyframe("", 5.5));
    }

    [Theory]
    [Trait("Category", "Media")]
    [InlineData("mkv")]
    [InlineData("mp4")]
    public async Task One_packet_gives_the_same_keyframe_as_a_window(string container)
    {
        if (_ffmpegDir is null && TestEnvironment.ToolsRequired) Assert.Fail("ffmpeg is missing (.tools/ffmpeg).");
        Assert.SkipWhen(_ffmpegDir is null, "ffmpeg is missing (npm run get-ffmpeg).");
        var path = Path.Combine(_dir, "Made Up Film (2001)." + container);
        await RunAsync("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=25", "-f", "lavfi", "-i", "sine=f=440",
            "-t", "30", "-c:v", "libx264", "-preset", "veryfast", "-g", "50", "-sc_threshold", "0", "-c:a", "aac", path);

        foreach (var at in new[] { 1.0, 3.99, 4.0, 11.3, 17.96, 29.0 })
        {
            var one = await RunAsync("ffprobe", PlaybackService.KeyframeArguments(path, 0, at, 0));
            var window = await RunAsync("ffprobe", PlaybackService.KeyframeArguments(path, 0, at, 6));
            var keyframe = PlaybackService.LastKeyframe(one, at);
            Assert.Equal(Math.Floor(at / 2) * 2, keyframe!.Value, 0.05);
            Assert.Equal(PlaybackService.LastKeyframe(window, at), keyframe);
            Assert.Single(one.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        }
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
}
