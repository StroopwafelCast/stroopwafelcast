using StroopwafelCast.Core.LiveTv.Teletext;
using static StroopwafelCast.Tests.LiveTv.Teletext.TeletextWriter;

namespace StroopwafelCast.Tests.LiveTv.Teletext;

public sealed class TeletextDecoderTests
{
    private readonly List<(int Page, long Time, string Text)> _shown = [];
    private readonly TeletextDecoder _decoder;

    public TeletextDecoderTests() => _decoder = new TeletextDecoder((page, time, text) => _shown.Add((page, time, text)));

    private void Send(long time, params byte[][] packets) => _decoder.Push(Payload(packets), time);

    [Fact]
    public void A_subtitle_page_shows_its_boxed_text_with_the_speakers_colours()
    {
        Send(1000, Header(0x888), Row(0x888, 20, Tall + Yellow + Box + "Is dit de weg?" + Unbox), Row(0x888, 22, Tall + White + Box + "Nee, hoor." + Cyan + "Jawel & <snel>!" + Unbox));
        Assert.Equal([(0x888, 1000L, "<c.yellow>Is dit de weg?</c>\nNee, hoor. <c.cyan>Jawel &amp; &lt;snel&gt;!</c>")], _shown);
    }

    [Fact]
    public void Only_the_flag_makes_a_page_a_subtitle()
    {
        Send(1, Header(0x888, subtitle: false), Row(0x888, 1, Box + "Nieuws uit de regio" + Unbox));
        Assert.Empty(_shown);
        Send(2, Header(0x150), Row(0x150, 20, Box + "Guten Tag" + Unbox));
        Assert.Equal([(0x150, 2L, "Guten Tag")], _shown);
        Send(3, Header(0x150, subtitle: false), Row(0x150, 20, Box + "Wetter" + Unbox)); // an ordinary page now
        Assert.Equal((0x150, 3L, ""), _shown[^1]);
    }

    [Fact]
    public void An_empty_page_takes_the_text_away()
    {
        Send(1, Header(0x888), Row(0x888, 22, Box + "Hallo" + Unbox));
        Send(2, Header(0x888));
        Assert.Equal([(0x888, 1L, "Hallo"), (0x888, 2L, "")], _shown);
    }

    [Fact]
    public void Without_the_erase_flag_the_other_rows_stay()
    {
        Send(1, Header(0x888), Row(0x888, 20, Box + "Een" + Unbox));
        Send(2, Header(0x888, erase: false), Row(0x888, 22, Box + "twee" + Unbox));
        Assert.Equal("Een\ntwee", _shown[^1].Text);
    }

    [Fact]
    public void A_page_over_two_packets_keeps_the_time_of_its_header()
    {
        Send(10, Header(0x888));
        Send(14, Row(0x888, 22, Box + "Later" + Unbox));
        Assert.Equal([(0x888, 10L, ""), (0x888, 10L, "Later")], _shown);
    }

    [Fact]
    public void Rows_go_to_the_page_their_magazine_is_sending()
    {
        // In parallel mode another magazine's page doesn't end this one; in serial mode every header does.
        Send(1, Header(0x888), Header(0x100, subtitle: false), Row(0x100, 5, Box + "Index" + Unbox), Row(0x888, 22, Box + "Goed" + Unbox));
        Assert.Equal("Goed", _shown[^1].Text);
        Send(2, Header(0x888), Header(0x100, subtitle: false, serial: true), Row(0x888, 22, Box + "Fout" + Unbox));
        Assert.Equal((0x888, 2L, ""), _shown[^1]);
        Send(3, Header(0x888), Header(0x889, subtitle: false), Row(0x888, 22, Box + "Fout" + Unbox)); // the same magazine
        Assert.Equal((0x888, 3L, ""), _shown[^1]);
    }

    [Fact]
    public void Text_outside_a_box_mosaics_and_the_row_under_double_height_dont_show()
    {
        Send(1, Header(0x888), Row(0x888, 20, "buiten " + Tall + Box + "binnen" + Mosaic + "\u007F!" + White + "  weer   tekst" + Unbox + " buiten"), Row(0x888, 21, Box + "onder" + Unbox));
        Assert.Equal("binnen weer tekst", _shown[^1].Text);
    }

    [Theory]
    [InlineData(0, "#", "£")]
    [InlineData(1, "@", "à")]
    [InlineData(2, "[", "Ä")]
    [InlineData(3, "`", "é")]
    [InlineData(4, "~", "ß")]
    [InlineData(5, "}", "è")]
    [InlineData(6, "\\", "ç")]
    public void Countries_have_letters_of_their_own(int national, string sent, string shown)
    {
        Send(1, Header(0x888, national: national), Row(0x888, 22, Box + "a" + sent + Unbox));
        Assert.Equal("a" + shown, _shown[^1].Text);
    }

    [Fact]
    public void Accents_replace_the_letters_sent_for_old_sets()
    {
        // "één café" with plain letters in the row; packet X/26 names the row, then the column with its accent. It goes on in a second packet.
        Send(1, Header(0x888), Row(0x888, 22, Box + "een cafe, 5 *" + Unbox),
            Enhancement(0x888, 0, [(40 + 22, 0x04, 0), (2, 0x12, 'e'), (3, 0x12, 'e'), .. Enumerable.Repeat((40, 0x07, 0), 10)]),
            Enhancement(0x888, 1, (9, 0x12, 'e'), (14, 0x0F, 0x56)));
        Assert.Equal("één café, 5 €", _shown[^1].Text);
    }

    [Fact]
    public void One_wrong_bit_is_repaired_and_a_damaged_letter_is_left_out()
    {
        var header = Header(0x888);
        header[7] ^= 0x10; // the byte with the subtitle flag
        var row = Row(0x888, 22, Box + "Goed zo" + Unbox);
        row[0] ^= 0x04;
        row[2 + 4] ^= 0x01; // the third letter: parity shows it's wrong, not what it was
        Send(1, header, row);
        Assert.Equal("Go d zo", _shown[^1].Text);

        header[7] ^= 0x01; // two wrong bits: not a header any more
        Send(2, header, Row(0x888, 22, Box + "Weg" + Unbox));
        Assert.Single(_shown);
    }

    [Fact]
    public void Triplets_survive_one_wrong_bit_and_two_are_noticed()
    {
        foreach (var value in new[] { 0, 1, 0x3FFFF, 0x2A5C3, 0x15A3C })
        {
            var good = Ham2418(value);
            Assert.Equal(value, TeletextCodes.Unham2418(good[0], good[1], good[2]));
            for (var bit = 0; bit < 24; bit++)
            {
                var bad = (byte[])good.Clone();
                bad[bit / 8] ^= (byte)(1 << (bit % 8));
                Assert.Equal(value, TeletextCodes.Unham2418(bad[0], bad[1], bad[2]));
                bad[((bit + 5) % 24) / 8] ^= (byte)(1 << ((bit + 5) % 24 % 8));
                Assert.Equal(-1, TeletextCodes.Unham2418(bad[0], bad[1], bad[2]));
            }
        }
    }

    [Fact]
    public void Damaged_or_foreign_data_is_skipped()
    {
        _decoder.Push([], 1);
        _decoder.Push([0x99, 0x03, 0x2C], 1); // not EBU data
        _decoder.Push([0x10, 0x03, 0x2C, 0xE7], 1); // cut off
        _decoder.Push([0x10, 0xFF, 0x2C, .. new byte[44], .. Payload(Header(0x888), Row(0x888, 22, Box + "Ja" + Unbox))[1..]], 2); // stuffing first
        Assert.Equal([(0x888, 2L, "Ja")], _shown);
        for (var code = 0x20; code < 0x80; code++) TeletextCodes.G2(code); // the whole set is there
        Assert.Equal('ŋ', TeletextCodes.G2(0x7E));
    }
}
