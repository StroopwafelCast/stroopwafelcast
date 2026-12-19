using System.Buffers.Binary;
using System.Text;
using StroopwafelCast.Core.Discs;

namespace StroopwafelCast.Tests.Discs;

/// <summary>
/// Builds a small Blu-ray image in memory: UDF with a metadata partition, as authoring tools write it, and clips cut into
/// extents that don't follow each other, listed over two descriptor blocks.
/// </summary>
internal static class TestBluray
{
    private const int Sector = 2048, Partition = 300, MetadataAt = 8, MetadataBlocks = 120;

    /// <summary>A clip as a disc has it, with the clock its first picture is on and a key per second.</summary>
    internal sealed record Clip(string Name, byte[] Data)
    {
        public IReadOnlyList<(long Pts, long Packet)> Keys { get; } = FindKeys(Data);
        public long Start => Keys[0].Pts;
    }

    internal sealed record Item(string Clip, long In, long Out);

    // ---- The disc's tables ---------------------------------------------------------------------------

    private static byte[] U16(int v) => [(byte)(v >> 8), (byte)v];
    private static byte[] U32(long v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];

    /// <summary>A playlist: every part with the same tracks, a mark at each of <paramref name="marks"/> (part, seconds into it).</summary>
    public static byte[] Playlist(IReadOnlyList<Item> items, IReadOnlyList<BlurayTrack> tracks, params (int Item, double At)[] marks)
    {
        byte[] Entry(BlurayTrack t)
        {
            var language = Encoding.ASCII.GetBytes(t.Language ?? "und");
            byte[] attributes = t.Type switch
            {
                "video" => [t.Coding, 0x61, 0, 0, 0],
                "audio" => [t.Coding, 0x61, .. language],
                _ => [t.Coding, .. language, 0],
            };
            return [9, 1, .. U16(t.Pid), 0, 0, 0, 0, 0, 0, (byte)attributes.Length, .. attributes];
        }
        int Count(string type) => tracks.Count(t => t.Type == type);
        byte[] streams = [0, 0, (byte)Count("video"), (byte)Count("audio"), (byte)Count("subtitle"), .. new byte[9], .. tracks.SelectMany(Entry)];
        var list = new List<byte>();
        foreach (var item in items)
        {
            byte[] body = [.. Encoding.ASCII.GetBytes(item.Clip), .. "M2TS"u8, 0, 1, 0, .. U32(item.In / 2), .. U32(item.Out / 2), .. new byte[12],
                .. U16(streams.Length), .. streams];
            list.AddRange([.. U16(body.Length), .. body]);
        }
        byte[] play = [.. U32(list.Count + 6), 0, 0, .. U16(items.Count), 0, 0, .. list];
        byte[] points = [.. U16(marks.Length), .. marks.SelectMany(m => (byte[])
            [0, 1, .. U16(m.Item), .. U32(items[m.Item].In / 2 + (long)(m.At * 45_000)), 0xFF, 0xFF, 0, 0, 0, 0])];
        return [.. "MPLS0200"u8, .. U32(40), .. U32(40 + play.Length), 0, 0, 0, 0, .. new byte[20], .. play, .. U32(points.Length), .. points];
    }

    /// <summary>A clip's information: one clock and the seek table, coarse entries of at most 64 keys.</summary>
    public static byte[] ClipInfo(IReadOnlyList<(long Pts, long Packet)> keys, int pid = 0x1011)
    {
        var coarse = new List<byte>();
        var fine = new List<byte>();
        (long, long)? last = null;
        var count = 0;
        for (var i = 0; i < keys.Count; i++)
        {
            var (pts, packet) = keys[i];
            if (last != (pts >> 20, packet >> 17))
            {
                last = (pts >> 20, packet >> 17);
                count++;
                coarse.AddRange([.. U32((long)i << 14 | pts >> 19 & 0x3FFE), .. U32(packet)]);
            }
            fine.AddRange(U32((pts >> 9 & 0x7FF) << 17 | packet & 0x1FFFF));
        }
        byte[] table = [.. U32(4 + coarse.Count), .. coarse, .. fine];
        byte[] map = [0, 1, .. U16(pid), .. U16(count >> 14 & 3 | 1 << 2), .. U32((long)(count & 0x3FFF) << 18 | (uint)keys.Count), .. U32(14), .. table];
        byte[] clock = [.. U32(0), 1, 0, .. U16(0x1001), .. U32(0), .. U32(0), .. U32(0)];
        byte[] sequences = [.. U32(clock.Length + 2), 0, 1, .. clock];
        return [.. "HDMV0200"u8, .. U32(40), .. U32(40), .. U32(40 + sequences.Length), .. new byte[20], .. sequences, .. U32(map.Length + 2), 0, 1, .. map];
    }

    /// <summary>The pictures a player can start at: video packets with the random access flag.</summary>
    private static List<(long, long)> FindKeys(byte[] clip)
    {
        var keys = new List<(long, long)>();
        for (var i = 0; i < clip.Length / 192; i++)
        {
            var p = clip.AsSpan(i * 192 + 4, 188);
            if (((p[1] & 0x1F) << 8 | p[2]) != 0x1011 || (p[1] & 0x40) == 0 || (p[3] & 0x20) == 0 || p[4] == 0 || (p[5] & 0x40) == 0) continue;
            if (BlurayStream.Pts(p[(5 + p[4])..]) is { } pts) keys.Add((pts, i));
        }
        return keys;
    }

    // ---- The image -----------------------------------------------------------------------------------

    /// <summary>An image with these files under BDMV ("STREAM/00001.m2ts").</summary>
    public static byte[] Image(IReadOnlyDictionary<string, byte[]> files)
    {
        var metadata = new byte[MetadataBlocks * Sector];
        var data = new List<byte>();
        var dataAt = MetadataAt + MetadataBlocks;
        var block = 1;

        void Put(int at, byte[] bytes) => bytes.CopyTo(metadata, at * Sector);
        byte[] Le16(int v) => [(byte)v, (byte)(v >> 8)];
        byte[] Le32(long v) => [(byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24)];
        byte[] Extent(long length, long at, int partition) => [.. Le32(length), .. Le32(at), .. Le16(partition), .. new byte[6]];

        byte[] FileEntry(long length, int allocation, byte[] body)
        {
            var fe = new byte[Sector];
            Le16(266).CopyTo(fe, 0);
            Le16(allocation).CopyTo(fe, 34);
            BinaryPrimitives.WriteInt64LittleEndian(fe.AsSpan(56), length);
            Le32(body.Length).CopyTo(fe, 212);
            body.CopyTo(fe, 216);
            return fe;
        }

        int File(byte[] content)
        {
            var at = block++;
            // Two pieces with a hole between them (the second half of a clip isn't next to the first).
            var first = Math.Min(content.Length, content.Length / 2 / Sector * Sector);
            List<byte[]> extents = [];
            foreach (var piece in first > 0 ? new[] { content[..first], content[first..] } : [content])
            {
                extents.Add(Extent(piece.Length, dataAt + data.Count / Sector, 0));
                data.AddRange(piece);
                data.AddRange(new byte[(Sector - data.Count % Sector) % Sector + Sector]);
            }
            if (extents.Count == 1) Put(at, FileEntry(content.Length, 1, extents[0]));
            else
            {
                var more = block++;
                Put(at, FileEntry(content.Length, 1, [.. extents[0], .. Le32(3L << 30 | Sector), .. Le32(more), .. Le16(1), .. new byte[6]]));
                Put(more, [.. Le16(258), .. new byte[18], .. Le32(16), .. extents[1]]);
            }
            return at;
        }

        int Folder(IEnumerable<(string Name, bool IsFolder, int At)> entries)
        {
            var at = block++;
            var body = new List<byte>();
            foreach (var (name, isFolder, icb) in entries.Prepend(("", true, at)))
            {
                var length = name.Length == 0 ? 0 : name.Length + 1;
                byte[] id = [.. Le16(257), .. new byte[16], (byte)((isFolder ? 2 : 0) | (name.Length == 0 ? 8 : 0)), (byte)length,
                    .. Extent(Sector, icb, 1), 0, 0, .. name.Length == 0 ? [] : new byte[] { 8 }, .. Encoding.Latin1.GetBytes(name)];
                body.AddRange(id);
                body.AddRange(new byte[(4 - id.Length % 4) % 4]);
            }
            Put(at, FileEntry(body.Count, 3, [.. body]));
            return at;
        }

        var folders = files.GroupBy(f => f.Key.Split('/')[0])
            .Select(g => (g.Key, true, Folder([.. g.Select(f => (f.Key.Split('/')[1], false, File(f.Value)))]))).ToList();
        var root = Folder([("BDMV", true, Folder(folders))]);
        byte[] fileSet = new byte[Sector];
        Le16(256).CopyTo(fileSet, 0);
        Extent(Sector, root, 1).CopyTo(fileSet, 400);
        Put(0, fileSet);

        var image = new byte[(Partition + dataAt) * Sector + data.Count];
        void Descriptor(int sector, int tag, params (int At, byte[] Bytes)[] fields)
        {
            Le16(tag).CopyTo(image, sector * Sector);
            foreach (var (at, bytes) in fields) bytes.CopyTo(image, sector * Sector + at);
        }
        Descriptor(256, 2, (16, Le32(3 * Sector)), (20, Le32(32)));
        Descriptor(32, 5, (188, Le32(Partition)));
        Descriptor(33, 6, (248, Extent(Sector, 0, 1)), (268, Le32(2)), (440, [1, 6, 1, 0, 0, 0]),
            (446, [2, 64, 0, 0, 0, .. "*UDF Metadata Partition"u8, .. new byte[12], .. Le32(0), .. new byte[20]]));
        Descriptor(34, 8);
        FileEntry(metadata.Length, 0, [.. Le32(metadata.Length), .. Le32(MetadataAt)]).CopyTo(image, Partition * Sector);
        metadata.CopyTo(image, (Partition + MetadataAt) * Sector);
        data.CopyTo(image, (Partition + dataAt) * Sector);
        return image;
    }
}
