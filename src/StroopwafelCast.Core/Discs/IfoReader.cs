using System.Buffers.Binary;
using System.Text;

namespace StroopwafelCast.Core.Discs;

/// <summary>
/// Parses DVD-Video info files (VIDEO_TS.IFO and VTS_nn_0.IFO) into <see cref="DvdDisc"/>. Offsets follow the
/// public DVD-Video documentation (mpucoder's "DVD-Video Information"); every read is bounds-checked, so a damaged
/// file gives a <see cref="DvdException"/>, never an index error.
/// </summary>
public static class IfoReader
{
    public static DvdDisc Read(DvdSource source)
    {
        var vmgData = source.ReadIfo(0);
        var vmg = ReadVmg(vmgData);
        var sets = new List<DvdTitleSet>();
        for (var n = 1; n <= vmg.TitleSetCount; n++)
        {
            try
            {
                sets.Add(ReadVts(source.ReadIfo(n), n));
            }
            catch (DvdException) when (n > 1)
            {
                // A title set that can't be read: keep the others (and its number), with nothing in it.
                sets.Add(Empty(n));
            }
        }
        return new DvdDisc(vmg, sets);
    }

    private static DvdTitleSet Empty(int n) =>
        new(n, [], [], [], DvdVideoAttributes.Unknown, [], [], DvdVideoAttributes.Unknown, [], []);

    public static DvdVmg ReadVmg(byte[] d)
    {
        var b = new Ifo(d);
        if (b.Text(0, 12) != "DVDVIDEO-VMG") throw new DvdException("VIDEO_TS.IFO isn't a DVD-Video info file.");
        var regionMask = b.U8(0x23);
        var titleSets = b.U16(0x3E);
        var firstPlayAt = (int)b.U32(0x84);
        var titleTable = (int)b.U32(0xC4) * DvdSource.SectorSize;
        var menus = (int)b.U32(0xC8) * DvdSource.SectorSize;

        DvdPgc? firstPlay = firstPlayAt > 0 && firstPlayAt < d.Length ? ReadPgc(b, firstPlayAt) : null;

        var titles = new List<DvdTitleEntry>();
        if (titleTable > 0)
        {
            var count = b.U16(titleTable);
            for (var i = 0; i < count; i++)
            {
                var e = titleTable + 8 + i * 12;
                titles.Add(new DvdTitleEntry(Vts: b.U8(e + 6), VtsTitle: b.U8(e + 7), Parts: b.U16(e + 2), Angles: b.U8(e + 1),
                    PlaybackType: b.U8(e)));
            }
        }
        return new DvdVmg(firstPlay, titles, menus > 0 ? ReadMenus(b, menus) : [], Video(b.U16(0x100)),
            Audio(b, 0x104, Math.Min(b.U16(0x102), (ushort)1)), titleSets, regionMask);
    }

    public static DvdTitleSet ReadVts(byte[] d, int number)
    {
        var b = new Ifo(d);
        if (b.Text(0, 12) != "DVDVIDEO-VTS") throw new DvdException($"VTS_{number:00}_0.IFO isn't a DVD-Video info file.");
        var parts = (int)b.U32(0xC8) * DvdSource.SectorSize;
        var pgcTable = (int)b.U32(0xCC) * DvdSource.SectorSize;
        var menus = (int)b.U32(0xD0) * DvdSource.SectorSize;
        var timeMaps = (int)b.U32(0xD4) * DvdSource.SectorSize;

        var pgcs = new List<DvdPgc>();
        if (pgcTable > 0)
        {
            var count = b.U16(pgcTable);
            for (var i = 0; i < count; i++)
                pgcs.Add(ReadPgc(b, pgcTable + (int)b.U32(pgcTable + 8 + i * 8 + 4)));
        }

        var titleParts = new List<IReadOnlyList<DvdPart>>();
        if (parts > 0)
        {
            var count = b.U16(parts);
            var end = parts + (int)b.U32(parts + 4) + 1;
            for (var i = 0; i < count; i++)
            {
                var start = parts + (int)b.U32(parts + 8 + i * 4);
                var stop = i + 1 < count ? parts + (int)b.U32(parts + 8 + (i + 1) * 4) : end;
                var list = new List<DvdPart>();
                for (var at = start; at + 4 <= stop; at += 4) list.Add(new DvdPart(b.U16(at), b.U16(at + 2)));
                titleParts.Add(list);
            }
        }

        var maps = new List<DvdTimeMap>();
        if (timeMaps > 0)
        {
            var count = b.U16(timeMaps);
            for (var i = 0; i < count; i++)
            {
                var m = timeMaps + (int)b.U32(timeMaps + 8 + i * 4);
                var unit = b.U8(m);
                var entries = b.U16(m + 2);
                var sectors = new long[entries];
                for (var k = 0; k < entries; k++) sectors[k] = b.U32(m + 4 + k * 4) & 0x7FFFFFFF;
                maps.Add(new DvdTimeMap(unit, sectors));
            }
        }

        return new DvdTitleSet(number, menus > 0 ? ReadMenus(b, menus) : [], pgcs, titleParts, Video(b.U16(0x200)),
            Audio(b, 0x204, Math.Min(b.U16(0x202), (ushort)8)), Subpictures(b, 0x256, Math.Min(b.U16(0x254), (ushort)32)),
            Video(b.U16(0x100)), Audio(b, 0x104, Math.Min(b.U16(0x102), (ushort)1)), maps);
    }

    private static List<DvdMenuLanguage> ReadMenus(Ifo b, int table)
    {
        var languages = new List<DvdMenuLanguage>();
        var count = b.U16(table);
        for (var i = 0; i < count; i++)
        {
            var e = table + 8 + i * 8;
            var language = Language(b, e);
            var unit = table + (int)b.U32(e + 4);
            var pgcCount = b.U16(unit);
            var pgcs = new List<DvdMenuPgc>();
            for (var p = 0; p < pgcCount; p++)
            {
                var pe = unit + 8 + p * 8;
                var category = b.U8(pe);
                pgcs.Add(new DvdMenuPgc(ReadPgc(b, unit + (int)b.U32(pe + 4)), category & 0x0F, (category & 0x80) != 0));
            }
            languages.Add(new DvdMenuLanguage(language ?? "", pgcs));
        }
        return languages;
    }

    private static DvdPgc ReadPgc(Ifo b, int p)
    {
        var programs = b.U8(p + 2);
        var cellCount = b.U8(p + 3);
        var (duration, fps) = Time(b, p + 4);
        var audio = new int?[8];
        for (var i = 0; i < 8; i++)
        {
            var v = b.U16(p + 0x0C + i * 2);
            audio[i] = (v & 0x8000) != 0 ? (v >> 8) & 0x07 : null;
        }
        var subpictures = new DvdSubpictureStreams?[32];
        for (var i = 0; i < 32; i++)
        {
            var v = b.U32(p + 0x1C + i * 4);
            subpictures[i] = (v & 0x80000000) != 0
                ? new DvdSubpictureStreams((int)(v >> 24) & 0x1F, (int)(v >> 16) & 0x1F, (int)(v >> 8) & 0x1F, (int)v & 0x1F)
                : null;
        }
        var palette = new uint[16];
        for (var i = 0; i < 16; i++) palette[i] = b.U32(p + 0xA4 + i * 4) & 0xFFFFFF;

        var commandsAt = b.U16(p + 0xE4);
        var programMapAt = b.U16(p + 0xE6);
        var playbackAt = b.U16(p + 0xE8);
        var positionAt = b.U16(p + 0xEA);

        List<byte[]> pre = [], post = [], cellCommands = [];
        if (commandsAt > 0)
        {
            var c = p + commandsAt;
            int preCount = b.U16(c), postCount = b.U16(c + 2), cellCount2 = b.U16(c + 4);
            var at = c + 8;
            for (var i = 0; i < preCount; i++, at += 8) pre.Add(b.Bytes(at, 8));
            for (var i = 0; i < postCount; i++, at += 8) post.Add(b.Bytes(at, 8));
            for (var i = 0; i < cellCount2; i++, at += 8) cellCommands.Add(b.Bytes(at, 8));
        }

        var programCells = new List<int>();
        if (programMapAt > 0)
            for (var i = 0; i < programs; i++) programCells.Add(b.U8(p + programMapAt + i));

        var cells = new List<DvdCell>();
        if (playbackAt > 0 && cellCount > 0)
        {
            for (var i = 0; i < cellCount; i++)
            {
                var c = p + playbackAt + i * 24;
                var flags = b.U8(c);
                var (cellDuration, _) = Time(b, c + 4);
                int vobId = 0, cellId = 0;
                if (positionAt > 0)
                {
                    vobId = b.U16(p + positionAt + i * 4);
                    cellId = b.U8(p + positionAt + i * 4 + 3);
                }
                cells.Add(new DvdCell(cellDuration, StillTime: b.U8(c + 2), Command: b.U8(c + 3), FirstSector: b.U32(c + 8),
                    LastVobuSector: b.U32(c + 16), LastSector: b.U32(c + 20), BlockMode: flags >> 6, BlockType: (flags >> 4) & 3,
                    Seamless: (flags & 0x08) != 0, Interleaved: (flags & 0x04) != 0, StcDiscontinuity: (flags & 0x02) != 0,
                    VobId: vobId, CellId: cellId));
            }
        }

        return new DvdPgc(duration, fps, programCells, cells, pre, post, cellCommands, b.U16(p + 0x9C), b.U16(p + 0x9E),
            b.U16(p + 0xA0), b.U8(p + 0xA2), b.U8(p + 0xA3), b.U32(p + 0x08), audio, subpictures, palette);
    }

    /// <summary>A BCD playback time (hh mm ss ff, the frame rate in the top bits of ff) in seconds, and the frame rate.</summary>
    internal static (double Seconds, double FrameRate) Time(Ifo b, int at) => Time(b.U8(at), b.U8(at + 1), b.U8(at + 2), b.U8(at + 3));

    public static (double Seconds, double FrameRate) Time(byte h, byte m, byte s, byte f)
    {
        var fps = (f >> 6) switch { 1 => 25.0, 3 => 30000.0 / 1001, _ => 0 };
        var frames = Bcd((byte)(f & 0x3F));
        var seconds = Bcd(h) * 3600 + Bcd(m) * 60 + Bcd(s) + (fps > 0 ? frames / fps : 0);
        return (seconds, fps);
    }

    private static int Bcd(byte v) => (v >> 4) * 10 + (v & 0x0F);

    private static DvdVideoAttributes Video(ushort v)
    {
        var pal = ((v >> 12) & 3) == 1;
        var height = pal ? 576 : 480;
        var (width, h) = ((v >> 3) & 7) switch
        {
            1 => (704, height),
            2 => (352, height),
            3 => (352, height / 2),
            _ => (720, height),
        };
        return new DvdVideoAttributes(Mpeg2: ((v >> 14) & 3) == 1, Pal: pal, Widescreen: ((v >> 10) & 3) == 3, width, h,
            Letterboxed: (v & 0x04) != 0);
    }

    private static List<DvdAudioAttributes> Audio(Ifo b, int at, int count)
    {
        var list = new List<DvdAudioAttributes>();
        for (var i = 0; i < count; i++)
        {
            var a = at + i * 8;
            var first = b.U8(a);
            var coding = (first >> 5) switch { 0 => "ac3", 2 => "mpeg1", 3 => "mpeg2", 4 => "lpcm", 6 => "dts", 7 => "sdds", _ => "unknown" };
            var hasLanguage = ((first >> 2) & 3) == 1;
            var second = b.U8(a + 1);
            var rate = ((second >> 4) & 3) == 1 ? 96000 : 48000;
            list.Add(new DvdAudioAttributes(coding, (second & 7) + 1, hasLanguage ? Language(b, a + 2) : null, b.U8(a + 5), rate));
        }
        return list;
    }

    private static List<DvdSubpictureAttributes> Subpictures(Ifo b, int at, int count)
    {
        var list = new List<DvdSubpictureAttributes>();
        for (var i = 0; i < count; i++)
        {
            var s = at + i * 6;
            var hasLanguage = (b.U8(s) & 3) == 1;
            list.Add(new DvdSubpictureAttributes(hasLanguage ? Language(b, s + 2) : null, b.U8(s + 5)));
        }
        return list;
    }

    /// <summary>A two-letter ISO 639 code, lower case; null when it isn't one.</summary>
    private static string? Language(Ifo b, int at)
    {
        var c1 = (char)b.U8(at);
        var c2 = (char)b.U8(at + 1);
        return char.IsAsciiLetter(c1) && char.IsAsciiLetter(c2) ? $"{char.ToLowerInvariant(c1)}{char.ToLowerInvariant(c2)}" : null;
    }

    /// <summary>Big-endian reads that throw <see cref="DvdException"/> outside the file.</summary>
    internal readonly struct Ifo(byte[] data)
    {
        private ReadOnlySpan<byte> At(int offset, int length) =>
            offset >= 0 && offset + length <= data.Length
                ? data.AsSpan(offset, length)
                : throw new DvdException("An info file on the disc is damaged (a table points outside it).");

        public byte U8(int at) => At(at, 1)[0];
        public ushort U16(int at) => BinaryPrimitives.ReadUInt16BigEndian(At(at, 2));
        public uint U32(int at) => BinaryPrimitives.ReadUInt32BigEndian(At(at, 4));
        public byte[] Bytes(int at, int length) => At(at, length).ToArray();
        public string Text(int at, int length) => Encoding.ASCII.GetString(At(at, length));
    }
}
