namespace StroopwafelCast.Core.Radio.Fm;

/// <summary>
/// Simulated stick I/Q: FM stations' 240 kHz baseband (from <see cref="FmModulator"/>) placed at their offsets in a
/// window (a multiple of 240 kHz wide), with a little noise, as unsigned 8-bit I/Q. For the simulator and tests.
/// </summary>
public sealed class FmWindow(int sampleRate, int seed = 1)
{
    private readonly int _factor = sampleRate / FmReceiver.MpxRate;
    private readonly Random _noise = new(seed);
    private long _n;

    /// <summary>One station: its baseband (looped) and where it sits from the window's centre.</summary>
    public sealed record Station(float[] I, float[] Q, double OffsetHz);

    public List<Station> Stations { get; } = [];

    /// <summary>Fills <paramref name="iq"/> (pairs of bytes) with the next samples.</summary>
    public void Fill(Span<byte> iq)
    {
        var count = iq.Length / 2;
        var scale = 0.6 / Math.Max(1, Stations.Count);
        for (var k = 0; k < count; k++, _n++)
        {
            double re = 0, im = 0;
            foreach (var s in Stations)
            {
                // Linear interpolation of the 240 kHz baseband, then the offset.
                var position = (double)_n / _factor;
                var index = (long)position;
                var frac = position - index;
                var a = (int)(index % s.I.Length);
                var b = (a + 1) % s.I.Length;
                var bi = s.I[a] + (s.I[b] - s.I[a]) * frac;
                var bq = s.Q[a] + (s.Q[b] - s.Q[a]) * frac;
                var (sin, cos) = Math.SinCos(2 * Math.PI * s.OffsetHz * _n / sampleRate);
                re += (bi * cos - bq * sin) * scale;
                im += (bi * sin + bq * cos) * scale;
            }
            re += (_noise.NextDouble() - 0.5) * 0.02;
            im += (_noise.NextDouble() - 0.5) * 0.02;
            iq[2 * k] = (byte)Math.Clamp(Math.Round(127.5 + re * 127.5), 0, 255);
            iq[2 * k + 1] = (byte)Math.Clamp(Math.Round(127.5 + im * 127.5), 0, 255);
        }
    }

    /// <summary>Renders a station: tones (or audio at 240 kHz) with RDS, <paramref name="seconds"/> long, to loop.</summary>
    public static Station Render(double offsetHz, RdsEncoder rds, double seconds, Func<int, (float L, float R)> audio)
    {
        var n = (int)(seconds * FmReceiver.MpxRate);
        var left = new float[n];
        var right = new float[n];
        for (var k = 0; k < n; k++) (left[k], right[k]) = audio(k);
        var i = new float[n];
        var q = new float[n];
        new FmModulator(rds).Process(left, right, i, q);
        return new Station(i, q, offsetHz);
    }
}
