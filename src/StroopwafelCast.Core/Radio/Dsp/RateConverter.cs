using System.Numerics;
using System.Runtime.InteropServices;

namespace StroopwafelCast.Core.Radio.Dsp;

/// <summary>
/// A complex signal (separate I and Q) from any sample rate to any other, streaming, in blocks of any length. One
/// low-pass, stored for every place an output can have between two inputs, so it filters and converts in one step.
/// </summary>
public sealed class RateConverter
{
    /// <summary>The share of the lowest of both rates that passes, to each side. What lies further out does not fold back into it.</summary>
    public const double Pass = 0.47;

    // Rates with more places between two inputs than this use the nearest place: an error of −60 dB at most, less than 8 bits have.
    private const int MaxPhases = 1024;

    private readonly float[][] _phases;
    private readonly int _taps;
    private readonly long _up, _down;
    private float[] _i, _q;
    private int _length;
    private int _position;
    private long _between; // where the next output is after _position, in 1/_up inputs

    public RateConverter(int inputRate, int outputRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(inputRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outputRate);
        var divisor = (int)BigInteger.GreatestCommonDivisor(inputRate, outputRate);
        (_up, _down) = (outputRate / divisor, inputRate / divisor);
        var lowest = Math.Min(inputRate, outputRate);
        // 5.5 / taps is how wide the slope of a Blackman window is. The next multiple of 16, for SIMD.
        _taps = ((int)Math.Ceiling(5.5 * inputRate / ((1 - 2 * Pass) * lowest)) + 15) / 16 * 16;
        var phases = (int)Math.Min(_up, MaxPhases);
        var whole = Fir.LowPass(phases * _taps, lowest / 2.0, (double)inputRate * phases);
        _phases = new float[phases][];
        for (var p = 0; p < phases; p++)
        {
            _phases[p] = new float[_taps];
            for (var t = 0; t < _taps; t++) _phases[p][_taps - 1 - t] = phases * whole[phases * t + p]; // turned around for Dot
        }
        _i = new float[_taps + 65536];
        _q = new float[_taps + 65536];
        _length = _taps - 1; // zeros as history
    }

    /// <summary>The most outputs that <paramref name="inputs"/> samples can give.</summary>
    public int MaxOutput(int inputs) => (int)(inputs * _up / _down) + 1;

    /// <summary>Converts a block; writes the outputs and returns how many.</summary>
    public int Process(ReadOnlySpan<float> i, ReadOnlySpan<float> q, Span<float> outI, Span<float> outQ)
    {
        if (_length + i.Length > _i.Length)
        {
            Array.Resize(ref _i, _length + i.Length);
            Array.Resize(ref _q, _i.Length);
        }
        i.CopyTo(_i.AsSpan(_length));
        q.CopyTo(_q.AsSpan(_length));
        _length += i.Length;

        var n = 0;
        var (step, rest) = ((int)(_down / _up), _down % _up);
        var exact = _phases.Length == _up;
        while (_position + _taps <= _length)
        {
            var taps = _phases[exact ? _between : _between * _phases.Length / _up];
            (outI[n], outQ[n]) = Dot(_i.AsSpan(_position, _taps), _q.AsSpan(_position, _taps), taps);
            n++;
            _position += step;
            _between += rest;
            if (_between < _up) continue;
            _between -= _up;
            _position++;
        }

        var keep = _length - _position; // never negative: the filter is longer than a step
        Array.Copy(_i, _position, _i, 0, keep);
        Array.Copy(_q, _position, _q, 0, keep);
        _length = keep;
        _position = 0;
        return n;
    }

    /// <summary>Σ i·taps and Σ q·taps in one pass; all of the same length, a multiple of 16.</summary>
    private static (float I, float Q) Dot(ReadOnlySpan<float> i, ReadOnlySpan<float> q, ReadOnlySpan<float> taps)
    {
        if (!Vector.IsHardwareAccelerated || Vector<float>.Count > 16) return (Fir.Dot(i, taps), Fir.Dot(q, taps));
        var vi = MemoryMarshal.Cast<float, Vector<float>>(i);
        var vq = MemoryMarshal.Cast<float, Vector<float>>(q);
        var vt = MemoryMarshal.Cast<float, Vector<float>>(taps);
        var (si, sq) = (Vector<float>.Zero, Vector<float>.Zero);
        for (var k = 0; k < vt.Length && k < vi.Length && k < vq.Length; k++)
        {
            si += vi[k] * vt[k];
            sq += vq[k] * vt[k];
        }
        return (Vector.Sum(si), Vector.Sum(sq));
    }
}
