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

/// <summary>A real signal at one and a half times its rate (32 to 48 kHz), streaming; blocks of an even length.</summary>
public sealed class UpThreeHalves
{
    private const int Taps = 96;

    // One long low-pass at three times the rate, a third of it for each of the three places between two samples; turned around for Dot.
    private static readonly float[][] Phases = MakePhases();

    private float[] _buffer = new float[Taps - 1];

    private static float[][] MakePhases()
    {
        var whole = Fir.LowPass(3 * Taps, 0.475, 3);
        var phases = new float[3][];
        for (var p = 0; p < 3; p++)
        {
            phases[p] = new float[Taps];
            for (var t = 0; t < Taps; t++) phases[p][Taps - 1 - t] = 3 * whole[3 * t + p];
        }
        return phases;
    }

    public void Process(ReadOnlySpan<float> input, Span<float> output)
    {
        const int history = Taps - 1;
        if (_buffer.Length != history + input.Length) Array.Resize(ref _buffer, history + input.Length);
        input.CopyTo(_buffer.AsSpan(history));
        for (var n = 0; n < input.Length * 3 / 2; n++)
        {
            var (at, phase) = Math.DivRem(2 * n, 3);
            output[n] = Fir.Dot(_buffer.AsSpan(at, Taps), Phases[phase]);
        }
        _buffer.AsSpan(input.Length, history).CopyTo(_buffer);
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

/// <summary>
/// A complex FFT of one power-of-two size with its tables made once, for signals that need thousands a second (DAB). Separate
/// real and imaginary parts, in place.
/// </summary>
public sealed class FftPlan
{
    private readonly int _size;
    private readonly int[] _swaps; // pairs of indices
    private readonly float[] _cos; // the stages' factors after each other: half a stage's length each
    private readonly float[] _sin;

    public FftPlan(int size)
    {
        if (size < 2 || !BitOperations.IsPow2(size)) throw new ArgumentOutOfRangeException(nameof(size));
        _size = size;
        var bits = BitOperations.Log2((uint)size);
        var swaps = new List<int>();
        for (var i = 0; i < size; i++)
        {
            var j = 0;
            for (var b = 0; b < bits; b++) j |= (i >> b & 1) << (bits - 1 - b);
            if (i < j) swaps.AddRange([i, j]);
        }
        _swaps = [.. swaps];
        _cos = new float[size];
        _sin = new float[size];
        for (var half = 1; half < size; half <<= 1)
            for (var k = 0; k < half; k++)
            {
                var (s, c) = Math.SinCos(-Math.PI * k / half);
                _cos[half + k] = (float)c;
                _sin[half + k] = (float)s;
            }
    }

    public void Forward(Span<float> re, Span<float> im)
    {
        re = re[.._size];
        im = im[.._size];
        for (var i = 0; i < _swaps.Length; i += 2)
        {
            var (a, b) = (_swaps[i], _swaps[i + 1]);
            (re[a], re[b]) = (re[b], re[a]);
            (im[a], im[b]) = (im[b], im[a]);
        }
        for (var half = 1; half < _size; half <<= 1)
        {
            var cos = _cos.AsSpan(half, half);
            var sin = _sin.AsSpan(half, half);
            for (var start = 0; start < _size; start += 2 * half)
            {
                var ra = re.Slice(start, half);
                var ia = im.Slice(start, half);
                var rb = re.Slice(start + half, half);
                var ib = im.Slice(start + half, half);
                var k = 0;
                if (half >= Vector<float>.Count)
                {
                    var c = MemoryMarshal.Cast<float, Vector<float>>(cos);
                    var s = MemoryMarshal.Cast<float, Vector<float>>(sin);
                    var vra = MemoryMarshal.Cast<float, Vector<float>>(ra);
                    var via = MemoryMarshal.Cast<float, Vector<float>>(ia);
                    var vrb = MemoryMarshal.Cast<float, Vector<float>>(rb);
                    var vib = MemoryMarshal.Cast<float, Vector<float>>(ib);
                    for (var v = 0; v < c.Length; v++)
                    {
                        var tr = vrb[v] * c[v] - vib[v] * s[v];
                        var ti = vrb[v] * s[v] + vib[v] * c[v];
                        vrb[v] = vra[v] - tr;
                        vib[v] = via[v] - ti;
                        vra[v] += tr;
                        via[v] += ti;
                    }
                    k = c.Length * Vector<float>.Count;
                }
                for (; k < half; k++)
                {
                    var tr = rb[k] * cos[k] - ib[k] * sin[k];
                    var ti = rb[k] * sin[k] + ib[k] * cos[k];
                    rb[k] = ra[k] - tr;
                    ib[k] = ia[k] - ti;
                    ra[k] += tr;
                    ia[k] += ti;
                }
            }
        }
    }

    /// <summary>The inverse, not divided by the size.</summary>
    public void Inverse(Span<float> re, Span<float> im) => Forward(im, re);
}
