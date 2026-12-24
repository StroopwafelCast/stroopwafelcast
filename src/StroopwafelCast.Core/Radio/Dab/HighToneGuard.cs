using StroopwafelCast.Core.Radio.Dsp;

namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>
/// Keeps a station's high tones in check after a damaged unit. With SBR, the upper part of the sound comes as changes since the
/// unit before. So after a lost one it can be more than 20 dB too loud, a burst of hiss, until the station sends whole values
/// again. For a second after a loss, the high tones get hardly louder than they were in the second before it. This delays the
/// sound by <see cref="Delay"/> samples, always.
/// </summary>
public sealed class HighToneGuard
{
    private const int Taps = 63;
    public const int Delay = Taps / 2;
    private const int BlockSize = 240;
    private const int Units = 25; // about a second: how far back it looks, and how long it holds after a loss
    private const float Release = 1.02f; // what's allowed grows a little with each unit after the loss
    private const float Steady = 3; // a whole unit's energy over the average before the loss

    private const float Quiet = 200 * 200; // 44 dB below the loudest there is: no need to hold that back

    private readonly float[] _low;
    private readonly float[][] _sound = [new float[Taps - 1], new float[Taps - 1]];
    private readonly float[][] _high = [[], []];
    private readonly float[] _loudest = new float[Units], _average = new float[Units];
    private int _heard, _since = Units;
    private float _gain = 1;

    /// <param name="format">A format with SBR: the core coder has the sound up to a quarter of the rate, SBR starts below that.</param>
    public HighToneGuard(DabSoundFormat format) => _low = Fir.LowPass(Taps, 0.65 * format.Rate / 4, format.Rate);

    /// <summary>A unit's stereo samples, changed in place. <paramref name="lost"/>: it was damaged, and this stands in for it.</summary>
    public void Process(Span<short> unit, bool lost)
    {
        var samples = unit.Length / 2;
        for (var c = 0; c < 2; c++)
        {
            Array.Resize(ref _sound[c], Taps - 1 + samples);
            Array.Resize(ref _high[c], samples);
            var (sound, high) = (_sound[c], _high[c]);
            for (var n = 0; n < samples; n++) sound[Taps - 1 + n] = unit[2 * n + c];
            for (var n = 0; n < samples; n++) high[n] = sound[n + Delay] - Fir.Dot(sound.AsSpan(n, Taps), _low);
        }

        _since = lost ? 0 : Math.Min(_since + 1, Units);
        var blocks = samples / BlockSize;
        Span<float> energy = stackalloc float[blocks];
        for (var b = 0; b < blocks; b++)
            energy[b] = (Energy(_high[0].AsSpan(b * BlockSize, BlockSize)) + Energy(_high[1].AsSpan(b * BlockSize, BlockSize))) / (2 * BlockSize);
        Span<float> target = stackalloc float[blocks];
        target.Fill(1);
        if (_since < Units)
        {
            if (_heard > 0) Hold(energy, target);
        }
        else
        {
            // What's usual, only learned from sound that is certainly right.
            (float loudest, float sum) = (0, 0);
            foreach (var e in energy)
            {
                loudest = Math.Max(loudest, e);
                sum += e;
            }
            _loudest[_heard % Units] = loudest;
            _average[_heard % Units] = sum / blocks;
            _heard++;
        }

        for (var n = 0; n < samples; n++)
        {
            var to = target[Math.Min(n / BlockSize, blocks - 1)];
            _gain += (to - _gain) * (to < _gain ? 0.05f : 0.005f); // down at once, up again slower
            if (_gain > 0.999f) _gain = 1;
            for (var c = 0; c < 2; c++)
                unit[2 * n + c] = (short)Math.Clamp(MathF.Round(_sound[c][n + Delay] - (1 - _gain) * _high[c][n]), short.MinValue, short.MaxValue);
        }
        foreach (var sound in _sound) sound.AsSpan(samples, Taps - 1).CopyTo(sound);
    }

    /// <summary>The gain for each block, so none is louder than the loudest before the loss, nor the unit much louder than the average.</summary>
    private void Hold(ReadOnlySpan<float> energy, Span<float> target)
    {
        var known = Math.Min(_heard, Units);
        var more = MathF.Pow(Release, _since);
        var (loudest, average) = (Quiet, 0f);
        for (var k = 0; k < known; k++)
        {
            loudest = Math.Max(loudest, _loudest[k]);
            average += _average[k] / known;
        }
        var sum = 0f;
        for (var b = 0; b < energy.Length; b++)
        {
            target[b] = Math.Min(1, loudest * more / (energy[b] + 1e-6f));
            sum += energy[b] * target[b];
        }
        var whole = Math.Min(1, Math.Max(Quiet, Steady * average) * more / (sum / energy.Length + 1e-6f));
        for (var b = 0; b < energy.Length; b++) target[b] = MathF.Sqrt(target[b] * whole);
        for (var b = 1; b < target.Length; b++) target[b - 1] = Math.Min(target[b - 1], target[b]); // down before it gets loud
    }

    private static float Energy(ReadOnlySpan<float> samples) => Fir.Dot(samples, samples);
}
