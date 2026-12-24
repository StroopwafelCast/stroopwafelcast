namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>
/// The smallest AAC encoder that makes DAB+ sound: a steady tone per channel, in AAC-LC frames of 960 samples (ISO/IEC 14496-3). With SBR
/// or parametric stereo in the format it's the core only, which decoders play without the parts that are missing.
/// </summary>
internal sealed class AacTone
{
    private const int Size = 960;
    private const int Gain = 100 + 77; // the size of the steps, 2^(77/4): the loudest line of a tone is just under 7 of them
    private const double Loudness = 6000; // of 32768

    // Codebook 7: pairs of 0–7 without their signs; the codes and their lengths.
    private static ReadOnlySpan<ushort> Codes =>
    [
        0x000, 0x005, 0x037, 0x074, 0x0f2, 0x1eb, 0x3ed, 0x7f7, 0x004, 0x00c, 0x035, 0x071, 0x0ec, 0x0ee, 0x1ee, 0x1f5,
        0x036, 0x034, 0x072, 0x0ea, 0x0f1, 0x1e9, 0x1f3, 0x3f5, 0x073, 0x070, 0x0eb, 0x0f0, 0x1f1, 0x1f0, 0x3ec, 0x3fa,
        0x0f3, 0x0ed, 0x1e8, 0x1ef, 0x3ef, 0x3f1, 0x3f9, 0x7fb, 0x1ed, 0x0ef, 0x1ea, 0x1f2, 0x3f3, 0x3f8, 0x7f9, 0x7fc,
        0x3ee, 0x1ec, 0x1f4, 0x3f4, 0x3f7, 0x7f8, 0xffd, 0xffe, 0x7f6, 0x3f0, 0x3f2, 0x3f6, 0x7fa, 0x7fd, 0xffc, 0xfff,
    ];

    private static ReadOnlySpan<byte> CodeLengths =>
    [
        1, 3, 6, 7, 8, 9, 10, 11, 3, 4, 6, 7, 8, 8, 9, 9, 6, 6, 7, 8, 8, 9, 9, 10, 7, 7, 8, 8, 9, 9, 10, 10,
        8, 8, 9, 9, 10, 10, 10, 11, 9, 8, 9, 9, 10, 10, 11, 11, 10, 9, 9, 10, 10, 11, 12, 12, 11, 10, 10, 10, 11, 11, 12, 12,
    ];

    private readonly double[] _tones;
    private readonly int _rate;
    private readonly int[] _bands; // where the bands of the spectrum end, up to 2 kHz or so
    private readonly Lines[] _lines;
    private long _frame;

    public AacTone(DabSoundFormat format, (double Left, double Right) tones)
    {
        _rate = format.Sbr ? format.Rate / 2 : format.Rate;
        _tones = format.Stereo ? [tones.Left, tones.Right] : [tones.Left];
        _bands = _rate switch
        {
            16000 => [8, 16, 24, 32, 40, 48, 56, 64, 72, 80, 88, 100, 112, 124, 136, 148, 160, 172, 184, 196, 212, 228, 244],
            24000 => [4, 8, 12, 16, 20, 24, 28, 32, 36, 40, 44, 52, 60, 68, 76, 84, 92, 100, 108, 116, 124, 136, 148, 160, 172, 188],
            _ => [4, 8, 12, 16, 20, 24, 28, 32, 36, 40, 48, 56, 64, 72, 80, 88, 96, 108, 120, 132, 144, 160],
        };
        _lines = [.. _tones.Select(tone => new Lines(tone, _rate, _bands[^1]))];
    }

    /// <summary>The next frame, exactly as long as asked (or cut off there).</summary>
    public void Next(Span<byte> unit)
    {
        unit.Clear();
        var bits = new Writer(unit);
        bits.Put(_tones.Length == 2 ? 1 : 0, 3); // a pair of channels, or one
        bits.Put(0, 4);
        if (_tones.Length == 2) bits.Put(0, 1); // each with its own settings
        for (var channel = 0; channel < _tones.Length; channel++) Channel(ref bits, Spectrum(channel));
        // What's left is filled up, then the end.
        while (bits.Left >= 3 + 4 + 8 + 3)
        {
            var bytes = (bits.Left - 3 - 3 - 4) / 8;
            var many = Math.Min(bytes - 1, 14 + 255); // the longer ones take a byte more to say so
            bits.Put(6, 3);
            if (many >= 15)
            {
                bits.Put(15, 4);
                bits.Put(many - 14, 8);
                bits.Skip(8 * many);
            }
            else
            {
                bits.Put(Math.Min(bytes, 14), 4);
                bits.Skip(8 * Math.Min(bytes, 14));
            }
        }
        bits.Put(7, 3);
        _frame++;
    }

    private void Channel(ref Writer bits, int[] spectrum)
    {
        bits.Put(Gain, 8);
        bits.Put(0, 1);
        bits.Put(0, 2); // one long window
        bits.Put(0, 1); // of a sine
        bits.Put(_bands.Length, 6);
        bits.Put(0, 1);
        // All bands with codebook 7 and the same gain.
        bits.Put(7, 4);
        if (_bands.Length >= 31) bits.Put(31, 5);
        bits.Put(_bands.Length % 31, 5);
        for (var b = 0; b < _bands.Length; b++) bits.Put(0, 1);
        bits.Put(0, 3); // no pulses, noise shaping or gain control
        for (var k = 0; k < spectrum.Length; k += 2)
        {
            var (a, b) = (spectrum[k], spectrum[k + 1]);
            var code = 8 * Math.Abs(a) + Math.Abs(b);
            bits.Put(Codes[code], CodeLengths[code]);
            if (a != 0) bits.Put(a < 0 ? 1 : 0, 1);
            if (b != 0) bits.Put(b < 0 ? 1 : 0, 1);
        }
    }

    /// <summary>What a channel's tone needs: the lines of the spectrum around it, each with its window and cosine (MDCT).</summary>
    private sealed class Lines
    {
        private const int Around = 8;
        private readonly double[][] _lines;
        public int First { get; }
        public int Count => _lines.Length;

        public Lines(double tone, int rate, int most)
        {
            var middle = (int)(tone / rate * 2 * Size);
            First = Math.Max(0, middle - Around);
            _lines = new double[Math.Max(0, Math.Min(most, middle + Around + 1) - First)][];
            for (var k = 0; k < _lines.Length; k++)
            {
                var line = _lines[k] = new double[2 * Size];
                for (var n = 0; n < line.Length; n++)
                    line[n] = 2 * Math.Sin(Math.PI * (n + 0.5) / line.Length) * Math.Cos(2 * Math.PI / line.Length * (n + (Size + 1) / 2.0) * (First + k + 0.5));
            }
        }

        public double Of(int k, ReadOnlySpan<double> samples)
        {
            double sum = 0;
            var line = _lines[k];
            for (var n = 0; n < line.Length; n++) sum += samples[n] * line[n];
            return sum;
        }
    }

    /// <summary>A tone's spectrum in this frame, in steps of the gain.</summary>
    private int[] Spectrum(int channel)
    {
        var spectrum = new int[_bands[^1]];
        Span<double> samples = stackalloc double[2 * Size];
        for (var n = 0; n < samples.Length; n++) samples[n] = Loudness * Math.Sin(2 * Math.PI * (_tones[channel] * (_frame * Size + n) / _rate % 1));
        var lines = _lines[channel];
        for (var k = 0; k < lines.Count; k++)
        {
            var value = lines.Of(k, samples);
            var size = Math.Pow(Math.Abs(value) * Math.Pow(2, -(Gain - 100) / 4.0), 0.75);
            spectrum[lines.First + k] = Math.Sign(value) * Math.Min(7, (int)(size + 0.4054));
        }
        return spectrum;
    }

    private ref struct Writer(Span<byte> data)
    {
        private readonly Span<byte> _data = data;
        private int _at;

        public readonly int Left => _data.Length * 8 - _at;

        public void Put(int value, int count)
        {
            for (var b = count - 1; b >= 0; b--, _at++)
                if ((value >> b & 1) != 0 && _at < _data.Length * 8) _data[_at / 8] |= (byte)(0x80 >> _at % 8);
        }

        public void Skip(int count) => _at += count;
    }
}
