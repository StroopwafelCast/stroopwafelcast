using StroopwafelCast.Core.Radio;
using Xunit;

namespace StroopwafelCast.Tests.Radio;

public sealed class NullSymbolsTests
{
    [Theory]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(15)]
    public void The_null_symbol_gives_the_signal_to_noise_ratio(double snr)
    {
        const int rate = RadioPool.FmRate;
        var random = new Random(3);
        var frame = (int)(0.096 * rate);
        var gap = (int)(0.0013 * rate);
        var signal = 30.0;
        var noise = signal / Math.Pow(10, snr / 20);
        var iq = new byte[rate / 4 * 2];
        for (var k = 0; k < iq.Length / 2; k++)
        {
            var level = k % frame < gap ? noise : Math.Sqrt(signal * signal + noise * noise);
            for (var part = 0; part < 2; part++)
                iq[2 * k + part] = (byte)Math.Clamp(Math.Round(127.5 + (random.NextDouble() * 2 - 1) * level), 0, 255);
        }

        Assert.InRange(NullSymbols.SnrDb(iq, rate) ?? double.NaN, snr - 1, snr + 1);
    }

    [Fact]
    public void Noise_has_no_null_symbols()
    {
        var iq = new byte[RadioPool.FmRate / 4 * 2];
        new Random(5).NextBytes(iq);
        Assert.Null(NullSymbols.SnrDb(iq, RadioPool.FmRate));
    }
}
