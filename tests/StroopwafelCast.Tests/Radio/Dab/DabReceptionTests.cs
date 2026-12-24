using StroopwafelCast.Core.Radio.Dab;

namespace StroopwafelCast.Tests.Radio.Dab;

/// <summary>Bad reception: noise, echoes, disturbances, and sticks that are off.</summary>
public sealed class DabReceptionTests
{
    private static DabTransmitter Transmitter() => DabReceiverTests.Transmitter();

    [Theory]
    [InlineData(20)]
    [InlineData(12)]
    [InlineData(9)]
    public void Noise_it_can_take_does_no_damage(double snr)
    {
        using var listener = new DabListener();
        listener.Process(new DabAir(Transmitter()) { SnrDb = snr }.Seconds(3));
        // The two most protected profiles, and the usual one, at every level.
        foreach (var sid in new uint[] { 0x1001, 0x1002, 0x1005 }) Assert.Equal(0, listener.Stations[sid].Units.Bad);
        Assert.InRange(listener.Receiver.Demodulator.SnrDb, snr - 3, snr + 3);
    }

    [Fact]
    public void Too_much_noise_gives_silence_and_the_list_stays_right()
    {
        var air = new DabAir(Transmitter()) { SnrDb = 15 };
        using var listener = new DabListener();
        listener.Process(air.Seconds(2));
        var names = listener.Receiver.Multiplex.Services.Values.Select(s => s.Label).Order().ToList();
        air.SnrDb = -3;
        listener.Process(air.Seconds(4));
        Assert.Equal(names, listener.Receiver.Multiplex.Services.Values.Select(s => s.Label).Order());
        Assert.InRange(listener.Receiver.FibsRight, 0, 0.3);
        // And back again.
        air.SnrDb = 15;
        listener.Process(air.Seconds(1));
        var before = listener.Stations.Values.Sum(s => s.Units.Bad);
        listener.Process(air.Seconds(1));
        Assert.Equal(before, listener.Stations.Values.Sum(s => s.Units.Bad));
        Assert.Equal(5, listener.Receiver.Multiplex.Services.Count);
    }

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
        listener.Process(new DabAir(Transmitter()) { ClockPpm = ppm, OffsetHz = ppm * 220, SnrDb = 18 }.Seconds(3));
        Assert.Equal(1, listener.Receiver.Demodulator.Searches);
        Assert.Equal(0, listener.Damaged);
    }

    public static TheoryData<int, float> EchoDelays() => new()
    {
        { 20, 0.9f }, // 10 µs: a building
        { 250, 0.7f },
        { 450, 0.8f }, // 220 µs: another transmitter of the same network, 65 km further
    };

    [Theory]
    [MemberData(nameof(EchoDelays))]
    public void Echoes_within_the_guard_interval_do_no_damage(int delay, float strength)
    {
        using var listener = new DabListener();
        listener.Process(new DabAir(Transmitter()) { Echoes = [(delay, strength)], SnrDb = 18 }.Seconds(3));
        foreach (var sid in new uint[] { 0x1001, 0x1002, 0x1005 }) Assert.Equal(0, listener.Stations[sid].Units.Bad);
    }

    [Fact]
    public void An_echo_that_is_stronger_than_the_first_signal_does_no_damage()
    {
        // The window has to start at the weak first one, not at the strongest.
        using var listener = new DabListener();
        listener.Process(new DabAir(Transmitter()) { Echoes = [(400, 1.6f)], SnrDb = 18 }.Seconds(3));
        foreach (var sid in new uint[] { 0x1001, 0x1002, 0x1005 }) Assert.Equal(0, listener.Stations[sid].Units.Bad);
    }

    [Fact]
    public void A_tone_in_the_band_costs_only_its_own_carriers()
    {
        using var listener = new DabListener();
        listener.Process(new DabAir(Transmitter()) { Tone = (123_400, 0.7), SnrDb = 15 }.Seconds(3));
        foreach (var sid in new uint[] { 0x1001, 0x1002, 0x1005 }) Assert.Equal(0, listener.Stations[sid].Units.Bad);
    }
}
