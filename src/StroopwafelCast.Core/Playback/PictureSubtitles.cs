using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;
using SkiaSharp;
using StroopwafelCast.Core.Discs;

namespace StroopwafelCast.Core.Playback;

/// <summary>
/// A picture subtitle for the player to draw: <see cref="Png"/> (base64) placed at <see cref="X"/>,<see cref="Y"/>
/// (<see cref="Width"/> × <see cref="Height"/>) on the frame it was authored for, shown from <see cref="Start"/> to
/// <see cref="End"/> seconds of the file (null: until the next one, at most 10 s). <see cref="Forced"/>: a line in
/// another language that shows with subtitles off.
/// </summary>
public sealed record PictureUnit(double Start, double? End, bool Forced, int X, int Y, int Width, int Height, string Png);

/// <summary>
/// One page of a track's picture subtitles: the units from the asked offset on (ask again from <see cref="Next"/>), and
/// whether every unit is there. <see cref="Width"/> × <see cref="Height"/> is the frame the units are placed on (a
/// Blu-ray's 1920 × 1080, a DVD's 720 × 576).
/// </summary>
public sealed record PictureSubtitlePage(bool Complete, long Next, int Width, int Height, IReadOnlyList<PictureUnit> Units);

/// <summary>A decoded picture subtitle: straight-alpha ARGB pixels, one <see cref="uint"/> each, rows top to bottom.</summary>
public sealed record PictureSubtitle(double Start, double? End, bool Forced, int X, int Y, int Width, int Height, uint[] Pixels)
{
    /// <summary>As a PNG, for the player to show as it is.</summary>
    public PictureUnit ToUnit()
    {
        var info = new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        // Bgra8888 in memory is a little-endian ARGB uint.
        System.Runtime.InteropServices.MemoryMarshal.AsBytes(Pixels.AsSpan()).CopyTo(bitmap.GetPixelSpan());
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return new PictureUnit(Start, End, Forced, X, Y, Width, Height, Convert.ToBase64String(data.AsSpan()));
    }
}

/// <summary>
/// Decodes PGS (Blu-ray) subtitles: the segments of a <c>.sup</c> grouped into display sets (presentation, windows,
/// palettes, objects, end). A set showing objects becomes one subtitle covering them all, ending where the next set
/// starts. Sets build on the ones before them in their epoch, so decoding only starts at an epoch start or an
/// acquisition point (which repeats everything), and a page ends at one.
/// </summary>
public static class PgsDecoder
{
    public readonly record struct Result(List<PictureSubtitle> Subtitles, int Next, int Width, int Height);

    private sealed class DisplaySet(int offset, long pts)
    {
        public int Offset { get; } = offset;
        public long Pts { get; } = pts;
        public int Width, Height, State, PaletteId;
        public List<(int Id, bool Forced, int X, int Y, (int X, int Y, int W, int H)? Crop)> Objects { get; } = [];
        public List<byte[]> Palettes { get; } = [];
        public List<byte[]> ObjectSegments { get; } = [];

        /// <summary>A place to start decoding: everything the set shows is in it.</summary>
        public bool Fresh => (State & 0xC0) != 0;
    }

    private sealed class PgsObject
    {
        public int Width, Height;
        public List<byte> Data = [];
        public bool Complete;
        public byte[]? Pixels;
    }

    /// <summary>
    /// The subtitles in <paramref name="data"/>, which starts at a display set where decoding can start. Unless
    /// <paramref name="final"/> (nothing comes after the data), only the sets before the last place to start are
    /// decoded, so each has its end; <see cref="Result.Next"/> is where that place is (0: nothing yet).
    /// <paramref name="shift"/> seconds are taken off every time.
    /// </summary>
    public static Result Decode(ReadOnlySpan<byte> data, bool final, double shift)
    {
        var sets = new List<DisplaySet>();
        DisplaySet? current = null;
        var at = 0;
        var parsed = 0;
        while (at + 13 <= data.Length)
        {
            if (data[at] != (byte)'P' || data[at + 1] != (byte)'G')
            {
                at++; // not a segment: look for the next one
                current = null;
                parsed = at;
                continue;
            }
            var pts = BinaryPrimitives.ReadUInt32BigEndian(data[(at + 2)..]);
            var type = data[at + 10];
            var size = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 11)..]);
            if (at + 13 + size > data.Length) break;
            var payload = data.Slice(at + 13, size);
            switch (type)
            {
                case 0x16 when size >= 11:
                    current = new DisplaySet(at, pts)
                    {
                        Width = BinaryPrimitives.ReadUInt16BigEndian(payload),
                        Height = BinaryPrimitives.ReadUInt16BigEndian(payload[2..]),
                        State = payload[7],
                        PaletteId = payload[9],
                    };
                    var p = 11;
                    for (var i = 0; i < payload[10] && p + 8 <= size; i++)
                    {
                        var flags = payload[p + 3];
                        (int, int, int, int)? crop = null;
                        if ((flags & 0x40) != 0 && p + 16 <= size)
                            crop = (BinaryPrimitives.ReadUInt16BigEndian(payload[(p + 8)..]), BinaryPrimitives.ReadUInt16BigEndian(payload[(p + 10)..]),
                                BinaryPrimitives.ReadUInt16BigEndian(payload[(p + 12)..]), BinaryPrimitives.ReadUInt16BigEndian(payload[(p + 14)..]));
                        current.Objects.Add((BinaryPrimitives.ReadUInt16BigEndian(payload[p..]), (flags & 0x80) != 0,
                            BinaryPrimitives.ReadUInt16BigEndian(payload[(p + 4)..]), BinaryPrimitives.ReadUInt16BigEndian(payload[(p + 6)..]), crop));
                        p += (flags & 0x40) != 0 ? 16 : 8;
                    }
                    break;
                case 0x14:
                    current?.Palettes.Add(payload.ToArray());
                    break;
                case 0x15:
                    current?.ObjectSegments.Add(payload.ToArray());
                    break;
                case 0x80:
                    if (current is not null) sets.Add(current);
                    current = null;
                    parsed = at + 13;
                    break;
            }
            at += 13 + size;
        }

        // Where this page stops: before the last place to start (whose time ends the set before it), or at the end.
        var cut = sets.Count;
        var next = parsed;
        if (!final)
        {
            cut = sets.FindLastIndex(s => s.Fresh);
            if (cut <= 0) return new Result([], 0, 0, 0);
            next = sets[cut].Offset;
        }

        var subtitles = new List<PictureSubtitle>();
        var palettes = new Dictionary<int, uint[]>();
        var objects = new Dictionary<int, PgsObject>();
        int width = 0, height = 0;
        for (var i = 0; i < cut; i++)
        {
            var set = sets[i];
            width = set.Width;
            height = set.Height;
            if ((set.State & 0x80) != 0)
            {
                palettes.Clear();
                objects.Clear();
            }
            foreach (var segment in set.Palettes) ReadPalette(segment, palettes, set.Height);
            foreach (var segment in set.ObjectSegments) ReadObject(segment, objects);
            if (set.Objects.Count == 0) continue;
            double? end = i + 1 < sets.Count ? Math.Round(sets[i + 1].Pts / 90000.0 - shift, 3) : null;
            var start = Math.Round(set.Pts / 90000.0 - shift, 3);
            if (end <= start) continue;
            if (Compose(set, palettes, objects) is not { } picture) continue;
            subtitles.Add(picture with { Start = start, End = end });
        }
        return new Result(subtitles, next, width, height);
    }

    private static void ReadPalette(byte[] segment, Dictionary<int, uint[]> palettes, int height)
    {
        if (segment.Length < 2) return;
        if (!palettes.TryGetValue(segment[0], out var palette)) palettes[segment[0]] = palette = new uint[256];
        for (var p = 2; p + 5 <= segment.Length; p += 5)
            palette[segment[p]] = Argb(segment[p + 1], segment[p + 2], segment[p + 3], segment[p + 4], hd: height <= 0 || height > 576);
    }

    private static void ReadObject(byte[] segment, Dictionary<int, PgsObject> objects)
    {
        if (segment.Length < 4) return;
        var id = BinaryPrimitives.ReadUInt16BigEndian(segment);
        var sequence = segment[3];
        PgsObject? o;
        if ((sequence & 0x80) != 0)
        {
            if (segment.Length < 11) return;
            objects[id] = o = new PgsObject
            {
                Width = BinaryPrimitives.ReadUInt16BigEndian(segment.AsSpan(7)),
                Height = BinaryPrimitives.ReadUInt16BigEndian(segment.AsSpan(9)),
            };
            o.Data.AddRange(segment.AsSpan(11));
        }
        else if (objects.TryGetValue(id, out o) && !o.Complete) o.Data.AddRange(segment.AsSpan(4));
        else return;
        if ((sequence & 0x40) != 0) o.Complete = true;
    }

    private static PictureSubtitle? Compose(DisplaySet set, Dictionary<int, uint[]> palettes, Dictionary<int, PgsObject> objects)
    {
        if (!palettes.TryGetValue(set.PaletteId, out var palette)) return null;
        var placed = new List<(PgsObject Object, int X, int Y, int SourceX, int SourceY, int W, int H)>();
        foreach (var (id, _, x, y, crop) in set.Objects)
        {
            if (!objects.TryGetValue(id, out var o) || !o.Complete || o.Width <= 0 || o.Height <= 0) continue;
            o.Pixels ??= Rle([.. o.Data], o.Width, o.Height);
            var (cx, cy, cw, ch) = crop ?? (0, 0, o.Width, o.Height);
            cw = Math.Min(cw, o.Width - cx);
            ch = Math.Min(ch, o.Height - cy);
            if (cw > 0 && ch > 0) placed.Add((o, x, y, cx, cy, cw, ch));
        }
        if (placed.Count == 0) return null;
        var left = placed.Min(p => p.X);
        var top = placed.Min(p => p.Y);
        var width = placed.Max(p => p.X + p.W) - left;
        var height = placed.Max(p => p.Y + p.H) - top;
        if (width > 4096 || height > 4096) return null;
        var pixels = new uint[width * height];
        foreach (var (o, x, y, sx, sy, w, h) in placed)
        {
            for (var row = 0; row < h; row++)
            {
                var from = (sy + row) * o.Width + sx;
                var to = (y - top + row) * width + (x - left);
                for (var col = 0; col < w; col++) pixels[to + col] = palette[o.Pixels![from + col]];
            }
        }
        return new PictureSubtitle(0, null, set.Objects.Any(o => o.Forced), left, top, width, height, pixels);
    }

    /// <summary>PGS run-length pixels: a colour byte, or 0 then a run (of colour 0, or of the colour after it), or 0 0 at a line's end.</summary>
    internal static byte[] Rle(byte[] data, int width, int height)
    {
        var pixels = new byte[width * height];
        int x = 0, y = 0, i = 0;
        while (i < data.Length && y < height)
        {
            var b = data[i++];
            int length;
            byte colour = 0;
            if (b != 0)
            {
                length = 1;
                colour = b;
            }
            else
            {
                if (i >= data.Length) break;
                var flag = data[i++];
                if (flag == 0)
                {
                    x = 0;
                    y++;
                    continue;
                }
                length = flag & 0x3F;
                if ((flag & 0x40) != 0)
                {
                    if (i >= data.Length) break;
                    length = (length << 8) | data[i++];
                }
                if ((flag & 0x80) != 0)
                {
                    if (i >= data.Length) break;
                    colour = data[i++];
                }
            }
            var run = Math.Min(length, width - x);
            if (run > 0)
            {
                pixels.AsSpan(y * width + x, run).Fill(colour);
                x += run;
            }
        }
        return pixels;
    }

    /// <summary>A palette entry (Y, Cr, Cb, alpha; studio range) as ARGB: BT.709 above standard definition, else BT.601.</summary>
    public static uint Argb(byte y, byte cr, byte cb, byte alpha, bool hd)
    {
        var l = 1.164 * (y - 16);
        double r, g, b;
        if (hd)
        {
            r = l + 1.793 * (cr - 128);
            g = l - 0.213 * (cb - 128) - 0.533 * (cr - 128);
            b = l + 2.112 * (cb - 128);
        }
        else
        {
            r = l + 1.596 * (cr - 128);
            g = l - 0.813 * (cr - 128) - 0.391 * (cb - 128);
            b = l + 2.018 * (cb - 128);
        }
        return (uint)alpha << 24 | (uint)Clamp(r) << 16 | (uint)Clamp(g) << 8 | (uint)Clamp(b);
    }

    private static int Clamp(double v) => (int)Math.Clamp(Math.Round(v), 0, 255);
}

/// <summary>
/// DVD subtitles out of an MPEG program stream: the extracted track (<c>-f vob</c>) or a VobSub <c>.sub</c>. Each
/// subpicture unit is a whole subtitle (<see cref="SpuDecoder"/>), coloured by the track's 16-colour palette (from its
/// <c>.idx</c>, or the idx-like header Matroska keeps).
/// </summary>
public static class DvdPictureDecoder
{
    public readonly record struct Result(List<PictureSubtitle> Subtitles, int Next);

    /// <summary>
    /// The units of substream <paramref name="substream"/> (0x20–0x3F) in <paramref name="data"/>, which starts at a pack.
    /// <see cref="Result.Next"/> is the pack where the first unit not yet whole begins (or the end of what was read).
    /// <paramref name="timeAt"/>, when given, times a unit by the offset of the pack it starts in (a VobSub's .idx),
    /// rather than by its timestamp.
    /// </summary>
    public static Result Decode(ReadOnlySpan<byte> data, int substream, IReadOnlyList<uint> palette, bool final, double shift,
        Func<int, double?>? timeAt = null)
    {
        var subtitles = new List<PictureSubtitle>();
        var assembler = new SpuDecoder.Assembler();
        var unitAt = -1;
        var at = 0;
        var next = 0;
        while (at + 14 <= data.Length)
        {
            if (data[at] != 0 || data[at + 1] != 0 || data[at + 2] != 1 || data[at + 3] != 0xBA)
            {
                var found = data[(at + 1)..].IndexOf([(byte)0, (byte)0, (byte)1, (byte)0xBA]);
                if (found < 0) break;
                at += 1 + found;
                continue;
            }
            // Packs are 2048 bytes (DVD sectors); otherwise up to the next pack header.
            int end;
            if (at + 2048 == data.Length || (at + 2052 <= data.Length && data.Slice(at + 2048, 4).SequenceEqual(PackStart))) end = at + 2048;
            else
            {
                var found = data[(at + 4)..].IndexOf(PackStart);
                if (found < 0 && !final) break; // the pack isn't all there yet
                end = found < 0 ? data.Length : at + 4 + found;
            }
            var pack = data[at..end];
            foreach (var p in ProgramStream.Packets(pack))
            {
                if (!p.IsPrivate1 || p.SubstreamId != substream) continue;
                long? pts = p.PtsAt > 0 ? ProgramStream.ReadTimestamp(pack[p.PtsAt..]) : null;
                if (assembler.Idle)
                {
                    if (pts is null) continue; // the rest of a unit begun before the data
                    unitAt = at;
                }
                if (assembler.Add(pack[(p.PayloadAt + 1)..p.End], pts) is not { } unit) continue;
                if (SpuDecoder.Decode(unit.Unit, unit.Pts) is { } spu)
                {
                    var time = timeAt?.Invoke(unitAt) ?? unit.Pts / 90000.0 - shift;
                    // A stop at the longest delay there is (ffmpeg's encoder writes that when it doesn't know) is no end.
                    double? stop = spu.End is { } e && e < OpenEnd ? Math.Round(time + e, 3) : null;
                    subtitles.Add(new PictureSubtitle(Math.Round(time + spu.Start, 3), stop, spu.Forced,
                        spu.X, spu.Y, spu.Width, spu.Height, Colour(spu, palette)));
                }
                unitAt = -1;
            }
            at = end;
            if (assembler.Idle) next = at;
        }
        if (!assembler.Idle && unitAt >= 0) next = unitAt;
        return new Result(subtitles, next);
    }

    private static ReadOnlySpan<byte> PackStart => [0, 0, 1, 0xBA];

    /// <summary>Seconds from a unit's start at which its stop means "until the next one" (the most is 0xFFFF × 1024 / 90 kHz).</summary>
    private const double OpenEnd = 700;

    private static uint[] Colour(Subpicture spu, IReadOnlyList<uint> palette)
    {
        var colours = new uint[4];
        for (var v = 0; v < 4; v++)
        {
            var rgb = palette.Count > spu.Colours[v] ? palette[spu.Colours[v]] & 0xFFFFFF : 0;
            colours[v] = (uint)(spu.Contrasts[v] * 17) << 24 | rgb;
        }
        var pixels = new uint[spu.Pixels.Length];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = colours[spu.Pixels[i] & 3];
        return pixels;
    }
}

/// <summary>The parts of a VobSub <c>.idx</c> (or Matroska's copy of its header) that drawing needs.</summary>
public sealed partial record VobSubIndex(int Width, int Height, IReadOnlyList<uint> Palette, int Substream, IReadOnlyList<(long FilePos, double Time)> Entries)
{
    /// <summary>The palette a track without one gets (what ffmpeg uses).</summary>
    private static readonly uint[] DefaultPalette =
    [
        0x000000, 0x0000ff, 0x00ff00, 0xff0000, 0xffff00, 0xff00ff, 0x00ffff, 0xffffff,
        0x808000, 0x8080ff, 0x800080, 0x80ff80, 0x008080, 0xff8080, 0x555555, 0xaaaaaa,
    ];

    /// <summary>The first language's stream and timestamps (as ffmpeg opens it); 720 × 576 and ffmpeg's palette when missing.</summary>
    public static VobSubIndex Parse(string idx)
    {
        var (width, height) = TranscodePlan.IdxCanvas(idx) ?? (720, 576);
        IReadOnlyList<uint> palette = DefaultPalette;
        if (PaletteLine().Match(idx) is { Success: true } m)
        {
            var colours = m.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(c => uint.TryParse(c, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? v : 0).ToList();
            if (colours.Count >= 16) palette = colours;
        }
        var substream = 0x20;
        var entries = new List<(long, double)>();
        var inFirst = false;
        foreach (var raw in idx.Split('\n'))
        {
            var line = raw.Trim();
            if (IdLine().Match(line) is { Success: true } id)
            {
                if (inFirst || entries.Count > 0) break;
                inFirst = true;
                substream = 0x20 + int.Parse(id.Groups[1].Value, CultureInfo.InvariantCulture);
            }
            else if (inFirst && EntryLine().Match(line) is { Success: true } e)
            {
                var time = int.Parse(e.Groups[1].Value, CultureInfo.InvariantCulture) * 3600 + int.Parse(e.Groups[2].Value, CultureInfo.InvariantCulture) * 60
                    + int.Parse(e.Groups[3].Value, CultureInfo.InvariantCulture) + int.Parse(e.Groups[4].Value, CultureInfo.InvariantCulture) / 1000.0;
                entries.Add((long.Parse(e.Groups[5].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture), time));
            }
        }
        return new VobSubIndex(width, height, palette, substream, entries);
    }

    [GeneratedRegex(@"^\s*palette:\s*(.+)$", RegexOptions.Multiline)]
    private static partial Regex PaletteLine();

    [GeneratedRegex(@"^id:\s*\w*,\s*index:\s*(\d+)")]
    private static partial Regex IdLine();

    [GeneratedRegex(@"^timestamp:\s*(\d+):(\d+):(\d+):(\d+),\s*filepos:\s*([0-9a-fA-F]+)")]
    private static partial Regex EntryLine();
}
