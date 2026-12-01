namespace StroopwafelCast.Core.Discs;

/// <summary>One PES packet inside a DVD pack: where its header, timestamps and payload are within the sector.</summary>
public readonly record struct PesPacket(int StreamId, int SubstreamId, int Start, int PayloadAt, int End, int PtsAt, int DtsAt)
{
    /// <summary>Private stream 1's substreams: 0x20–0x3F subpictures, 0x80–0x87 AC-3, 0x88–0x8F DTS, 0xA0–0xA7 LPCM.</summary>
    public bool IsPrivate1 => StreamId == 0xBD;

    public bool IsVideo => StreamId is >= 0xE0 and <= 0xEF;

    /// <summary>MPEG audio streams 0xC0–0xC7.</summary>
    public bool IsMpegAudio => StreamId is >= 0xC0 and <= 0xC7;
}

/// <summary>
/// The MPEG-2 program stream as DVDs use it: every 2048-byte sector is one pack (pack header, perhaps a system header,
/// then PES packets), so packs can be read, filtered and retimed one sector at a time.
/// </summary>
public static class ProgramStream
{
    /// <summary>The PES packets of one pack (empty when the sector isn't a pack).</summary>
    public static List<PesPacket> Packets(ReadOnlySpan<byte> s)
    {
        var list = new List<PesPacket>(2);
        if (s.Length < 14 || s[0] != 0 || s[1] != 0 || s[2] != 1 || s[3] != 0xBA) return list;
        var at = (s[4] & 0xC0) == 0x40 ? 14 + (s[13] & 7) : 12; // MPEG-2 pack header, else MPEG-1
        while (at + 6 <= s.Length)
        {
            if (s[at] != 0 || s[at + 1] != 0 || s[at + 2] != 1) break;
            int id = s[at + 3];
            var length = (s[at + 4] << 8) | s[at + 5];
            var end = at + 6 + length;
            if (end > s.Length) break;
            if (id is 0xBB or 0xBE or 0xBF)
            {
                list.Add(new PesPacket(id, -1, at, at + 6, end, -1, -1));
                at = end;
                continue;
            }
            int payload, ptsAt = -1, dtsAt = -1;
            if ((s[at + 6] & 0xC0) == 0x80)
            {
                var flags = s[at + 7];
                payload = at + 9 + s[at + 8];
                if ((flags & 0x80) != 0) ptsAt = at + 9;
                if ((flags & 0xC0) == 0xC0) dtsAt = at + 14;
            }
            else
            {
                // MPEG-1 style header (menus authored as MPEG-1): stuffing, optional STD buffer, then timestamps.
                var p = at + 6;
                while (p < end && s[p] == 0xFF) p++;
                if (p < end && (s[p] & 0xC0) == 0x40) p += 2;
                if (p < end && (s[p] & 0xF0) == 0x20) { ptsAt = p; p += 5; }
                else if (p < end && (s[p] & 0xF0) == 0x30) { ptsAt = p; dtsAt = p + 5; p += 10; }
                else p++;
                payload = p;
            }
            if (payload > end) break;
            var sub = id == 0xBD && payload < end ? s[payload] : -1;
            list.Add(new PesPacket(id, sub, at, payload, end, ptsAt, dtsAt));
            at = end;
        }
        return list;
    }

    /// <summary>A 33-bit PTS/DTS (90 kHz) from its 5 bytes.</summary>
    public static long ReadTimestamp(ReadOnlySpan<byte> t) =>
        ((long)(t[0] & 0x0E) << 29) | ((long)t[1] << 22) | ((long)(t[2] & 0xFE) << 14) | ((long)t[3] << 7) | ((long)t[4] >> 1);

    /// <summary>Writes a PTS/DTS keeping its 4-bit prefix and markers.</summary>
    public static void WriteTimestamp(Span<byte> t, long value)
    {
        value &= 0x1FFFFFFFF;
        t[0] = (byte)((t[0] & 0xF1) | (int)((value >> 29) & 0x0E));
        t[1] = (byte)(value >> 22);
        t[2] = (byte)(((value >> 14) & 0xFE) | 1);
        t[3] = (byte)(value >> 7);
        t[4] = (byte)(((value << 1) & 0xFE) | 1);
    }

    /// <summary>An MPEG-2 pack header's SCR base (90 kHz), bytes 4–9 of the sector.</summary>
    public static long ReadScr(ReadOnlySpan<byte> s) =>
        ((long)(s[4] & 0x38) << 27) | ((long)(s[4] & 0x03) << 28) | ((long)s[5] << 20) | ((long)(s[6] & 0xF8) << 12) |
        ((long)(s[6] & 0x03) << 13) | ((long)s[7] << 5) | ((long)s[8] >> 3);

    /// <summary>Writes an MPEG-2 pack header's SCR base, keeping its extension and markers.</summary>
    public static void WriteScr(Span<byte> s, long value)
    {
        value &= 0x1FFFFFFFF;
        s[4] = (byte)((s[4] & 0xC4) | (int)((value >> 27) & 0x38) | (int)((value >> 28) & 0x03));
        s[5] = (byte)(value >> 20);
        s[6] = (byte)((s[6] & 0x04) | (int)((value >> 12) & 0xF8) | (int)((value >> 13) & 0x03));
        s[7] = (byte)(value >> 5);
        s[8] = (byte)((s[8] & 0x07) | (int)((value << 3) & 0xF8));
    }

    /// <summary>True when any PES packet of the pack is CSS-scrambled (its scrambling control bits are set).</summary>
    public static bool IsScrambled(ReadOnlySpan<byte> s)
    {
        foreach (var p in Packets(s))
        {
            if (p.StreamId is 0xBB or 0xBE or 0xBF) continue;
            if (p.Start + 6 < s.Length && (s[p.Start + 6] & 0xC0) == 0x80 && (s[p.Start + 6] & 0x30) != 0) return true;
        }
        return false;
    }
}
