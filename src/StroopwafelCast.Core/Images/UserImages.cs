using System.Security.Cryptography;
using StroopwafelCast.Core.Configuration;
using SkiaSharp;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Images;

/// <summary>
/// People's pictures: checked to be a picture (Skia must decode it), cropped to the middle square, scaled to
/// 256×256 and saved as JPEG in data/images/users, named by their contents (<c>{hash}.jpg</c>, the hash also being
/// the URL's version). A picture nobody has any more is deleted by whoever let go of it (<see cref="Forget"/>).
/// </summary>
public sealed class UserImages(StroopwafelCastPaths paths)
{
    public const string Folder = "users";
    public const int MaxBytes = 20 * 1024 * 1024;
    public const int Size = 256;
    private const int MaxSource = 10_000;

    private readonly string _dir = Path.Combine(paths.ImagesDir, Folder);

    /// <summary>The picture's hash once saved, or null when it isn't one Skia can read (or it's absurdly large).</summary>
    public string? Save(byte[] bytes) => Render(bytes) is { } jpeg ? Store(jpeg) : null;

    /// <summary>The picture as it's kept (the middle square, 256×256 JPEG), or null when it isn't one.</summary>
    public static byte[]? Render(byte[] bytes)
    {
        using var codec = SKCodec.Create(new MemoryStream(bytes)); // SKBitmap.Decode throws on what isn't a picture
        if (codec is null) return null;
        if (codec.Info.Width <= 0 || codec.Info.Height <= 0 || codec.Info.Width > MaxSource || codec.Info.Height > MaxSource) return null;
        using var decoded = SKBitmap.Decode(codec);
        if (decoded is null) return null;

        // Phone photos are stored sideways with an orientation flag; draw them the way they're seen.
        using var bitmap = Upright(decoded, codec.EncodedOrigin);
        var side = Math.Min(bitmap.Width, bitmap.Height);
        var target = Math.Min(Size, side);
        using var square = new SKBitmap(new SKImageInfo(target, target));
        using (var canvas = new SKCanvas(square))
        {
            canvas.Clear(SKColors.Black);
            var source = SKRect.Create((bitmap.Width - side) / 2f, (bitmap.Height - side) / 2f, side, side);
            using var image = SKImage.FromBitmap(bitmap);
            canvas.DrawImage(image, source, SKRect.Create(0, 0, target, target), new SKSamplingOptions(SKCubicResampler.Mitchell));
        }
        using var jpeg = SKImage.FromBitmap(square).Encode(SKEncodedImageFormat.Jpeg, 90);
        return jpeg?.ToArray();
    }

    /// <summary>Keeps a rendered picture (<see cref="Render"/>) under its hash.</summary>
    public string Store(byte[] jpeg)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(jpeg).AsSpan(0, 8));
        var path = PathOf(hash)!;
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(_dir);
            var temp = path + $".{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(temp, jpeg);
            SharedFile.Replace(temp, path);
        }
        return hash;
    }

    /// <summary>The file of a picture, or null for something that isn't a hash this store made.</summary>
    public string? PathOf(string? hash) =>
        hash is { Length: 16 } && hash.All(char.IsAsciiHexDigitLower) ? Path.Combine(_dir, $"{hash}.jpg") : null;

    /// <summary>Deletes a picture nobody has any more (<paramref name="stillUsed"/>: someone else has the same one).</summary>
    public void Forget(string? hash, bool stillUsed)
    {
        if (stillUsed || PathOf(hash) is not { } path) return;
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>The three turns phones use (EXIF 3, 6 and 8); mirrored orientations are rare and drawn as stored.</summary>
    private static SKBitmap Upright(SKBitmap bitmap, SKEncodedOrigin origin)
    {
        if (origin is not (SKEncodedOrigin.BottomRight or SKEncodedOrigin.RightTop or SKEncodedOrigin.LeftBottom))
            return bitmap.Copy();
        var sideways = origin != SKEncodedOrigin.BottomRight;
        var result = new SKBitmap(sideways ? bitmap.Height : bitmap.Width, sideways ? bitmap.Width : bitmap.Height);
        using var canvas = new SKCanvas(result);
        switch (origin)
        {
            case SKEncodedOrigin.BottomRight:
                canvas.RotateDegrees(180, result.Width / 2f, result.Height / 2f);
                break;
            case SKEncodedOrigin.RightTop: // turned a quarter clockwise
                canvas.Translate(result.Width, 0);
                canvas.RotateDegrees(90);
                break;
            default: // LeftBottom: a quarter anticlockwise
                canvas.Translate(0, result.Height);
                canvas.RotateDegrees(270);
                break;
        }
        using var image = SKImage.FromBitmap(bitmap);
        canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default);
        return result;
    }
}
