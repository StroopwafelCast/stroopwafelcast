using System.Buffers.Binary;
using System.Text;

namespace StroopwafelCast.Core.Discs;

/// <summary>
/// The little of UDF (ECMA-167) needed to find files on an image: the anchor at sector 256, the partition, the file set,
/// and directories of file identifiers pointing at file entries with their extents. DVD-Video is UDF 1.02; a Blu-ray is
/// UDF 2.50, which can keep its directories in a metadata partition (a file that holds the partition's blocks) and lists
/// the extents of a long file over several descriptor blocks.
/// </summary>
internal sealed class UdfReader
{
    private const int Sector = DvdSource.SectorSize;

    internal sealed record Extent(long Sector, long Length);

    internal sealed record Entry(string Name, bool IsDirectory, long IcbSector, IReadOnlyList<Extent> Extents);

    private readonly long _partitionStart;

    /// <summary>The metadata partition's number and where its blocks are; -1 without one.</summary>
    private int _metadataPartition = -1;
    private IReadOnlyList<Extent> _metadata = [];

    private UdfReader(long partitionStart) => _partitionStart = partitionStart;

    public IReadOnlyList<Entry> Root { get; private set; } = [];

    public static UdfReader Read(Stream stream)
    {
        var anchor = ReadSector(stream, 256);
        if (Tag(anchor) != 2) throw new DvdException("Not a video disc: no UDF file system.");
        var vdsLength = BinaryPrimitives.ReadUInt32LittleEndian(anchor.AsSpan(16));
        var vdsStart = BinaryPrimitives.ReadUInt32LittleEndian(anchor.AsSpan(20));

        long? partitionStart = null;
        (uint Lbn, int Partition)? fileSet = null;
        (int Partition, uint Lbn)? metadataFile = null;
        for (var i = 0; i < Math.Min(64, vdsLength / Sector); i++)
        {
            var d = ReadSector(stream, vdsStart + i);
            var tag = Tag(d);
            if (tag == 5) partitionStart ??= BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(188));
            else if (tag == 6)
            {
                fileSet = (BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(252)), BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(256)));
                metadataFile = MetadataFile(d);
            }
            else if (tag == 8) break;
        }
        if (partitionStart is null || fileSet is null) throw new DvdException("The disc's UDF file system is incomplete.");

        var reader = new UdfReader(partitionStart.Value);
        if (metadataFile is { } file)
        {
            reader._metadata = reader.ReadEntry(stream, "the metadata", isDirectory: false, file.Lbn, partition: 0).Extents;
            reader._metadataPartition = file.Partition;
        }
        var fsd = ReadSector(stream, reader.SectorOf(fileSet.Value.Partition, fileSet.Value.Lbn));
        if (Tag(fsd) != 256) throw new DvdException("The disc's UDF file set is missing.");
        var root = reader.ReadEntry(stream, "", isDirectory: true, BinaryPrimitives.ReadUInt32LittleEndian(fsd.AsSpan(404)),
            BinaryPrimitives.ReadUInt16LittleEndian(fsd.AsSpan(408)));
        reader.Root = reader.List(stream, root);
        return reader;
    }

    /// <summary>The metadata partition of a logical volume descriptor: its number among the partition maps and its file.</summary>
    private static (int Partition, uint Lbn)? MetadataFile(byte[] d)
    {
        var count = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(268));
        for (int i = 0, at = 440; i < count && at + 2 <= d.Length && d[at + 1] >= 2 && at + d[at + 1] <= d.Length; at += d[at + 1], i++)
        {
            if (d[at] == 2 && d[at + 1] >= 64 && Encoding.ASCII.GetString(d, at + 5, 23) == "*UDF Metadata Partition")
                return (i, BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(at + 40)));
        }
        return null;
    }

    /// <summary>The image's sector of a partition's block.</summary>
    private long SectorOf(int partition, long lbn)
    {
        if (partition != _metadataPartition) return _partitionStart + lbn;
        foreach (var extent in _metadata)
        {
            var sectors = (extent.Length + Sector - 1) / Sector;
            if (lbn < sectors) return extent.Sector + lbn;
            lbn -= sectors;
        }
        throw new DvdException("The disc's UDF metadata is cut short.");
    }

    /// <summary>The entries of a directory.</summary>
    public IReadOnlyList<Entry> List(Stream stream, Entry directory)
    {
        var data = ReadAll(stream, directory);
        var entries = new List<Entry>();
        for (var at = 0; at + 38 <= data.Length;)
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)) != 257) break;
            var characteristics = data[at + 18];
            var nameLength = data[at + 19];
            var icb = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 24));
            var partition = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at + 28));
            var useLength = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at + 36));
            var nameAt = at + 38 + useLength;
            if (nameAt + nameLength > data.Length) break;
            var isParent = (characteristics & 0x08) != 0;
            if (!isParent && nameLength > 0)
            {
                var name = DString(data.AsSpan(nameAt, nameLength));
                entries.Add(ReadEntry(stream, name, (characteristics & 0x02) != 0, icb, partition));
            }
            at += (38 + useLength + nameLength + 3) & ~3;
        }
        return entries;
    }

    private Entry ReadEntry(Stream stream, string name, bool isDirectory, uint icbLbn, int partition)
    {
        var sector = SectorOf(partition, icbLbn);
        var fe = ReadSector(stream, sector);
        var tag = Tag(fe);
        int eaAt, adAt;
        if (tag == 261) (eaAt, adAt) = (168, 176);
        else if (tag == 266) (eaAt, adAt) = (208, 216);
        else throw new DvdException($"The disc's file entry for {name} is unreadable.");
        var allocation = BinaryPrimitives.ReadUInt16LittleEndian(fe.AsSpan(34)) & 7;
        var length = (long)BinaryPrimitives.ReadUInt64LittleEndian(fe.AsSpan(56));
        var eaLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(fe.AsSpan(eaAt));
        var adLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(fe.AsSpan(eaAt + 4));
        var ads = adAt + eaLength;
        if (ads + adLength > Sector) throw new DvdException($"The disc's file entry for {name} is too large.");

        var extents = new List<Extent>();
        if (allocation == 3)
        {
            // Data embedded in the entry: only small directories do this; keep it as a pseudo extent (negative sector).
            extents.Add(new Extent(-sector * Sector - ads, Math.Min(length, adLength)));
        }
        else
        {
            var size = allocation == 1 ? 16 : 8;
            var left = length;
            var (block, at, end) = (fe, ads, ads + adLength);
            for (var blocks = 0; at + size <= end && left > 0;)
            {
                var raw = BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(at));
                var extentLength = raw & 0x3FFFFFFF;
                var type = raw >> 30;
                if (extentLength == 0) break;
                var lbn = BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(at + 4));
                var inPartition = size == 16 ? BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(at + 8)) : partition;
                at += size;
                if (type == 3)
                {
                    // The list goes on in another block (an allocation extent descriptor).
                    block = ReadSector(stream, SectorOf(inPartition, lbn));
                    if (Tag(block) != 258 || ++blocks > 4096) throw new DvdException($"The disc's extents of {name} are unreadable.");
                    at = 24;
                    end = Math.Min(Sector, 24 + (int)BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(20)));
                    continue;
                }
                var take = Math.Min(extentLength, left);
                if (type == 0) extents.Add(new Extent(SectorOf(inPartition, lbn), take));
                left -= take;
            }
        }
        return new Entry(name, isDirectory, sector, extents);
    }

    internal static byte[] ReadAll(Stream stream, Entry entry)
    {
        var total = entry.Extents.Sum(e => e.Length);
        if (total > 4 * 1024 * 1024) throw new DvdException("A directory or table on the disc is too large.");
        var data = new byte[total];
        var at = 0;
        foreach (var extent in entry.Extents)
        {
            stream.Position = extent.Sector >= 0 ? extent.Sector * Sector : -extent.Sector;
            stream.ReadExactly(data, at, (int)extent.Length);
            at += (int)extent.Length;
        }
        return data;
    }

    private static byte[] ReadSector(Stream stream, long sector)
    {
        var data = new byte[Sector];
        stream.Position = sector * Sector;
        var read = stream.ReadAtLeast(data, Sector, throwOnEndOfStream: false);
        if (read < Sector) throw new DvdException("The disc image is cut short.");
        return data;
    }

    private static int Tag(byte[] d) => BinaryPrimitives.ReadUInt16LittleEndian(d);

    /// <summary>An OSTA compressed unicode name: 8 = one byte per character, 16 = UTF-16 big endian.</summary>
    private static string DString(ReadOnlySpan<byte> d) => d[0] switch
    {
        8 => Encoding.Latin1.GetString(d[1..]),
        16 => Encoding.BigEndianUnicode.GetString(d[1..]),
        _ => Encoding.Latin1.GetString(d[1..]),
    };
}
