using System.Buffers.Binary;

namespace StroopwafelCast.Core.Playback.Hls;

/// <summary>The video track of a fragmented MP4, from its <c>moov</c>: what the times in its fragments are in.</summary>
public sealed record FragmentTrack(uint Id, uint Timescale);

/// <summary>
/// Where a fragment (<c>moof</c>) starts and how long it is, in seconds, by its video track, and whether it starts with
/// a keyframe. Reads only what ffmpeg's MP4 muxer writes for <see cref="Remuxer"/>.
/// </summary>
public sealed record FragmentInfo(double Start, double Duration, bool StartsWithKeyframe)
{
    /// <summary>Set in a sample's flags when it isn't a keyframe (ISO/IEC 14496-12, 8.8.3.1).</summary>
    private const uint NonSync = 0x10000;

    /// <summary>The video track, or null when the header has none.</summary>
    /// <param name="moov">The content of the box, without its header.</param>
    public static FragmentTrack? VideoTrack(ReadOnlySpan<byte> moov)
    {
        while (Next(ref moov, out var type, out var trak))
        {
            if (type != "trak") continue;
            var mdia = Find(trak, "mdia");
            var handler = Find(mdia, "hdlr");
            if (handler.Length < 12 || !handler[8..12].SequenceEqual("vide"u8)) continue;
            var tkhd = Find(trak, "tkhd");
            var mdhd = Find(mdia, "mdhd");
            // Version 1 has 64-bit creation and modification times before the field.
            var id = BinaryPrimitives.ReadUInt32BigEndian(tkhd[(tkhd[0] == 1 ? 20 : 12)..]);
            var timescale = BinaryPrimitives.ReadUInt32BigEndian(mdhd[(mdhd[0] == 1 ? 20 : 12)..]);
            return timescale == 0 ? null : new FragmentTrack(id, timescale);
        }
        return null;
    }

    /// <summary>The fragment, or null when it has no video.</summary>
    /// <param name="moof">The content of the box, without its header.</param>
    public static FragmentInfo? Read(ReadOnlySpan<byte> moof, FragmentTrack video)
    {
        while (Next(ref moof, out var type, out var traf))
        {
            if (type != "traf") continue;
            var tfhd = Find(traf, "tfhd");
            if (BinaryPrimitives.ReadUInt32BigEndian(tfhd[4..]) != video.Id) continue;
            var flags = Flags(tfhd);
            var at = 8;
            if ((flags & 0x1) != 0) at += 8; // base data offset
            if ((flags & 0x2) != 0) at += 4; // sample description
            var defaultDuration = (flags & 0x8) != 0 ? Take(tfhd, ref at) : 0;
            if ((flags & 0x10) != 0) at += 4; // sample size
            var defaultFlags = (flags & 0x20) != 0 ? Take(tfhd, ref at) : NonSync;

            var tfdt = Find(traf, "tfdt");
            var start = tfdt[0] == 1 ? BinaryPrimitives.ReadUInt64BigEndian(tfdt[4..]) : BinaryPrimitives.ReadUInt32BigEndian(tfdt[4..]);

            ulong duration = 0;
            uint? first = null;
            while (Next(ref traf, out var kind, out var trun))
            {
                if (kind != "trun") continue;
                var run = Flags(trun);
                var count = BinaryPrimitives.ReadUInt32BigEndian(trun[4..]);
                var pos = 8;
                if ((run & 0x1) != 0) pos += 4; // data offset
                uint? firstFlags = (run & 0x4) != 0 ? Take(trun, ref pos) : null;
                for (var i = 0u; i < count; i++)
                {
                    duration += (run & 0x100) != 0 ? Take(trun, ref pos) : defaultDuration;
                    if ((run & 0x200) != 0) pos += 4; // size
                    var sample = (run & 0x400) != 0 ? Take(trun, ref pos) : defaultFlags;
                    if ((run & 0x800) != 0) pos += 4; // composition offset
                    if (i == 0) first ??= firstFlags ?? sample;
                }
            }
            if (first is null) return null;
            return new FragmentInfo((double)start / video.Timescale, (double)duration / video.Timescale, (first & NonSync) == 0);
        }
        return null;
    }

    private static uint Flags(ReadOnlySpan<byte> box) => BinaryPrimitives.ReadUInt32BigEndian(box) & 0xFFFFFF;

    private static uint Take(ReadOnlySpan<byte> box, ref int at)
    {
        var value = BinaryPrimitives.ReadUInt32BigEndian(box[at..]);
        at += 4;
        return value;
    }

    private static ReadOnlySpan<byte> Find(ReadOnlySpan<byte> boxes, string name)
    {
        while (Next(ref boxes, out var type, out var content))
            if (type == name) return content;
        throw new InvalidDataException($"The stream has no {name} box.");
    }

    /// <summary>Takes the next box off <paramref name="boxes"/>; false at the end.</summary>
    private static bool Next(scoped ref ReadOnlySpan<byte> boxes, out string type, out ReadOnlySpan<byte> content)
    {
        type = "";
        content = default;
        if (boxes.Length < 8) return false;
        var size = BinaryPrimitives.ReadUInt32BigEndian(boxes);
        if (size < 8 || size > boxes.Length) throw new InvalidDataException("The stream has a broken box.");
        type = System.Text.Encoding.Latin1.GetString(boxes[4..8]);
        content = boxes[8..(int)size];
        boxes = boxes[(int)size..];
        return true;
    }
}
