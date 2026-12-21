using StroopwafelCast.Core.Radio.Dsp;

namespace StroopwafelCast.Core.Radio.Fm;

/// <summary>
/// One FM station out of a stick's I/Q window: mixed to 0 Hz, filtered and decimated to 240 kHz, demodulated (the
/// multiplex: mono, the 19 kHz pilot, stereo on 38 kHz, RDS on 57 kHz), then stereo through a pilot PLL, 50 µs
/// de-emphasis (Europe) and 48 kHz s16le PCM; RDS into <see cref="Rds"/>.
/// </summary>
public sealed class FmReceiver
{
    public const int MpxRate = 240_000;
    public const int AudioRate = 48_000;
    private const double MaxDeviation = 2 * Math.PI * 75_000 / MpxRate; // radians per sample at 75 kHz
    private const double PilotHz = 19_000;
    // Stations keep it within 2 Hz, and the stick's clock adds a few at most. Unbounded, the loop wanders off on a mono
    // station and takes the sound for the pilot after some seconds: stereo out of nothing, heavily distorted.
    private const double PilotMin = 2 * Math.PI * (PilotHz - 20) / MpxRate, PilotMax = 2 * Math.PI * (PilotHz + 20) / MpxRate;

    private readonly Mixer _mixer;
    private readonly ComplexDecimator _stage1;
    private readonly ComplexDecimator _stage2;
    private readonly Decimator _sum = new(Fir.LowPass(97, 15_500, MpxRate), MpxRate / AudioRate);
    private readonly Decimator _diff = new(Fir.LowPass(97, 15_500, MpxRate), MpxRate / AudioRate);
    private readonly RdsDemodulator _rds;
    // Reception quality: the multiplex is empty from 65 to 95 kHz (above RDS, below the channel filter), so what's
    // there is noise, which grows fast as the signal weakens. Every 8th output is enough to measure its power.
    private readonly Decimator _quiet = new(Fir.BandPass(97, 65_000, 95_000, MpxRate), 8);
    private float[] _quietOut = [];
    private double _noise = -1;

    private float[] _i = [], _q = [], _mi = [], _mq = [], _ai = [], _aq = [], _bi = [], _bq = [], _mpx = [], _pilot = [], _diffIn = [];
    private float[] _sumOut = [], _diffOut = [];
    private float _lastI = 1, _lastQ;

    // Pilot PLL
    private double _theta, _omega = 2 * Math.PI * PilotHz / MpxRate, _pilotAmp, _errLp;
    private double _deL, _deR;
    private readonly double _deAlpha = 1 - Math.Exp(-1.0 / (AudioRate * 50e-6));

    public FmReceiver(double offsetHz, int inputRate)
    {
        if (inputRate % MpxRate != 0) throw new ArgumentException("The input rate must be a multiple of 240 kHz.", nameof(inputRate));
        OffsetHz = offsetHz;
        var factor = inputRate / MpxRate;
        // Two stages: to 480 kHz (a short filter: what folds back lies far outside the channel), then to 240 kHz.
        var first = factor / 2;
        var mid = inputRate / first;
        _mixer = new Mixer(offsetHz, inputRate);
        _stage1 = new ComplexDecimator(Fir.LowPass(12 * first + 1, 110_000, inputRate), first);
        _stage2 = new ComplexDecimator(Fir.LowPass(65, 108_000, mid), 2);
        _rds = new RdsDemodulator(Rds);
    }

    public double OffsetHz { get; }
    public RdsState Rds { get; } = new();

    /// <summary>The stereo pilot was found (and the sound is stereo).</summary>
    public bool Stereo => _pilotAmp > 0.25 * PilotExpected;

    /// <summary>
    /// Reception quality in dB: a full pilot's power over the noise in the multiplex's empty band (about half a second
    /// of averaging). It follows the C/N: about C/N (in 240 kHz) − 10 dB, from noise only (−11) up to 60+ for a perfect
    /// signal; clean stereo needs about 16.
    /// </summary>
    public double QualityDb => _noise < 0 ? double.NegativeInfinity : 10 * Math.Log10(PilotExpected * PilotExpected / Math.Max(_noise, 1e-12));

    private static double PilotExpected => MaxDeviation * 0.09; // the pilot is 8–10 % of the deviation

    /// <summary>Unsigned 8-bit I/Q in; 48 kHz stereo s16le out (appended to <paramref name="pcm"/>).</summary>
    public void Process(ReadOnlySpan<byte> iq, List<byte> pcm)
    {
        var n = iq.Length / 2;
        Ensure(ref _i, n);
        Ensure(ref _q, n);
        Ensure(ref _mi, n);
        Ensure(ref _mq, n);
        for (var k = 0; k < n; k++)
        {
            _i[k] = (iq[2 * k] - 127.5f) / 127.5f;
            _q[k] = (iq[2 * k + 1] - 127.5f) / 127.5f;
        }
        _mixer.Process(_i.AsSpan(0, n), _q.AsSpan(0, n), _mi, _mq);
        Ensure(ref _ai, n / 2 + 64);
        Ensure(ref _aq, n / 2 + 64);
        var m = _stage1.Process(_mi.AsSpan(0, n), _mq.AsSpan(0, n), _ai, _aq);
        Ensure(ref _bi, m / 2 + 64);
        Ensure(ref _bq, m / 2 + 64);
        var count = _stage2.Process(_ai.AsSpan(0, m), _aq.AsSpan(0, m), _bi, _bq);
        ProcessBaseband(_bi.AsSpan(0, count), _bq.AsSpan(0, count), pcm);
    }

    /// <summary>The station's complex baseband at 240 kHz in (tests, the simulator); PCM out.</summary>
    public void ProcessBaseband(ReadOnlySpan<float> bi, ReadOnlySpan<float> bq, List<byte> pcm)
    {
        var count = bi.Length;
        Ensure(ref _mpx, count);
        Ensure(ref _pilot, count);
        Ensure(ref _diffIn, count);
        // FM discriminator: the phase step between samples.
        for (var k = 0; k < count; k++)
        {
            var re = bi[k] * _lastI + bq[k] * _lastQ;
            var im = bq[k] * _lastI - bi[k] * _lastQ;
            _mpx[k] = MathF.Atan2(im, re);
            _lastI = bi[k];
            _lastQ = bq[k];
        }
        // Pilot PLL (normalised error, ~30 Hz loop), stereo carrier from twice its phase.
        const double kp = 2.2e-3, ki = 1.2e-6;
        for (var k = 0; k < count; k++)
        {
            var x = _mpx[k];
            _pilot[k] = (float)_theta; // the phase at this sample, before the loop moves on
            var (s, c) = Math.SinCos(_theta);
            _pilotAmp += 0.0005 * (2 * x * c - _pilotAmp);
            var q = 2 * x * -s;
            var err = q / Math.Max(_pilotAmp, PilotExpected * 0.2);
            _errLp += 0.05 * (err - _errLp);
            _omega = Math.Clamp(_omega + ki * _errLp, PilotMin, PilotMax);
            _theta += _omega + kp * _errLp;
            if (_theta > Math.PI) _theta -= 2 * Math.PI;
        }
        Ensure(ref _sumOut, count / (MpxRate / AudioRate) + 8);
        Ensure(ref _diffOut, count / (MpxRate / AudioRate) + 8);
        var stereo = Stereo;
        for (var k = 0; k < count; k++)
            _diffIn[k] = stereo ? (float)(_mpx[k] * 2 * -Math.Sin(2 * _pilot[k])) : 0f;
        var a = _sum.Process(_mpx.AsSpan(0, count), _sumOut);
        _diff.Process(_diffIn.AsSpan(0, count), _diffOut);
        _rds.Process(_mpx.AsSpan(0, count), _pilot.AsSpan(0, count));
        Ensure(ref _quietOut, count / 8 + 8);
        var quiet = _quiet.Process(_mpx.AsSpan(0, count), _quietOut);
        for (var k = 0; k < quiet; k++)
        {
            var p = (double)_quietOut[k] * _quietOut[k];
            _noise = _noise < 0 ? p : _noise + 7e-5 * (p - _noise); // 30 000 outputs a second: about 0.5 s
        }

        // L = sum + diff, R = sum − diff; de-emphasis; full deviation at −3 dB (stations use all of it, filters overshoot).
        var scale = 0.7 * 32767 / MaxDeviation;
        for (var k = 0; k < a; k++)
        {
            var l = _sumOut[k] + _diffOut[k];
            var r = _sumOut[k] - _diffOut[k];
            _deL += _deAlpha * (l - _deL);
            _deR += _deAlpha * (r - _deR);
            Write(pcm, _deL * scale);
            Write(pcm, _deR * scale);
        }
    }

    private static void Write(List<byte> pcm, double v)
    {
        var s = (short)Math.Clamp(Math.Round(v), short.MinValue, short.MaxValue);
        pcm.Add((byte)s);
        pcm.Add((byte)(s >> 8));
    }

    private static void Ensure(ref float[] buffer, int n)
    {
        if (buffer.Length < n) buffer = new float[Math.Max(n, buffer.Length * 2)];
    }
}

/// <summary>
/// RDS out of the multiplex: 57 kHz (three times the pilot's phase) to 0 Hz, filtered to 15 kHz, the remaining carrier
/// phase from the squared signal, resampled to 16 samples per bit (1187.5 bit/s), biphase symbols with the bit
/// timing chosen per 256 bits, differential decoding, block sync.
/// </summary>
public sealed class RdsDemodulator
{
    private const int Rate = 15_000;
    private const int PerBit = 16;
    private const int ChunkBits = 256;
    private readonly ComplexDecimator _filter = new(Fir.LowPass(161, 2_600, FmReceiver.MpxRate), FmReceiver.MpxRate / Rate);
    private readonly RdsBlockSync _sync = new();
    private float[] _ri = [], _rq = [], _oi = [], _oq = [];
    private double _phi, _sqI, _sqQ;
    private double _resample; // position in input samples of the next 19 kHz output
    private float _previous;
    private readonly List<float> _bits = [];
    private int _next = -1;
    private int _lastSymbol;

    public RdsDemodulator(RdsState state)
    {
        _sync.Group += state.Add;
    }

    public int GoodBlocks => _sync.GoodBlocks;
    public int BadBlocks => _sync.BadBlocks;

    public void Process(ReadOnlySpan<float> mpx, ReadOnlySpan<float> pilotPhase)
    {
        var n = mpx.Length;
        if (_ri.Length < n)
        {
            _ri = new float[n];
            _rq = new float[n];
        }
        for (var k = 0; k < n; k++)
        {
            var (s, c) = Math.SinCos(3 * pilotPhase[k]);
            _ri[k] = (float)(mpx[k] * c);
            _rq[k] = (float)(-mpx[k] * s);
        }
        var outLength = n / (FmReceiver.MpxRate / Rate) + 8;
        if (_oi.Length < outLength)
        {
            _oi = new float[outLength];
            _oq = new float[outLength];
        }
        var m = _filter.Process(_ri.AsSpan(0, n), _rq.AsSpan(0, n), _oi, _oq);
        for (var k = 0; k < m; k++)
        {
            // The carrier phase (BPSK): the squared signal drops the data; averaged over ~0.1 s, its angle is twice the
            // phase. Mixed with three times the pilot's phase, it hardly moves; unwrapped so it never jumps by 180°.
            double zi = _oi[k], zq = _oq[k];
            _sqI += 0.0007 * (zi * zi - zq * zq - _sqI);
            _sqQ += 0.0007 * (2 * zi * zq - _sqQ);
            var half = Math.Atan2(_sqQ, _sqI) / 2;
            while (half - _phi > Math.PI / 2) half -= Math.PI;
            while (half - _phi < -Math.PI / 2) half += Math.PI;
            _phi = half;
            var (ps, pc) = Math.SinCos(_phi);
            Resample((float)(zi * pc + zq * ps));
        }
        DecodeBits();
    }

    /// <summary>15 kHz → 19 kHz (16 samples per bit) by linear interpolation.</summary>
    private void Resample(float x)
    {
        const double step = (double)Rate / (1187.5 * PerBit);
        while (_resample < 1)
        {
            _bits.Add((float)(_previous + (x - _previous) * _resample));
            _resample += step;
        }
        _resample -= 1;
        _previous = x;
    }

    private float Match(int t)
    {
        float m = 0;
        for (var j = 0; j < PerBit / 2; j++) m += _bits[t + j];
        for (var j = PerBit / 2; j < PerBit; j++) m -= _bits[t + j];
        return m;
    }

    private void DecodeBits()
    {
        while (_bits.Count >= (ChunkBits + 2) * PerBit)
        {
            // The timing (0..15) that gives the strongest symbols over this chunk.
            var best = 0;
            var bestScore = -1.0;
            for (var o = 0; o < PerBit; o++)
            {
                double score = 0;
                for (var b = 0; b < ChunkBits; b++) score += Math.Abs(Match(o + b * PerBit));
                if (score > bestScore)
                {
                    bestScore = score;
                    best = o;
                }
            }
            // Keep the bit grid continuous: the nearest start with that timing.
            var start = _next < 0 ? best : _next + ((best - _next % PerBit + PerBit + PerBit / 2) % PerBit - PerBit / 2);
            if (start < 0) start += PerBit;
            var t = start;
            for (; t + PerBit <= ChunkBits * PerBit; t += PerBit)
            {
                var symbol = Match(t) > 0 ? 1 : 0;
                _sync.Push(symbol ^ _lastSymbol);
                _lastSymbol = symbol;
            }
            _bits.RemoveRange(0, t);
            _next = 0;
        }
    }
}

/// <summary>
/// An FM broadcast transmitter for tests and the simulator: stereo audio (240 kHz), the 19 kHz pilot, L−R on 38 kHz and
/// RDS on 57 kHz, frequency-modulated with 75 kHz deviation into complex baseband at 240 kHz.
/// </summary>
public sealed class FmModulator(RdsEncoder? rds)
{
    private const double Rate = FmReceiver.MpxRate;
    private double _pilotPhase, _fmPhase;
    private readonly Queue<int> _rdsBits = new();
    private double _halfPosition;
    private int _encoded, _half;

    /// <summary>Audio (−1…1, 240 kHz) in; baseband I/Q out.</summary>
    public void Process(ReadOnlySpan<float> left, ReadOnlySpan<float> right, Span<float> i, Span<float> q)
    {
        var pilotStep = 2 * Math.PI * 19_000 / Rate;
        var deviation = 2 * Math.PI * 75_000 / Rate;
        for (var k = 0; k < left.Length; k++)
        {
            var sum = (left[k] + right[k]) / 2;
            var diff = (left[k] - right[k]) / 2;
            var mpx = 0.8 * (sum + diff * Math.Sin(2 * _pilotPhase)) + 0.09 * Math.Sin(_pilotPhase) + 0.05 * NextRds() * Math.Sin(3 * _pilotPhase);
            _pilotPhase += pilotStep;
            if (_pilotPhase > 2 * Math.PI) _pilotPhase -= 2 * Math.PI;
            _fmPhase += deviation * mpx;
            if (_fmPhase > Math.PI) _fmPhase -= 2 * Math.PI;
            else if (_fmPhase < -Math.PI) _fmPhase += 2 * Math.PI;
            var (s, c) = Math.SinCos(_fmPhase);
            i[k] = (float)c;
            q[k] = (float)s;
        }
    }

    /// <summary>The biphase RDS signal (±1) for the next sample: differentially encoded bits, two half-symbols each.</summary>
    private double NextRds()
    {
        if (rds is null) return 0;
        const double halfPerSample = 2 * 1187.5 / Rate;
        _halfPosition += halfPerSample;
        if (_halfPosition >= 1)
        {
            _halfPosition -= 1;
            _half ^= 1;
            if (_half == 0)
            {
                if (_rdsBits.Count == 0)
                    foreach (var bit in RdsEncoder.Bits(rds.Next()))
                        _rdsBits.Enqueue(bit);
                _encoded ^= _rdsBits.Dequeue();
            }
        }
        var first = _encoded == 1 ? 1 : -1;
        return _half == 0 ? first : -first;
    }
}
