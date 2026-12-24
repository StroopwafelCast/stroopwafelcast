using System.Text;
using StroopwafelCast.Core.Radio.Dab;

namespace StroopwafelCast.Tests.Radio.Dab;

/// <summary>The running text and the slideshow from hand-made blocks.</summary>
public sealed class DabPadTests
{
    private static readonly int[] Sizes = [4, 6, 8, 12, 16, 24, 32, 48];

    private static byte[] Checked(params byte[] group)
    {
        byte[] all = [.. group, 0, 0];
        Crc16.Ccitt.Append(all);
        return all;
    }

    /// <summary>An access unit with these blocks: a list of what's in it, then the blocks, all backwards.</summary>
    private static byte[] Unit(params (int Type, byte[] Data)[] parts)
    {
        var data = new List<byte>();
        foreach (var (type, part) in parts) data.Add((byte)(Array.FindIndex(Sizes, s => s >= part.Length) << 5 | type));
        if (parts.Length < 4) data.Add(0);
        foreach (var (_, part) in parts) data.AddRange([.. part, .. new byte[Sizes.First(s => s >= part.Length) - part.Length]]);
        data.Reverse();
        return Element([.. data, 0x20, 0x02]);
    }

    private static byte[] Element(byte[] pad) => pad.Length < 255 ? [0x80, (byte)pad.Length, .. pad, 1, 2, 3] : [0x80, 255, (byte)(pad.Length - 255), .. pad, 1, 2, 3];

    /// <summary>A text's pieces, each with its checksum.</summary>
    private static List<byte[]> Text(string text, bool toggle = false, int charset = 15)
    {
        var pieces = Encoding.UTF8.GetBytes(text).Chunk(16).ToList();
        return
        [
            .. pieces.Select((p, i) => Checked(
                [(byte)((toggle ? 0x80 : 0) | (i == 0 ? 0x40 : 0) | (i == pieces.Count - 1 ? 0x20 : 0) | (p.Length - 1)), (byte)(i == 0 ? charset << 4 : i << 4), .. p])),
        ];
    }

    private static readonly byte[] TakeAway = Checked(0x11, 0x00);

    /// <summary>A picture's data groups: the header's piece, then the file's.</summary>
    private static List<byte[]> Picture(int id, byte[] file, int size = 100, int type = 3, int kind = 2, int? length = null)
    {
        var bytes = length ?? file.Length;
        byte[] header = [(byte)(bytes >> 20), (byte)(bytes >> 12), (byte)(bytes >> 4), (byte)(bytes << 4), 3, (byte)(0x80 | kind << 1), (byte)type];
        var pieces = file.Chunk(size).ToList();
        return [Group(3, 0, true, header), .. pieces.Select((p, i) => Group(4, i, i == pieces.Count - 1, p))];

        byte[] Group(int groupKind, int number, bool last, byte[] data) => Checked(
            [(byte)(0x70 | groupKind), 0, (byte)((last ? 0x80 : 0) | number >> 8), (byte)number, 0x12, (byte)(id >> 8), (byte)id, (byte)(data.Length >> 8), (byte)data.Length, .. data]);
    }

    /// <summary>Sends a data group as a station does: how long it is, then its bytes over some access units.</summary>
    private static void Send(DabPad pad, byte[] group, int type = 12)
    {
        var first = group.Take(32).ToArray();
        pad.AddUnit(Unit((1, Checked((byte)(group.Length >> 8), (byte)group.Length)), (type, first)));
        foreach (var part in group.Skip(32).Chunk(48)) pad.AddUnit(Unit((type + 1, part)));
    }

    private static byte[] File(int length, int seed = 1)
    {
        var file = new byte[length];
        new Random(seed).NextBytes(file);
        return file;
    }

    [Theory]
    [InlineData("Short")]
    [InlineData("Exactly 16 chars")]
    [InlineData("A text of more than one piece, with Één ïndrukwekkend teken")]
    public void A_text_comes_in_pieces(string text)
    {
        var pad = new DabPad();
        Assert.Null(pad.Text);
        foreach (var piece in Text(text)) pad.AddUnit(Unit((2, piece)));
        Assert.Equal(text, pad.Text);
    }

    [Fact]
    public void The_longest_text_has_eight_pieces()
    {
        var text = string.Concat(Enumerable.Range(0, 128).Select(n => (char)('a' + n % 26)));
        var pad = new DabPad();
        foreach (var piece in Text(text)) pad.AddUnit(Unit((2, piece)));
        Assert.Equal(text, pad.Text);
    }

    [Fact]
    public void A_piece_can_be_spread_over_units()
    {
        var pad = new DabPad();
        var piece = Text("Spread over many")[0]; // 20 bytes
        pad.AddUnit(Unit((2, piece[..8])));
        pad.AddUnit(Unit((3, piece[8..12])));
        pad.AddUnit([0x20, 1, 2, 3]); // none in this one
        pad.AddUnit(Unit((3, piece[12..])));
        Assert.Equal("Spread over many", pad.Text);
    }

    [Fact]
    public void A_unit_without_a_list_goes_on_as_the_one_before()
    {
        var pad = new DabPad();
        var piece = Text("Goes on as before")[0]; // 20 bytes
        pad.AddUnit(Unit((2, piece[..6]))); // with its list of two: eight bytes
        foreach (var part in piece[6..].Chunk(8))
            pad.AddUnit(Element([.. part.Concat(new byte[8 - part.Length]).Reverse(), 0x20, 0x00]));
        Assert.Null(pad.Text); // the second piece is still to come
        pad.AddUnit(Unit((2, Text("Goes on as before")[1])));
        Assert.Equal("Goes on as before", pad.Text);
    }

    [Fact]
    public void The_short_kind_has_three_bytes_a_unit()
    {
        var pad = new DabPad();
        var piece = Text("Hello")[0]; // 9 bytes
        pad.AddUnit(Element([piece[2], piece[1], piece[0], 2, 0x10, 0x02]));
        pad.AddUnit(Element([piece[5], piece[4], piece[3], 3, 0x10, 0x02]));
        pad.AddUnit(Element([piece[8], piece[7], piece[6], 3, 0x10, 0x02]));
        Assert.Equal("Hello", pad.Text);
    }

    [Fact]
    public void A_new_text_waits_until_it_is_whole()
    {
        var pad = new DabPad();
        foreach (var piece in Text("The first text of a station")) pad.AddUnit(Unit((2, piece)));
        var next = Text("Another one that is also long", toggle: true);
        pad.AddUnit(Unit((2, next[1])));
        Assert.Equal("The first text of a station", pad.Text);
        pad.AddUnit(Unit((2, next[0]))); // the first piece came last
        Assert.Equal("Another one that is also long", pad.Text);
        pad.AddUnit(Unit((2, TakeAway)));
        Assert.Equal("", pad.Text);
    }

    [Fact]
    public void A_damaged_piece_does_not_count()
    {
        var pad = new DabPad();
        var piece = Text("Damaged")[0];
        piece[4] ^= 0x20;
        pad.AddUnit(Unit((2, piece)));
        Assert.Null(pad.Text);
    }

    [Theory]
    [InlineData(1, "image/jpeg")]
    [InlineData(3, "image/png")]
    public void A_picture_comes_in_pieces(int type, string contentType)
    {
        var file = File(1234);
        var pad = new DabPad();
        foreach (var group in Picture(7, file, type: type)) Send(pad, group);
        Assert.Equal((contentType, 1), (pad.Slide!.Value.ContentType, pad.Slides));
        Assert.Equal(file, pad.Slide.Value.Bytes);
    }

    [Fact]
    public void Text_and_picture_come_beside_each_other_and_of_another_type()
    {
        var file = File(300);
        var pad = new DabPad { SlideshowType = 14 };
        var groups = Picture(7, file);
        var text = Text("Beside");
        foreach (var group in groups)
        {
            pad.AddUnit(Unit((1, Checked((byte)(group.Length >> 8), (byte)group.Length)), (14, group[..16])));
            foreach (var part in group[16..].Chunk(24)) pad.AddUnit(Unit((15, [.. part, .. new byte[24 - part.Length]]), (2, text[0])));
        }
        Assert.Equal("Beside", pad.Text);
        Assert.Equal(file, pad.Slide?.Bytes);
    }

    [Fact]
    public void A_missing_piece_comes_with_the_next_round()
    {
        var file = File(500);
        var groups = Picture(9, file);
        var pad = new DabPad();
        foreach (var group in groups.Where((_, i) => i != 3)) Send(pad, group);
        Assert.Null(pad.Slide);
        foreach (var group in groups.Take(4)) Send(pad, group);
        Assert.Equal(file, pad.Slide?.Bytes);
        // Again and again the same one: still one picture.
        foreach (var group in groups.Concat(groups)) Send(pad, group);
        Assert.Equal(1, pad.Slides);
    }

    [Fact]
    public void The_header_may_come_after_the_file()
    {
        var file = File(500);
        var groups = Picture(9, file);
        var pad = new DabPad();
        foreach (var group in groups.Skip(1).Append(groups[0])) Send(pad, group);
        Assert.Equal(file, pad.Slide?.Bytes);
    }

    [Fact]
    public void The_next_picture_takes_the_place_of_the_last()
    {
        var pad = new DabPad();
        foreach (var group in Picture(1, File(200, 1))) Send(pad, group);
        foreach (var group in Picture(2, File(250, 2)).Take(2)) Send(pad, group);
        Assert.Equal(File(200, 1), pad.Slide?.Bytes); // until the next is whole
        foreach (var group in Picture(3, File(300, 3))) Send(pad, group);
        Assert.Equal((2, 300), (pad.Slides, pad.Slide!.Value.Bytes.Length));
    }

    [Fact]
    public void What_is_no_picture_or_has_the_wrong_size_does_not_count()
    {
        var pad = new DabPad();
        foreach (var group in Picture(1, File(200), kind: 1)) Send(pad, group); // a text file
        foreach (var group in Picture(2, File(200), type: 0)) Send(pad, group); // a GIF
        foreach (var group in Picture(3, File(200), length: 150)) Send(pad, group);
        foreach (var group in Picture(4, File(200), length: 3 << 20)) Send(pad, group); // more than a megabyte
        Assert.Null(pad.Slide);
    }

    [Fact]
    public void Any_bytes_can_be_read()
    {
        var random = new Random(8);
        var pad = new DabPad();
        for (var round = 0; round < 100_000; round++)
        {
            var unit = new byte[random.Next(600)];
            random.NextBytes(unit);
            if (unit.Length > 3 && random.Next(8) > 0)
            {
                unit[0] = 0x80;
                var length = unit[1] = (byte)random.Next(Math.Min(255, unit.Length));
                if (length > 1 && 2 + length <= unit.Length) (unit[length], unit[1 + length]) = ((byte)(random.Next(4) << 4), 2);
            }
            pad.AddUnit(unit);
            pad.AddFrame(unit.Length < 4 ? new byte[4] : unit, random.Next(2) * 2 + 2);
        }
        // And right checksums around any content.
        for (var round = 0; round < 20_000; round++)
        {
            var group = new byte[random.Next(1, 60)];
            random.NextBytes(group);
            if (random.Next(2) == 0) pad.AddUnit(Unit((2, Checked(group[..Math.Min(group.Length, 40)]))));
            else
            {
                if (group.Length > 5) (group[0], group[4]) = ((byte)(0x70 | random.Next(3, 5)), 0x12);
                Send(pad, Checked(group));
            }
        }
    }
}
