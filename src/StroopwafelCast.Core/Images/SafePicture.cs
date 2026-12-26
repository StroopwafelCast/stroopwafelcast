using SkiaSharp;

namespace StroopwafelCast.Core.Images;

/// <summary>
/// Decodes pictures that came from outside: uploads, TMDB, logos, guides, broadcasts, files next to media. A small file
/// can say it is huge (a one-colour PNG of 10,000×10,000 is 400 KB, and 400 MB decoded), so the size is judged before
/// anything is decoded, a picture is decoded no larger than its use needs where the format allows (JPEG and WebP), and
/// large ones are decoded one at a time.
/// </summary>
public static class SafePicture
{
    /// <summary>More than any phone's photo of 48 megapixels; 256 MB decoded.</summary>
    public const long MaxPixels = 64_000_000;

    private const long LargePixels = 16_000_000;
    private static readonly SemaphoreSlim Large = new(1);

    /// <summary>A decoded picture: as large as it was, or smaller (<see cref="Original"/> has its own size).</summary>
    public sealed class Decoded(SKBitmap bitmap, SKImageInfo original, SKEncodedOrigin origin, bool large) : IDisposable
    {
        private bool _large = large;

        /// <summary>Immutable, so an <see cref="SKImage"/> of it shares its pixels instead of copying them.</summary>
        public SKBitmap Bitmap => bitmap;
        public SKImageInfo Original => original;
        public SKEncodedOrigin Origin => origin;

        public void Dispose()
        {
            bitmap.Dispose();
            if (_large) Large.Release();
            _large = false;
        }
    }

    /// <summary>
    /// The picture, or null when Skia can't read it or it's too large. <paramref name="enough"/>: whether a smaller size
    /// is still large enough for its use (none: decoded at its own size). <paramref name="keepColors"/>: in its own
    /// colour space, not taken for sRGB.
    /// </summary>
    public static Decoded? Decode(Stream stream, Func<SKSizeI, bool>? enough = null, bool keepColors = true)
    {
        using var codec = SKCodec.Create(stream); // SKBitmap.Decode throws on what isn't a picture
        if (codec is null) return null;
        var original = codec.Info;
        if (original.Width <= 0 || original.Height <= 0 || (long)original.Width * original.Height > MaxPixels) return null;

        // The smallest step of 1/8 that is still enough.
        var size = original.Size;
        for (var step = 1; enough is not null && step < 8; step++)
        {
            var scaled = codec.GetScaledDimensions(step / 8f);
            if (scaled.Width <= 0 || scaled.Height <= 0 || !enough(scaled)) continue;
            size = scaled;
            break;
        }

        // What the decoder needs follows the picture's own size too (a progressive JPEG is kept whole).
        var large = (long)original.Width * original.Height > LargePixels;
        if (large) Large.Wait();
        SKBitmap? bitmap = null;
        try
        {
            var alpha = original.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul;
            var info = new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, alpha, keepColors ? original.ColorSpace : null);
            bitmap = new SKBitmap(info);
            if (codec.GetPixels(info, bitmap.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) return null;
            bitmap.SetImmutable();
            var decoded = new Decoded(bitmap, original, codec.EncodedOrigin, large);
            (bitmap, large) = (null, false);
            return decoded;
        }
        finally
        {
            bitmap?.Dispose();
            if (large) Large.Release();
        }
    }

    public static Decoded? Decode(byte[] bytes, Func<SKSizeI, bool>? enough = null) => Decode(new MemoryStream(bytes), enough);
}
