using StroopwafelCast.Core.Radio.Dab;

namespace StroopwafelCast.Tests.Radio.Dab;

/// <summary>The whole way from a made-up transmitter to the sound, and what can change on the way.</summary>
public sealed class DabReceiverTests
{
    private static readonly byte[] Picture = [.. Enumerable.Range(0, 1500).Select(n => (byte)(n * 7))];

    internal static DabTestStation[] Stations() =>
    [
        new() { Sid = 0x1001, Label = "Alpha FM", Bitrate = 64, ProgrammeType = 11, Text = "Now: a song – by somebody", Slide = (Picture, "image/png"), Tones = (440, 880) },
        new() { Sid = 0x1002, Label = "Beta", Bitrate = 88, Level = 2, Format = new(32000, true, true, false), Tones = (500, 750) },
        new() { Sid = 0x1003, Label = "Gamma Één", Bitrate = 128, Level = 4, Format = new(48000, false, true, false), Tones = (1000, 300) },
        new() { Sid = 0x1004, Label = "Delta", Bitrate = 32, ProfileB = true, Format = new(48000, true, false, false), Tones = (600, 0) },
        new() { Sid = 0x1005, Label = "Epsilon", Bitrate = 72, Level = 1, Format = new(32000, false, true, false), Tones = (350, 700) },
    ];

    internal static DabTransmitter Transmitter() => new(0x8123, "Test ensemble", Stations());

    [Fact]
    public void Every_station_is_found_and_plays()
    {
        DabListener.NeedsSound();
        using var listener = new DabListener();
        listener.Process(new DabAir(Transmitter()).Seconds(4));

        var multiplex = listener.Receiver.Multiplex;
        Assert.Equal(0x8123, multiplex.Id);
        Assert.Equal("Test ensemble", multiplex.Label);
        Assert.Equal(["Alpha FM", "Beta", "Gamma Één", "Delta", "Epsilon"], multiplex.Services.Values.OrderBy(s => s.Id).Select(s => s.Label));
        Assert.Equal([64, 88, 128, 32, 72], multiplex.Services.Values.OrderBy(s => s.Id).Select(s => multiplex.Subchannels[s.Audio!.Subchannel].Bitrate));
        Assert.Equal("Rock Music", multiplex.Services[0x1001].ProgrammeType);
        Assert.All(listener.Stations.Values, s => Assert.Equal((true, 0L), (s.Plus!.Value, s.Units.Bad)));
        foreach (var station in Stations())
        {
            // At 48 kHz stereo: as much sound as time, less the start.
            Assert.InRange(listener.Sound[station.Sid].Count / 192000.0, 3.2, 4);
            var right = station.Format.Stereo ? station.Tones.Right : station.Tones.Left;
            var (left, second) = (listener.Tone(station.Sid, 0), listener.Tone(station.Sid, 1));
            Assert.Equal(station.Tones.Left, left.Hz, 5.0);
            Assert.Equal(right, second.Hz, 5.0);
            Assert.InRange(left.Level, 0.15, 0.22); // 6000 of 32768
        }
        Assert.Equal("Now: a song – by somebody", listener.Stations[0x1001].Text);
        Assert.Equal("image/png", listener.Stations[0x1001].Slide?.ContentType);
        Assert.Equal(Picture, listener.Stations[0x1001].Slide?.Bytes);
        Assert.Null(listener.Stations[0x1002].Text);
        Assert.Null(listener.Stations[0x1002].Slide);
    }

    [Fact]
    public void The_first_sound_comes_within_a_second()
    {
        var air = new DabAir(Transmitter());
        air.Take(70_000); // somewhere in a frame
        using var listener = new DabListener();
        listener.Process(air.Seconds(1));
        Assert.Equal(5, listener.Stations.Count);
        Assert.All(listener.Stations.Values, s => Assert.InRange(s.Units.Good, 1, 100));
    }

    [Fact]
    public void Lost_samples_cost_little_and_the_rest_keeps_its_place()
    {
        var air = new DabAir(Transmitter()) { SnrDb = 15 };
        using var listener = new DabListener();
        listener.Process(air.Seconds(2));
        for (var round = 0; round < 4; round++)
        {
            air.Take(10_000 + 137 * round); // 5 ms that never came
            listener.Process(air.Seconds(2));
        }
        // A frame or two each time, not a new start of everything (which takes half a second of sound).
        Assert.InRange(listener.Damaged, 0, 0.10);
        foreach (var station in Stations()) Assert.InRange(listener.Sound[station.Sid].Count / 192000.0, 9.2, 10.1);
    }

    [Fact]
    public void Another_channel_takes_over_after_a_new_tune()
    {
        using var listener = new DabListener();
        listener.Process(new DabAir(Transmitter()).Seconds(2));
        listener.Process(new DabAir(new DabTransmitter(0x8222, "Other", new DabTestStation { Sid = 0x2001, Label = "Zeta" })) { OffsetHz = -2000 }.Seconds(2));
        Assert.Equal(0x8222, listener.Receiver.Multiplex.Id);
        Assert.Equal("Other", listener.Receiver.Multiplex.Label);
        Assert.Equal(["Zeta"], listener.Receiver.Multiplex.Services.Values.Select(s => s.Label));
        Assert.InRange(listener.Stations[0x2001].Units.Good, 20, 100);
    }

    [Fact]
    public void A_station_that_changes_its_format_and_place_plays_on()
    {
        DabListener.NeedsSound();
        var transmitter = Transmitter();
        var air = new DabAir(transmitter) { SnrDb = 20 };
        using var listener = new DabListener();
        listener.Process(air.Seconds(3));
        Assert.Equal(440, listener.Tone(0x1001, 0).Hz, 5.0);
        // At night: the others get smaller or go, this one gets another rate, size and format.
        transmitter.Change(
            new DabTestStation { Sid = 0x1002, Label = "Beta", Bitrate = 48, Format = new(48000, true, false, false) },
            new DabTestStation { Sid = 0x1001, Label = "Alpha FM", Bitrate = 96, Level = 2, Format = new(32000, true, true, false), Tones = (800, 900), Text = "Good night" });
        listener.Process(air.Seconds(4));
        Assert.Equal(800, listener.Tone(0x1001, 0).Hz, 5.0);
        Assert.Equal(900, listener.Tone(0x1001, 1).Hz, 5.0);
        Assert.Equal("Good night", listener.Stations[0x1001].Text);
        // Its time went on: 7 seconds, at most one missing.
        Assert.InRange(listener.Sound[0x1001].Count / 192000.0, 5.8, 7);
    }

    [Fact]
    public void The_cif_count_goes_around()
    {
        var transmitter = Transmitter();
        transmitter.SkipTo(4980);
        using var listener = new DabListener();
        listener.Process(new DabAir(transmitter).Seconds(3));
        Assert.Equal(0, listener.Damaged);
    }

    [Theory]
    [InlineData(40)]
    [InlineData(500)]
    public void A_station_can_start_with_what_came_before(int history)
    {
        var air = new DabAir(Transmitter());
        var (always, later) = (new DabReceiver(), new DabReceiver(history));
        var (all, kept) = (new List<byte[]>(), new List<byte[]>());
        always.Listen(0x1001, (_, _, data) => all.Add(data.ToArray()));
        var iq = air.Seconds(2);
        always.Process(iq);
        later.Process(iq);
        var expected = Math.Min(history, (int)(later.History.TotalMilliseconds / DabMode.CifMilliseconds));
        Assert.True(expected >= 40);
        later.Listen(0x1001, (_, _, data) => kept.Add(data.ToArray()), fromHistory: true);
        iq = air.Seconds(0.5);
        always.Process(iq);
        later.Process(iq);
        // The pieces from before, and then those of the half second, without one missing or double.
        Assert.InRange(kept.Count, expected + 15, expected + 25);
        Assert.Equal(all.TakeLast(kept.Count), kept);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4095)]
    [InlineData(131_072)]
    [InlineData(1_000_001)]
    public void The_size_of_the_pieces_does_not_matter(int bytes)
    {
        var iq = new DabAir(Transmitter()) { SnrDb = 20 }.Seconds(0.5);
        var receiver = new DabReceiver();
        for (var at = 0; at < iq.Length; at += bytes) receiver.Process(iq.AsSpan(at, Math.Min(bytes, iq.Length - at)));
        Assert.Equal(5, receiver.Multiplex.Services.Count);
        Assert.Equal(receiver.Fibs.Total, receiver.Fibs.Right);
    }
}
