using System.Numerics;
using StroopwafelCast.Core.LiveTv.Teletext;
using StroopwafelCast.Core.LiveTv.Tuners.Si;

namespace StroopwafelCast.Tests.LiveTv.Teletext;

/// <summary>Writes made-up teletext: the 42-byte packets of a page, their PES payload, and a transport stream with them.</summary>
public static class TeletextWriter
{
    public const string Box = "\u000B\u000B", Unbox = "\u000A\u000A", Tall = "\u000D";
    public const string Red = "\u0001", Green = "\u0002", Yellow = "\u0003", Cyan = "\u0006", White = "\u0007", Mosaic = "\u0011";

    /// <summary>A page's header. <paramref name="page"/>: 0x888 is page 888; <paramref name="national"/> is C12 to C14 with C12 as bit 0.</summary>
    public static byte[] Header(int page, bool subtitle = true, bool erase = true, bool serial = false, int national = 0)
    {
        var p = Start(page, 0);
        int[] digits = [page & 0xF, (page >> 4) & 0xF, 0, erase ? 8 : 0, 0, subtitle ? 8 : 0, 0, (serial ? 1 : 0) | (national << 1)];
        for (var i = 0; i < digits.Length; i++) p[2 + i] = TeletextCodes.Ham84(digits[i]);
        for (var i = 10; i < 42; i++) p[i] = Odd(' ');
        return p;
    }

    /// <summary>A row of a page, padded with spaces; control codes are characters below a space.</summary>
    public static byte[] Row(int page, int row, string text)
    {
        var p = Start(page, row);
        for (var i = 0; i < 40; i++) p[2 + i] = Odd(i < text.Length ? text[i] : ' ');
        return p;
    }

    /// <summary>A packet X/26 with up to 13 triplets; the rest end it.</summary>
    public static byte[] Enhancement(int page, int designation, params (int Address, int Mode, int Data)[] triplets)
    {
        var p = Start(page, 26);
        p[2] = TeletextCodes.Ham84(designation);
        for (var i = 0; i < 13; i++)
        {
            var (address, mode, data) = i < triplets.Length ? triplets[i] : (0x3F, 0x1F, 0x7F);
            Ham2418(address | (mode << 6) | (data << 11)).CopyTo(p, 3 + i * 3);
        }
        return p;
    }

    private static byte[] Start(int page, int row)
    {
        var p = new byte[42];
        var magazine = (page >> 8) & 7;
        p[0] = TeletextCodes.Ham84(magazine | ((row & 1) << 3));
        p[1] = TeletextCodes.Ham84(row >> 1);
        return p;
    }

    private static byte Odd(char c) => (byte)((BitOperations.PopCount((uint)c) & 1) == 0 ? c | 0x80 : c);

    /// <summary>Hamming 24/18 as the standard writes it: data bits at every position that isn't a power of two, odd parity in each group.</summary>
    public static byte[] Ham2418(int value)
    {
        var bits = new bool[25]; // 1 to 24
        var next = 0;
        for (var position = 1; position <= 23; position++)
            if (!BitOperations.IsPow2(position))
                bits[position] = ((value >> next++) & 1) != 0;
        for (var group = 1; group <= 16; group <<= 1)
        {
            var ones = Enumerable.Range(1, 23).Count(p => p != group && (p & group) != 0 && bits[p]);
            bits[group] = ones % 2 == 0;
        }
        bits[24] = bits.Count(b => b) % 2 == 0;
        var word = Enumerable.Range(1, 24).Where(p => bits[p]).Sum(p => 1 << (p - 1));
        return [(byte)word, (byte)(word >> 8), (byte)(word >> 16)];
    }

    /// <summary>The payload of a PES packet with these teletext packets.</summary>
    public static byte[] Payload(params byte[][] packets)
    {
        var payload = new List<byte> { 0x10 };
        foreach (var packet in packets)
        {
            payload.AddRange([0x03, 0x2C, 0xE7, 0xE4]);
            payload.AddRange(packet.Select(TeletextCodes.Reverse));
        }
        return [.. payload];
    }

    /// <summary>TS packets of one teletext PES packet.</summary>
    public static byte[] Packets(byte[] payload, int pid, long pts, ref int counter)
    {
        var length = 8 + payload.Length;
        pts &= (1L << 33) - 1;
        byte[] pes =
        [
            0, 0, 1, 0xBD, (byte)(length >> 8), (byte)length, 0x84, 0x80, 5,
            (byte)(0x21 | ((pts >> 29) & 0x0E)), (byte)(pts >> 22), (byte)(0x01 | ((pts >> 14) & 0xFE)), (byte)(pts >> 7), (byte)(0x01 | (pts << 1)),
            .. payload,
        ];
        var packets = new List<byte>();
        for (var offset = 0; offset < pes.Length;)
        {
            var take = Math.Min(184, pes.Length - offset);
            packets.AddRange([0x47, (byte)((offset == 0 ? 0x40 : 0) | (pid >> 8)), (byte)pid, (byte)((take < 184 ? 0x30 : 0x10) | counter)]);
            counter = (counter + 1) & 0xF;
            if (take < 184)
            {
                packets.Add((byte)(183 - take));
                if (take < 183) packets.Add(0);
                packets.AddRange(Enumerable.Repeat((byte)0xFF, Math.Max(0, 182 - take)));
            }
            packets.AddRange(pes.AsSpan(offset, take));
            offset += take;
        }
        return [.. packets];
    }

    /// <summary>A transport stream with only teletext (Dutch, service 1): what comes at each time, in seconds.</summary>
    public static byte[] Stream(IEnumerable<(double At, byte[] Payload)> pages)
    {
        const int pmtPid = 0x20, pid = 0x100;
        var pat = new TsSectionPacketizer(SiIds.PatPid);
        var pmt = new TsSectionPacketizer(pmtPid);
        var patSection = SectionWriter.Pat(1, 0, [new PatProgram(1, pmtPid)]);
        byte[] descriptor = [0x56, 5, (byte)'d', (byte)'u', (byte)'t', 0x09, 0x00]; // the first page, 100, as many channels say
        var pmtSection = SectionWriter.Long(SiIds.PmtTable, 1, 0, 0, 0, [0xFF, 0xFF, 0xF0, 0, 0x06, 0xE0 | (pid >> 8), pid & 0xFF, 0xF0, (byte)descriptor.Length, .. descriptor]);
        var stream = new List<byte>();
        var counter = 0;
        foreach (var (at, payload) in pages)
        {
            foreach (var packet in pat.Packets(patSection).Concat(pmt.Packets(pmtSection))) stream.AddRange(packet);
            stream.AddRange(Packets(payload, pid, (long)Math.Round(at * 90_000), ref counter));
        }
        return [.. stream];
    }
}
