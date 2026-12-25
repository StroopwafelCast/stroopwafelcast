namespace StroopwafelCast.Core.LiveTv.Tuners.Si;

/// <summary>CRC-32/MPEG-2 (poly 0x04C11DB7, init 0xFFFFFFFF, not reflected, no final xor): every PSI/SI section ends with it.</summary>
public static class Crc32Mpeg
{
    private static readonly uint[] Table = Build();

    private static uint[] Build()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i << 24;
            for (var bit = 0; bit < 8; bit++) c = (c & 0x80000000) != 0 ? (c << 1) ^ 0x04C11DB7 : c << 1;
            table[i] = c;
        }
        return table;
    }

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data) crc = (crc << 8) ^ Table[((crc >> 24) ^ b) & 0xFF];
        return crc;
    }
}

/// <summary>Reading MPEG transport stream packets (188 bytes, sync byte 0x47).</summary>
public static class TsPacket
{
    public const int Size = 188;
    public const byte Sync = 0x47;
    public const int NullPid = 0x1FFF;

    public static int Pid(ReadOnlySpan<byte> p) => ((p[1] & 0x1F) << 8) | p[2];

    public static bool PayloadUnitStart(ReadOnlySpan<byte> p) => (p[1] & 0x40) != 0;

    public static bool TransportError(ReadOnlySpan<byte> p) => (p[1] & 0x80) != 0;

    /// <summary>The transport scrambling control bits: non-zero means the payload is encrypted.</summary>
    public static int Scrambling(ReadOnlySpan<byte> p) => (p[3] >> 6) & 0x03;

    public static bool HasAdaptation(ReadOnlySpan<byte> p) => (p[3] & 0x20) != 0;

    public static bool HasPayload(ReadOnlySpan<byte> p) => (p[3] & 0x10) != 0;

    public static int ContinuityCounter(ReadOnlySpan<byte> p) => p[3] & 0x0F;

    /// <summary>The payload after the header and any adaptation field (empty when there is none).</summary>
    public static ReadOnlySpan<byte> Payload(ReadOnlySpan<byte> p)
    {
        if (!HasPayload(p)) return [];
        var start = 4;
        if (HasAdaptation(p)) start += 1 + p[4];
        return start >= Size ? [] : p[start..Size];
    }

    /// <summary>The PCR in 27 MHz ticks, when the adaptation field carries one.</summary>
    public static bool TryPcr(ReadOnlySpan<byte> p, out long pcr)
    {
        pcr = 0;
        if (!HasAdaptation(p) || p[4] < 7 || (p[5] & 0x10) == 0) return false;
        long @base = ((long)p[6] << 25) | ((long)p[7] << 17) | ((long)p[8] << 9) | ((long)p[9] << 1) | ((long)p[10] >> 7);
        var extension = ((p[10] & 0x01) << 8) | p[11];
        pcr = @base * 300 + extension;
        return true;
    }

    /// <summary>Whether the adaptation field says this packet starts a new, discontinuous timeline.</summary>
    public static bool Discontinuity(ReadOnlySpan<byte> p) => HasAdaptation(p) && p[4] > 0 && (p[5] & 0x80) != 0;
}

/// <summary>Reading the header of a PES packet (a picture, sound, teletext) at the start of a TS packet's payload.</summary>
public static class PesHeader
{
    /// <summary>The presentation time (90 kHz, 33 bits), when this is the start of a PES packet that has one.</summary>
    public static bool TryPts(ReadOnlySpan<byte> p, out long pts)
    {
        pts = 0;
        if (p.Length < 14 || p[0] != 0 || p[1] != 0 || p[2] != 1 || (p[7] & 0x80) == 0) return false;
        pts = ((long)(p[9] & 0x0E) << 29) | ((long)p[10] << 22) | ((long)(p[11] & 0xFE) << 14) | ((long)p[12] << 7) | ((long)p[13] >> 1);
        return true;
    }
}

/// <summary>
/// Puts the PES packets of a stream's private data (teletext) together again from its TS packets. For a transport
/// stream with one such stream; packets of others are skipped.
/// </summary>
public sealed class PesAssembler
{
    private const byte PrivateStream1 = 0xBD;
    private readonly byte[] _buffer = new byte[6 + ushort.MaxValue];
    private int _pid = -1, _length, _expected;

    /// <summary>Calls <paramref name="complete"/> with the payload and the time of each whole PES packet that has a time.</summary>
    public void Push(ReadOnlySpan<byte> packet, PesHandler complete)
    {
        var payload = TsPacket.Payload(packet);
        if (TsPacket.PayloadUnitStart(packet) && payload.Length >= 9 && payload[0] == 0 && payload[1] == 0 && payload[2] == 1 && payload[3] == PrivateStream1)
        {
            _pid = TsPacket.Pid(packet);
            _length = 0;
            _expected = 6 + ((payload[4] << 8) | payload[5]);
        }
        else if (TsPacket.Pid(packet) != _pid || _expected == 0) return;
        var take = Math.Min(payload.Length, _expected - _length);
        payload[..take].CopyTo(_buffer.AsSpan(_length));
        _length += take;
        if (_length < _expected) return;
        var pes = _buffer.AsSpan(0, _expected);
        _expected = 0;
        if (PesHeader.TryPts(pes, out var pts) && 9 + pes[8] < pes.Length) complete(pes[(9 + pes[8])..], pts);
    }

    public delegate void PesHandler(ReadOnlySpan<byte> payload, long pts);
}

/// <summary>
/// Cuts a byte stream into whole TS packets, finding the sync byte again after garbage. The demux delivers whole
/// packets, but reads don't have to end on a packet boundary.
/// </summary>
public sealed class TsPacketizer
{
    private readonly byte[] _carry = new byte[TsPacket.Size];
    private int _carried;

    public long Resyncs { get; private set; }

    /// <summary>Calls <paramref name="packet"/> for every whole packet in what was carried over plus <paramref name="data"/>.</summary>
    public void Push(ReadOnlySpan<byte> data, PacketHandler packet)
    {
        if (_carried > 0)
        {
            var need = TsPacket.Size - _carried;
            if (data.Length < need)
            {
                data.CopyTo(_carry.AsSpan(_carried));
                _carried += data.Length;
                return;
            }
            data[..need].CopyTo(_carry.AsSpan(_carried));
            data = data[need..];
            _carried = 0;
            if (_carry[0] == TsPacket.Sync) packet(_carry);
            else Resyncs++;
        }
        var i = 0;
        while (i < data.Length)
        {
            if (data[i] != TsPacket.Sync)
            {
                var next = data[i..].IndexOf(TsPacket.Sync);
                Resyncs++;
                if (next < 0) return;
                i += next;
                continue;
            }
            if (data.Length - i < TsPacket.Size)
            {
                data[i..].CopyTo(_carry);
                _carried = data.Length - i;
                return;
            }
            packet(data.Slice(i, TsPacket.Size));
            i += TsPacket.Size;
        }
    }

    public delegate void PacketHandler(ReadOnlySpan<byte> packet);
}

/// <summary>
/// Reassembles PSI/SI sections on one PID: pointer fields, sections spanning packets, several sections in one packet,
/// stuffing. Sections whose CRC fails, or that a continuity error interrupted, are dropped.
/// </summary>
public sealed class SectionAssembler
{
    private readonly byte[] _buffer = new byte[4096 + 3];
    private int _length;
    private int _expected = -1; // total section length including the 3-byte header, once known
    private int _lastCc = -1;

    public long CrcErrors { get; private set; }

    /// <summary>Feeds one packet of this PID; calls <paramref name="section"/> for each complete, valid section.</summary>
    public void Push(ReadOnlySpan<byte> packet, Action<ReadOnlyMemory<byte>> section)
    {
        if (TsPacket.TransportError(packet)) return;
        if (!TsPacket.HasPayload(packet)) return;
        var cc = TsPacket.ContinuityCounter(packet);
        if (_lastCc >= 0 && cc == _lastCc) return; // a duplicate
        var continuous = _lastCc < 0 || cc == ((_lastCc + 1) & 0x0F);
        _lastCc = cc;
        var payload = TsPacket.Payload(packet);
        if (payload.IsEmpty) return;

        if (TsPacket.PayloadUnitStart(packet))
        {
            var pointer = payload[0];
            if (1 + pointer > payload.Length)
            {
                Reset();
                return;
            }
            // The bytes before the pointer finish the section in progress.
            if (_length > 0 && continuous) Append(payload.Slice(1, pointer), section);
            Reset();
            Append(payload[(1 + pointer)..], section);
        }
        else if (_length > 0)
        {
            if (!continuous)
            {
                Reset();
                return;
            }
            Append(payload, section);
        }
    }

    private void Append(ReadOnlySpan<byte> data, Action<ReadOnlyMemory<byte>> section)
    {
        while (!data.IsEmpty)
        {
            if (_length == 0 && data[0] == 0xFF) return; // stuffing after the last section
            if (_expected < 0)
            {
                var take = Math.Min(3 - _length, data.Length);
                data[..take].CopyTo(_buffer.AsSpan(_length));
                _length += take;
                data = data[take..];
                if (_length < 3) return;
                _expected = 3 + (((_buffer[1] & 0x0F) << 8) | _buffer[2]);
                if (_expected > _buffer.Length)
                {
                    Reset();
                    return;
                }
            }
            var copy = Math.Min(_expected - _length, data.Length);
            data[..copy].CopyTo(_buffer.AsSpan(_length));
            _length += copy;
            data = data[copy..];
            if (_length < _expected) return;

            var complete = _buffer.AsSpan(0, _expected);
            var syntax = (complete[1] & 0x80) != 0;
            // Long sections carry a CRC (TDT, a short section, doesn't).
            if (!syntax || Crc32Mpeg.Compute(complete) == 0) section(complete.ToArray());
            else CrcErrors++;
            Reset();
        }
    }

    private void Reset()
    {
        _length = 0;
        _expected = -1;
    }
}
