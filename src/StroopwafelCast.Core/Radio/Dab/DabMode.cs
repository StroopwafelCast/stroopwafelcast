namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>
/// DAB's transmission mode I (ETSI EN 300 401, clause 14), the only one still on the air: a frame of 96 ms is a null symbol, a
/// phase reference symbol and 75 symbols with data on 1536 carriers 1 kHz apart.
/// </summary>
public static class DabMode
{
    public const int SampleRate = 2_048_000;
    public const int Carriers = 1536;
    public const int Useful = 2048; // samples of a symbol
    public const int Guard = 504; // its cyclic prefix
    public const int Symbol = Useful + Guard;
    public const int Null = 2656;
    public const int Symbols = 76; // the phase reference symbol and the data symbols
    public const int DataSymbols = Symbols - 1;
    public const int Frame = Null + Symbols * Symbol;

    /// <summary>The first data symbols are the FIC (what's in the ensemble), the others four CIFs (the stations).</summary>
    public const int FicSymbols = 3;

    public const int SymbolBits = 2 * Carriers;
    public const int Cifs = 4;
    public const int CifSymbols = (DataSymbols - FicSymbols) / Cifs;
    public const int CifBits = CifSymbols * SymbolBits;

    /// <summary>A capacity unit, the smallest addressable part of a CIF.</summary>
    public const int UnitBits = 64;

    public const int Units = CifBits / UnitBits;
    public const int CifMilliseconds = 24;

    /// <summary>The FFT bin of each symbol's n-th QPSK value: frequency interleaving (clause 14.6).</summary>
    public static readonly int[] Bins = MakeBins();

    /// <summary>The phase reference symbol's phases (clause 14.3.2) per FFT bin, in quarter turns; -1 where no carrier is.</summary>
    public static readonly sbyte[] Reference = MakeReference();

    private static int[] MakeBins()
    {
        var bins = new int[Carriers];
        var at = 0;
        var n = 0;
        for (var i = 0; i < Useful; i++)
        {
            if (at is >= 256 and <= 1792 and not 1024) bins[n++] = (at - 1024) & (Useful - 1);
            at = (13 * at + 511) & (Useful - 1);
        }
        return bins;
    }

    private static sbyte[] MakeReference()
    {
        ReadOnlySpan<byte> h =
        [
            0, 2, 0, 0, 0, 0, 1, 1, 2, 0, 0, 0, 2, 2, 1, 1,
            0, 3, 2, 3, 0, 1, 3, 0, 2, 1, 2, 3, 2, 3, 3, 0,
            0, 0, 0, 2, 0, 2, 1, 3, 2, 2, 0, 2, 2, 0, 1, 3,
            0, 1, 2, 1, 0, 3, 3, 2, 2, 3, 2, 1, 2, 1, 3, 2,
        ];
        // Per 32 carriers from -768 up (without the middle one): the row of h and the offset.
        ReadOnlySpan<byte> rows = [0, 1, 2, 3, 0, 1, 2, 3, 0, 1, 2, 3, 0, 1, 2, 3, 0, 1, 2, 3, 0, 1, 2, 3, 0, 3, 2, 1, 0, 3, 2, 1, 0, 3, 2, 1, 0, 3, 2, 1, 0, 3, 2, 1, 0, 3, 2, 1];
        ReadOnlySpan<byte> offsets = [1, 2, 0, 1, 3, 2, 2, 3, 2, 1, 2, 3, 1, 2, 3, 3, 2, 2, 2, 1, 1, 3, 1, 2, 3, 1, 1, 1, 2, 2, 1, 0, 2, 2, 3, 3, 0, 2, 1, 3, 3, 3, 3, 0, 3, 0, 1, 1];
        var phases = new sbyte[Useful];
        phases.AsSpan().Fill(-1);
        for (var n = 0; n < Carriers; n++)
        {
            var k = n - Carriers / 2;
            if (k >= 0) k++;
            phases[k & (Useful - 1)] = (sbyte)((h[rows[n / 32] * 16 + n % 16] + offsets[n / 32]) & 3);
        }
        return phases;
    }
}
