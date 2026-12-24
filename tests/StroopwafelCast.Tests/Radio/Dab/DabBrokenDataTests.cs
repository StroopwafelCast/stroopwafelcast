using StroopwafelCast.Core.Radio.Dab;

namespace StroopwafelCast.Tests.Radio.Dab;

/// <summary>Whatever comes in, nothing crashes or hangs, and sound keeps its time.</summary>
public sealed class DabBrokenDataTests
{
    [Fact]
    public void Samples_without_a_signal_give_nothing()
    {
        var random = new Random(1);
        var noise = new byte[DabMode.SampleRate * 2];
        random.NextBytes(noise);
        using var listener = new DabListener();
        listener.Process(noise);
        listener.Process(new byte[DabMode.SampleRate]);
        listener.Process(Enumerable.Repeat((byte)127, DabMode.SampleRate).ToArray());
        listener.Process(Enumerable.Repeat((byte)255, DabMode.SampleRate).ToArray());
        // Bursts with silence between them, as long as a null symbol.
        listener.Process(Enumerable.Range(0, DabMode.SampleRate * 2).Select(n => (byte)(n / 2 % 20_000 < DabMode.Null ? 127 : random.Next(256))).ToArray());
        Assert.Empty(listener.Stations);
        Assert.Equal(0, listener.Receiver.Multiplex.Id);
        Assert.Equal(0, listener.Receiver.Fibs.Right);
    }

    [Fact]
    public void A_signal_comes_back_after_nonsense()
    {
        var random = new Random(2);
        var air = new DabAir(DabReceiverTests.Transmitter()) { SnrDb = 18 };
        using var listener = new DabListener();
        for (var round = 0; round < 5; round++)
        {
            var iq = air.Seconds(0.4 + 0.1 * round);
            // Cut off anywhere, also in the middle of a sample.
            listener.Process(iq.AsSpan(0, iq.Length - random.Next(100_000)));
            var nonsense = new byte[random.Next(300_000)];
            random.NextBytes(nonsense);
            listener.Process(nonsense);
        }
        listener.Process(air.Seconds(1.5));
        var bad = listener.Stations.Values.Sum(s => s.Units.Bad);
        listener.Process(air.Seconds(1));
        Assert.Equal(5, listener.Stations.Count);
        Assert.Equal(bad, listener.Stations.Values.Sum(s => s.Units.Bad));
    }

    public static TheoryData<int, bool, bool, bool> Formats()
    {
        var data = new TheoryData<int, bool, bool, bool>();
        foreach (var rate in new[] { 32000, 48000 })
            foreach (var sbr in new[] { false, true })
            {
                data.Add(rate, sbr, true, false);
                data.Add(rate, sbr, false, false);
                if (sbr) data.Add(rate, sbr, false, true);
            }
        return data;
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void Any_sound_data_with_right_checksums_can_be_decoded(int rate, bool sbr, bool stereo, bool parametric)
    {
        Assert.SkipUnless(DabSound.Problem is null, "libfaad2 isn't here");
        var format = new DabSoundFormat(rate, sbr, stereo, parametric);
        long bytes = 0;
        using var station = new DabStation(pcm => bytes += pcm.Length);
        const int count = 40;
        for (var n = 0; n < count; n++)
            foreach (var part in DabSuperFrameTests.Make(format, 64, n).Frame.Chunk(192)) station.Add(true, part);
        Assert.Equal(count * format.Units, station.Units.Good);
        // Whatever the decoder made of it: as much sound as time.
        Assert.InRange(bytes, (count - 1) * 23040, count * 23040);
    }

    [Fact]
    public void Real_sound_data_with_wrong_bits_can_be_decoded()
    {
        Assert.SkipUnless(DabSound.Problem is null, "libfaad2 isn't here");
        var random = new Random(5);
        var tone = new AacTone(new(48000, false, true, false), (440, 880));
        using var sound = new DabSound();
        var pcm = new List<byte>();
        for (var n = 0; n < 2000; n++)
        {
            var unit = new byte[200];
            tone.Next(unit);
            for (var wrong = random.Next(4); wrong > 0; wrong--) unit[random.Next(200)] ^= (byte)(1 << random.Next(8));
            sound.Decode(new(48000, false, true, false), unit.AsSpan(0, random.Next(20) == 0 ? random.Next(200) : 200), pcm);
            Assert.Equal((n + 1) * 960 * 4, pcm.Count);
        }
    }

    [Fact]
    public void Any_pieces_of_any_size_can_come_in()
    {
        var random = new Random(6);
        using var station = new DabStation(_ => { });
        for (var n = 0; n < 5000; n++)
        {
            var data = new byte[random.Next(20) switch { 0 => 0, 1 => random.Next(1200), _ => 24 * random.Next(1, 48) }];
            random.NextBytes(data);
            if (data.Length > 4 && random.Next(2) == 0) (data[0], data[1]) = (0xFF, (byte)(0xF4 | random.Next(2) << 3));
            station.Add(random.Next(2) == 0, data);
        }
    }
}
