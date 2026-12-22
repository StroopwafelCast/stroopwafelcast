using System.Diagnostics;
using StroopwafelCast.Core.Discs;
using StroopwafelCast.Core.IO;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Trickplay;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace StroopwafelCast.Core.Images;

/// <summary>
/// Takes a frame out of a video for an episode or extra without a picture (<see cref="Entities.ArtworkSource.Frame"/>) or a disc's
/// extra (<see cref="Discs.DiscExtras"/>). It reads one keyframe per try, as the seek previews do (<see cref="TrickplayPlan"/>). Videos are opened read-only.
/// </summary>
public sealed class VideoFrames(FfmpegLocator locator, ILogger<VideoFrames> logger)
{
    private const int MaxSide = 1280;
    private const int Quality = 88;

    /// <summary>The average brightness (0–255) below which a frame is a fade or a night scene: a later one is tried.</summary>
    public const double Dark = 28;

    /// <summary>Where a frame is taken, as parts of the video: past the intro, before the end gives much away. The start only
    /// when those gave nothing: a short video can have one keyframe, its first.</summary>
    private static readonly double[] Moments = [0.2, 0.35, 0.5, 0];

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    /// <summary>A season page asks for many at once: the disk and the CPU get a few at a time.</summary>
    private readonly SemaphoreSlim _limit = new(3);

    public bool Available => locator.FfmpegPath is not null;

    /// <summary>Saves a frame of the video as JPEG: the first that isn't dark, else the brightest. False when there's none.</summary>
    public Task<bool> SaveAsync(string path, string? container, ProbeStream video, double duration, string destination, CancellationToken ct)
    {
        var quick = TrickplayPlan.QuickOpen(container);
        return SaveAsync(path, video, duration, MaxSide, destination, async (ffmpeg, at, filters, size) =>
        {
            var frame = quick ? await GrabAsync(ffmpeg, TrickplayPlan.Arguments(path, video, at, filters, quick: true), size, null, ct) : null;
            if (frame is not null) return frame;
            // Its header didn't tell ffmpeg enough: the usual open.
            quick = false;
            return await GrabAsync(ffmpeg, TrickplayPlan.Arguments(path, video, at, filters), size, null, ct);
        }, ct);
    }

    /// <summary>
    /// The same of a disc's video: <paramref name="open"/> gives the disc's stream from a moment (seconds), in ffmpeg's
    /// <paramref name="format"/>, which goes to its stdin.
    /// </summary>
    public Task<bool> SaveDiscAsync(string path, Func<double, Stream> open, string format, ProbeStream video, double duration, int maxSide,
        string destination, CancellationToken ct) =>
        SaveAsync(path, video, duration, maxSide, destination, (ffmpeg, at, filters, size) =>
            GrabAsync(ffmpeg, TrickplayPlan.DiscArguments(filters, format), size, () => open(at), ct), ct);

    private async Task<bool> SaveAsync(string path, ProbeStream video, double duration, int maxSide, string destination,
        Func<string, double, string, int, Task<byte[]?>> grab, CancellationToken ct)
    {
        if (locator.FfmpegPath is not { } ffmpeg) return false;
        var (shownWidth, shownHeight) = TranscodePlan.DisplaySize(video);
        var longest = Math.Max(shownWidth, shownHeight);
        var (width, height) = TrickplayPlan.Size(video, longest > 0 ? Math.Min(longest, maxSide) : maxSide);
        var filters = TrickplayPlan.Filters(video, width, height);
        await _limit.WaitAsync(ct);
        try
        {
            byte[]? best = null;
            var brightest = -1.0;
            foreach (var moment in Moments)
            {
                if (moment == 0 && best is not null) break;
                if (await grab(ffmpeg, duration * moment, filters, width * height * 4) is not { } frame) continue;
                var brightness = Brightness(frame);
                if (brightness > brightest) (best, brightest) = (frame, brightness);
                if (brightness >= Dark) break;
            }
            if (best is null)
            {
                logger.LogWarning("No picture from {Path}: ffmpeg gave no frame", path);
                return false;
            }
            Write(best, width, height, destination);
            return true;
        }
        finally
        {
            _limit.Release();
        }
    }

    /// <summary>The average brightness of RGBA pixels, 0–255 (every 16th pixel is plenty).</summary>
    public static double Brightness(ReadOnlySpan<byte> rgba)
    {
        double sum = 0;
        var count = 0;
        for (var i = 0; i + 3 < rgba.Length; i += 64, count++)
            sum += 0.2126 * rgba[i] + 0.7152 * rgba[i + 1] + 0.0722 * rgba[i + 2];
        return count == 0 ? 0 : sum / count;
    }

    private static void Write(byte[] rgba, int width, int height, string destination)
    {
        using var image = SKImage.FromPixelCopy(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque), rgba);
        using var jpeg = image.Encode(SKEncodedImageFormat.Jpeg, Quality);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temp = destination + $".{Guid.NewGuid():N}.tmp";
        using (var output = File.Create(temp))
            jpeg.SaveTo(output);
        SharedFile.Replace(temp, destination);
    }

    /// <summary>One frame as raw RGBA (of a disc: from the stream <paramref name="disc"/> opens); null when ffmpeg gives none.</summary>
    private static async Task<byte[]?> GrabAsync(string ffmpeg, List<string> arguments, int size, Func<Stream>? disc, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(ffmpeg)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = disc is not null, UseShellExecute = false,
        };
        foreach (var arg in arguments) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi.Utf8()) ?? throw new InvalidOperationException("Could not start ffmpeg.");
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        var feed = disc is null ? Task.FromResult<string?>(null) : Task.Run(() => DiscFeed.Run(process, disc, timeout.Token), CancellationToken.None);
        try
        {
            var frame = new byte[size];
            var read = await process.StandardOutput.BaseStream.ReadAtLeastAsync(frame, size, throwOnEndOfStream: false, timeout.Token);
            await process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            await errors;
            if (await feed is { } error) throw new IOException(error);
            return read == size ? frame : null;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            await feed;
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }
}
