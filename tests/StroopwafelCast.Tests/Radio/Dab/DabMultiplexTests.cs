using StroopwafelCast.Core.Radio.Dab;

namespace StroopwafelCast.Tests.Radio.Dab;

/// <summary>The station list from hand-made FIBs, so not from our own transmitter's idea of them.</summary>
public sealed class DabMultiplexTests
{
    // The ensemble 8123 with the CIF count 2 * 250 + 7.
    private static readonly byte[] Ensemble = [0x05, 0x00, 0x81, 0x23, 0x02, 0x07];

    // Subchannel 3 from unit 96, 48 units, EEP 3-A (64 kbit/s); and service 1234 with DAB+ in it.
    private static readonly byte[] Place = [0x05, 0x01, 0x0C, 0x60, 0x88, 0x30];
    private static readonly byte[] Service = [0x06, 0x02, 0x12, 0x34, 0x01, 0x3F, 0x0E];

    private static byte[] Label(int extension, int id, string text, int charset = 0) =>
        [0x35, (byte)(charset << 4 | extension), (byte)(id >> 8), (byte)id, .. System.Text.Encoding.UTF8.GetBytes(text.PadRight(16)), 0xFF, 0x00];

    /// <summary>A frame's twelve FIBs, each with its checksum; the ones not given are empty.</summary>
    private static byte[] Frame(params byte[][][] fibs)
    {
        var frame = new byte[12 * 32];
        for (var n = 0; n < 12; n++)
        {
            var fib = frame.AsSpan(n * 32, 32);
            fib[..30].Fill(0xFF);
            var at = 0;
            foreach (var fig in n < fibs.Length ? fibs[n] : [])
            {
                fig.CopyTo(fib[at..]);
                at += fig.Length;
            }
            Assert.InRange(at, 0, 30);
            Crc16.Ccitt.Append(fib);
        }
        return frame;
    }

    private static DabMultiplex After(int times, params byte[][][] fibs)
    {
        var multiplex = new DabMultiplex();
        for (var n = 0; n < times; n++) multiplex.Read(Frame(fibs));
        return multiplex;
    }

    private static readonly byte[][][] Usual = [[Ensemble, Place, Service], [Label(1, 0x1234, "Alpha")], [Label(0, 0x8123, "Test")]];

    [Fact]
    public void A_station_has_its_place_name_and_kind()
    {
        var multiplex = After(3, Usual);
        Assert.Equal((0x8123, "Test", 507), (multiplex.Id, multiplex.Label, multiplex.CifCount));
        var service = Assert.Single(multiplex.Services).Value;
        Assert.Equal((0x1234u, "Alpha", new DabAudioComponent(3, true), 12), (service.Id, service.Label, service.Audio, service.SlideshowType));
        var place = multiplex.Subchannels[3];
        Assert.Equal((96, 48, 64, 192), (place.Start, place.Units, place.Bitrate, place.FrameBytes));
    }

    [Fact]
    public void Something_that_came_once_does_not_count_yet()
    {
        var multiplex = After(1, Usual);
        Assert.Equal(0, multiplex.Id);
        Assert.Empty(multiplex.Services);
        Assert.Empty(multiplex.Subchannels);
    }

    [Fact]
    public void A_broken_block_is_left_out()
    {
        var multiplex = new DabMultiplex();
        var frame = Frame(Usual);
        frame[5] ^= 1;
        for (var n = 0; n < 3; n++) Assert.Equal(11, multiplex.Read(frame));
        Assert.Equal(0, multiplex.Id);
        Assert.Null(multiplex.CifCount);
    }

    [Theory]
    [InlineData(0, 507)]
    [InlineData(3, 506)] // the FIBs of the second CIF
    [InlineData(11, 504)]
    public void The_count_is_the_first_cifs(int fib, int count)
    {
        var fibs = Enumerable.Repeat(Array.Empty<byte[]>(), 12).ToArray();
        fibs[fib] = [Ensemble];
        Assert.Equal(count, After(1, fibs).CifCount);
    }

    [Fact]
    public void Classic_dab_has_the_short_form()
    {
        // Subchannel 5 from unit 200, table index 35: 128 kbit/s in 96 units. MP2 (type 0).
        var multiplex = After(3, [[Ensemble, [0x04, 0x01, 0x14, 0xC8, 0x23], [0x06, 0x02, 0x43, 0x21, 0x01, 0x00, 0x16]]]);
        var place = multiplex.Subchannels[5];
        Assert.Equal((200, 96, 128), (place.Start, place.Units, place.Bitrate));
        Assert.Equal(new DabAudioComponent(5, false), multiplex.Services[0x4321].Audio);
    }

    [Fact]
    public void The_first_of_two_sounds_is_the_primary_one()
    {
        // Two components: the second is the primary.
        byte[] service = [0x08, 0x02, 0x12, 0x34, 0x02, 0x3F, 0x10, 0x3F, 0x0E];
        Assert.Equal(3, After(3, [[Ensemble, Place, service]]).Services[0x1234].Audio!.Subchannel);
    }

    [Fact]
    public void A_data_service_has_no_sound()
    {
        // A 32-bit id (P/D set), a packet component.
        byte[] data = [0x08, 0x22, 0xE0, 0x12, 0x34, 0x56, 0x01, 0xC0, 0x06];
        byte[] label = [0x37, 0x05, 0xE0, 0x12, 0x34, 0x56, .. "Traffic info    "u8, 0xFF, 0x00];
        var multiplex = After(3, [[Ensemble, Place, data], [label]]);
        var service = multiplex.Services[0xE0123456];
        Assert.Equal(("Traffic info", null), (service.Label, service.Audio));
    }

    [Fact]
    public void The_next_configuration_and_other_ensembles_do_not_count()
    {
        byte[] nextPlace = [.. Place], otherService = [.. Service];
        nextPlace[1] |= 0x80; // C/N
        nextPlace[2] = 0x10;
        otherService[1] |= 0x40; // OE
        otherService[2] = 0x55;
        var multiplex = After(4, [[Ensemble, Place, Service], [nextPlace, otherService]]);
        Assert.Equal([3], multiplex.Subchannels.Keys);
        Assert.Equal([0x1234u], multiplex.Services.Keys);
    }

    [Fact]
    public void Places_that_cannot_be_are_refused()
    {
        // From unit 840 with 48 units: past the end. And a protection option that doesn't exist.
        var multiplex = After(3, [[Ensemble, [0x05, 0x01, 0x0F, 0x48, 0x88, 0x30], [0x05, 0x01, 0x10, 0x00, 0xA8, 0x30]]]);
        Assert.Empty(multiplex.Subchannels);
    }

    [Fact]
    public void The_slideshow_can_have_another_type()
    {
        // FIG 0/13: user application 2 with X-PAD type 14.
        byte[] application = [0x08, 0x0D, 0x12, 0x34, 0x01, 0x00, 0x42, 0x0E, 0x3C];
        Assert.Equal(14, After(4, [[Ensemble, Place, Service], [application]]).Services[0x1234].SlideshowType);
    }

    [Theory]
    [InlineData(15, "Żółty kanał")]
    [InlineData(0, "Plain")]
    public void Names_have_a_character_set(int charset, string name)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(name);
        byte[] label = [0x35, (byte)(charset << 4 | 1), 0x12, 0x34, .. bytes, .. new byte[16 - bytes.Length], 0xFF, 0x00];
        Assert.Equal(name, After(4, [[Ensemble, Place, Service], [label]]).Services[0x1234].Label);
    }

    [Fact]
    public void A_station_that_is_gone_disappears_and_bad_reception_removes_none()
    {
        var multiplex = After(3, Usual);
        var version = multiplex.Version;
        for (var n = 0; n < 500; n++) multiplex.Read(new byte[12 * 32].Select(_ => (byte)0x55).ToArray());
        Assert.Single(multiplex.Services);
        Assert.Equal(version, multiplex.Version);
        for (var n = 0; n < 50; n++) multiplex.Read(Frame([Ensemble, Place]));
        Assert.Single(multiplex.Services);
        for (var n = 0; n < 70; n++) multiplex.Read(Frame([Ensemble, Place]));
        Assert.Empty(multiplex.Services);
        Assert.True(multiplex.Version > version);
    }

    [Fact]
    public void Any_content_with_a_right_checksum_can_be_read()
    {
        var random = new Random(3);
        var multiplex = new DabMultiplex();
        for (var round = 0; round < 20_000; round++)
        {
            var frame = new byte[12 * 32];
            random.NextBytes(frame);
            for (var n = 0; n < 12; n++)
            {
                // Mostly the kinds there are, with any length.
                if (random.Next(4) > 0) (frame[n * 32], frame[n * 32 + 1]) = ((byte)(random.Next(2) << 5 | random.Next(32)), (byte)random.Next(32));
                Crc16.Ccitt.Append(frame.AsSpan(n * 32, 32));
            }
            Assert.Equal(12, multiplex.Read(frame));
            Assert.All(multiplex.Subchannels.Values, s => Assert.InRange(s.Start + s.Units, 1, DabMode.Units));
        }
    }
}
