using System.Buffers.Binary;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Radio.Dab;
using StroopwafelCast.Core.Radio.Dsp;
using StroopwafelCast.Core.Radio.Sdr;

namespace StroopwafelCast.Tests.Radio;

/// <summary>
/// The device of a made-up server: a simulated stick's samples at another rate and in another format, as strong as
/// its gain makes them.
/// </summary>
internal sealed class MadeUpRadio(IIqSource source, double levelDb, double dbPerStep) : IDisposable
{
    private readonly Lock _gate = new();
    private IDisposable? _subscription;
    private volatile int _tuning;

    public int Gain { get; set; }
    public long Hz { get; private set; }

    /// <summary>Its samples at <paramref name="hz"/> go to <paramref name="send"/> from now on.</summary>
    public void Start(long hz, int rate, IqFormat format, Action<byte[]> send)
    {
        Stop();
        Hz = hz;
        // The simulated stick only knows whole channels; the rest of the way is a shift.
        var dab = DabChannels.All.MinBy(c => Math.Abs(c.Hz - hz)).Hz;
        var (channel, stickRate) = Math.Abs(dab - hz) < 100_000 ? (dab, RadioPool.DabRate) : ((hz + 12_500) / 25_000 * 25_000, RadioPool.FmRate);
        source.Tune(channel, stickRate);
        var mixer = new Mixer(hz - channel, stickRate);
        var converter = new RateConverter(stickRate, rate);
        var tuning = _tuning;
        var subscription = source.Subscribe(iq =>
        {
            if (tuning != _tuning) return; // what still waited of the last frequency
            var count = iq.Length / 2;
            var (i, q, mi, mq) = (new float[count], new float[count], new float[count], new float[count]);
            for (var k = 0; k < count; k++) (i[k], q[k]) = ((iq[2 * k] - 127.5f) / 127.5f, (iq[2 * k + 1] - 127.5f) / 127.5f);
            mixer.Process(i, q, mi, mq);
            var (oi, oq) = (new float[converter.MaxOutput(count)], new float[converter.MaxOutput(count)]);
            var n = converter.Process(mi, mq, oi, oq);
            var level = (float)Math.Pow(10, (levelDb + Gain * dbPerStep) / 20);
            // In parts of 10 ms, as a device gives them.
            for (var at = 0; at < n && tuning == _tuning; at += rate / 100) send(Write(oi.AsSpan(at, Math.Min(rate / 100, n - at)), oq.AsSpan(at, Math.Min(rate / 100, n - at)), level, format));
        }, "made-up radio");
        lock (_gate) _subscription = subscription;
    }

    public void Stop()
    {
        lock (_gate)
        {
            _tuning++;
            _subscription?.Dispose();
            _subscription = null;
        }
    }

    private static byte[] Write(ReadOnlySpan<float> i, ReadOnlySpan<float> q, float level, IqFormat format)
    {
        var size = IqConverter.BytesOf(format) / 2;
        var raw = new byte[2 * i.Length * size];
        for (var k = 0; k < 2 * i.Length; k++)
        {
            var value = Math.Clamp((k % 2 == 0 ? i[k / 2] : q[k / 2]) * level, -1, 1); // it clips
            var to = raw.AsSpan(k * size, size);
            switch (format)
            {
                case IqFormat.U8: to[0] = (byte)Math.Round(127.5 + 127.5 * value); break;
                case IqFormat.S8: to[0] = (byte)(sbyte)Math.Round(127 * value); break;
                case IqFormat.S16: BinaryPrimitives.WriteInt16LittleEndian(to, (short)(Math.Round(2047 * value) * 16)); break; // 12 bits
                case IqFormat.F32: BinaryPrimitives.WriteSingleLittleEndian(to, value); break;
            }
        }
        return raw;
    }

    public void Dispose() => Stop();
}
