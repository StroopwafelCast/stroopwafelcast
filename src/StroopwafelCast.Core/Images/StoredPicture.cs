using System.Security.Cryptography;
using SkiaSharp;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Images;

/// <summary>
/// A picture an admin chose, kept in a folder of data/images: checked to be a picture (Skia must decode it), scaled
/// down to fit, named by its contents (the same picture again writes nothing new). Files nothing uses any more are
/// swept by <see cref="ImageStore.SweepAsync"/>.
/// </summary>
public static class StoredPicture
{
    public const int MaxBytes = 20 * 1024 * 1024;

    public sealed record Saved(string RelativePath, string Hash, int Width, int Height);

    /// <summary>The picture saved, or null when it isn't one Skia can read (or it's too large, <see cref="SafePicture"/>).</summary>
    public static Saved? Save(byte[] bytes, string imagesDir, string folderName, int maxWidth, int maxHeight, SKEncodedImageFormat format)
    {
        // At least the size it's kept at: the side that decides the scale below gets there first.
        using var decoded = SafePicture.Decode(bytes, size => size.Width >= maxWidth || size.Height >= maxHeight);
        if (decoded is null) return null;
        var bitmap = decoded.Bitmap;

        var original = decoded.Original;
        var scale = Math.Min(1, Math.Min(maxWidth / (double)original.Width, maxHeight / (double)original.Height));
        var width = Math.Max(1, (int)Math.Round(original.Width * scale));
        var height = Math.Max(1, (int)Math.Round(original.Height * scale));
        using var sized = scale < 1 ? bitmap.Resize(new SKImageInfo(width, height), new SKSamplingOptions(SKCubicResampler.Mitchell)) : null;
        using var image = SKImage.FromBitmap(sized ?? bitmap);
        using var encoded = image.Encode(format, 90);
        if (encoded is null) return null;
        var data = encoded.ToArray();

        var hash = Convert.ToHexStringLower(SHA256.HashData(data).AsSpan(0, 8));
        var name = $"{hash}.{(format == SKEncodedImageFormat.Png ? "png" : "jpg")}";
        var folder = Path.Combine(imagesDir, folderName);
        var path = Path.Combine(folder, name);
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(folder);
            var temp = path + $".{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(temp, data);
            SharedFile.Replace(temp, path);
        }
        return new Saved($"{folderName}/{name}", hash[..8], width, height);
    }
}
