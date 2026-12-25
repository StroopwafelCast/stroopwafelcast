using StroopwafelCast.Core.Radio.Sdr;

namespace StroopwafelCast.Tests.Radio;

public sealed class SoapyMessageTests
{
    private static SoapyMessage.Reader Read(byte[] message) => new(message.AsSpan(0, SoapyMessage.HeaderLength), message.AsSpan(SoapyMessage.HeaderLength));

    /// <summary>Byte for byte as SoapyRemote's own client packs it: a call, and 2.048 MHz as 2^21 × 0.9765625.</summary>
    [Fact]
    public void Has_the_bytes_of_the_protocol()
    {
        var message = new SoapyMessage(SoapyCall.SetSampleRate).Char(1).Int(0).Double(2_048_000).ToArray();
        Assert.Equal(
            "53525043" + "00000400" + "0000002C" // SRPC, the version, 44 bytes
            + "0F" + "02" + "00000384" // the call, 900
            + "00" + "01" + "02" + "00000000"
            + "04" + "02" + "00000015" + "03" + "001F400000000000"
            + "43505253", // CPRS
            Convert.ToHexString(message));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-1)]
    [InlineData(0.1)]
    [InlineData(-49.6)]
    [InlineData(227_360_000)]
    [InlineData(1e300)]
    [InlineData(1e-300)]
    public void A_number_comes_back_exactly(double value) => Assert.Equal(value, Read(new SoapyMessage().Double(value).ToArray()).Double());

    [Fact]
    public void Everything_comes_back()
    {
        var made = new Dictionary<string, string> { ["driver"] = "madeup", ["label"] = "Één radio" };
        var reader = Read(new SoapyMessage(SoapyCall.Find).Bool(true).Int(-5).Long(long.MinValue).String("").Dictionary(made).Dictionaries([made, new Dictionary<string, string>()])
            .Sizes(0, 7).Range(new(1, 2)).Ranges(new(3, 4), new(5, 6)).Char(200).ToArray());
        Assert.Equal(SoapyCall.Find, reader.Call());
        Assert.True(reader.Bool());
        Assert.Equal(-5, reader.Int());
        Assert.Equal(long.MinValue, reader.Long());
        Assert.Equal("", reader.String());
        Assert.Equal(made, reader.Dictionary());
        Assert.Equal([made, []], reader.Dictionaries());
        Assert.Equal([0, 7], reader.Sizes());
        Assert.Equal(new SoapyRange(1, 2), reader.Range());
        Assert.Equal([new SoapyRange(3, 4), new SoapyRange(5, 6)], reader.Ranges());
        Assert.Equal(200, reader.Char());
    }

    [Fact]
    public void An_older_server_has_no_steps_in_a_range()
    {
        var with = new SoapyMessage().Range(new(1, 2)).ToArray();
        byte[] without = [.. with[..^(15 + 4)], .. with[^4..]]; // one number less
        without[6] = 3; // version 0.3.0
        Assert.Equal(new SoapyRange(1, 2), Read(without).Range());
    }

    [Fact]
    public void An_error_of_the_server_is_an_exception() =>
        Assert.Equal("no device", Assert.Throws<SoapyException>(() => { Read(new SoapyMessage().Exception("no device").ToArray()); }).Message);

    [Fact]
    public void An_error_of_the_server_stays_on_one_line() =>
        Assert.Equal("lost  [INF] a made-up line   end", Assert.Throws<SoapyException>(() =>
        {
            Read(new SoapyMessage().Exception("lost\r\n[INF] a made-up line\u2028\u0085\u001bend").ToArray());
        }).Message);

    [Fact]
    public void Broken_messages_never_do_more_than_fail()
    {
        var good = new SoapyMessage().Dictionaries([new Dictionary<string, string> { ["driver"] = "madeup" }]).ToArray();
        var random = new Random(9);
        for (var n = 0; n < 20_000; n++)
        {
            var broken = (byte[])good.Clone();
            for (var k = random.Next(1, 4); k > 0; k--) broken[random.Next(SoapyMessage.HeaderLength, broken.Length - 4)] = (byte)random.Next(256);
            try
            {
                Read(broken).Dictionaries();
            }
            catch (Exception ex) when (ex is InvalidDataException or SoapyException)
            {
                // as it should
            }
        }
        foreach (var length in new[] { 0, 16, -1, int.MaxValue })
            Assert.Throws<InvalidDataException>(() =>
            {
                var header = good[..SoapyMessage.HeaderLength];
                System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(8), length);
                SoapyMessage.LengthAfter(header);
            });
        Assert.Throws<InvalidDataException>(() => SoapyMessage.LengthAfter("HTTP/1.1 400"u8));
    }
}
