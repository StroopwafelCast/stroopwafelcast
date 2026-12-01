using System.Buffers.Binary;

namespace StroopwafelCast.Core.Discs;

/// <summary>
/// A decoded subpicture unit: a 2-bit indexed bitmap (one byte per pixel, values 0–3) placed at
/// <see cref="X"/>,<see cref="Y"/> in storage pixels, shown from <see cref="Start"/> to <see cref="End"/> seconds after
/// its PTS (End null: until the next one). <see cref="Colours"/> and <see cref="Contrasts"/> are its own palette
/// indices and alphas (0–15) for pixel indices 0–3, used outside a highlighted button.
/// </summary>
public sealed record Subpicture(
    long Pts,
    double Start,
    double? End,
    bool Forced,
    int X,
    int Y,
    int Width,
    int Height,
    byte[] Pixels,
    int[] Colours,
    int[] Contrasts);

/// <summary>Decodes DVD subpicture units (the run-length bitmaps of menus' buttons and of subtitles).</summary>
public static class SpuDecoder
{
    /// <summary>Gathers subpicture units of one stream from PES payloads (without the substream byte).</summary>
    public sealed class Assembler
    {
        private byte[]? _unit;
        private int _filled;
        private long _pts;

        /// <summary>No unit begun: the next payload must be a unit's first (one that carries a PTS).</summary>
        public bool Idle => _unit is null;

        /// <summary>Adds a payload; returns a whole unit when this one completes it.</summary>
        public (byte[] Unit, long Pts)? Add(ReadOnlySpan<byte> payload, long? pts)
        {
            if (_unit is null)
            {
                if (payload.Length < 2) return null;
                var size = BinaryPrimitives.ReadUInt16BigEndian(payload);
                if (size < 4) return null;
                _unit = new byte[size];
                _filled = 0;
                _pts = pts ?? 0;
            }
            var take = Math.Min(payload.Length, _unit.Length - _filled);
            payload[..take].CopyTo(_unit.AsSpan(_filled));
            _filled += take;
            if (_filled < _unit.Length) return null;
            var done = (_unit, _pts);
            _unit = null;
            return done;
        }
    }

    /// <summary>Decodes one whole unit. Returns null for a unit without a picture.</summary>
    public static Subpicture? Decode(byte[] unit, long pts)
    {
        if (unit.Length < 4) return null;
        var commandsAt = BinaryPrimitives.ReadUInt16BigEndian(unit.AsSpan(2));
        int x1 = 0, x2 = -1, y1 = 0, y2 = -1, top = -1, bottom = -1;
        int[] colours = [0, 1, 2, 3], contrasts = [0, 15, 15, 15];
        double? start = null, end = null;
        var forced = false;

        var sequence = commandsAt;
        for (var guard = 0; guard < 64 && sequence + 4 <= unit.Length; guard++)
        {
            var delay = BinaryPrimitives.ReadUInt16BigEndian(unit.AsSpan(sequence)) * 1024 / 90000.0;
            var next = BinaryPrimitives.ReadUInt16BigEndian(unit.AsSpan(sequence + 2));
            var at = sequence + 4;
            var stop = false;
            while (at < unit.Length && !stop)
            {
                switch (unit[at++])
                {
                    case 0x00: forced = true; start ??= delay; break;
                    case 0x01: start ??= delay; break;
                    case 0x02: end ??= delay; break;
                    case 0x03:
                        if (at + 2 > unit.Length) { stop = true; break; }
                        colours = Nibbles(unit[at], unit[at + 1]);
                        at += 2;
                        break;
                    case 0x04:
                        if (at + 2 > unit.Length) { stop = true; break; }
                        contrasts = Nibbles(unit[at], unit[at + 1]);
                        at += 2;
                        break;
                    case 0x05:
                        if (at + 6 > unit.Length) { stop = true; break; }
                        x1 = (unit[at] << 4) | (unit[at + 1] >> 4);
                        x2 = ((unit[at + 1] & 0x0F) << 8) | unit[at + 2];
                        y1 = (unit[at + 3] << 4) | (unit[at + 4] >> 4);
                        y2 = ((unit[at + 4] & 0x0F) << 8) | unit[at + 5];
                        at += 6;
                        break;
                    case 0x06:
                        if (at + 4 > unit.Length) { stop = true; break; }
                        top = BinaryPrimitives.ReadUInt16BigEndian(unit.AsSpan(at));
                        bottom = BinaryPrimitives.ReadUInt16BigEndian(unit.AsSpan(at + 2));
                        at += 4;
                        break;
                    case 0x07:
                        // Colour/contrast changes per area: skipped (rare; the plain colours still show).
                        if (at + 2 > unit.Length) { stop = true; break; }
                        at += BinaryPrimitives.ReadUInt16BigEndian(unit.AsSpan(at));
                        break;
                    default:
                        stop = true; // 0xFF CMD_END, or anything unknown
                        break;
                }
            }
            if (next == sequence) break;
            sequence = next;
        }

        var width = x2 - x1 + 1;
        var height = y2 - y1 + 1;
        if (width <= 0 || height <= 0 || width > 1920 || height > 1152 || top < 0 || bottom < 0) return null;
        var pixels = new byte[width * height];
        var data = unit.AsSpan(0, Math.Min(unit.Length, commandsAt));
        DecodeField(data, top, pixels, width, height, 0);
        DecodeField(data, bottom, pixels, width, height, 1);
        return new Subpicture(pts, start ?? 0, end, forced, x1, y1, width, height, pixels, colours, contrasts);
    }

    /// <summary>Palette index or contrast nibbles, stored as e2 e1 p b; returned for pixel indices 0 (b) to 3 (e2).</summary>
    private static int[] Nibbles(byte a, byte b) => [b & 0x0F, b >> 4, a & 0x0F, a >> 4];

    private static void DecodeField(ReadOnlySpan<byte> data, int offset, byte[] pixels, int width, int height, int first)
    {
        var reader = new NibbleReader(data, offset);
        for (var y = first; y < height; y += 2)
        {
            var x = 0;
            while (x < width)
            {
                if (reader.AtEnd) return;
                int v = reader.Next();
                if (v < 0x4)
                {
                    v = (v << 4) | reader.Next();
                    if (v < 0x10)
                    {
                        v = (v << 4) | reader.Next();
                        if (v < 0x40)
                        {
                            v = (v << 4) | reader.Next();
                            if (v < 0x4) v |= (width - x) << 2; // run to the end of the line
                        }
                    }
                }
                var length = Math.Min(v >> 2, width - x);
                var colour = (byte)(v & 3);
                pixels.AsSpan(y * width + x, length).Fill(colour);
                x += Math.Max(length, 1);
            }
            reader.Align();
        }
    }

    private ref struct NibbleReader(ReadOnlySpan<byte> data, int offset)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _nibble = offset * 2;

        public readonly bool AtEnd => _nibble / 2 >= _data.Length;

        public int Next()
        {
            if (AtEnd) return 0;
            var b = _data[_nibble / 2];
            var v = (_nibble & 1) == 0 ? b >> 4 : b & 0x0F;
            _nibble++;
            return v;
        }

        public void Align()
        {
            if ((_nibble & 1) != 0) _nibble++;
        }
    }
}
