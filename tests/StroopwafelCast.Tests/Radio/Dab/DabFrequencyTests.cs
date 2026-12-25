using StroopwafelCast.Core.Radio.Dab;

namespace StroopwafelCast.Tests.Radio.Dab;

/// <summary>Sticks whose frequency and clock are off, as every cheap one's are.</summary>
public sealed class DabFrequencyTests
{
    private static DabTransmitter Transmitter() => DabReceiverTests.Transmitter();

    [Theory]
    [InlineData(0)]
    [InlineData(690)]
    [InlineData(-499)]
    [InlineData(501)]
    [InlineData(1500)] // exactly between two whole kHz
    [InlineData(-7300)]
    [InlineData(22000)] // a stick that's 100 ppm off
    [InlineData(-39900)]
    public void A_stick_that_is_off_frequency_is_followed(double hz)
    {
        using var listener = new DabListener();
        listener.Process(new DabAir(Transmitter()) { OffsetHz = hz, SnrDb = 15 }.Seconds(2));
        Assert.Equal(hz, listener.Receiver.Demodulator.OffsetHz, 20.0);
        Assert.Equal(0, listener.Damaged);
    }

    [Fact]
    public void A_frequency_that_drifts_is_followed()
    {
        // A stick that warms up, much faster than a real one: through ±500 Hz, where whole carriers could be mistaken.
        var air = new DabAir(Transmitter()) { OffsetHz = 300, SnrDb = 15 };
        using var listener = new DabListener();
        for (var hz = 300; hz < 900; hz += 10)
        {
            air.OffsetHz = hz;
            listener.Process(air.Seconds(0.05));
        }
        Assert.Equal(890, listener.Receiver.Demodulator.OffsetHz, 30.0);
        Assert.InRange(listener.Receiver.Demodulator.Searches, 1, 2);
        Assert.InRange(listener.Damaged, 0, 0.05);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(-100)]
    [InlineData(6)]
    public void A_clock_that_is_off_is_followed(double ppm)
    {
        using var listener = new DabListener();
        listener.Process(new DabAir(Transmitter()) { ClockPpm = ppm, OffsetHz = ppm * 220, SnrDb = 18 }.Seconds(2));
        Assert.Equal(1, listener.Receiver.Demodulator.Searches);
        Assert.Equal(0, listener.Damaged);
    }
}
