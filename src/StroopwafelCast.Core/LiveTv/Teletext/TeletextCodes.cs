using System.Text;

namespace StroopwafelCast.Core.LiveTv.Teletext;

/// <summary>
/// Teletext's error correction and characters (ETSI EN 300 706): Hamming 8/4 and 24/18, odd parity, the Latin G0 set
/// with its national options, the Latin G2 set and the accents of packet X/26. Bytes are as they are stored in a
/// transport stream after <see cref="Reverse"/>: the first bit sent is bit 0.
/// </summary>
public static class TeletextCodes
{
    private static readonly byte[] Reversed = Enumerable.Range(0, 256).Select(ReverseBits).ToArray();

    /// <summary>The 16 codewords of Hamming 8/4, by value.</summary>
    private static ReadOnlySpan<byte> Hamming84 => [0x15, 0x02, 0x49, 0x5E, 0x64, 0x73, 0x38, 0x2F, 0xD0, 0xC7, 0x8C, 0x9B, 0xA1, 0xB6, 0xFD, 0xEA];

    private static readonly sbyte[] Unhammed84 = BuildUnhammed84();

    private static byte ReverseBits(int b)
    {
        var r = 0;
        for (var i = 0; i < 8; i++) r |= ((b >> i) & 1) << (7 - i);
        return (byte)r;
    }

    private static sbyte[] BuildUnhammed84()
    {
        var table = new sbyte[256];
        for (var b = 0; b < 256; b++)
        {
            table[b] = -1;
            for (var value = 0; value < 16; value++)
                if (System.Numerics.BitOperations.PopCount((uint)(b ^ Hamming84[value])) <= 1)
                    table[b] = (sbyte)value;
        }
        return table;
    }

    /// <summary>Transport streams send teletext bytes with their bits turned around.</summary>
    public static byte Reverse(byte b) => Reversed[b];

    /// <summary>The 4 bits of a Hamming 8/4 byte (one wrong bit is corrected), or -1.</summary>
    public static int Unham84(byte b) => Unhammed84[b];

    /// <summary>The codeword of 4 bits.</summary>
    public static byte Ham84(int value) => Hamming84[value];

    /// <summary>The 18 bits of a Hamming 24/18 triplet (one wrong bit is corrected), or -1.</summary>
    public static int Unham2418(byte b0, byte b1, byte b2)
    {
        var word = b0 | (b1 << 8) | (b2 << 16);
        // Positions are 1 to 24. The XOR of the positions 1 to 23 that are set is 31 in a good word (odd parity in every
        // group), and so is the parity of all 24.
        var syndrome = 0x1F;
        for (var position = 1; position <= 23; position++)
            if ((word >> (position - 1) & 1) != 0)
                syndrome ^= position;
        if (syndrome != 0)
        {
            var odd = (System.Numerics.BitOperations.PopCount((uint)word) & 1) != 0;
            if (odd || syndrome > 23) return -1; // two wrong bits
            word ^= 1 << (syndrome - 1);
        }
        return ((word >> 2) & 0x1) | ((word >> 3) & 0xE) | ((word >> 4) & 0x7F0) | ((word >> 5) & 0x3F800);
    }

    /// <summary>The 7 bits of a byte with odd parity, or -1.</summary>
    public static int Parity(byte b) => (System.Numerics.BitOperations.PopCount(b) & 1) != 0 ? b & 0x7F : -1;

    /// <summary>The 13 places of the Latin G0 set that differ between countries.</summary>
    private const string NationalPlaces = "\u0023\u0024\u0040\u005B\u005C\u005D\u005E\u005F\u0060\u007B\u007C\u007D\u007E";

    /// <summary>What stands there, by the national option of the page header (C12 is bit 0), for Western and Central Europe.</summary>
    private static readonly string[] NationalOptions =
    [
        "£$@←½→↑#―¼‖¾÷", // English (Dutch channels use it too)
        "éïàëêùî#èâôûç", // French
        "#¤ÉÄÖÅÜ_éäöåü", // Swedish, Finnish, Hungarian
        "#ůčťžýířéáěúš", // Czech, Slovak
        "#$§ÄÖÜ^_°äöüß", // German
        "ç$¡áéíóú¿üñèà", // Portuguese, Spanish
        "£$é°ç→↑#ùàòèì", // Italian
        "£$@←½→↑#―¼‖¾÷", // reserved
    ];

    /// <summary>A character of the Latin G0 set (0x20 to 0x7F) under a national option.</summary>
    public static char G0(int code, int nationalOption)
    {
        if (code == 0x7F) return '■';
        var place = NationalPlaces.IndexOf((char)code, StringComparison.Ordinal);
        return place >= 0 ? NationalOptions[nationalOption & 7][place] : (char)code;
    }

    /// <summary>The Latin G2 set (0x20 to 0x7F); a space where it has nothing, and in the column of accents (0x40).</summary>
    private const string G2Set =
        " ¡¢£$¥#§¤‘“«←↑→↓" + "°±²³×µ¶·÷’”»¼½¾¿" + "                " + "―¹®©™♪€‰α   ⅛⅜⅝⅞" + "ΩÆĐªĦ ĲĿŁØŒºÞŦŊŉ" + "ĸæđðħıĳŀłøœßþŧŋ■";

    public static char G2(int code) => G2Set[code - 0x20];

    /// <summary>The combining accents a packet X/26 names with 1 to 15 (grave, acute, circumflex… caron).</summary>
    private const string Accents = "\u0300\u0301\u0302\u0303\u0304\u0306\u0307\u0308\u0323\u030A\u0327\u0332\u030B\u0328\u030C";

    /// <summary>A letter with one of the accents (0: none), as one character where Unicode has it.</summary>
    public static string Accented(int letter, int accent)
    {
        var plain = letter == 0x2A && accent == 0 ? "@" : ((char)letter).ToString(); // "*" without an accent is how X/26 sends "@"
        return accent == 0 ? plain : (plain + Accents[accent - 1]).Normalize(NormalizationForm.FormC);
    }
}
