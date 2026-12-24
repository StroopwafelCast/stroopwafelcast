using StroopwafelCast.Core.Radio.Dab;

namespace StroopwafelCast.Tests.Radio.Dab;

/// <summary>The layers under the sound: checksums, protection, the Viterbi decoder, Reed-Solomon. Each alone.</summary>
public sealed class DabCodingTests
{
    private static byte[] Random(int bytes, int seed)
    {
        var data = new byte[bytes];
        new Random(seed).NextBytes(data);
        return data;
    }

    [Fact]
    public void The_checksum_is_the_standard_one()
    {
        // The check value of CRC-16/GENIBUS, which is this one.
        Assert.Equal(0xD64E, Crc16.Ccitt.Of("123456789"u8));
        byte[] block = [1, 2, 3, 0, 0];
        Crc16.Ccitt.Append(block);
        Assert.True(Crc16.Ccitt.Matches(block));
        block[1] ^= 0x10;
        Assert.False(Crc16.Ccitt.Matches(block));
    }

    [Fact]
    public void The_fire_code_is_the_remainder_of_its_polynomial()
    {
        // One bit, 16 places up, leaves the polynomial itself (x^16 + 0x782F).
        Assert.Equal(0x782F, Crc16.Fire.Of([0, 0, 1]));
        Assert.Equal(0, Crc16.Fire.Of(new byte[9]));
    }

    [Fact]
    public void Energy_dispersal_starts_as_the_standard_says_and_undoes_itself()
    {
        var data = new byte[288];
        EnergyDispersal.Apply(data);
        Assert.Equal([0x07, 0xBE], data[..2]); // 0000 0111 1011 1110
        EnergyDispersal.Apply(data);
        Assert.All(data, b => Assert.Equal(0, b));
    }

    public static TheoryData<bool, int, int> EqualProfiles()
    {
        var data = new TheoryData<bool, int, int>();
        for (var level = 1; level <= 4; level++)
        {
            foreach (var n in new[] { 1, 2, 8, 24 }) data.Add(false, level, n);
            foreach (var n in new[] { 1, 3, 6 }) data.Add(true, level, n);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(EqualProfiles))]
    public void Equal_protection_fills_its_capacity_units(bool b, int level, int n)
    {
        int[] steps = b ? [27, 21, 18, 15] : [12, 8, 6, 4];
        var units = n * steps[level - 1];
        var protection = Protection.Equal(b, level, units)!;
        Assert.Equal(units * DabMode.UnitBits, protection.Positions.Length);
        Assert.Equal(n * (b ? 32 : 8) * DabMode.CifMilliseconds, protection.DataBits);
    }

    [Theory]
    [InlineData(false, 3, 5)] // not whole steps
    [InlineData(true, 1, 26)]
    [InlineData(false, 0, 12)]
    [InlineData(false, 5, 12)]
    [InlineData(false, 3, 0)]
    [InlineData(false, 4, 864)] // more than the 384 kbit/s there can be
    public void Sizes_that_do_not_exist_give_no_protection(bool b, int level, int units) => Assert.Null(Protection.Equal(b, level, units));

    [Fact]
    public void Unequal_protection_fits_the_sizes_of_the_standard()
    {
        // Table 8 of EN 300 401: capacity units and kbit/s of a few, the last included. Some leave up to 8 bits unused.
        foreach (var (index, units, bitrate) in new[] { (0, 16, 32), (4, 35, 32), (14, 32, 64), (23, 84, 80), (36, 116, 128), (52, 232, 224), (63, 416, 384) })
        {
            var protection = Protection.ForUnequal(index)!;
            Assert.InRange(units * DabMode.UnitBits - protection.Positions.Length, 0, 8);
            Assert.Equal(bitrate * DabMode.CifMilliseconds, protection.DataBits);
        }
        Assert.Null(Protection.ForUnequal(64));
        Assert.Null(Protection.ForUnequal(-1));
    }

    [Fact]
    public void Every_unequal_protection_is_a_whole_number_of_24_ms()
    {
        for (var index = 0; index < 64; index++) Assert.Equal(0, Protection.ForUnequal(index)!.DataBits % (8 * DabMode.CifMilliseconds));
    }

    /// <summary>Data through the code, as sure bits, with some turned around or left out, and back.</summary>
    private static byte[] ThroughCode(byte[] data, Protection protection, Func<int, sbyte, sbyte> channel)
    {
        var sent = ConvolutionalCode.Encode(data, protection);
        var code = new sbyte[4 * (protection.DataBits + 6)];
        for (var i = 0; i < sent.Length; i++) code[protection.Positions[i]] = channel(i, (sbyte)(sent[i] == 0 ? 60 : -60));
        var back = new byte[protection.DataBits / 8];
        new Viterbi().Decode(code, protection.DataBits, back);
        return back;
    }

    [Theory]
    [MemberData(nameof(EqualProfiles))]
    public void Clean_bits_come_back_at_every_protection(bool b, int level, int n)
    {
        int[] steps = b ? [27, 21, 18, 15] : [12, 8, 6, 4];
        var protection = Protection.Equal(b, level, n * steps[level - 1])!;
        var data = Random(protection.DataBits / 8, 5);
        Assert.Equal(data, ThroughCode(data, protection, (_, bit) => bit));
    }

    [Fact]
    public void Wrong_and_missing_bits_are_corrected()
    {
        var protection = Protection.Equal(false, 3, 48)!; // 64 kbit/s, half of the bits are for correcting
        var data = Random(protection.DataBits / 8, 6);
        // One in fifteen is wrong, but less sure; another one in ten is missing.
        var random = new Random(7);
        Assert.Equal(data, ThroughCode(data, protection, (_, bit) => random.Next(150) switch { < 10 => (sbyte)(-bit / 4), < 25 => 0, _ => bit }));
        // Two wrong ones beside each other, every 60 bits.
        Assert.Equal(data, ThroughCode(data, protection, (i, bit) => i % 60 < 2 ? (sbyte)-bit : bit));
    }

    [Fact]
    public void The_longest_and_loudest_code_does_not_overflow()
    {
        var protection = Protection.Equal(false, 1, 576)!; // 384 kbit/s
        var data = Random(protection.DataBits / 8, 8);
        Assert.Equal(data, ThroughCode(data, protection, (_, bit) => bit > 0 ? sbyte.MaxValue : (sbyte)-127));
        var random = new Random(9);
        _ = ThroughCode(data, protection, (_, _) => (sbyte)random.Next(-128, 128)); // noise at full strength only has to end
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public void Reed_solomon_corrects_up_to_five_bytes(int errors)
    {
        var random = new Random(errors);
        for (var round = 0; round < 200; round++)
        {
            var word = Random(ReedSolomon.Length, 100 + round);
            ReedSolomon.Encode(word);
            var received = word.ToArray();
            foreach (var place in Enumerable.Range(0, ReedSolomon.Length).OrderBy(_ => random.Next()).Take(errors)) received[place] ^= (byte)random.Next(1, 256);
            Assert.Equal(errors, ReedSolomon.Decode(received));
            Assert.Equal(word, received);
        }
    }

    [Fact]
    public void Reed_solomon_leaves_a_word_with_too_many_errors_alone()
    {
        var random = new Random(4);
        var refused = 0;
        for (var round = 0; round < 500; round++)
        {
            var word = Random(ReedSolomon.Length, 1000 + round);
            ReedSolomon.Encode(word);
            foreach (var place in Enumerable.Range(0, ReedSolomon.Length).OrderBy(_ => random.Next()).Take(8)) word[place] ^= (byte)random.Next(1, 256);
            var received = word.ToArray();
            if (ReedSolomon.Decode(received) >= 0) continue;
            refused++;
            Assert.Equal(word, received);
        }
        // A few look like another word with five errors; that's how the code is.
        Assert.InRange(refused, 495, 500);
    }

    [Fact]
    public void The_carriers_are_in_the_order_of_the_standard()
    {
        // The first of table 45 of EN 300 401 (mode I): -513, -14, 329.
        Assert.Equal([-513 + 2048, -14 + 2048, 329], DabMode.Bins[..3]);
        Assert.Equal(DabMode.Carriers, DabMode.Bins.Distinct().Count());
        Assert.DoesNotContain(0, DabMode.Bins);
        Assert.All(DabMode.Bins, bin => Assert.True(DabMode.Reference[bin] >= 0));
        Assert.Equal(DabMode.Carriers, DabMode.Reference.Count(p => p >= 0));
    }

    [Fact]
    public void Texts_come_in_three_character_sets()
    {
        Assert.Equal("Été à la cafétéria €", DabText.Decode(DabText.ToLatin("Été à la cafétéria €"), 0));
        Assert.Equal("Ñandú", DabText.Decode([0x8A, (byte)'a', (byte)'n', (byte)'d', 0x88], 0));
        Assert.Equal("Żółć", DabText.Decode("Żółć"u8, 15));
        Assert.Equal("Ωmega", DabText.Decode([0x03, 0xA9, 0, (byte)'m', 0, (byte)'e', 0, (byte)'g', 0, (byte)'a'], 6));
        // Padding and control characters go, a new line is a space.
        Assert.Equal("Two lines", DabText.Decode([.. "Two"u8, 0x0A, .. "lines"u8, 0, 0x1F, .. "   "u8], 0));
    }
}
