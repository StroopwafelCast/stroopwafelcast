using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>The 16-bit checksums DAB uses, most significant bit first.</summary>
public sealed class Crc16(ushort polynomial, ushort initial, ushort final)
{
    /// <summary>Over FIBs, access units and data groups (CCITT, inverted).</summary>
    public static readonly Crc16 Ccitt = new(0x1021, 0xFFFF, 0xFFFF);

    /// <summary>Over the start of a DAB+ super frame.</summary>
    public static readonly Crc16 Fire = new(0x782F, 0, 0);

    private readonly ushort[] _table = MakeTable(polynomial);

    private static ushort[] MakeTable(ushort polynomial)
    {
        var table = new ushort[256];
        for (var i = 0; i < 256; i++)
        {
            var crc = i << 8;
            for (var b = 0; b < 8; b++) crc = (crc & 0x8000) != 0 ? crc << 1 ^ polynomial : crc << 1;
            table[i] = (ushort)crc;
        }
        return table;
    }

    public ushort Of(ReadOnlySpan<byte> data)
    {
        var crc = initial;
        foreach (var b in data) crc = (ushort)(crc << 8 ^ _table[(crc >> 8 ^ b) & 0xFF]);
        return (ushort)(crc ^ final);
    }

    /// <summary>Whether the last two bytes are the checksum of the ones before.</summary>
    public bool Matches(ReadOnlySpan<byte> data) => data.Length > 2 && Of(data[..^2]) == (data[^2] << 8 | data[^1]);

    /// <summary>Writes the checksum of the bytes before it in the last two.</summary>
    public void Append(Span<byte> data)
    {
        var crc = Of(data[..^2]);
        data[^2] = (byte)(crc >> 8);
        data[^1] = (byte)crc;
    }
}

/// <summary>Energy dispersal (clause 10): the data mixed with a fixed pseudo-random sequence; twice gives the data again.</summary>
public static class EnergyDispersal
{
    private static readonly byte[] Sequence = Make(384 * 3); // the most a station can have in 24 ms: 384 kbit/s

    private static byte[] Make(int bytes)
    {
        var sequence = new byte[bytes];
        var register = 0x1FF;
        for (var i = 0; i < bytes * 8; i++)
        {
            var bit = (register >> 8 ^ register >> 4) & 1;
            register = (register << 1 | bit) & 0x1FF;
            sequence[i / 8] |= (byte)(bit << (7 - i % 8));
        }
        return sequence;
    }

    public static void Apply(Span<byte> data)
    {
        for (var i = 0; i < data.Length; i++) data[i] ^= Sequence[i];
    }
}

/// <summary>
/// How strongly some bits are protected (clause 11): every bit becomes four, of which a pattern leaves some out. Holds where each
/// sent bit belongs in the full code.
/// </summary>
public sealed class Protection
{
    /// <summary>Which of the eight groups of four gets its next bit first, from the weakest pattern to the strongest.</summary>
    private static ReadOnlySpan<byte> GroupOrder => [0, 4, 2, 6, 1, 5, 3, 7];

    /// <summary>The unequal protection of classic DAB, by its number in the FIC: kbit/s, level, blocks and patterns of its four parts (clause 11.3.1).</summary>
    private static readonly short[] Unequal =
    [
        32, 5, 3, 4, 17, 0, 5, 3, 2, 0, 32, 4, 3, 3, 18, 0, 11, 6, 5, 0, 32, 3, 3, 4, 14, 3, 15, 9, 6, 8, 32, 2, 3, 4, 14, 3, 22, 13, 8, 13,
        32, 1, 3, 5, 13, 3, 24, 17, 12, 17, 48, 5, 4, 3, 26, 3, 5, 4, 2, 3, 48, 4, 3, 4, 26, 3, 9, 6, 4, 6, 48, 3, 3, 4, 26, 3, 15, 10, 6, 9,
        48, 2, 3, 4, 26, 3, 24, 14, 8, 15, 48, 1, 3, 5, 25, 3, 24, 18, 13, 18, 56, 5, 6, 10, 23, 3, 5, 4, 2, 3, 56, 4, 6, 10, 23, 3, 9, 6, 4, 5,
        56, 3, 6, 12, 21, 3, 16, 7, 6, 9, 56, 2, 6, 10, 23, 3, 23, 13, 8, 13, 64, 5, 6, 9, 31, 2, 5, 3, 2, 3, 64, 4, 6, 9, 33, 0, 11, 6, 5, 0,
        64, 3, 6, 12, 27, 3, 16, 8, 6, 9, 64, 2, 6, 10, 29, 3, 23, 13, 8, 13, 64, 1, 6, 11, 28, 3, 24, 18, 12, 18, 80, 5, 6, 10, 41, 3, 6, 3, 2, 3,
        80, 4, 6, 10, 41, 3, 11, 6, 5, 6, 80, 3, 6, 11, 40, 3, 16, 8, 6, 7, 80, 2, 6, 10, 41, 3, 23, 13, 8, 13, 80, 1, 6, 10, 41, 3, 24, 17, 12, 18,
        96, 5, 7, 9, 53, 3, 5, 4, 2, 4, 96, 4, 7, 10, 52, 3, 9, 6, 4, 6, 96, 3, 6, 12, 51, 3, 16, 9, 6, 10, 96, 2, 6, 10, 53, 3, 22, 12, 9, 12,
        96, 1, 6, 13, 50, 3, 24, 18, 13, 19, 112, 5, 14, 17, 50, 3, 5, 4, 2, 5, 112, 4, 11, 21, 49, 3, 9, 6, 4, 8, 112, 3, 11, 23, 47, 3, 16, 8, 6, 9,
        112, 2, 11, 21, 49, 3, 23, 12, 9, 14, 128, 5, 12, 19, 62, 3, 5, 3, 2, 4, 128, 4, 11, 21, 61, 3, 11, 6, 5, 7, 128, 3, 11, 22, 60, 3, 16, 9, 6, 10,
        128, 2, 11, 21, 61, 3, 22, 12, 9, 14, 128, 1, 11, 20, 62, 3, 24, 17, 13, 19, 160, 5, 11, 19, 87, 3, 5, 4, 2, 4, 160, 4, 11, 23, 83, 3, 11, 6, 5, 9,
        160, 3, 11, 24, 82, 3, 16, 8, 6, 11, 160, 2, 11, 21, 85, 3, 22, 11, 9, 13, 160, 1, 11, 22, 84, 3, 24, 18, 12, 19, 192, 5, 11, 20, 110, 3, 6, 4, 2, 5,
        192, 4, 11, 22, 108, 3, 10, 6, 4, 9, 192, 3, 11, 24, 106, 3, 16, 10, 6, 11, 192, 2, 11, 20, 110, 3, 22, 13, 9, 13, 192, 1, 11, 21, 109, 3, 24, 20, 13, 24,
        224, 5, 12, 22, 131, 3, 8, 6, 2, 6, 224, 4, 12, 26, 127, 3, 12, 8, 4, 11, 224, 3, 11, 20, 134, 3, 16, 10, 7, 9, 224, 2, 11, 22, 132, 3, 24, 16, 10, 15,
        224, 1, 11, 24, 130, 3, 24, 20, 12, 20, 256, 5, 11, 24, 154, 3, 6, 5, 2, 5, 256, 4, 11, 24, 154, 3, 12, 9, 5, 10, 256, 3, 11, 27, 151, 3, 16, 10, 7, 10,
        256, 2, 11, 22, 156, 3, 24, 14, 10, 13, 256, 1, 11, 26, 152, 3, 24, 19, 14, 18, 320, 5, 11, 26, 200, 3, 8, 5, 2, 6, 320, 4, 11, 25, 201, 3, 13, 9, 5, 10,
        320, 2, 11, 26, 200, 3, 24, 17, 9, 17, 384, 5, 11, 27, 247, 3, 8, 6, 2, 7, 384, 3, 11, 24, 250, 3, 16, 9, 7, 10, 384, 1, 12, 28, 245, 3, 24, 20, 14, 23,
    ];

    /// <summary>The FIC's: four blocks a frame, each 768 bits sent as 2304.</summary>
    public static readonly Protection Fic = new((21, 16), (3, 15));

    /// <summary>For each sent bit its place in the full code, in order.</summary>
    public int[] Positions { get; }

    /// <summary>The bits before the code: a multiple of 32.</summary>
    public int DataBits { get; }

    private Protection(params ReadOnlySpan<(int Blocks, int Pattern)> parts)
    {
        var positions = new List<int>();
        var at = 0;
        foreach (var (blocks, pattern) in parts)
            for (var bit = 0; bit < blocks * 128; bit++, at++)
                if (Sends(pattern, at % 32)) positions.Add(at);
        DataBits = at / 4;
        // The six zeros that empty the coder: two of every four.
        for (var bit = 0; bit < 24; bit++, at++)
            if (bit % 4 < 2) positions.Add(at);
        Positions = [.. positions];
    }

    private static bool Sends(int pattern, int bit)
    {
        // Pattern 1 sends the first of every four and one second; each next pattern sends one bit more.
        var (group, place) = Math.DivRem(bit, 4);
        return place == 0 || (place - 1) * 8 + GroupOrder.IndexOf((byte)group) < pattern;
    }

    /// <summary>
    /// The equal protection of DAB+ (clause 11.3.2) for a station's size in capacity units; null when they don't go together.
    /// </summary>
    /// <param name="b">Profile B (in steps of 32 kbit/s) instead of A (in steps of 8).</param>
    /// <param name="level">1 (strongest) to 4.</param>
    public static Protection? Equal(bool b, int level, int units)
    {
        if (level is < 1 or > 4 || units <= 0) return null;
        ReadOnlySpan<int> steps = b ? [27, 21, 18, 15] : [12, 8, 6, 4];
        var (n, rest) = Math.DivRem(units, steps[level - 1]);
        if (rest != 0 || n > (b ? 12 : 48)) return null;
        if (b)
        {
            ReadOnlySpan<int> patterns = [10, 6, 4, 2];
            return new((24 * n - 3, patterns[level - 1]), (3, patterns[level - 1] - 1));
        }
        return level switch
        {
            1 => new((6 * n - 3, 24), (3, 23)),
            2 when n == 1 => new((5, 13), (1, 12)),
            2 => new((2 * n - 3, 14), (4 * n + 3, 13)),
            3 => new((6 * n - 3, 8), (3, 7)),
            _ => new((4 * n - 3, 3), (2 * n + 3, 2)),
        };
    }

    /// <summary>The unequal protection of classic DAB by its number in the FIC (0–63).</summary>
    public static Protection? ForUnequal(int index)
    {
        if (index < 0 || index >= Unequal.Length / 10) return null;
        var row = Unequal.AsSpan(index * 10 + 2, 8);
        return new((row[0], row[4]), (row[1], row[5]), (row[2], row[6]), (row[3], row[7]));
    }
}

/// <summary>DAB's convolutional code (clause 11.1): every bit gives four, from it and the six bits before.</summary>
public static class ConvolutionalCode
{
    /// <summary>Which of the last seven bits each output adds up, the newest in the lowest bit.</summary>
    internal static ReadOnlySpan<byte> Taps => [0b1101101, 0b1001111, 0b1010011, 0b1101101];

    /// <summary>The four outputs for each content of the register.</summary>
    private static readonly byte[] Outputs = MakeOutputs();

    private static byte[] MakeOutputs()
    {
        var outputs = new byte[4 * 128];
        for (var i = 0; i < outputs.Length; i++) outputs[i] = (byte)(BitOperations.PopCount((uint)(i / 4 & Taps[i % 4])) & 1);
        return outputs;
    }

    /// <summary>The code's sent bits (one per byte) of <paramref name="data"/>, as many as the protection says.</summary>
    public static byte[] Encode(ReadOnlySpan<byte> data, Protection protection)
    {
        var full = new byte[protection.DataBits * 4 + 24];
        var register = 0;
        for (var i = 0; i < protection.DataBits + 6; i++)
        {
            var bit = i < protection.DataBits ? data[i / 8] >> (7 - i % 8) & 1 : 0;
            register = register << 1 & 0x7F | bit;
            Outputs.AsSpan(4 * register, 4).CopyTo(full.AsSpan(4 * i, 4));
        }
        var positions = protection.Positions;
        var sent = new byte[positions.Length];
        for (var i = 0; i < sent.Length; i++) sent[i] = full[positions[i]];
        return sent;
    }
}

/// <summary>
/// The most likely data for received code bits (the Viterbi algorithm). A received bit is how sure it is: positive for a 0,
/// negative for a 1, 0 when it wasn't sent.
/// </summary>
public sealed class Viterbi
{
    private const int States = 64;
    private const int Renormalize = 16; // steps between keeping the metrics small: 16 × 508 stays far within 16 bits

    // For each pair of old states j and j + 32 (the oldest bit) with a new 0: the sign of the first/last, second and third output.
    private static readonly short[] SignA = Signs(0);
    private static readonly short[] SignB = Signs(1);
    private static readonly short[] SignC = Signs(2);

    private readonly short[] _metrics = new short[2 * States];
    private ulong[] _decisions = [];

    private static short[] Signs(int output)
    {
        var signs = new short[States / 2];
        for (var j = 0; j < signs.Length; j++)
            signs[j] = (short)((BitOperations.PopCount((uint)(j << 1 & ConvolutionalCode.Taps[output])) & 1) == 0 ? 0 : -1);
        return signs;
    }

    /// <summary>
    /// Decodes <paramref name="dataBits"/> bits (and the six zeros behind them) from the full code's
    /// <c>4 × (dataBits + 6)</c> received bits into bytes.
    /// </summary>
    public void Decode(ReadOnlySpan<sbyte> code, int dataBits, Span<byte> data)
    {
        var steps = dataBits + 6;
        if (_decisions.Length < steps) _decisions = new ulong[steps];
        code = code[..(4 * steps)];
        var from = _metrics.AsSpan(0, States);
        var to = _metrics.AsSpan(States, States);
        from.Fill(-20000); // it starts empty
        from[0] = 0;
        for (var i = 0; i < steps; i++)
        {
            var a = (short)(code[4 * i] + code[4 * i + 3]);
            _decisions[i] = Step(ref MemoryMarshal.GetReference(from), ref MemoryMarshal.GetReference(to), a, code[4 * i + 1], code[4 * i + 2]);
            var swap = from;
            from = to;
            to = swap;
            if (i % Renormalize == Renormalize - 1) Lower(from);
        }
        // It ends empty too: back from state 0.
        data[..((dataBits + 7) / 8)].Clear();
        var state = 0;
        for (var i = steps - 1; i >= 0; i--)
        {
            var bit = state & 1;
            var j = state >> 1;
            var oldest = (int)(_decisions[i] >> (j + 32 * bit)) & 1;
            if (i < dataBits) data[i / 8] |= (byte)(bit << (7 - i % 8));
            state = j | oldest << 5;
        }
    }

    /// <summary>One bit: for each new state the better of its two old states; says which (evens low, odds high).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Step(ref short from, ref short to, short a, short b, short c)
    {
        ulong decisions = 0;
        var va = Vector128.Create(a);
        var vb = Vector128.Create(b);
        var vc = Vector128.Create(c);
        ref var signA = ref MemoryMarshal.GetArrayDataReference(SignA);
        ref var signB = ref MemoryMarshal.GetArrayDataReference(SignB);
        ref var signC = ref MemoryMarshal.GetArrayDataReference(SignC);
        for (var j = 0; j < States / 2; j += 8)
        {
            // x ^ -1 - -1 is -x: the metric of a new 0 after an oldest 0. The other three are the same or its negative.
            var sa = Vector128.LoadUnsafe(ref signA, (nuint)j);
            var sb = Vector128.LoadUnsafe(ref signB, (nuint)j);
            var sc = Vector128.LoadUnsafe(ref signC, (nuint)j);
            var metric = (va ^ sa) - sa + ((vb ^ sb) - sb) + ((vc ^ sc) - sc);
            var low = Vector128.LoadUnsafe(ref from, (nuint)j);
            var high = Vector128.LoadUnsafe(ref from, (nuint)(j + 32));
            var zero0 = low + metric;
            var zero1 = high - metric;
            var one0 = low - metric;
            var one1 = high + metric;
            decisions |= (ulong)Vector128.GreaterThan(zero1, zero0).ExtractMostSignificantBits() << j;
            decisions |= (ulong)Vector128.GreaterThan(one1, one0).ExtractMostSignificantBits() << (j + 32);
            var evens = Vector128.Max(zero0, zero1);
            var odds = Vector128.Max(one0, one1);
            Interleave(evens, odds, out var first, out var second);
            first.StoreUnsafe(ref to, (nuint)(2 * j));
            second.StoreUnsafe(ref to, (nuint)(2 * j + 8));
        }
        return decisions;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Interleave(Vector128<short> evens, Vector128<short> odds, out Vector128<short> first, out Vector128<short> second)
    {
        if (Sse2.IsSupported)
        {
            first = Sse2.UnpackLow(evens, odds);
            second = Sse2.UnpackHigh(evens, odds);
        }
        else if (AdvSimd.Arm64.IsSupported)
        {
            first = AdvSimd.Arm64.ZipLow(evens, odds);
            second = AdvSimd.Arm64.ZipHigh(evens, odds);
        }
        else
        {
            first = (Vector128.WidenLower(evens.AsUInt16()) | Vector128.WidenLower(odds.AsUInt16()) << 16).AsInt16();
            second = (Vector128.WidenUpper(evens.AsUInt16()) | Vector128.WidenUpper(odds.AsUInt16()) << 16).AsInt16();
        }
    }

    private static void Lower(Span<short> metrics)
    {
        var most = short.MinValue;
        foreach (var m in metrics) most = Math.Max(most, m);
        // Never more than about 6 × 508 × 2 behind; the start values are.
        for (var i = 0; i < metrics.Length; i++) metrics[i] = (short)Math.Max(metrics[i] - most, -20000);
    }
}

/// <summary>
/// The Reed-Solomon code of DAB+ (ETSI TS 102 563, clause 6.1): ten check bytes after 110 bytes, which correct up to five wrong
/// bytes of the 120.
/// </summary>
public static class ReedSolomon
{
    public const int Length = 120;
    public const int Data = 110;
    private const int Checks = Length - Data;

    private static readonly byte[] Exp = new byte[512];
    private static readonly byte[] Log = new byte[256];
    private static readonly byte[] Generator = MakeGenerator();

    private static byte[] MakeGenerator()
    {
        var x = 1;
        for (var i = 0; i < 255; i++)
        {
            Exp[i] = Exp[i + 255] = (byte)x;
            Log[x] = (byte)i;
            x <<= 1;
            if (x > 255) x ^= 0x11D;
        }
        // The product of (x - α^i), i = 0–9, the highest power first.
        var generator = new byte[Checks + 1];
        generator[0] = 1;
        for (var i = 0; i < Checks; i++)
            for (var k = i + 1; k > 0; k--)
                generator[k] ^= Times(generator[k - 1], Exp[i]);
        return generator;
    }

    private static byte Times(byte a, byte b) => a == 0 || b == 0 ? (byte)0 : Exp[Log[a] + Log[b]];
    private static byte Over(byte a, byte b) => a == 0 ? (byte)0 : Exp[Log[a] + 255 - Log[b]];

    /// <summary>Writes the last ten bytes from the first 110.</summary>
    public static void Encode(Span<byte> word)
    {
        var rest = word.Slice(Data, Checks);
        rest.Clear();
        for (var i = 0; i < Data; i++)
        {
            var factor = (byte)(word[i] ^ rest[0]);
            rest[1..].CopyTo(rest);
            rest[^1] = 0;
            for (var k = 0; k < Checks; k++) rest[k] ^= Times(Generator[k + 1], factor);
        }
    }

    /// <summary>Corrects the word; how many bytes were wrong, or -1 when there were too many (the word is left as it was).</summary>
    public static int Decode(Span<byte> word)
    {
        Span<byte> syndromes = stackalloc byte[Checks];
        var clean = true;
        for (var i = 0; i < Checks; i++)
        {
            byte s = 0;
            var root = Exp[i];
            for (var k = 0; k < Length; k++) s = (byte)(Times(s, root) ^ word[k]);
            syndromes[i] = s;
            clean &= s == 0;
        }
        if (clean) return 0;

        // Berlekamp-Massey: the polynomial whose roots tell where the errors are.
        Span<byte> locator = stackalloc byte[Checks + 1];
        Span<byte> previous = stackalloc byte[Checks + 1];
        Span<byte> kept = stackalloc byte[Checks + 1];
        locator.Clear();
        previous.Clear();
        locator[0] = previous[0] = 1;
        var errors = 0;
        var gap = 1;
        byte last = 1;
        for (var n = 0; n < Checks; n++)
        {
            var difference = syndromes[n];
            for (var i = 1; i <= errors; i++) difference ^= Times(locator[i], syndromes[n - i]);
            if (difference == 0)
            {
                gap++;
                continue;
            }
            locator.CopyTo(kept);
            var factor = Over(difference, last);
            for (var i = 0; i + gap <= Checks; i++) locator[i + gap] ^= Times(factor, previous[i]);
            if (2 * errors <= n)
            {
                errors = n + 1 - errors;
                kept.CopyTo(previous);
                last = difference;
                gap = 1;
            }
            else gap++;
        }
        if (errors > Checks / 2) return -1;

        // The errors' sizes come from this polynomial (Forney).
        Span<byte> evaluator = stackalloc byte[Checks];
        for (var i = 0; i < Checks; i++)
        {
            byte sum = 0;
            for (var k = 0; k <= Math.Min(i, errors); k++) sum ^= Times(locator[k], syndromes[i - k]);
            evaluator[i] = sum;
        }
        Span<int> places = stackalloc int[Checks];
        Span<byte> sizes = stackalloc byte[Checks];
        var found = 0;
        for (var place = 0; place < Length && found < errors; place++)
        {
            // The byte at `place` has the power 119 - place; try the inverse of α to that power.
            var inverse = (255 - (Length - 1 - place)) % 255;
            byte value = 0, slope = 0, size = 0;
            for (var i = errors; i >= 0; i--) value ^= Times(locator[i], Exp[inverse * i % 255]);
            if (value != 0) continue;
            for (var i = 1; i <= errors; i += 2) slope ^= Times(locator[i], Exp[inverse * (i - 1) % 255]);
            if (slope == 0) return -1;
            for (var i = 0; i < Checks; i++) size ^= Times(evaluator[i], Exp[inverse * i % 255]);
            places[found] = place;
            sizes[found++] = Times(Over(size, slope), Exp[(Length - 1 - place) % 255]);
        }
        // Too many errors mostly show as roots outside the 120 bytes.
        if (found != errors) return -1;
        for (var i = 0; i < found; i++) word[places[i]] ^= sizes[i];
        return found;
    }
}
