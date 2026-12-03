using System.Security.Cryptography;
using StroopwafelCast.Core.Configuration;
using SkiaSharp;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Images;

/// <summary>
/// Images admins choose for collections: checked to be a picture (Skia must decode it), scaled to fit a poster's
/// 1000×1500, saved as JPEG in data/images/collections, named by their contents (re-uploading the same picture
/// writes nothing new). Files nothing uses any more are swept by <see cref="ImageStore.SweepAsync"/>.
/// </summary>
public sealed class CollectionImages(StroopwafelCastPaths paths)
{
    public const int MaxBytes = 20 * 1024 * 1024;
    private const int MaxWidth = 1000, MaxHeight = 1500, MaxSource = 10_000;

    public sealed record Saved(string RelativePath, string Hash, int Width, int Height);

    /// <summary>The picture saved, or null when it isn't one Skia can read (or it's absurdly large).</summary>
    public Saved? Save(byte[] bytes)
    {
        using var codec = SKCodec.Create(new MemoryStream(bytes)); // SKBitmap.Decode throws on what isn't a picture
        if (codec is null) return null;
        if (codec.Info.Width <= 0 || codec.Info.Height <= 0 || codec.Info.Width > MaxSource || codec.Info.Height > MaxSource) return null;
        using var bitmap = SKBitmap.Decode(codec);
        if (bitmap is null) return null;

        var scale = Math.Min(1, Math.Min(MaxWidth / (double)bitmap.Width, MaxHeight / (double)bitmap.Height));
        var width = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
        var height = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
        using var sized = scale < 1 ? bitmap.Resize(new SKImageInfo(width, height), new SKSamplingOptions(SKCubicResampler.Mitchell)) : null;
        using var image = SKImage.FromBitmap(sized ?? bitmap);
        using var jpeg = image.Encode(SKEncodedImageFormat.Jpeg, 90);
        if (jpeg is null) return null;
        var data = jpeg.ToArray();

        var hash = Convert.ToHexStringLower(SHA256.HashData(data).AsSpan(0, 8));
        var folder = Path.Combine(paths.ImagesDir, ImageStore.CollectionImageFolder);
        var path = Path.Combine(folder, $"{hash}.jpg");
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(folder);
            var temp = path + $".{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(temp, data);
            SharedFile.Replace(temp, path);
        }
        return new Saved($"{ImageStore.CollectionImageFolder}/{hash}.jpg", hash[..8], width, height);
    }
}
