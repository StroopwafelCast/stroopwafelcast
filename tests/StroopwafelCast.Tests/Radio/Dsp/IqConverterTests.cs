using System.Buffers.Binary;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Radio.Dab;
using StroopwafelCast.Core.Radio.Dsp;
using StroopwafelCast.Core.Radio.Fm;
using StroopwafelCast.Tests.Radio.Dab;

namespace StroopwafelCast.Tests.Radio.Dsp;

public sealed class IqConverterTests
{
    /// <summary>Made-up stations with some noise, and what the receiver gets from them without a converter.</summary>
    private static readonly Lazy<(byte[] Iq, DabListener Direct)> Air = new(() =>
    {
        var iq = new DabAir(DabReceiverTests.Transmitter()) { SnrDb = 15 }.Seconds(1.2);
        var direct = new DabListener();
        direct.Process(iq);
        return (iq, direct);
    });

    /// <summary>Our samples as a device writes them, at another rate and a level of its own.</summary>
    private static byte[] AsDevice(byte[] iq, int rate, int deviceRate, IqFormat format, float level = 1)
    {
        var count = iq.Length / 2;
        var (i, q) = (new float[count], new float[count]);
        for (var k = 0; k < count; k++) (i[k], q[k]) = ((iq[2 * k] - 127.5f) / 127.5f, (iq[2 * k + 1] - 127.5f) / 127.5f);
        if (rate != deviceRate)
        {
            var converter = new RateConverter(rate, deviceRate);
            var (oi, oq) = (new float[converter.MaxOutput(count)], new float[converter.MaxOutput(count)]);
            count = converter.Process(i, q, oi, oq);
            (i, q) = (oi, oq);
        }
        var size = IqConverter.BytesOf(format) / 2;
        var raw = new byte[2 * count * size];
        for (var k = 0; k < 2 * count; k++)
        {
            var value = (k % 2 == 0 ? i : q)[k / 2] * level;
            var to = raw.AsSpan(k * size, size);
            switch (format)
            {
                case IqFormat.U8: to[0] = (byte)Math.Clamp(Math.Round(127.5 + 127.5 * value), 0, 255); break;
                case IqFormat.S8: to[0] = (byte)(sbyte)Math.Clamp(Math.Round(128 * value), -128, 127); break;
                case IqFormat.S16: BinaryPrimitives.WriteInt16LittleEndian(to, (short)Math.Clamp(Math.Round(32768 * value), short.MinValue, short.MaxValue)); break;
                case IqFormat.F32: BinaryPrimitives.WriteSingleLittleEndian(to, value); break;
            }
        }
        return raw;
    }

    /// <summary>In blocks that end in the middle of a sample, as a network gives them.</summary>
    private static byte[] Convert(IqConverter converter, byte[] raw, int block = 65_537)
    {
        var iq = new List<byte>();
        for (var at = 0; at < raw.Length; at += block) iq.AddRange(converter.Process(raw.AsSpan(at, Math.Min(block, raw.Length - at))));
        return [.. iq];
    }

    private static double Rms(ReadOnlySpan<byte> iq)
    {
        double sum = 0;
        foreach (var b in iq) sum += (b - 127.5) * (b - 127.5);
        return Math.Sqrt(sum / iq.Length) / 127.5;
    }

    [Theory]
    [InlineData(2_048_000, IqFormat.U8, 1)]
    [InlineData(2_400_000, IqFormat.U8, 1)]
    [InlineData(2_500_000, IqFormat.S16, 0.02)] // a device with 12 bits that uses a few of them
    [InlineData(3_000_000, IqFormat.S16, 1)]
    [InlineData(4_000_000, IqFormat.S8, 0.6)]
    [InlineData(10_000_000, IqFormat.F32, 0.001)]
    public void The_same_DAB_stations_come_out_undamaged(int deviceRate, IqFormat format, float level)
    {
        var (iq, direct) = Air.Value;
        using var converted = new DabListener();
        converted.Process(Convert(new IqConverter(format, deviceRate, DabMode.SampleRate), AsDevice(iq, DabMode.SampleRate, deviceRate, format, level)));

        Assert.Equal(direct.Receiver.Multiplex.Services.Values.Select(s => (s.Id, s.Label)).Order(),
            converted.Receiver.Multiplex.Services.Values.Select(s => (s.Id, s.Label)).Order());
        foreach (var sid in new uint[] { 0x1001, 0x1002, 0x1005 })
        {
            Assert.Equal(0, converted.Stations[sid].Units.Bad);
            Assert.InRange(converted.Stations[sid].Units.Good, direct.Stations[sid].Units.Good - 5, direct.Stations[sid].Units.Good + 5);
        }
        Assert.InRange(converted.Receiver.Demodulator.SnrDb, direct.Receiver.Demodulator.SnrDb - 1, 40);
    }

    [Theory]
    [InlineData(2_400_000)]
    [InlineData(9_600_000)]
    public void An_FM_station_next_to_a_strong_one_sounds_as_well(int deviceRate)
    {
        // Made at the device's own rate, so our converter is only on the way in.
        var rds = new RdsEncoder(0x8ABC, "TESTFM");
        static (float, float) Sound(int k) => ((float)(0.5 * Math.Sin(2 * Math.PI * 1000 * k / 240_000)), (float)(0.5 * Math.Sin(2 * Math.PI * 400 * k / 240_000)));
        var window = new FmWindow(deviceRate) { Stations = { FmWindow.Render(-300_000, rds, 1, Sound), FmWindow.Render(500_000, rds, 1, Sound) } };
        var raw = new byte[deviceRate * 2 * 2];
        window.Fill(raw);
        var receiver = new FmReceiver(-300_000, 1_920_000);
        var pcm = new List<byte>();
        foreach (var part in Convert(new IqConverter(IqFormat.U8, deviceRate, 1_920_000), raw).Chunk(65_536)) receiver.Process(part, pcm);
        Assert.True(receiver.Stereo);
        Assert.Equal(0x8ABC, receiver.Rds.Pi);
        Assert.InRange(receiver.QualityDb, 25, 100);
    }

    [Theory]
    [InlineData(0.0005)]
    [InlineData(0.05)]
    [InlineData(1)]
    public void The_level_fits_eight_bits(float level)
    {
        var iq = new DabAir(DabReceiverTests.Transmitter()).Seconds(0.5);
        var converted = Convert(new IqConverter(IqFormat.F32, DabMode.SampleRate, DabMode.SampleRate), AsDevice(iq, DabMode.SampleRate, DabMode.SampleRate, IqFormat.F32, level));
        Assert.InRange(Rms(converted.AsSpan(0, 400_000)), 0.2, 0.3); // from the start
        Assert.InRange(Rms(converted.AsSpan(converted.Length - 400_000)), 0.2, 0.3);
        Assert.True(NullSymbols.Detect(converted)); // the dips are still there
    }

    [Fact]
    public void Silence_and_broken_numbers_do_not_stay()
    {
        var converter = new IqConverter(IqFormat.F32, 2_500_000, DabMode.SampleRate);
        Assert.All(converter.Process(new byte[80_000]), b => Assert.InRange(b, 127, 128));
        var broken = new byte[80_000];
        for (var k = 0; k < broken.Length; k += 4)
            BinaryPrimitives.WriteSingleLittleEndian(broken.AsSpan(k), (k / 4 % 3) switch { 0 => float.NaN, 1 => float.PositiveInfinity, _ => float.NegativeInfinity });
        converter.Process(broken);
        var iq = new DabAir(DabReceiverTests.Transmitter()).Seconds(1.5);
        using var listener = new DabListener();
        listener.Process(Convert(converter, AsDevice(iq, DabMode.SampleRate, 2_500_000, IqFormat.F32)));
        Assert.Equal(5, listener.Receiver.Multiplex.Services.Count);
    }
}
