using StroopwafelCast.Core.Radio.Dab;

namespace StroopwafelCast.Tests.Radio.Dab;

/// <summary>From a station's 24 ms pieces to its access units, with hand-made super frames; and classic DAB's frames.</summary>
public sealed class DabSuperFrameTests
{
    private static readonly DabSoundFormat Format = new(48000, true, true, false); // three units

    /// <summary>A super frame of random units, and those units.</summary>
    internal static (byte[] Frame, List<byte[]> Units) Make(DabSoundFormat format, int bitrate, int seed)
    {
        var random = new Random(seed);
        var words = bitrate / 8;
        var (frame, end) = (new byte[words * ReedSolomon.Length], words * ReedSolomon.Data);
        frame[2] = (byte)((format.Rate == 48000 ? 0x40 : 0) | (format.Sbr ? 0x20 : 0) | (format.Stereo ? 0x10 : 0) | (format.ParametricStereo ? 8 : 0));
        var first = format.Units switch { 2 => 5, 3 => 6, 4 => 8, _ => 11 };
        // Units of different sizes, their starts as 12-bit numbers from the fourth byte on.
        var starts = Enumerable.Range(0, format.Units + 1).Select(u => first + (end - first) * u / format.Units + (u > 0 && u < format.Units ? random.Next(-5, 6) : 0)).ToArray();
        for (var u = 1; u < format.Units; u++)
            for (var b = 0; b < 12; b++)
                if ((starts[u] >> (11 - b) & 1) != 0) frame[3 + (12 * (u - 1) + b) / 8] |= (byte)(0x80 >> (12 * (u - 1) + b) % 8);
        var units = new List<byte[]>();
        for (var u = 0; u < format.Units; u++)
        {
            var unit = frame.AsSpan(starts[u]..starts[u + 1]);
            random.NextBytes(unit);
            Crc16.Ccitt.Append(unit);
            units.Add(unit[..^2].ToArray());
        }
        var fire = Crc16.Fire.Of(frame.AsSpan(2, 9));
        (frame[0], frame[1]) = ((byte)(fire >> 8), (byte)fire);
        Protect(frame);
        return (frame, units);
    }

    internal static void Protect(byte[] frame)
    {
        var words = frame.Length / ReedSolomon.Length;
        for (var w = 0; w < words; w++)
        {
            var word = Enumerable.Range(0, ReedSolomon.Length).Select(k => frame[k * words + w]).ToArray();
            ReedSolomon.Encode(word);
            for (var k = 0; k < word.Length; k++) frame[k * words + w] = word[k];
        }
    }

    private sealed class Reader
    {
        public DabSuperFrame Frames { get; }
        public List<byte[]> Units { get; } = [];
        public Reader() => Frames = new DabSuperFrame((_, unit) => Units.Add(unit.ToArray()));

        public void Add(byte[] super)
        {
            foreach (var part in super.Chunk(super.Length / 5)) Frames.Add(part);
        }
    }

    public static TheoryData<int, bool, int> Formats() => new() { { 32000, true, 2 }, { 48000, true, 3 }, { 32000, false, 4 }, { 48000, false, 6 } };

    [Theory]
    [MemberData(nameof(Formats))]
    public void The_units_come_out_as_they_went_in(int rate, bool sbr, int count)
    {
        var format = new DabSoundFormat(rate, sbr, true, false);
        Assert.Equal((count, 120 * rate / 1000), (format.Units, format.Units * format.Samples));
        var reader = new Reader();
        var expected = new List<byte[]>();
        for (var n = 0; n < 4; n++)
        {
            var (frame, units) = Make(format, 72, n);
            reader.Add(frame);
            expected.AddRange(units);
        }
        Assert.Equal(expected, reader.Units);
        Assert.Equal(format, reader.Frames.Format);
        Assert.Equal((4L * count, 0L, 0L, 0L), (reader.Frames.UnitsGood, reader.Frames.UnitsBad, reader.Frames.Corrected, reader.Frames.Uncorrectable));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void The_start_is_found_at_any_piece(int skip)
    {
        var reader = new Reader();
        foreach (var part in Make(Format, 64, 1).Frame.Chunk(192).Skip(skip)) reader.Frames.Add(part);
        Assert.Empty(reader.Units);
        var (frame, units) = Make(Format, 64, 2);
        reader.Add(frame);
        Assert.Equal(units, reader.Units);
    }

    [Fact]
    public void A_run_of_wrong_bytes_is_corrected()
    {
        var (frame, units) = Make(Format, 64, 3);
        // Eight words lie across the frame: 40 bytes in a row are five in each.
        for (var i = 200; i < 240; i++) frame[i] ^= 0xA5;
        var reader = new Reader();
        reader.Add(frame);
        Assert.Equal(units, reader.Units);
        Assert.Equal((40L, 0L), (reader.Frames.Corrected, reader.Frames.Uncorrectable));
    }

    [Fact]
    public void One_damaged_unit_leaves_the_others()
    {
        var reader = new Reader();
        reader.Add(Make(Format, 64, 4).Frame);
        var (frame, units) = Make(Format, 64, 5);
        for (var i = 400; i < 480; i++) frame[i] ^= 0x5A; // ten in each word, in the middle unit
        reader.Add(frame);
        Assert.Equal([units[0], [], units[2]], reader.Units[3..]);
        Assert.Equal((5L, 1L), (reader.Frames.UnitsGood, reader.Frames.UnitsBad));
    }

    [Fact]
    public void A_lost_super_frame_still_takes_its_time()
    {
        var reader = new Reader();
        reader.Add(Make(Format, 64, 6).Frame);
        reader.Add(new byte[960]);
        var (frame, units) = Make(Format, 64, 7);
        reader.Add(frame);
        Assert.Equal([[], [], [], .. units], reader.Units[3..]);
        Assert.True(reader.Frames.Synced);
    }

    [Fact]
    public void After_a_while_without_any_the_start_is_looked_for_again()
    {
        var reader = new Reader();
        reader.Add(Make(Format, 64, 8).Frame);
        for (var n = 0; n < 52; n++) reader.Frames.Add(new byte[192]); // not whole super frames
        Assert.False(reader.Frames.Synced);
        reader.Units.Clear();
        var (frame, units) = Make(Format, 64, 9);
        reader.Add(frame);
        Assert.Equal(units, reader.Units);
    }

    [Fact]
    public void Another_size_starts_again()
    {
        var reader = new Reader();
        reader.Add(Make(Format, 64, 10).Frame);
        reader.Units.Clear();
        var (frame, units) = Make(new DabSoundFormat(32000, true, true, false), 96, 11);
        reader.Add(frame);
        Assert.Equal(units, reader.Units);
        Assert.Equal(32000, reader.Frames.Format!.Rate);
    }

    [Fact]
    public void Silence_on_the_air_is_no_super_frame()
    {
        // All zeros are a right Reed-Solomon word, and a right fire code.
        var reader = new Reader();
        for (var n = 0; n < 20; n++) reader.Frames.Add(new byte[192]);
        Assert.False(reader.Frames.Synced);
        Assert.Empty(reader.Units);
    }

    [Fact]
    public void Units_that_overlap_are_refused()
    {
        var (frame, _) = Make(Format, 64, 12);
        (frame[3], frame[4], frame[5]) = (0x20, 0x01, 0x00); // the second at 512, the third at 256
        var fire = Crc16.Fire.Of(frame.AsSpan(2, 9));
        (frame[0], frame[1]) = ((byte)(fire >> 8), (byte)fire);
        Protect(frame);
        var reader = new Reader();
        reader.Add(frame);
        Assert.Empty(reader.Units);
    }

    // ---- Classic DAB --------------------------------------------------------------------------------------------------

    /// <summary>An MP2 frame's header: 48 kHz at 128 kbit/s stereo, or 24 kHz at 64 kbit/s.</summary>
    private static byte[] Mp2(bool half, byte fill)
    {
        var frame = new byte[half ? 192 : 384];
        Array.Fill(frame, fill);
        byte[] header = half ? [0xFF, 0xF4, 0x84, 0x00] : [0xFF, 0xFC, 0x84, 0x00];
        header.CopyTo(frame, 0);
        return frame;
    }

    [Fact]
    public void Classic_dab_passes_through_with_its_text()
    {
        var got = new List<byte[]>();
        using var station = new DabStation(got.Add);
        // "Hi" as one piece, in the frame's last bytes: backwards, then four checksum bytes, then what kind it is.
        byte[] piece = [0x61, 0xF0, (byte)'H', (byte)'i', 0, 0];
        Crc16.Ccitt.Append(piece);
        var frame = Mp2(half: false, 0x33);
        byte[] list = [1 << 5 | 2, 0, .. piece];
        list.Reverse().ToArray().CopyTo(frame, frame.Length - 6 - list.Length);
        (frame[^2], frame[^1]) = (0x20, 0x02);
        station.Add(false, frame);
        station.Add(false, new byte[384]); // damaged: no header
        station.Add(false, Mp2(half: false, 0x44));
        Assert.Equal([frame, Mp2(half: false, 0x44)], got);
        Assert.Equal((false, (2L, 1L), "Hi"), (station.Plus!.Value, station.Units, station.Text));
    }

    [Fact]
    public void Classic_dab_at_half_the_rate_has_a_header_every_other_piece()
    {
        var got = new List<byte[]>();
        using var station = new DabStation(got.Add);
        var second = Enumerable.Repeat((byte)0x55, 192).ToArray();
        station.Add(false, second); // the second half of one whose start we missed
        station.Add(false, Mp2(half: true, 0x33));
        station.Add(false, second);
        station.Add(false, Mp2(half: true, 0x34));
        station.Add(false, second);
        station.Add(false, second); // a start that was damaged
        Assert.Equal((4L, 2L), station.Units);
        Assert.Equal([Mp2(half: true, 0x33), second, Mp2(half: true, 0x34), second], got);
    }
}
