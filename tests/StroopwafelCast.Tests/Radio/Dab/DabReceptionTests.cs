using StroopwafelCast.Core.Radio.Dab;

namespace StroopwafelCast.Tests.Radio.Dab;

/// <summary>Bad reception: noise, echoes and disturbances.</summary>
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
        listener.Process(new DabAir(Transmitter()) { SnrDb = snr }.Seconds(2));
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
        listener.Process(new DabAir(Transmitter()) { Echoes = [(delay, strength)], SnrDb = 18 }.Seconds(2));
        foreach (var sid in new uint[] { 0x1001, 0x1002, 0x1005 }) Assert.Equal(0, listener.Stations[sid].Units.Bad);
    }

    [Fact]
    public void An_echo_that_is_stronger_than_the_first_signal_does_no_damage()
    {
        // The window has to start at the weak first one, not at the strongest.
        using var listener = new DabListener();
        listener.Process(new DabAir(Transmitter()) { Echoes = [(400, 1.6f)], SnrDb = 18 }.Seconds(2));
        foreach (var sid in new uint[] { 0x1001, 0x1002, 0x1005 }) Assert.Equal(0, listener.Stations[sid].Units.Bad);
    }

    [Fact]
    public void A_tone_in_the_band_costs_only_its_own_carriers()
    {
        using var listener = new DabListener();
        listener.Process(new DabAir(Transmitter()) { Tone = (123_400, 0.7), SnrDb = 15 }.Seconds(2));
        foreach (var sid in new uint[] { 0x1001, 0x1002, 0x1005 }) Assert.Equal(0, listener.Stations[sid].Units.Bad);
    }
}
