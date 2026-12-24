namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>How a DAB+ station's sound is coded (ETSI TS 102 563, clause 5.2).</summary>
/// <param name="Rate">Of the sound that comes out: 32000 or 48000.</param>
/// <param name="Sbr">The high tones come separately (HE-AAC): AAC itself is at half the rate.</param>
/// <param name="ParametricStereo">AAC itself is mono, with how to spread it (HE-AAC v2).</param>
public sealed record DabSoundFormat(int Rate, bool Sbr, bool Stereo, bool ParametricStereo)
{
    /// <summary>Access units in a super frame of 120 ms.</summary>
    public int Units => (Rate == 48000 ? 6 : 4) / (Sbr ? 2 : 1);

    /// <summary>Samples (per channel) an access unit gives.</summary>
    public int Samples => 120 * Rate / 1000 / Units;

    public int Channels => Stereo || ParametricStereo ? 2 : 1;
}

/// <summary>
/// The sound of a DAB+ station from its data: five times 24 ms make a super frame, protected by <see cref="ReedSolomon"/>, with two
/// to six access units (AAC frames) that each have a checksum.
/// </summary>
/// <param name="onUnit">Gets each access unit in its turn (without its checksum); empty when it was damaged.</param>
public sealed class DabSuperFrame(Action<DabSoundFormat, ReadOnlyMemory<byte>> onUnit)
{
    private const int Frames = 5;
    private const int LostAfter = 10; // super frames (1.2 s) that can't be read before the place is looked for again

    private byte[] _raw = []; // the last five, the oldest first
    private byte[] _fixed = [];
    private int _filled;
    private bool _synced;
    private int _bad;
    private DabSoundFormat? _format;

    public long UnitsGood { get; private set; }
    public long UnitsBad { get; private set; }

    /// <summary>Bytes Reed-Solomon corrected, and words it couldn't.</summary>
    public long Corrected { get; private set; }

    public long Uncorrectable { get; private set; }
    public bool Synced => _synced;
    public DabSoundFormat? Format => _format;

    /// <summary>Takes the station's next 24 ms.</summary>
    public void Add(ReadOnlySpan<byte> frame)
    {
        if (_raw.Length != frame.Length * Frames)
        {
            // A new size: start again. Only sizes that divide in Reed-Solomon's words exist.
            _filled = 0;
            _synced = false;
            _raw = new byte[frame.Length * Frames];
            _fixed = new byte[_raw.Length];
        }
        if (_raw.Length == 0 || _raw.Length % ReedSolomon.Length != 0) return;
        if (_filled == Frames)
        {
            _raw.AsSpan(frame.Length).CopyTo(_raw);
            _filled--;
        }
        frame.CopyTo(_raw.AsSpan(_filled++ * frame.Length));
        if (_filled < Frames) return;

        _raw.CopyTo(_fixed, 0);
        var (corrected, uncorrectable) = Correct(_fixed);
        var header = Crc16.Fire.Of(_fixed.AsSpan(2, 9)) == (_fixed[0] << 8 | _fixed[1]) && _fixed.AsSpan(0, 11).ContainsAnyExcept((byte)0);
        if (!_synced)
        {
            // Every 24 ms could be the first.
            if (!header) return;
            _synced = true;
            _bad = 0;
        }
        Corrected += corrected;
        Uncorrectable += uncorrectable;
        _filled = 0;
        if (header && Read()) _bad = 0;
        else
        {
            Lost();
            if (++_bad >= LostAfter) _synced = false;
        }
    }

    private static (int Corrected, int Uncorrectable) Correct(Span<byte> frame)
    {
        // The words lie across the frame, so that a run of errors is spread over them.
        var words = frame.Length / ReedSolomon.Length;
        Span<byte> word = stackalloc byte[ReedSolomon.Length];
        var (corrected, uncorrectable) = (0, 0);
        for (var w = 0; w < words; w++)
        {
            for (var k = 0; k < word.Length; k++) word[k] = frame[k * words + w];
            var errors = ReedSolomon.Decode(word);
            if (errors < 0) uncorrectable++;
            if (errors <= 0) continue;
            corrected += errors;
            for (var k = 0; k < word.Length; k++) frame[k * words + w] = word[k];
        }
        return (corrected, uncorrectable);
    }

    private bool Read()
    {
        var frame = _fixed.AsSpan();
        var flags = frame[2];
        var format = new DabSoundFormat((flags & 0x40) != 0 ? 48000 : 32000, (flags & 0x20) != 0, (flags & 0x10) != 0, (flags & 0x08) != 0);
        // Where each unit starts: the first right behind this list of 12-bit numbers.
        var units = format.Units;
        Span<int> starts = stackalloc int[units + 1];
        starts[0] = 3 + (12 * (units - 1) + 7) / 8;
        for (var u = 1; u < units; u++)
        {
            var at = 3 * 8 + 12 * (u - 1);
            starts[u] = at % 8 == 0 ? frame[at / 8] << 4 | frame[at / 8 + 1] >> 4 : (frame[at / 8] & 0x0F) << 8 | frame[at / 8 + 1];
        }
        starts[units] = frame.Length / ReedSolomon.Length * ReedSolomon.Data;
        for (var u = 0; u < units; u++)
            if (starts[u] + 2 >= starts[u + 1]) return false;
        _format = format;
        for (var u = 0; u < units; u++)
        {
            var unit = _fixed.AsMemory(starts[u], starts[u + 1] - starts[u]);
            if (Crc16.Ccitt.Matches(unit.Span))
            {
                UnitsGood++;
                onUnit(format, unit[..^2]);
            }
            else
            {
                UnitsBad++;
                onUnit(format, default);
            }
        }
        return true;
    }

    /// <summary>The whole super frame is gone: its time still passes.</summary>
    private void Lost()
    {
        if (_format is not { } format) return;
        UnitsBad += format.Units;
        for (var u = 0; u < format.Units; u++) onUnit(format, default);
    }
}
