using System.Runtime.InteropServices;

namespace StroopwafelCast.Core.Radio.Dsp;

/// <summary>How a radio device writes the I and Q of a sample (little endian).</summary>
public enum IqFormat { U8, S8, S16, F32 }

/// <summary>
/// The samples of any radio device as ours: unsigned 8-bit I/Q at the rate the receivers ask for. Devices with more
/// bits often use only a few of them, so it also brings the signal to a level that fits 8 bits well.
/// </summary>
public sealed class IqConverter
{
    /// <summary>The level it aims for (RMS of I and of Q, of 1): room for peaks that are 12 dB higher.</summary>
    public const float Level = 0.25f;

    // The level follows the average over half a second in parts of 10 ms: a DAB null symbol (1.3 ms) must stay a dip.
    private const int PartsASecond = 100, Average = 50;

    private readonly IqFormat _format;
    private readonly RateConverter? _converter;
    private readonly int _part;
    private readonly byte[] _cut = new byte[8]; // a sample that came in two blocks
    private int _cutLength;
    private float[] _i = [], _q = [], _oi = [], _oq = [];
    private double _power, _partPower;
    private int _partLength, _parts;
    private float _gain;

    public IqConverter(IqFormat format, int inputRate, int outputRate)
    {
        _format = format;
        _converter = inputRate == outputRate ? null : new RateConverter(inputRate, outputRate);
        _part = outputRate / PartsASecond;
        SampleBytes = BytesOf(format);
    }

    /// <summary>The bytes of one sample, I and Q.</summary>
    public int SampleBytes { get; }

    /// <summary>What it makes the signal stronger by now, in dB.</summary>
    public double GainDb => _gain > 0 ? 20 * Math.Log10(_gain) : 0;

    /// <summary>The power of the last block as it came in: the mean square of I and of Q, of 1.</summary>
    public double InputPower { get; private set; }

    public static int BytesOf(IqFormat format) => format switch { IqFormat.S16 => 4, IqFormat.F32 => 8, _ => 2 };

    /// <summary>Converts a block of any length; empty while there is no whole sample.</summary>
    public byte[] Process(ReadOnlySpan<byte> raw)
    {
        var count = (_cutLength + raw.Length) / SampleBytes;
        Ensure(ref _i, count);
        Ensure(ref _q, count);
        var at = 0;
        if (_cutLength > 0)
        {
            var missing = Math.Min(SampleBytes - _cutLength, raw.Length);
            raw[..missing].CopyTo(_cut.AsSpan(_cutLength));
            _cutLength += missing;
            raw = raw[missing..];
            if (_cutLength < SampleBytes) return [];
            Read(_cut.AsSpan(0, SampleBytes), 0);
            at = 1;
        }
        var whole = raw.Length / SampleBytes * SampleBytes;
        Read(raw[..whole], at);
        raw[whole..].CopyTo(_cut);
        _cutLength = raw.Length - whole;

        InputPower = count == 0 ? 0 : (Fir.Dot(_i.AsSpan(0, count), _i.AsSpan(0, count)) + Fir.Dot(_q.AsSpan(0, count), _q.AsSpan(0, count))) / (2.0 * count);
        if (_converter is null) return Write(_i.AsSpan(0, count), _q.AsSpan(0, count));
        Ensure(ref _oi, _converter.MaxOutput(count));
        Ensure(ref _oq, _oi.Length);
        var n = _converter.Process(_i.AsSpan(0, count), _q.AsSpan(0, count), _oi, _oq);
        return Write(_oi.AsSpan(0, n), _oq.AsSpan(0, n));
    }

    private void Read(ReadOnlySpan<byte> raw, int at)
    {
        var i = _i.AsSpan(at);
        var q = _q.AsSpan(at);
        switch (_format)
        {
            case IqFormat.U8:
                for (var k = 0; k < raw.Length / 2; k++) (i[k], q[k]) = ((raw[2 * k] - 127.5f) / 127.5f, (raw[2 * k + 1] - 127.5f) / 127.5f);
                break;
            case IqFormat.S8:
                for (var k = 0; k < raw.Length / 2; k++) (i[k], q[k]) = ((sbyte)raw[2 * k] / 128f, (sbyte)raw[2 * k + 1] / 128f);
                break;
            case IqFormat.S16:
                var shorts = MemoryMarshal.Cast<byte, short>(raw);
                for (var k = 0; k < shorts.Length / 2; k++) (i[k], q[k]) = (shorts[2 * k] / 32768f, shorts[2 * k + 1] / 32768f);
                break;
            case IqFormat.F32:
                var floats = MemoryMarshal.Cast<byte, float>(raw);
                for (var k = 0; k < floats.Length / 2; k++)
                {
                    // One sample that is not a number would stay in the filter and the level.
                    i[k] = float.IsFinite(floats[2 * k]) ? floats[2 * k] : 0;
                    q[k] = float.IsFinite(floats[2 * k + 1]) ? floats[2 * k + 1] : 0;
                }
                break;
        }
    }

    private byte[] Write(ReadOnlySpan<float> i, ReadOnlySpan<float> q)
    {
        var iq = new byte[2 * i.Length];
        for (var start = 0; start < i.Length;)
        {
            var n = Math.Min(_part - _partLength, i.Length - start);
            var pi = i.Slice(start, n);
            var pq = q.Slice(start, n);
            _partPower += Fir.Dot(pi, pi) + Fir.Dot(pq, pq);
            _partLength += n;
            if (_parts == 0) SetGain(_partPower / (2 * _partLength)); // the first part has no level yet
            for (var k = 0; k < n; k++)
            {
                iq[2 * (start + k)] = Byte(pi[k] * _gain);
                iq[2 * (start + k) + 1] = Byte(pq[k] * _gain);
            }
            start += n;
            if (_partLength < _part) break;
            _parts = Math.Min(_parts + 1, Average);
            _power += (_partPower / (2 * _part) - _power) / _parts;
            SetGain(_power);
            (_partPower, _partLength) = (0, 0);
        }
        return iq;
    }

    private void SetGain(double power) => _gain = power > 1e-14 ? (float)(Level / Math.Sqrt(power)) : 0;

    private static byte Byte(float value) => (byte)Math.Clamp(127.5f + 127.5f * value + 0.5f, 0, 255);

    private static void Ensure(ref float[] buffer, int length)
    {
        if (buffer.Length < length) buffer = new float[length];
    }
}
