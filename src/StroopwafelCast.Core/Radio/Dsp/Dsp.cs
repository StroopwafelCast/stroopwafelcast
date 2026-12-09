using System.Numerics;
using System.Runtime.InteropServices;

namespace StroopwafelCast.Core.Radio.Dsp;

/// <summary>Filter design and small helpers.</summary>
public static class Fir
{
    /// <summary>A windowed-sinc low-pass (Blackman), unity gain at DC.</summary>
    public static float[] LowPass(int taps, double cutoffHz, double sampleRate)
    {
        var h = new float[taps];
        var fc = cutoffHz / sampleRate;
        var m = taps - 1;
        double sum = 0;
        for (var i = 0; i < taps; i++)
        {
            var x = i - m / 2.0;
            var sinc = x == 0 ? 2 * fc : Math.Sin(2 * Math.PI * fc * x) / (Math.PI * x);
            var window = 0.42 - 0.5 * Math.Cos(2 * Math.PI * i / m) + 0.08 * Math.Cos(4 * Math.PI * i / m);
            h[i] = (float)(sinc * window);
            sum += h[i];
        }
        for (var i = 0; i < taps; i++) h[i] = (float)(h[i] / sum);
        return h;
    }

    /// <summary>A band-pass from <paramref name="lowHz"/> to <paramref name="highHz"/>: the difference of two low-passes.</summary>
    public static float[] BandPass(int taps, double lowHz, double highHz, double sampleRate)
    {
        var high = LowPass(taps, highHz, sampleRate);
        var low = LowPass(taps, lowHz, sampleRate);
        for (var i = 0; i < taps; i++) high[i] -= low[i];
        return high;
    }

    /// <summary>Σ a[i]·b[i] over b's length, with SIMD.</summary>
    public static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var n = b.Length;
        var i = 0;
        var acc = Vector<float>.Zero;
        if (Vector.IsHardwareAccelerated && n >= Vector<float>.Count)
        {
            var va = MemoryMarshal.Cast<float, Vector<float>>(a[..(n - n % Vector<float>.Count)]);
            var vb = MemoryMarshal.Cast<float, Vector<float>>(b[..(n - n % Vector<float>.Count)]);
            for (var k = 0; k < vb.Length; k++) acc += va[k] * vb[k];
            i = vb.Length * Vector<float>.Count;
        }
        var sum = Vector.Sum(acc);
        for (; i < n; i++) sum += a[i] * b[i];
        return sum;
    }
}

/// <summary>
/// A real FIR that keeps only every <c>factor</c>-th output (filtering and decimating in one), streaming: input in
/// any chunk sizes, history carried over.
/// </summary>
public sealed class Decimator
{
    private readonly float[] _taps;
    private readonly int _factor;
    private float[] _buffer;
    private int _length;
    private int _position;

    public Decimator(float[] taps, int factor)
    {
        _taps = taps;
        _factor = factor;
        _buffer = new float[taps.Length + 4096];
        _length = taps.Length - 1; // zeros as history
    }

    /// <summary>Filters <paramref name="input"/>; writes the outputs and returns how many (about input/factor).</summary>
    public int Process(ReadOnlySpan<float> input, Span<float> output)
    {
        Append(input);
        var n = 0;
        var taps = _taps.Length;
        while (_position + taps <= _length)
        {
            output[n++] = Fir.Dot(_buffer.AsSpan(_position, taps), _taps);
            _position += _factor;
        }
        Compact();
        return n;
    }

    private void Append(ReadOnlySpan<float> input)
    {
        if (_length + input.Length > _buffer.Length)
            Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _length + input.Length));
        input.CopyTo(_buffer.AsSpan(_length));
        _length += input.Length;
    }

    private void Compact()
    {
        var keep = _length - _position;
        Array.Copy(_buffer, _position, _buffer, 0, keep);
        _length = keep;
        _position = 0;
    }
}

/// <summary>A complex signal (separate I and Q) through the same decimating FIR.</summary>
public sealed class ComplexDecimator(float[] taps, int factor)
{
    private readonly Decimator _i = new(taps, factor);
    private readonly Decimator _q = new(taps, factor);

    public int Process(ReadOnlySpan<float> i, ReadOnlySpan<float> q, Span<float> outI, Span<float> outQ)
    {
        var n = _i.Process(i, outI);
        _q.Process(q, outQ);
        return n;
    }
}

/// <summary>Shifts a complex signal by −frequency (a mixer with a numerically controlled oscillator).</summary>
public sealed class Mixer(double frequencyHz, double sampleRate)
{
    private readonly double _step = -2 * Math.PI * frequencyHz / sampleRate;
    private double _phase;

    public void Process(ReadOnlySpan<float> i, ReadOnlySpan<float> q, Span<float> outI, Span<float> outQ)
    {
        var (sinStep, cosStep) = Math.SinCos(_step);
        var (s, c) = Math.SinCos(_phase);
        for (var k = 0; k < i.Length; k++)
        {
            outI[k] = (float)(i[k] * c - q[k] * s);
            outQ[k] = (float)(i[k] * s + q[k] * c);
            var nc = c * cosStep - s * sinStep;
            s = s * cosStep + c * sinStep;
            c = nc;
        }
        _phase = (_phase + _step * i.Length) % (2 * Math.PI);
    }
}

/// <summary>An in-place radix-2 FFT (power-of-two sizes), for power spectra.</summary>
public static class Fft
{
    public static void Transform(Span<float> re, Span<float> im)
    {
        var n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (var len = 2; len <= n; len <<= 1)
        {
            var angle = -2 * Math.PI / len;
            var (ws, wc) = Math.SinCos(angle);
            for (var i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                for (var k = 0; k < len / 2; k++)
                {
                    var a = i + k;
                    var b = a + len / 2;
                    var tr = (float)(re[b] * cr - im[b] * ci);
                    var ti = (float)(re[b] * ci + im[b] * cr);
                    re[b] = re[a] - tr;
                    im[b] = im[a] - ti;
                    re[a] += tr;
                    im[a] += ti;
                    var ncr = cr * wc - ci * ws;
                    ci = cr * ws + ci * wc;
                    cr = ncr;
                }
            }
        }
    }

    /// <summary>
    /// The averaged power spectrum (dB, DC in the middle) of unsigned 8-bit I/Q, <paramref name="size"/> bins, with a
    /// Hann window; the DC offset is removed first.
    /// </summary>
    public static double[] PowerSpectrum(ReadOnlySpan<byte> iq, int size)
    {
        var frames = iq.Length / 2 / size;
        var acc = new double[size];
        var re = new float[size];
        var im = new float[size];
        double meanI = 0, meanQ = 0;
        for (var k = 0; k < iq.Length / 2; k++)
        {
            meanI += iq[2 * k];
            meanQ += iq[2 * k + 1];
        }
        meanI /= Math.Max(1, iq.Length / 2);
        meanQ /= Math.Max(1, iq.Length / 2);
        for (var f = 0; f < frames; f++)
        {
            for (var k = 0; k < size; k++)
            {
                var w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * k / (size - 1));
                re[k] = (float)((iq[2 * (f * size + k)] - meanI) * w);
                im[k] = (float)((iq[2 * (f * size + k) + 1] - meanQ) * w);
            }
            Transform(re, im);
            for (var k = 0; k < size; k++) acc[(k + size / 2) % size] += re[k] * re[k] + im[k] * im[k];
        }
        for (var k = 0; k < size; k++) acc[k] = 10 * Math.Log10(acc[k] / Math.Max(1, frames) + 1e-9);
        return acc;
    }
}
