using StroopwafelCast.Core.Radio.Dsp;

namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>
/// What happens to a transmitter's signal on its way to a stick and in it: noise, echoes, a stick that's off frequency (and so has a
/// clock that's off), a disturbance on one frequency, 8-bit samples.
/// </summary>
public sealed class DabAir(DabTransmitter transmitter, int seed = 1)
{
    private const float Level = 30; // of the 127 a sample can have
    private const int Past = 4096; // samples kept for the echoes

    private const int Taps = 16, Phases = 256; // of the filter that takes samples in between

    private static readonly float[] Noise = MakeNoise();
    private static readonly float[][] Between = MakeBetween();

    private readonly Random _random = new(seed);
    private readonly float[] _i = new float[Past + DabMode.Frame], _q = new float[Past + DabMode.Frame];
    private readonly float[] _sentI = new float[Past + DabMode.Frame], _sentQ = new float[Past + DabMode.Frame]; // without the echoes
    private int _at = Past + DabMode.Frame;
    private double _turns; // of the frequency that is off, so it can change without a jump
    private double _toneTurns;
    private double _clock;

    /// <summary>The signal over the noise in the band, in dB.</summary>
    public double SnrDb { get; set; } = double.PositiveInfinity;

    /// <summary>How far off the stick is.</summary>
    public double OffsetHz { get; set; }

    /// <summary>How much too slow its sample clock runs, in millionths.</summary>
    public double ClockPpm { get; set; }

    /// <summary>Other ways the signal comes in: how many samples later, how strong.</summary>
    public (int Delay, float Strength)[] Echoes { get; set; } = [];

    /// <summary>A steady tone in the band: where, and how strong against the whole signal.</summary>
    public (double Hz, double Strength) Tone { get; set; }

    private static float[] MakeNoise()
    {
        var random = new Random(11);
        var noise = new float[1 << 20];
        for (var n = 0; n < noise.Length; n++)
            noise[n] = (float)(Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble()));
        return noise;
    }

    /// <summary>A windowed sinc for each part of the way between two samples.</summary>
    private static float[][] MakeBetween()
    {
        var filters = new float[Phases][];
        for (var phase = 0; phase < Phases; phase++)
        {
            var filter = filters[phase] = new float[Taps];
            for (var t = 0; t < Taps; t++)
            {
                var x = t - (Taps / 2 - 1) - (double)phase / Phases;
                var window = 0.5 + 0.5 * Math.Cos(2 * Math.PI * x / (Taps + 1));
                filter[t] = (float)(window * (Math.Abs(x) < 1e-9 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x)));
            }
        }
        return filters;
    }

    public byte[] Seconds(double seconds) => Take((int)(seconds * DabMode.SampleRate));

    /// <summary>The next samples as a stick gives them.</summary>
    public byte[] Take(int samples)
    {
        var iq = new byte[2 * samples];
        // The noise is in all of the 2.048 MHz, the signal in 1.536 of it.
        var noise = double.IsPositiveInfinity(SnrDb) ? 0 : (float)Math.Sqrt(Math.Pow(10, -SnrDb / 10) * DabMode.Useful / DabMode.Carriers / 2);
        var (stepSin, stepCos) = Math.SinCos(2 * Math.PI * OffsetHz / DabMode.SampleRate);
        var (toneStepSin, toneStepCos) = Math.SinCos(2 * Math.PI * Tone.Hz / DabMode.SampleRate);
        for (var done = 0; done < samples;)
        {
            var count = Math.Min(1024, samples - done);
            // Exact at the start of every piece, turned on from there.
            var (sin, cos) = Math.SinCos(2 * Math.PI * _turns);
            var (toneSin, toneCos) = Math.SinCos(2 * Math.PI * _toneTurns);
            _turns = (_turns + count * OffsetHz / DabMode.SampleRate) % 1;
            _toneTurns = (_toneTurns + count * Tone.Hz / DabMode.SampleRate) % 1;
            var random = _random.Next(Noise.Length - 2 * count);
            for (var n = 0; n < count; n++)
            {
                var (i, q) = Next();
                iq[2 * (done + n)] = Sample(i * cos - q * sin + Tone.Strength * toneCos + noise * Noise[random + 2 * n]);
                iq[2 * (done + n) + 1] = Sample(i * sin + q * cos + Tone.Strength * toneSin + noise * Noise[random + 2 * n + 1]);
                (sin, cos) = (sin * stepCos + cos * stepSin, cos * stepCos - sin * stepSin);
                (toneSin, toneCos) = (toneSin * toneStepCos + toneCos * toneStepSin, toneCos * toneStepCos - toneSin * toneStepSin);
            }
            done += count;
        }
        return iq;

        static byte Sample(double value) => (byte)Math.Clamp(Math.Round(127.5 + Level * value), 0, 255);
    }

    private (float I, float Q) Next()
    {
        // A slow clock takes its samples a little further apart.
        _clock += ClockPpm * 1e-6;
        if (_clock >= 1)
        {
            _clock--;
            _at++;
        }
        else if (_clock < 0)
        {
            _clock++;
            _at--;
        }
        if (_at >= _i.Length)
        {
            foreach (var part in new[] { _i, _q, _sentI, _sentQ }) part.AsSpan(DabMode.Frame).CopyTo(part);
            transmitter.Frame(_sentI.AsSpan(Past), _sentQ.AsSpan(Past));
            _sentI.AsSpan(Past).CopyTo(_i.AsSpan(Past));
            _sentQ.AsSpan(Past).CopyTo(_q.AsSpan(Past));
            foreach (var (delay, strength) in Echoes)
                for (var n = Past; n < _i.Length; n++)
                {
                    _i[n] += strength * _sentI[n - delay];
                    _q[n] += strength * _sentQ[n - delay];
                }
            _at -= DabMode.Frame;
        }
        var at = _at++;
        if (ClockPpm == 0) return (_i[at], _q[at]);
        var filter = Between[(int)(_clock * Phases)];
        return (Fir.Dot(_i.AsSpan(at - Taps, Taps), filter), Fir.Dot(_q.AsSpan(at - Taps, Taps), filter));
    }
}
