using System.Numerics;
using System.Runtime.InteropServices;
using StroopwafelCast.Core.Radio.Dsp;

namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>
/// From a stick's samples to DAB frames: finds the null symbol, then the exact start and frequency from the phase reference
/// symbol, and gives the 75 data symbols of each frame as soft bits. Each frame is measured on its own (it's all in memory
/// before it's demodulated), so a jump in time or frequency costs a frame or two.
/// </summary>
/// <param name="onFrame">Gets the frame's soft bits (<see cref="DabMode.DataSymbols"/> × <see cref="DabMode.SymbolBits"/>; positive for a 0).</param>
public sealed class DabDemodulator(Action<sbyte[]> onFrame)
{
    private const int MaxCarrierShift = 40; // how far off the search looks: 40 kHz, a stick that is 180 ppm off
    private const int Margin = DabMode.Guard / 2; // where in the guard interval a window starts, before the paths are known
    private const int Reach = 1024; // samples kept on both sides of a frame, for a start that moved
    private const double PeakOverMean = 4; // of the channel's impulse response, to be a phase reference symbol
    private const double Copied = 0.4; // how much of the usual likeness a guard interval must have to its symbol's end
    private const double LikeReference = 0.15; // the phase steps between carriers, to be a phase reference symbol
    private const int LevelBlock = 64;
    private const float Smooth = 0.3f; // how much a frame counts in a carrier's strength and noise (measured: a slower one misses changes)
    private const float SoftScale = 20; // puts a bit that is just readable at about the middle of the range

    private readonly FftPlan _fft = new(DabMode.Useful);
    private readonly sbyte[] _soft = new sbyte[DabMode.DataSymbols * DabMode.SymbolBits];
    private float[] _i = new float[4 * DabMode.Frame];
    private float[] _q = new float[4 * DabMode.Frame];
    private int _length;
    private bool _locked;
    private int _start; // of the phase reference symbol (with its guard interval) in the buffer
    private double _hz; // the frequency correction
    private float _meanI, _meanQ;
    private byte? _half;

    // One symbol's, reused.
    private readonly float[] _re = new float[DabMode.Useful];
    private readonly float[] _im = new float[DabMode.Useful];
    private readonly float[] _lastRe = new float[DabMode.Useful];
    private readonly float[] _lastIm = new float[DabMode.Useful];
    private readonly float[] _mixCos = new float[DabMode.Useful];
    private readonly float[] _mixSin = new float[DabMode.Useful];
    private double _mixHz = double.NaN;

    // How each carrier turned from symbol to symbol, in the order of the bits.
    private readonly float[] _difRe = new float[DabMode.DataSymbols * DabMode.Carriers];
    private readonly float[] _difIm = new float[DabMode.DataSymbols * DabMode.Carriers];

    // Its strength and noise: the sums over the frame per FFT bin, then smoothed over frames in the order of the bits.
    private readonly float[] _weight = new float[DabMode.Carriers];
    private readonly float[] _m2 = new float[DabMode.Carriers];
    private readonly float[] _m4 = new float[DabMode.Carriers];
    private readonly float[] _power = new float[DabMode.Useful];
    private readonly float[] _squares = new float[DabMode.Useful];

    // How much each symbol's guard interval is like the end it was copied from (0-1).
    private readonly double[] _likeness = new double[DabMode.Symbols];

    /// <summary>Whether the last frame was where it was expected.</summary>
    public bool Locked => _locked;

    /// <summary>How far off the stick's frequency is, in Hz.</summary>
    public double OffsetHz => _hz;

    /// <summary>The signal over the noise of the last frames, in dB.</summary>
    public double SnrDb { get; private set; }

    /// <summary>Frames given so far, and how often the search had to start (again).</summary>
    public long Frames { get; private set; }

    public long Searches { get; private set; }

    /// <summary>Takes unsigned 8-bit I/Q in any chunk size.</summary>
    public void Process(ReadOnlySpan<byte> iq)
    {
        if (iq.IsEmpty) return;
        if (_half is { } i)
        {
            // Half a sample was left over.
            _half = null;
            Process([i, iq[0]]);
            iq = iq[1..];
        }
        if (iq.Length % 2 != 0)
        {
            _half = iq[^1];
            iq = iq[..^1];
        }
        while (iq.Length > 0)
        {
            var n = Math.Min(iq.Length / 2, DabMode.Frame);
            Append(iq[..(2 * n)]);
            iq = iq[(2 * n)..];
            while (_locked ? TryFrame() : TrySearch())
            {
            }
        }
    }

    private void Append(ReadOnlySpan<byte> iq)
    {
        var n = iq.Length / 2;
        if (_length + n > _i.Length) throw new InvalidOperationException("The DAB demodulator doesn't use its samples.");
        // The stick's own offset around the middle of its range moves slowly.
        long sumI = 0, sumQ = 0;
        for (var k = 0; k < n; k++)
        {
            sumI += iq[2 * k];
            sumQ += iq[2 * k + 1];
        }
        var pull = Math.Min(1f, n / (float)DabMode.Frame * 0.5f);
        if (_meanI == 0) pull = 1;
        _meanI += (sumI / (float)n - _meanI) * pull;
        _meanQ += (sumQ / (float)n - _meanQ) * pull;
        for (var k = 0; k < n; k++)
        {
            _i[_length + k] = iq[2 * k] - _meanI;
            _q[_length + k] = iq[2 * k + 1] - _meanQ;
        }
        _length += n;
    }

    private void Drop(int samples)
    {
        _length -= samples;
        _i.AsSpan(samples, _length).CopyTo(_i);
        _q.AsSpan(samples, _length).CopyTo(_q);
        _start -= samples;
    }

    // ---- The search -------------------------------------------------------------------------------------------------

    /// <summary>Looks for a null symbol in the next frame's worth of samples; false when there aren't enough yet.</summary>
    private bool TrySearch()
    {
        const int needed = DabMode.Frame + DabMode.Null + 2 * DabMode.Symbol + 2 * Reach;
        if (_length < needed) return false;
        Searches++;
        var end = FindNull(needed);
        if (end < 0 || !TryLock(end))
        {
            Drop(DabMode.Frame / 2);
            return true;
        }
        _locked = true;
        return true;
    }

    /// <summary>Where the quietest stretch as long as a null symbol ends; -1 when it isn't quiet.</summary>
    private int FindNull(int samples)
    {
        const int width = DabMode.Null / LevelBlock;
        var blocks = samples / LevelBlock;
        Span<double> sums = stackalloc double[blocks + 1];
        sums[0] = 0;
        for (var b = 0; b < blocks; b++)
        {
            var i = _i.AsSpan(b * LevelBlock, LevelBlock);
            var q = _q.AsSpan(b * LevelBlock, LevelBlock);
            sums[b + 1] = sums[b] + Fir.Dot(i, i) + Fir.Dot(q, q);
        }
        var best = double.MaxValue;
        var at = -1;
        // The two symbols behind it must be in the buffer too.
        for (var b = 0; b + width <= blocks - (2 * DabMode.Symbol + 2 * Reach) / LevelBlock; b++)
        {
            var sum = sums[b + width] - sums[b];
            if (sum >= best) continue;
            best = sum;
            at = b + width;
        }
        var mean = sums[blocks] / blocks;
        return best / width < 0.8 * mean ? at * LevelBlock : -1;
    }

    /// <summary>Finds the frequency and the exact start from the phase reference symbol that starts about here.</summary>
    private bool TryLock(int about)
    {
        _start = about;
        if (_start < Reach) _start = Reach;
        // Within ±500 Hz from the guard intervals of this symbol and the next, then whole kHz from the reference phases.
        var fraction = Fraction(2);
        var best = 0.0;
        var shift = 0;
        Transform(_start + Margin, fraction, _re, _im);
        for (var s = -MaxCarrierShift; s <= MaxCarrierShift; s++)
        {
            var match = ReferenceMatch(s);
            if (match <= best) continue;
            best = match;
            shift = s;
        }
        if (best < LikeReference) return false;
        _hz = fraction + 1000 * shift;
        return Place();
    }

    /// <summary>
    /// How well the symbol in <see cref="_re"/> has the reference's steps in phase from carrier to carrier, <paramref name="shift"/>
    /// carriers up (0–1; noise gives a few hundredths). Steps don't mind a start that is some samples off.
    /// </summary>
    private double ReferenceMatch(int shift)
    {
        double re = 0, im = 0, all = 0;
        var reference = DabMode.Reference;
        for (var k = -DabMode.Carriers / 2; k < DabMode.Carriers / 2; k++)
        {
            if (k is 0 or -1) continue;
            var a = (k + shift) & (DabMode.Useful - 1);
            var b = (a + 1) & (DabMode.Useful - 1);
            var stepRe = _re[b] * _re[a] + _im[b] * _im[a];
            var stepIm = _im[b] * _re[a] - _re[b] * _im[a];
            all += Math.Sqrt(stepRe * stepRe + stepIm * stepIm);
            switch ((reference[(k + 1) & (DabMode.Useful - 1)] - reference[k & (DabMode.Useful - 1)]) & 3)
            {
                case 0: re += stepRe; im += stepIm; break;
                case 1: re += stepIm; im -= stepRe; break;
                case 2: re -= stepRe; im -= stepIm; break;
                default: re -= stepIm; im += stepRe; break;
            }
        }
        return all > 0 ? Math.Sqrt(re * re + im * im) / all : 0;
    }

    // ---- A frame ----------------------------------------------------------------------------------------------------

    private bool TryFrame()
    {
        if (_start < Reach)
        {
            // Only after a jump: the start is out of reach.
            _locked = false;
            return true;
        }
        if (_length < _start + DabMode.Symbols * DabMode.Symbol + Reach) return false;
        var fraction = Fraction(DabMode.Symbols);
        // The same frequency, whichever side of ±500 Hz the guard intervals give.
        _hz = fraction + 1000 * Math.Round((_hz - fraction) / 1000);
        if (!Place())
        {
            // Samples were lost, or it's another channel now: look for a start from here.
            _locked = false;
            Drop(Math.Max(0, _start - Reach - DabMode.Null));
            return true;
        }
        Demodulate();
        Frames++;
        onFrame(_soft);
        _start += DabMode.Frame;
        Drop(_start - DabMode.Null - Reach);
        return true;
    }

    /// <summary>
    /// The frequency's part within ±500 Hz: how the phase turns between a guard interval and the end of its symbol, which it's a
    /// copy of. The first part of the guard interval is left out: echoes of the symbol before are in it.
    /// </summary>
    private double Fraction(int symbols)
    {
        double re = 0, im = 0;
        for (var s = 0; s < symbols; s++)
        {
            double symbolRe = 0, symbolIm = 0;
            var at = _start + s * DabMode.Symbol + Margin / 2;
            const int n = DabMode.Guard - Margin;
            var i0 = _i.AsSpan(at, n);
            var q0 = _q.AsSpan(at, n);
            var i1 = _i.AsSpan(at + DabMode.Useful, n);
            var q1 = _q.AsSpan(at + DabMode.Useful, n);
            symbolRe += Fir.Dot(i0, i1) + Fir.Dot(q0, q1);
            symbolIm += Fir.Dot(i0, q1) - Fir.Dot(q0, i1);
            var power = Fir.Dot(i0, i0) + Fir.Dot(q0, q0) + Fir.Dot(i1, i1) + Fir.Dot(q1, q1);
            _likeness[s] = power > 0 ? 2 * Math.Sqrt(symbolRe * symbolRe + symbolIm * symbolIm) / power : 0;
            re += symbolRe;
            im += symbolIm;
        }
        return Math.Atan2(im, re) / (2 * Math.PI) * DabMode.SampleRate / DabMode.Useful;
    }

    /// <summary>
    /// The frame's exact start, from the channel's impulse response: the 504 samples (as long as the guard interval) that hold the most
    /// of it. False, with the start left as it was, when there's no phase reference symbol here.
    /// </summary>
    private bool Place()
    {
        Transform(_start + Margin, _hz, _re, _im);
        for (var bin = 0; bin < DabMode.Useful; bin++)
        {
            var (re, im) = (_re[bin], _im[bin]);
            (_re[bin], _im[bin]) = DabMode.Reference[bin] switch
            {
                0 => (re, im),
                1 => (im, -re),
                2 => (-re, -im),
                3 => (-im, re),
                _ => (0f, 0f),
            };
        }
        _fft.Inverse(_re, _im);
        double sum = 0;
        float peak = 0;
        var strongest = 0;
        for (var n = 0; n < DabMode.Useful; n++)
        {
            var power = _re[n] * _re[n] + _im[n] * _im[n];
            _re[n] = power;
            sum += power;
            if (power <= peak) continue;
            peak = power;
            strongest = n;
        }
        // The noise and the echoes too small to matter don't count.
        var floor = (float)Math.Max(sum / DabMode.Useful * 3, peak * 0.01);
        if (peak < PeakOverMean * PeakOverMean * sum / DabMode.Useful) return false;
        // Each start that keeps the strongest path in its window: the one at which most of the others are in it too.
        var from = strongest - (DabMode.Guard - 1);
        double window = 0;
        for (var n = 0; n < DabMode.Guard; n++) window += Path(from + n);
        var (best, first, last) = (window, from, from);
        for (var n = from + 1; n <= strongest; n++)
        {
            window += Path(n + DabMode.Guard - 1) - Path(n - 1);
            if (window > best * 1.001)
            {
                best = window;
                first = last = n;
            }
            else if (window >= best * 0.999 && n == last + 1) last = n;
        }
        // In the middle of the starts that are as good: room for drift on both sides.
        var move = (((first + last) / 2 + DabMode.Useful / 2) & (DabMode.Useful - 1)) - DabMode.Useful / 2;
        if (_start + move < Reach / 2) return false;
        _start += move;
        return true;

        float Path(int n) => _re[n & (DabMode.Useful - 1)] is var power && power < floor ? 0 : power;
    }

    private void Demodulate()
    {
        const int carriers = DabMode.Carriers;
        var bins = DabMode.Bins;
        // The window of each symbol starts where the last sample of the symbol before has gone and its own guard interval still is.
        Transform(_start + Margin, _hz, _re, _im);
        Array.Clear(_power);
        Array.Clear(_squares);
        AddPower();
        _re.CopyTo(_lastRe, 0);
        _im.CopyTo(_lastIm, 0);
        Measure();
        // The mixing starts at 0 for every symbol: turn what it should have turned in the symbol before.
        var (sin, cos) = Math.SinCos(-2 * Math.PI * _hz * DabMode.Symbol / DabMode.SampleRate);
        var (turnRe, turnIm) = ((float)cos, (float)sin);
        for (var s = 0; s < DabMode.DataSymbols; s++)
        {
            Transform(_start + (s + 1) * DabMode.Symbol + Margin, _hz, _re, _im);
            AddPower();
            var difRe = _difRe.AsSpan(s * carriers, carriers);
            var difIm = _difIm.AsSpan(s * carriers, carriers);
            for (var n = 0; n < carriers; n++)
            {
                var bin = bins[n];
                var re = _re[bin] * _lastRe[bin] + _im[bin] * _lastIm[bin];
                var im = _im[bin] * _lastRe[bin] - _re[bin] * _lastIm[bin];
                difRe[n] = re * turnRe - im * turnIm;
                difIm[n] = re * turnIm + im * turnRe;
            }
            _re.CopyTo(_lastRe, 0);
            _im.CopyTo(_lastIm, 0);
        }
        Soften();
    }

    /// <summary>
    /// The soft bits: how much likelier a 0 is than a 1. A carrier's turn is the product of two symbols, so one in a fade gives little by
    /// itself; the noise can differ per carrier too (a disturbance beside or on it), so that's measured.
    /// </summary>
    private void Soften()
    {
        const int carriers = DabMode.Carriers;
        var bins = DabMode.Bins;
        for (var n = 0; n < carriers; n++)
        {
            // Every symbol is as strong as the next: what varies is noise. From the mean of the power (m2) and of its square (m4) follow
            // the signal (h) and the noise (v), also when the noise is the stronger one.
            var bin = bins[n];
            var m2 = _power[bin] / DabMode.Symbols;
            var m4 = _squares[bin] / DabMode.Symbols;
            if (Frames == 0) (_m2[n], _m4[n]) = (m2, m4);
            _m2[n] += Smooth * (m2 - _m2[n]);
            _m4[n] += Smooth * (m4 - _m4[n]);
            var h = MathF.Sqrt(Math.Max(0, 2 * _m2[n] * _m2[n] - _m4[n]));
            var v = Math.Max(_m2[n] - h, _m2[n] * 1e-3f); // no carrier is worth endlessly much
            _weight[n] = v > 0 ? SoftScale * 2 * h / (v * (2 * h + v)) : 0;
        }
        // Where samples were lost the symbols after it aren't where they should be, and look as sure as the others: they count as unknown.
        var usual = _likeness.Order().ElementAt(DabMode.Symbols * 3 / 4);
        for (var s = 0; s < DabMode.DataSymbols; s++)
        {
            if (_likeness[s + 1] < Copied * usual || _likeness[s] < Copied * usual)
            {
                _soft.AsSpan(s * DabMode.SymbolBits, DabMode.SymbolBits).Clear();
                continue;
            }
            var difRe = _difRe.AsSpan(s * carriers, carriers);
            var difIm = _difIm.AsSpan(s * carriers, carriers);
            var bitsRe = _soft.AsSpan(s * DabMode.SymbolBits, carriers);
            var bitsIm = _soft.AsSpan(s * DabMode.SymbolBits + carriers, carriers);
            for (var n = 0; n < carriers; n++)
            {
                bitsRe[n] = (sbyte)Math.Clamp(difRe[n] * _weight[n], -127, 127);
                bitsIm[n] = (sbyte)Math.Clamp(difIm[n] * _weight[n], -127, 127);
            }
        }
    }

    private void AddPower()
    {
        var re = MemoryMarshal.Cast<float, Vector<float>>(_re.AsSpan());
        var im = MemoryMarshal.Cast<float, Vector<float>>(_im.AsSpan());
        var powers = MemoryMarshal.Cast<float, Vector<float>>(_power.AsSpan());
        var squares = MemoryMarshal.Cast<float, Vector<float>>(_squares.AsSpan());
        for (var v = 0; v < re.Length; v++)
        {
            var power = re[v] * re[v] + im[v] * im[v];
            powers[v] += power;
            squares[v] += power * power;
        }
    }

    /// <summary>The signal over the noise: the carriers against the empty bins beside them, in the phase reference symbol.</summary>
    private void Measure()
    {
        double signal = 0, noise = 0;
        const int half = DabMode.Carriers / 2;
        for (var k = 1; k <= half / 2; k++) signal += Power(k) + Power(-k);
        for (var k = half + 20; k < half + 120; k++) noise += Power(k) + Power(-k);
        signal /= half;
        noise /= 200;
        var snr = 10 * Math.Log10(Math.Max(signal, 1e-9) / Math.Max(noise, 1e-9));
        SnrDb = Frames == 0 ? snr : SnrDb + 0.2 * (snr - SnrDb);

        double Power(int k)
        {
            var bin = k & (DabMode.Useful - 1);
            return _lastRe[bin] * _lastRe[bin] + _lastIm[bin] * _lastIm[bin];
        }
    }

    /// <summary>The spectrum of the 2048 samples from <paramref name="at"/>, moved <paramref name="hz"/> down.</summary>
    private void Transform(int at, double hz, float[] re, float[] im)
    {
        if (hz != _mixHz)
        {
            _mixHz = hz;
            for (var n = 0; n < DabMode.Useful; n++)
            {
                var (s, c) = Math.SinCos(-2 * Math.PI * hz * n / DabMode.SampleRate);
                _mixCos[n] = (float)c;
                _mixSin[n] = (float)s;
            }
        }
        var i = MemoryMarshal.Cast<float, Vector<float>>(_i.AsSpan(at, DabMode.Useful));
        var q = MemoryMarshal.Cast<float, Vector<float>>(_q.AsSpan(at, DabMode.Useful));
        var cos = MemoryMarshal.Cast<float, Vector<float>>(_mixCos.AsSpan());
        var sin = MemoryMarshal.Cast<float, Vector<float>>(_mixSin.AsSpan());
        var outRe = MemoryMarshal.Cast<float, Vector<float>>(re.AsSpan());
        var outIm = MemoryMarshal.Cast<float, Vector<float>>(im.AsSpan());
        for (var v = 0; v < outRe.Length; v++)
        {
            outRe[v] = i[v] * cos[v] - q[v] * sin[v];
            outIm[v] = i[v] * sin[v] + q[v] * cos[v];
        }
        _fft.Forward(re, im);
    }
}
