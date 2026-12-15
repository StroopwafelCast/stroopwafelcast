using System.Buffers.Binary;
using System.Diagnostics;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Discs;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Tests.Support;

namespace StroopwafelCast.Tests.Playback;

/// <summary>Writes PGS segments, as a Blu-ray's subtitle track holds them.</summary>
internal static class PgsWriter
{
    public const byte EpochStart = 0x80, AcquisitionPoint = 0x40, Normal = 0x00;

    public static byte[] Segment(double seconds, byte type, byte[] payload)
    {
        var s = new byte[13 + payload.Length];
        s[0] = (byte)'P';
        s[1] = (byte)'G';
        BinaryPrimitives.WriteUInt32BigEndian(s.AsSpan(2), (uint)Math.Round(seconds * 90000));
        s[10] = type;
        BinaryPrimitives.WriteUInt16BigEndian(s.AsSpan(11), (ushort)payload.Length);
        payload.CopyTo(s, 13);
        return s;
    }

    public record struct Placed(int Id, int X, int Y, bool Forced = false, (int X, int Y, int W, int H)? Crop = null);

    public static byte[] Composition(double seconds, int number, byte state, IReadOnlyList<Placed> objects, bool paletteUpdate = false,
        int width = 1920, int height = 1080)
    {
        var p = new List<byte>();
        p.AddRange(U16(width));
        p.AddRange(U16(height));
        p.Add(0x10);
        p.AddRange(U16(number));
        p.Add(state);
        p.Add(paletteUpdate ? (byte)0x80 : (byte)0);
        p.Add(0); // palette 0
        p.Add((byte)objects.Count);
        foreach (var o in objects)
        {
            p.AddRange(U16(o.Id));
            p.Add(0);
            p.Add((byte)((o.Forced ? 0x80 : 0) | (o.Crop is null ? 0 : 0x40)));
            p.AddRange(U16(o.X));
            p.AddRange(U16(o.Y));
            if (o.Crop is { } c) p.AddRange([.. U16(c.X), .. U16(c.Y), .. U16(c.W), .. U16(c.H)]);
        }
        return Segment(seconds, 0x16, [.. p]);
    }

    public static byte[] Window(double seconds) => Segment(seconds, 0x17, [1, 0, 0, 0, 0, 0, 0, 1, 0, 1]);

    /// <summary>Palette 0: entries (id, Y, Cr, Cb, alpha).</summary>
    public static byte[] Palette(double seconds, params (byte Id, byte Y, byte Cr, byte Cb, byte Alpha)[] entries) =>
        Segment(seconds, 0x14, [0, 0, .. entries.SelectMany(e => new[] { e.Id, e.Y, e.Cr, e.Cb, e.Alpha })]);

    /// <summary>An object's pixels (one colour index each, rows top to bottom) in one segment, or split in two.</summary>
    public static byte[][] Object(double seconds, int id, byte[,] pixels, bool split = false)
    {
        var data = Rle(pixels);
        var head = new List<byte>();
        head.AddRange(U16(id));
        head.Add(0);
        var length = data.Length + 4;
        var first = new List<byte>(head) { split ? (byte)0x80 : (byte)0xC0, (byte)(length >> 16), (byte)(length >> 8), (byte)length };
        first.AddRange(U16(pixels.GetLength(1)));
        first.AddRange(U16(pixels.GetLength(0)));
        if (!split) return [Segment(seconds, 0x15, [.. first, .. data])];
        var half = data.Length / 2;
        return [Segment(seconds, 0x15, [.. first, .. data[..half]]), Segment(seconds, 0x15, [.. head, 0x40, .. data[half..]])];
    }

    public static byte[] End(double seconds) => Segment(seconds, 0x80, []);

    /// <summary>A display set showing <paramref name="pixels"/> at x, y (a new epoch).</summary>
    public static byte[] Show(double seconds, int number, int x, int y, byte[,] pixels, bool forced = false) =>
    [
        .. Composition(seconds, number, EpochStart, [new Placed(0, x, y, forced)]), .. Window(seconds), .. WhiteAndGrey(seconds),
        .. Object(seconds, 0, pixels)[0], .. End(seconds),
    ];

    /// <summary>A display set taking the subtitle away.</summary>
    public static byte[] Clear(double seconds, int number) => [.. Composition(seconds, number, Normal, []), .. Window(seconds), .. End(seconds)];

    /// <summary>Entry 1 opaque white, entry 2 half-transparent black; 0 left out (transparent).</summary>
    public static byte[] WhiteAndGrey(double seconds) => Palette(seconds, (1, 235, 128, 128, 255), (2, 16, 128, 128, 128));

    public static byte[,] Bars(int width, int height)
    {
        var pixels = new byte[height, width];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                pixels[y, x] = y == 0 ? (byte)0 : x < width / 2 ? (byte)1 : (byte)2;
        return pixels;
    }

    private static byte[] Rle(byte[,] pixels)
    {
        var output = new List<byte>();
        for (var y = 0; y < pixels.GetLength(0); y++)
        {
            for (var x = 0; x < pixels.GetLength(1);)
            {
                var c = pixels[y, x];
                var n = 1;
                while (x + n < pixels.GetLength(1) && pixels[y, x + n] == c && n < 16383) n++;
                if (c == 0) output.AddRange(n < 64 ? [0, (byte)n] : [0, (byte)(0x40 | (n >> 8)), (byte)n]);
                else if (n < 3) output.AddRange(Enumerable.Repeat(c, n));
                else output.AddRange(n < 64 ? [0, (byte)(0x80 | n), c] : [0, (byte)(0xC0 | (n >> 8)), (byte)n, c]);
                x += n;
            }
            output.AddRange([0, 0]);
        }
        return [.. output];
    }

    private static byte[] U16(int v) => [(byte)(v >> 8), (byte)v];
}

public sealed class PgsDecoderTests
{
    private static readonly byte[] Track =
    [
        .. PgsWriter.Show(1, 0, 760, 950, PgsWriter.Bars(400, 60)), .. PgsWriter.Clear(3, 1),
        .. PgsWriter.Show(4, 2, 810, 100, PgsWriter.Bars(300, 40), forced: true), .. PgsWriter.Clear(6, 3),
    ];

    [Fact]
    public void A_whole_track_gives_each_subtitle_its_place_time_and_colours()
    {
        var result = PgsDecoder.Decode(Track, final: true, shift: 0);

        Assert.Equal((1920, 1080), (result.Width, result.Height));
        Assert.Equal(Track.Length, result.Next);
        Assert.Collection(result.Subtitles,
            first =>
            {
                Assert.Equal((1.0, (double?)3.0, false), (first.Start, first.End, first.Forced));
                Assert.Equal((760, 950, 400, 60), (first.X, first.Y, first.Width, first.Height));
                Assert.Equal(0u, first.Pixels[0] >> 24); // the top row: transparent
                Assert.Equal(0xFFFFFFFFu, first.Pixels[400 + 10]); // studio-range white, opaque
                Assert.Equal(0x80000000u, first.Pixels[400 + 300]); // black at half alpha
            },
            second =>
            {
                Assert.Equal((4.0, (double?)6.0, true), (second.Start, second.End, second.Forced));
                Assert.Equal((810, 100, 300, 40), (second.X, second.Y, second.Width, second.Height));
            });
    }

    [Fact]
    public void A_track_still_being_written_stops_before_its_last_epoch_so_every_subtitle_has_its_end()
    {
        var result = PgsDecoder.Decode(Track, final: false, shift: 0);

        var subtitle = Assert.Single(result.Subtitles);
        Assert.Equal((1.0, (double?)3.0), (subtitle.Start, subtitle.End));
        var second = PgsWriter.Show(1, 0, 760, 950, PgsWriter.Bars(400, 60)).Length + PgsWriter.Clear(3, 1).Length;
        Assert.Equal(second, result.Next);

        // From there, the rest comes once nothing more is written.
        Assert.Empty(PgsDecoder.Decode(Track.AsSpan(second), final: false, shift: 0).Subtitles);
        var rest = PgsDecoder.Decode(Track.AsSpan(second), final: true, shift: 0);
        Assert.Equal(4.0, Assert.Single(rest.Subtitles).Start);
    }

    [Fact]
    public void Nothing_comes_from_a_part_without_a_place_to_stop_or_a_set_cut_off()
    {
        var first = PgsWriter.Show(1, 0, 760, 950, PgsWriter.Bars(400, 60));
        Assert.Equal(0, PgsDecoder.Decode(first, final: false, shift: 0).Next);
        Assert.Empty(PgsDecoder.Decode(first.AsSpan(0, first.Length - 5), final: true, shift: 0).Subtitles);
    }

    [Fact]
    public void Times_are_moved_by_the_shift()
    {
        var result = PgsDecoder.Decode(Track, final: true, shift: 0.5);
        Assert.Equal([0.5, 3.5], result.Subtitles.Select(s => s.Start));
        Assert.Equal([2.5, 5.5], result.Subtitles.Select(s => s.End!.Value));
    }

    [Fact]
    public void Two_objects_split_over_segments_and_cropped_make_one_picture_over_both()
    {
        byte[] set =
        [
            .. PgsWriter.Composition(2, 0, PgsWriter.EpochStart,
                [new PgsWriter.Placed(0, 100, 900), new PgsWriter.Placed(1, 200, 980, Crop: (10, 0, 50, 20))]),
            .. PgsWriter.Window(2), .. PgsWriter.WhiteAndGrey(2),
            .. PgsWriter.Object(2, 0, PgsWriter.Bars(80, 30), split: true).SelectMany(s => s),
            .. PgsWriter.Object(2, 1, PgsWriter.Bars(100, 20))[0],
            .. PgsWriter.End(2), .. PgsWriter.Clear(5, 1),
        ];

        var subtitle = Assert.Single(PgsDecoder.Decode(set, final: true, shift: 0).Subtitles);

        Assert.Equal((100, 900, 150, 100), (subtitle.X, subtitle.Y, subtitle.Width, subtitle.Height));
        Assert.Equal(0xFFFFFFFFu, subtitle.Pixels[1 * 150 + 0]); // the first object's second row
        Assert.Equal(0u, subtitle.Pixels[50 * 150 + 0]); // between the two
        Assert.Equal(0xFFFFFFFFu, subtitle.Pixels[81 * 150 + 100]); // the second, cropped from x 10: still its white half
        Assert.Equal(0x80000000u, subtitle.Pixels[81 * 150 + 145]); // and its grey half
    }

    [Fact]
    public void A_palette_update_shows_the_same_object_in_new_colours()
    {
        byte[] set =
        [
            .. PgsWriter.Show(1, 0, 760, 950, PgsWriter.Bars(400, 60)),
            .. PgsWriter.Composition(2, 1, PgsWriter.Normal, [new PgsWriter.Placed(0, 760, 950)], paletteUpdate: true),
            .. PgsWriter.Palette(2, (1, 235, 128, 128, 64)), .. PgsWriter.End(2),
            .. PgsWriter.Clear(3, 2),
        ];

        var result = PgsDecoder.Decode(set, final: true, shift: 0);

        Assert.Equal([1.0, 2.0], result.Subtitles.Select(s => s.Start));
        Assert.Equal(0x40FFFFFFu, result.Subtitles[1].Pixels[400 + 10]); // faded
        Assert.Equal(0x80000000u, result.Subtitles[1].Pixels[400 + 300]); // the entry left alone
    }

    [Fact]
    public void Standard_definition_colours_use_bt601()
    {
        Assert.Equal(0xFFFE0000u, PgsDecoder.Argb(81, 240, 90, 255, hd: false)); // red
        Assert.Equal(0x80000000u, PgsDecoder.Argb(16, 128, 128, 128, hd: true));
    }

    [Fact]
    public void A_unit_becomes_a_png_of_its_size()
    {
        var subtitle = PgsDecoder.Decode(Track, final: true, shift: 0).Subtitles[0];
        var unit = subtitle.ToUnit();
        var png = Convert.FromBase64String(unit.Png);
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], png[..4]);
        Assert.Equal(400, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
        Assert.Equal(60, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
        Assert.Equal((1.0, (double?)3.0, 760, 950), (unit.Start, unit.End, unit.X, unit.Y));
    }
}

/// <summary>Builds DVD subpicture units and packs them, as a VOB or a VobSub .sub holds them.</summary>
internal static class DvdWriter
{
    /// <summary>A unit of a <paramref name="width"/> × <paramref name="height"/> box in colour 1 (top row colour 0).</summary>
    public static byte[] Unit(int x, int y, int width, int height, double end, bool forced = false)
    {
        // Every line is one "to the end of the line" run (nibbles 0 0 0 c), so each field is 2 bytes a line.
        var top = new List<byte>();
        var bottom = new List<byte>();
        for (var row = 0; row < height; row++) (row % 2 == 0 ? top : bottom).AddRange([0, row == 0 ? (byte)0 : (byte)1]);
        var topAt = 4;
        var bottomAt = topAt + top.Count;
        var first = bottomAt + bottom.Count;
        var second = first + 4 + 1 + 3 + 3 + 7 + 5 + 1;
        var unit = new List<byte> { 0, 0, (byte)(first >> 8), (byte)first };
        unit.AddRange(top);
        unit.AddRange(bottom);
        unit.AddRange([0, 0, (byte)(second >> 8), (byte)second, forced ? (byte)0x00 : (byte)0x01]);
        unit.AddRange([0x03, 0x32, 0x10]); // colours: pixel 0 → 0, 1 → 1, 2 → 2, 3 → 3
        unit.AddRange([0x04, 0xFF, 0xF0]); // contrasts: 0 transparent, the rest opaque
        int x2 = x + width - 1, y2 = y + height - 1;
        unit.AddRange([0x05, (byte)(x >> 4), (byte)((x & 0xF) << 4 | x2 >> 8), (byte)x2, (byte)(y >> 4), (byte)((y & 0xF) << 4 | y2 >> 8), (byte)y2]);
        unit.AddRange([0x06, (byte)(topAt >> 8), (byte)topAt, (byte)(bottomAt >> 8), (byte)bottomAt]);
        unit.Add(0xFF);
        var delay = (int)Math.Round(end * 90000 / 1024);
        unit.AddRange([(byte)(delay >> 8), (byte)delay, (byte)(second >> 8), (byte)second, 0x02, 0xFF]);
        var size = unit.Count;
        unit[0] = (byte)(size >> 8);
        unit[1] = (byte)size;
        return [.. unit];
    }

    /// <summary>2048-byte packs carrying <paramref name="unit"/> on substream 0x20, the first with its timestamp.</summary>
    public static byte[] Packs(byte[] unit, double seconds, int perPack = 2000)
    {
        var packs = new List<byte>();
        for (var at = 0; at < unit.Length; at += perPack)
        {
            var part = unit.AsSpan(at, Math.Min(perPack, unit.Length - at));
            var pack = new byte[2048];
            byte[] header = [0, 0, 1, 0xBA, 0x44, 0, 4, 0, 4, 1, 1, 0x89, 0xC3, 0xF8];
            header.CopyTo(pack, 0);
            var p = 14;
            var withPts = at == 0;
            var pesHeader = withPts ? 5 : 0;
            var length = 3 + pesHeader + 1 + part.Length;
            byte[] pes = [0, 0, 1, 0xBD, (byte)(length >> 8), (byte)length, 0x81, withPts ? (byte)0x80 : (byte)0, (byte)pesHeader];
            pes.CopyTo(pack, p);
            p += pes.Length;
            if (withPts)
            {
                pack[p] = 0x21;
                ProgramStream.WriteTimestamp(pack.AsSpan(p, 5), (long)Math.Round(seconds * 90000));
                p += 5;
            }
            pack[p++] = 0x20;
            part.CopyTo(pack.AsSpan(p));
            p += part.Length;
            var padding = 2048 - p - 6;
            byte[] pad = [0, 0, 1, 0xBE, (byte)(padding >> 8), (byte)padding];
            pad.CopyTo(pack, p);
            pack.AsSpan(p + 6).Fill(0xFF);
            packs.AddRange(pack);
        }
        return [.. packs];
    }
}

public sealed class DvdPictureDecoderTests
{
    private static readonly uint[] Palette = [0x000000, 0xffffff, 0x808080, 0x000000, .. Enumerable.Repeat(0u, 12)];

    [Fact]
    public void Units_get_their_times_colours_and_place()
    {
        byte[] data = [.. DvdWriter.Packs(DvdWriter.Unit(100, 400, 300, 40, end: 2), 11), .. DvdWriter.Packs(DvdWriter.Unit(50, 20, 200, 30, end: 1.5, forced: true), 14)];

        var result = DvdPictureDecoder.Decode(data, 0x20, Palette, final: true, shift: 10);

        Assert.Equal(data.Length, result.Next);
        Assert.Collection(result.Subtitles,
            first =>
            {
                Assert.Equal((1.0, false), (first.Start, first.Forced));
                Assert.Equal(3.0, first.End!.Value, 2); // in the unit's 1024-tick steps
                Assert.Equal((100, 400, 300, 40), (first.X, first.Y, first.Width, first.Height));
                Assert.Equal(0u, first.Pixels[0]);
                Assert.Equal(0xFFFFFFFFu, first.Pixels[300 + 5]);
            },
            second =>
            {
                Assert.Equal((4.0, true), (second.Start, second.Forced));
                Assert.Equal(5.5, second.End!.Value, 2);
            });
    }

    [Fact]
    public void A_unit_not_all_there_is_left_for_the_next_page()
    {
        var first = DvdWriter.Packs(DvdWriter.Unit(100, 400, 300, 40, end: 2), 11);
        var split = DvdWriter.Packs(DvdWriter.Unit(100, 400, 720, 500, end: 2), 14, perPack: 400);
        Assert.True(split.Length > 2048);
        byte[] data = [.. first, .. split[..2048]];

        var result = DvdPictureDecoder.Decode(data, 0x20, Palette, final: false, shift: 10);

        Assert.Single(result.Subtitles);
        Assert.Equal(first.Length, result.Next);
        Assert.Equal(2, DvdPictureDecoder.Decode([.. first, .. split], 0x20, Palette, final: true, shift: 10).Subtitles.Count);
    }

    [Fact]
    public void A_vobsub_idx_times_units_by_where_they_start()
    {
        byte[] data = [.. DvdWriter.Packs(DvdWriter.Unit(100, 400, 300, 40, end: 2), 0.2), .. DvdWriter.Packs(DvdWriter.Unit(50, 20, 200, 30, end: 1), 0.4)];
        var idx = VobSubIndex.Parse("""
            # VobSub index file, v7 (do not modify this line!)
            size: 720x576
            palette: 000000, ffffff, 808080, 000000, 000000, 000000, 000000, 000000, 000000, 000000, 000000, 000000, 000000, 000000, 000000, 000000
            id: nl, index: 0
            timestamp: 00:01:02:500, filepos: 000000000
            timestamp: 01:00:00:000, filepos: 000000800
            id: en, index: 1
            timestamp: 00:00:01:000, filepos: 000001000
            """);

        Assert.Equal((720, 576, 0x20), (idx.Width, idx.Height, idx.Substream));
        Assert.Equal(0xffffffu, idx.Palette[1]);
        var times = idx.Entries.ToDictionary(e => e.FilePos, e => e.Time);
        var result = DvdPictureDecoder.Decode(data, idx.Substream, idx.Palette, final: true, shift: 0, at => times.TryGetValue(at, out var t) ? t : null);

        Assert.Equal([62.5, 3600.0], result.Subtitles.Select(s => s.Start));
    }

    [Fact]
    public void The_longest_stop_there_is_means_no_end()
    {
        var data = DvdWriter.Packs(DvdWriter.Unit(100, 400, 300, 40, end: 0xFFFF * 1024 / 90000.0), 11);
        Assert.Null(Assert.Single(DvdPictureDecoder.Decode(data, 0x20, Palette, final: true, shift: 10).Subtitles).End);
    }

    [Fact]
    public void A_header_without_a_palette_gets_ffmpegs()
    {
        var idx = VobSubIndex.Parse("size: 1920x1080\n");
        Assert.Equal((1920, 1080), (idx.Width, idx.Height));
        Assert.Equal(16, idx.Palette.Count);
        Assert.Equal(0x0000ffu, idx.Palette[1]);
    }
}

/// <summary>Picture tracks copied out of a generated file with the portable ffmpeg (<c>npm run get-ffmpeg</c>), and paged.</summary>
[Trait("Category", "Media")]
public sealed class PictureSubtitleExtractionTests : IAsyncDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "swc-pictures-" + Guid.NewGuid().ToString("N"));
    private readonly string? _ffmpegDir = FindFfmpeg();
    private SubtitleService? _service;

    public PictureSubtitleExtractionTests() => Directory.CreateDirectory(_dir);

    public async ValueTask DisposeAsync()
    {
        if (_service is not null) await _service.DisposeAsync();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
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

    [Fact]
    public async Task Embedded_pgs_and_dvd_tracks_page_with_the_files_times()
    {
        if (_ffmpegDir is null)
        {
            if (TestEnvironment.ToolsRequired) Assert.Fail("ffmpeg is missing (.tools/ffmpeg).");
            Assert.Skip("ffmpeg is missing (npm run get-ffmpeg).");
        }
        // The first subtitle at 0: ffmpeg's program stream muxer would move it if the copy weren't shifted.
        byte[] track =
        [
            .. PgsWriter.Show(0, 0, 760, 950, PgsWriter.Bars(400, 60)), .. PgsWriter.Clear(2, 1),
            .. PgsWriter.Show(3, 2, 810, 100, PgsWriter.Bars(300, 40), forced: true), .. PgsWriter.Clear(5, 3),
        ];
        Directory.CreateDirectory(Path.Combine(_dir, "made"));
        var sup = Path.Combine(_dir, "made", "track.sup");
        await File.WriteAllBytesAsync(sup, track, TestContext.Current.CancellationToken);
        var path = Path.Combine(_dir, "Made Up Film (2003).mkv");
        await RunAsync("-v", "error", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25", "-copyts", "-i", sup, "-t", "6",
            "-map", "0:v", "-map", "1:s", "-map", "1:s", "-c:v", "libx264", "-preset", "ultrafast", "-c:s:0", "copy", "-c:s:1", "dvdsub", path);

        var info = new FileInfo(path);
        var file = new MediaFile { RelativePath = Path.GetFileName(path), Container = "mkv", Size = info.Length, ModifiedAt = info.LastWriteTimeUtc };
        var source = new PlaybackSource(file, path, [
            new(0, "video", "h264", "High", null, null, true, false, null, null, 640, 360, 8, "yuv420p", null, FrameRate: 25, FieldOrder: "progressive"),
            new(1, "subtitle", "hdmv_pgs_subtitle", null, "nld", null, false, false, null, null, 1920, 1080, null, null, null),
            new(2, "subtitle", "dvd_subtitle", null, "nld", null, false, false, null, null, 1920, 1080, null, null, null),
        ]);
        _service = new SubtitleService(new StroopwafelCastPaths(Path.Combine(_dir, "data")), new FfmpegLocator(_ffmpegDir), TimeProvider.System,
            new CapturingLogger<SubtitleService>());
        var tracks = await _service.ListAsync(source, TestContext.Current.CancellationToken);
        Assert.All(tracks, t => Assert.True(SubtitleService.Drawable(source, t)));

        foreach (var key in new[] { "e1", "e2" })
        {
            var units = new List<PictureUnit>();
            long offset = 0;
            PictureSubtitlePage page;
            var deadline = DateTime.UtcNow.AddSeconds(30);
            do
            {
                page = await _service.PicturesAsync(source, tracks.First(t => t.Key == key), offset, TestContext.Current.CancellationToken);
                units.AddRange(page.Units);
                offset = page.Next;
                if (!page.Complete) await Task.Delay(100, TestContext.Current.CancellationToken);
            } while (!page.Complete && DateTime.UtcNow < deadline);

            Assert.True(page.Complete, key);
            Assert.Equal((1920, 1080), (page.Width, page.Height));
            Assert.Equal([0.0, 3.0], units.Select(u => u.Start));
            if (key == "e1") Assert.Equal([false, true], units.Select(u => u.Forced)); // ffmpeg's DVD encoder leaves the flag out
            Assert.Equal((760, 950), (units[0].X, units[0].Y));
        }
        Assert.Equal(2.0, (await _service.PicturesAsync(source, tracks[0], 0, TestContext.Current.CancellationToken)).Units[0].End);
    }

    private async Task RunAsync(params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(_ffmpegDir!, "ffmpeg")) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi)!;
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, await errors);
    }
}
