using System.Text;

namespace StroopwafelCast.Core.LiveTv.Teletext;

/// <summary>
/// Reads subtitle pages from teletext (ETSI EN 300 706 in the PES packets of EN 300 472). A page is a subtitle when its
/// header has the subtitle flag (C6), whatever its number: some channels have an ordinary page 888. Only the text in a
/// box shows, as on a TV. Says what a page shows after every PES packet that changed it, so a subtitle never waits
/// for the next page.
/// </summary>
/// <param name="shown">
/// Page (0x888 is page 888), the time of its header, and its text as WebVTT cue text ("" when the page is empty). The
/// same page and time again replaces the text: more of the page came.
/// </param>
public sealed class TeletextDecoder(Action<int, long, string> shown)
{
    private const int Columns = 40;
    private const int LastRow = 23; // row 24 holds the coloured links
    private const byte DoubleHeight = 0x0D, StartBox = 0x0B, EndBox = 0x0A;
    private static readonly string?[] Colours = [null, "red", "lime", "yellow", "blue", "magenta", "cyan", null]; // WebVTT's names; white is the default

    /// <summary>A subtitle page as received: 40 codes for each row, and the characters packet X/26 puts over them.</summary>
    private sealed class Page(int number)
    {
        public int Number { get; } = number;
        public long Time;
        public int NationalOption;
        public bool Changed;
        public int EnhancedRow;
        public readonly byte[]?[] Rows = new byte[LastRow + 1][];
        public readonly Dictionary<(int Row, int Column), string> Enhanced = [];
    }

    private readonly Dictionary<int, Page> _pages = [];
    private readonly Page?[] _open = new Page?[8]; // the subtitle page each magazine is sending

    /// <summary>One PES packet of the teletext stream: its payload (from the data identifier) and its time.</summary>
    public void Push(ReadOnlySpan<byte> payload, long time)
    {
        if (payload.IsEmpty || payload[0] is < 0x10 or > 0x1F) return; // not EBU data
        Span<byte> packet = stackalloc byte[42];
        for (var i = 1; i + 2 <= payload.Length; i += 2 + payload[i + 1])
        {
            // Unit 2 is teletext, 3 teletext subtitles: line, framing code, then the 42 bytes of a packet.
            if (payload[i] is not (0x02 or 0x03) || payload[i + 1] < 44 || i + 46 > payload.Length) continue;
            for (var b = 0; b < 42; b++) packet[b] = TeletextCodes.Reverse(payload[i + 4 + b]);
            Packet(packet, time);
        }
        foreach (var page in _pages.Values)
        {
            if (!page.Changed) continue;
            page.Changed = false;
            shown(page.Number, page.Time, Text(page));
        }
    }

    private void Packet(ReadOnlySpan<byte> packet, long time)
    {
        int low = TeletextCodes.Unham84(packet[0]), high = TeletextCodes.Unham84(packet[1]);
        if (low < 0 || high < 0) return;
        var magazine = low & 7; // 0 is magazine 8
        var row = (low >> 3) | (high << 1);
        var data = packet[2..];
        if (row == 0) Header(magazine, data, time);
        else if (_open[magazine] is { } page)
        {
            if (row <= LastRow) Row(page, row, data);
            else if (row == 26) Enhance(page, data);
        }
    }

    private void Header(int magazine, ReadOnlySpan<byte> data, long time)
    {
        _open[magazine] = null;
        Span<int> digits = stackalloc int[8];
        for (var i = 0; i < 8; i++)
            if ((digits[i] = TeletextCodes.Unham84(data[i])) < 0)
                return;
        var serial = (digits[7] & 1) != 0;
        if (serial) Array.Clear(_open); // one page at a time: a header ends the page of every magazine
        if (digits[0] > 9 || digits[1] > 9) return; // a filler, or a page people can't choose
        var number = ((magazine == 0 ? 8 : magazine) << 8) | (digits[1] << 4) | digits[0];
        var isSubtitle = (digits[5] & 8) != 0;
        _pages.TryGetValue(number, out var page);
        if (!isSubtitle)
        {
            // An ordinary page now: what it showed as a subtitle ends.
            if (page is null) return;
            _pages.Remove(number);
            shown(number, time, "");
            return;
        }
        if (page is null) _pages[number] = page = new Page(number);
        var erase = (digits[3] & 8) != 0;
        if (erase) Array.Clear(page.Rows);
        page.Enhanced.Clear();
        page.EnhancedRow = 0;
        page.Time = time;
        page.NationalOption = digits[7] >> 1;
        page.Changed = true;
        _open[magazine] = page;
    }

    private static void Row(Page page, int row, ReadOnlySpan<byte> data)
    {
        var codes = page.Rows[row] ??= Enumerable.Repeat((byte)' ', Columns).ToArray();
        for (var column = 0; column < Columns; column++)
            if (TeletextCodes.Parity(data[column]) is var code and >= 0) // a damaged character leaves what was there
                codes[column] = (byte)code;
        page.Changed = true;
    }

    /// <summary>Packet X/26: 13 triplets that move to a place and put a character there (accents, mostly).</summary>
    private static void Enhance(Page page, ReadOnlySpan<byte> data)
    {
        for (var i = 1; i + 3 <= Columns; i += 3)
        {
            var triplet = TeletextCodes.Unham2418(data[i], data[i + 1], data[i + 2]);
            if (triplet < 0) continue;
            int address = triplet & 0x3F, mode = (triplet >> 6) & 0x1F, value = triplet >> 11;
            if (address >= Columns)
            {
                if (address == 0x3F && mode == 0x1F) return; // the end
                if (mode == 0x04) page.EnhancedRow = address == Columns ? 24 : address - Columns; // also for the next packet
                continue;
            }
            if (value < 0x20 || page.EnhancedRow is 0 or > LastRow) continue;
            var text = mode switch
            {
                0x0F => TeletextCodes.G2(value).ToString(),
                >= 0x10 => TeletextCodes.Accented(value, mode & 0x0F),
                _ => null,
            };
            if (text is null) continue;
            page.Enhanced[(page.EnhancedRow, address)] = text;
            page.Changed = true;
        }
    }

    // ---- The page as text --------------------------------------------------------------------------------------------

    private static string Text(Page page)
    {
        var lines = new List<string>();
        for (var row = 1; row <= LastRow; row++)
        {
            if (page.Rows[row] is not { } codes) continue;
            if (Line(page, row, codes) is { Length: > 0 } line) lines.Add(line);
            if (codes.Contains(DoubleHeight)) row++; // its lower half covers the next row
        }
        return string.Join('\n', lines);
    }

    /// <summary>The row's boxed text with each speaker's colour as a class; runs of spaces become one.</summary>
    private static string Line(Page page, int row, byte[] codes)
    {
        var runs = new List<(string? Colour, StringBuilder Text)>();
        string? colour = null;
        bool boxed = false, graphics = false, space = false;
        for (var column = 0; column < Columns; column++)
        {
            var code = codes[column];
            string text;
            if (code < 0x20)
            {
                switch (code)
                {
                    case StartBox: boxed = true; break;
                    case EndBox: boxed = false; break;
                    case <= 0x07:
                        colour = Colours[code];
                        graphics = false;
                        break;
                    case >= 0x10 and <= 0x17: graphics = true; break;
                }
                text = " "; // a control code takes a place on the screen
            }
            else if (!boxed) continue;
            else if (page.Enhanced.TryGetValue((row, column), out var enhanced)) text = enhanced;
            else text = graphics && code is < 0x40 or >= 0x60 ? " " : TeletextCodes.G0(code, page.NationalOption).ToString();

            if (text is " ")
            {
                space = runs.Count > 0;
                continue;
            }
            if (runs.Count == 0 || runs[^1].Colour != colour)
            {
                // The space between two colours belongs to neither.
                if (space) runs.Add((null, new StringBuilder(" ")));
                runs.Add((colour, new StringBuilder()));
            }
            else if (space) runs[^1].Text.Append(' ');
            space = false;
            runs[^1].Text.Append(text switch { "&" => "&amp;", "<" => "&lt;", ">" => "&gt;", _ => text });
        }
        return string.Concat(runs.Select(r => r.Colour is null ? r.Text.ToString() : $"<c.{r.Colour}>{r.Text}</c>"));
    }
}
