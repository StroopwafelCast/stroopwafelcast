using System.Buffers;
using System.Text;
using StroopwafelCast.Core.Radio;

namespace StroopwafelCast.Tests.Radio;

/// <summary>A station as one AAC stream for music apps: the sound out of our TS segments, and ICY titles in between.</summary>
public sealed class LiveAacTests
{
    private static byte[] Packet(int pid, bool start, byte[] payload)
    {
        var p = new byte[188];
        p[0] = 0x47;
        p[1] = (byte)((start ? 0x40 : 0) | (pid >> 8));
        p[2] = (byte)pid;
        var stuffing = 184 - payload.Length;
        if (stuffing == 0)
        {
            p[3] = 0x10;
        }
        else
        {
            p[3] = 0x30; // an adaptation field to fill the packet
            p[4] = (byte)(stuffing - 1);
            if (stuffing > 1) p[5] = 0;
            for (var i = 6; i < 4 + stuffing; i++) p[i] = 0xFF;
        }
        payload.CopyTo(p, 4 + stuffing);
        return p;
    }

    private static byte[] Pes(byte streamId, byte[] data) =>
        [0, 0, 1, streamId, 0, 0, 0x80, 0x80, 5, 0x21, 0, 1, 0, 1, .. data];

    private static byte[] Bytes(int count, byte value) => Enumerable.Repeat(value, count).ToArray();

    [Fact]
    public void The_sound_is_the_first_audio_streams_PES_payloads()
    {
        byte[] pat = [0, 0, 0xB0, 0x0D, 0, 1, 0xC1, 0, 0, 0, 1, 0xF0, 0, 0x2A, 0xB1, 0x04, 0xB2];
        var first = Bytes(100, 0xA1);
        var rest = Bytes(184, 0xA2);
        var ts = new List<byte>();
        ts.AddRange(Packet(0, true, pat));
        ts.Add(0x00); // a stray byte: found the sync again
        ts.AddRange(Packet(0x100, true, Pes(0xC0, first)));
        ts.AddRange(Packet(0x101, true, Pes(0xC1, Bytes(50, 0xB1)))); // a second sound: left out
        ts.AddRange(Packet(0x100, false, rest));
        ts.AddRange(Packet(0x100, true, Pes(0xC0, [0xA3])));

        Assert.Equal([.. first, .. rest, 0xA3], AdtsFromTs.Extract(ts.ToArray()));
        Assert.Empty(AdtsFromTs.Extract(Packet(0, true, pat)));
    }

    [Fact]
    public void Titles_go_between_the_sound_when_they_change()
    {
        var icy = new IcyMetadata(10);
        var output = new ArrayBufferWriter<byte>();
        icy.Write(Bytes(25, 1), "It's on", output);
        var block = IcyMetadata.Block("It's on");
        Assert.Equal([.. Bytes(10, 1), .. block, .. Bytes(10, 1), 0, .. Bytes(5, 1)], output.WrittenSpan.ToArray());

        // The same title: empty blocks. Another: its block.
        output.ResetWrittenCount();
        icy.Write(Bytes(5, 2), "It's on", output);
        icy.Write(Bytes(10, 3), "Next", output);
        Assert.Equal([.. Bytes(5, 2), 0, .. Bytes(10, 3), .. IcyMetadata.Block("Next")], output.WrittenSpan.ToArray());

        // Lengths in 16s, zeros after; a quote can't end the title early.
        Assert.Equal(2, block[0]);
        Assert.Equal(33, block.Length);
        Assert.Equal("StreamTitle='It’s on';", Encoding.UTF8.GetString(block, 1, block.Length - 1).TrimEnd('\0'));
        var long_ = IcyMetadata.Block(new string('ä', 5000));
        Assert.True(long_.Length <= 1 + 255 * 16);
        Assert.Equal(long_.Length, 1 + long_[0] * 16);
        Assert.EndsWith("ä';", Encoding.UTF8.GetString(long_, 1, long_.Length - 1).TrimEnd('\0'));
    }

    [Fact]
    public void What_was_on_at_a_moment_is_the_last_title_before_it_else_the_first()
    {
        var now = new NowPlaying();
        var at = new DateTime(2026, 11, 24, 12, 0, 0, DateTimeKind.Utc);
        Assert.Null(now.TextAt(at));
        now.Add("A", at);
        now.Add("B", at.AddSeconds(10));
        Assert.Equal("A", now.TextAt(at.AddSeconds(-5)));
        Assert.Equal("A", now.TextAt(at.AddSeconds(5)));
        Assert.Equal("B", now.TextAt(at.AddSeconds(10)));
    }
}
