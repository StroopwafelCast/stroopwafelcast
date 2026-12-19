using SkiaSharp;

namespace StroopwafelCast.Core.Trickplay;

/// <summary>The part of a video's frame that holds its picture, as fractions of the frame's width and height.</summary>
public sealed record PictureArea(double X, double Y, double Width, double Height)
{
    /// <summary>No black bars: the picture fills its frame.</summary>
    public static PictureArea Whole { get; } = new(0, 0, 1, 1);
}

/// <summary>
/// Finds the black bars inside a video's frame (a wide film on a Blu-ray, 4:3 in a 16:9 recording) from its seek previews,
/// which show every minute of it: so nothing is read again, and a film with some scenes over the full frame keeps it.
/// Players leave the bars out of view where the window has room for a larger picture.
/// </summary>
public static class BlackBars
{
    /// <summary>A pixel this bright (of 255) is picture: over the noise WebP leaves in black.</summary>
    private const int Dark = 24;

    /// <summary>This many of them in a row or column make it picture.</summary>
    private const int MinPixels = 3;

    /// <summary>Fewer thumbnails with a picture than this say too little about a whole video.</summary>
    private const int MinThumbnails = 10;

    /// <summary>A bar's edge is hard: at least this share of the thumbnails reach it. A dark film's isn't.</summary>
    private const double MinReach = 0.25;

    /// <summary>Two bars together thinner than this aren't worth it (the ragged edges of old recordings).</summary>
    private const double MinBars = 0.03;

    /// <summary>Less picture than this along a side is a mistake.</summary>
    private const double MinPicture = 0.4;

    /// <summary>The picture of a video whose previews are all made; null when a sheet can't be read.</summary>
    public static PictureArea? Measure(string dir, TrickplayManifest manifest)
    {
        List<Edges> edges = [];
        for (var sheet = 0; sheet * manifest.Columns * manifest.Rows < manifest.Count; sheet++)
        {
            var tiles = Math.Min(manifest.Columns * manifest.Rows, manifest.Count - sheet * manifest.Columns * manifest.Rows);
            var rows = (tiles + manifest.Columns - 1) / manifest.Columns;
            var info = new SKImageInfo(manifest.Columns * manifest.Width, rows * manifest.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
            using var decoded = SKBitmap.Decode(TrickplayStore.SheetPath(dir, sheet), info);
            if (decoded is null || decoded.Width < info.Width || decoded.Height < info.Height) return null;
            var pixels = decoded.GetPixelSpan();
            for (var i = 0; i < tiles; i++)
                if (EdgesOf(pixels, decoded.RowBytes, i % manifest.Columns * manifest.Width, i / manifest.Columns * manifest.Height, manifest.Width, manifest.Height) is { } found)
                    edges.Add(found);
        }
        return AreaOf(edges, manifest.Width, manifest.Height);
    }

    /// <summary>How many black rows and columns a thumbnail has on each side.</summary>
    public readonly record struct Edges(int Left, int Top, int Right, int Bottom);

    /// <summary>One thumbnail's edges in a sheet of RGBA pixels; null when it's all dark.</summary>
    public static Edges? EdgesOf(ReadOnlySpan<byte> pixels, int rowBytes, int left, int top, int width, int height)
    {
        Span<int> columns = width <= 1024 ? stackalloc int[width] : new int[width];
        columns.Clear();
        int first = -1, last = -1;
        for (var y = 0; y < height; y++)
        {
            var row = pixels.Slice((top + y) * rowBytes + left * 4, width * 4);
            var bright = 0;
            for (var x = 0; x < width; x++)
            {
                if ((row[x * 4] * 54 + row[x * 4 + 1] * 183 + row[x * 4 + 2] * 19) >> 8 <= Dark) continue;
                bright++;
                columns[x]++;
            }
            if (bright < MinPixels) continue;
            if (first < 0) first = y;
            last = y;
        }
        int from = 0, to = width - 1;
        while (from < width && columns[from] < MinPixels) from++;
        while (to > from && columns[to] < MinPixels) to--;
        return first < 0 || from >= width ? null : new Edges(from, first, width - 1 - to, height - 1 - last);
    }

    /// <summary>The picture all thumbnails' pictures fit in.</summary>
    public static PictureArea AreaOf(IReadOnlyList<Edges> edges, int width, int height)
    {
        if (edges.Count < MinThumbnails) return PictureArea.Whole;
        var (left, right) = Bars(edges, e => e.Left, e => e.Right, width);
        var (top, bottom) = Bars(edges, e => e.Top, e => e.Bottom, height);
        return new PictureArea(left, top, 1 - left - right, 1 - top - bottom);
    }

    private static (double, double) Bars(IReadOnlyList<Edges> edges, Func<Edges, int> near, Func<Edges, int> far, int size)
    {
        var (a, b) = (Bar(edges, near), Bar(edges, far));
        var share = (a + b) / (double)size;
        return share is < MinBars or > 1 - MinPicture ? (0, 0) : (a / (double)size, b / (double)size);
    }

    private static int Bar(IReadOnlyList<Edges> edges, Func<Edges, int> side)
    {
        var bar = edges.Min(side);
        return edges.Count(e => side(e) <= bar + 1) >= edges.Count * MinReach ? bar : 0;
    }
}
