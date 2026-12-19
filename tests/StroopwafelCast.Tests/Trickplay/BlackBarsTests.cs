using SkiaSharp;
using StroopwafelCast.Core.Trickplay;
using Xunit;

namespace StroopwafelCast.Tests.Trickplay;

public sealed class BlackBarsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("black-bars").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static BlackBars.Edges Wide => new(0, 23, 0, 23);
    private static BlackBars.Edges Full => new(0, 0, 0, 0);

    private static List<BlackBars.Edges> Film(int wide, params BlackBars.Edges[] others) => [.. Enumerable.Repeat(Wide, wide), .. others];

    [Fact]
    public void A_wide_film_is_the_picture_between_its_bars()
    {
        // Dark scenes end before the edge; they don't make the picture smaller.
        var area = BlackBars.AreaOf(Film(40, new(30, 60, 12, 24), new(0, 25, 0, 90)), 320, 180);
        Assert.Equal((0, 1), (area.X, area.Width));
        Assert.Equal(23 / 180.0, area.Y, 6);
        Assert.Equal(134 / 180.0, area.Height, 6);
    }

    [Fact]
    public void A_film_with_scenes_over_the_full_frame_keeps_it() =>
        Assert.Equal(PictureArea.Whole, BlackBars.AreaOf(Film(100, Full), 320, 180));

    [Fact]
    public void A_dark_film_has_no_hard_edge() =>
        Assert.Equal(PictureArea.Whole, BlackBars.AreaOf([.. Enumerable.Range(0, 40).Select(i => new BlackBars.Edges(0, 10 + i, 0, 10 + i))], 320, 180));

    [Fact]
    public void A_few_thumbnails_or_thin_bars_are_left_alone()
    {
        Assert.Equal(PictureArea.Whole, BlackBars.AreaOf(Film(9), 320, 180));
        Assert.Equal(PictureArea.Whole, BlackBars.AreaOf([.. Enumerable.Repeat(new BlackBars.Edges(4, 1, 4, 1), 40)], 320, 180));
    }

    [Fact]
    public void Bars_at_the_sides_are_found_in_the_sheets()
    {
        const int width = 64, height = 36;
        var manifest = new TrickplayManifest(60, width, height, 10, 10, 112, 112);
        for (var sheet = 0; sheet < 2; sheet++)
        {
            var tiles = sheet == 0 ? 100 : 12;
            using var bitmap = new SKBitmap(10 * width, (tiles + 9) / 10 * height);
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.Black);
                using var paint = new SKPaint { Color = new SKColor(200, 120, 40) };
                for (var i = 0; i < tiles; i++)
                    if (i % 7 != 3) canvas.DrawRect(i % 10 * width + 8, i / 10 * height, width - 16, height, paint); // some are black
            }
            using var image = SKImage.FromBitmap(bitmap);
            using var webp = image.Encode(SKEncodedImageFormat.Webp, 80);
            TrickplayStore.WriteSheet(_dir, sheet, webp.SaveTo);
        }
        var area = BlackBars.Measure(_dir, manifest)!;
        Assert.Equal((0, 1), (area.Y, area.Height));
        Assert.Equal(8.0 / width, area.X, 0.02);
        Assert.Equal(48.0 / width, area.Width, 0.04);
    }

    [Fact]
    public void A_missing_sheet_says_nothing() =>
        Assert.Null(BlackBars.Measure(_dir, new TrickplayManifest(60, 64, 36, 10, 10, 20, 20)));
}
