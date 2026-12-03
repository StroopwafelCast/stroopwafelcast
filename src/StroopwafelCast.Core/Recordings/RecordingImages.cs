using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Images;
using SkiaSharp;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Recordings;

/// <summary>
/// A recording's pictures, kept in data/images/recordings (named by their contents, swept when unused by
/// <see cref="ImageStore.SweepAsync"/>): the guide's picture of the programme, and a frame of the recording itself.
/// </summary>
public sealed class RecordingImages(StroopwafelCastPaths paths)
{
    private const int MaxWidth = 1280, MaxHeight = 1280, MaxSource = 10_000;

    public sealed record Saved(string RelativePath, string Hash, int Width, int Height);

    /// <summary>The picture scaled to fit 1280×1280 and saved as JPEG; null when Skia can't read it.</summary>
    public Saved? Save(byte[] bytes)
    {
        using var codec = SKCodec.Create(new MemoryStream(bytes));
        if (codec is null) return null;
        if (codec.Info.Width <= 0 || codec.Info.Height <= 0 || codec.Info.Width > MaxSource || codec.Info.Height > MaxSource) return null;
        using var bitmap = SKBitmap.Decode(codec);
        if (bitmap is null) return null;
        var scale = Math.Min(1, Math.Min(MaxWidth / (double)bitmap.Width, MaxHeight / (double)bitmap.Height));
        var width = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
        var height = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
        using var sized = scale < 1 ? bitmap.Resize(new SKImageInfo(width, height), new SKSamplingOptions(SKCubicResampler.Mitchell)) : null;
        using var image = SKImage.FromBitmap(sized ?? bitmap);
        using var jpeg = image.Encode(SKEncodedImageFormat.Jpeg, 88);
        if (jpeg is null) return null;
        var data = jpeg.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(data).AsSpan(0, 8));
        var folder = Path.Combine(paths.ImagesDir, ImageStore.RecordingImageFolder);
        var path = Path.Combine(folder, $"{hash}.jpg");
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(folder);
            var temp = path + $".{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(temp, data);
            SharedFile.Replace(temp, path);
        }
        return new Saved($"{ImageStore.RecordingImageFolder}/{hash}.jpg", hash[..8], width, height);
    }

    /// <summary>A frame from <paramref name="at"/> seconds into the recording, as JPEG bytes (null when ffmpeg can't).</summary>
    public static async Task<byte[]?> FrameAsync(string ffmpeg, string file, double at, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(ffmpeg) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in new[]
                 {
                     "-hide_banner", "-loglevel", "error", "-ss", at.ToString("0.###", CultureInfo.InvariantCulture), "-i", file,
                     "-map", "0:v:0", "-frames:v", "1", "-vf", "scale=1280:-2", "-f", "image2", "-c:v", "mjpeg", "pipe:1",
                 })
            psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi.Utf8());
        if (process is null) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var output = new MemoryStream();
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.StandardOutput.BaseStream.CopyToAsync(output, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            await stderr;
            return process.ExitCode == 0 && output.Length > 0 ? output.ToArray() : null;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch (InvalidOperationException) { }
            return null;
        }
    }
}
