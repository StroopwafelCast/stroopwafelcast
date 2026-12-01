using System.Text;

namespace StroopwafelCast.Core.Radio.Fm;

/// <summary>
/// RDS (IEC 62106) blocks: 16 data bits + a 10-bit check word (CRC, g(x) = x¹⁰+x⁸+x⁷+x⁵+x⁴+x³+1) plus an offset word
/// that says which block of the group it is (A, B, C, C', D).
/// </summary>
public static class RdsBlock
{
    public const int Poly = 0x5B9;
    public static readonly ushort[] Offsets = [0x0FC, 0x198, 0x168, 0x350, 0x1B4]; // A, B, C, C', D

    public static int CheckWord(int data)
    {
        var reg = data << 10;
        for (var bit = 25; bit >= 10; bit--)
            if ((reg & (1 << bit)) != 0)
                reg ^= Poly << (bit - 10);
        return reg & 0x3FF;
    }

    /// <summary>The 26-bit block for data at an offset (0 = A … 4 = D).</summary>
    public static int Encode(int data, int offset) => (data << 10) | (CheckWord(data) ^ Offsets[offset]);

    /// <summary>Which offset (0..4) a 26-bit word is a valid block for, or -1.</summary>
    public static int OffsetOf(int word)
    {
        var syndrome = CheckWord(word >> 10) ^ (word & 0x3FF);
        for (var i = 0; i < Offsets.Length; i++)
            if (syndrome == Offsets[i])
                return i;
        return -1;
    }

    /// <summary>RDS's character table (EN 50067 annex E): ASCII plus accented letters in 0x80–0x9F.</summary>
    public static char Char(int b) => b switch
    {
        >= 0x20 and < 0x7F when b != 0x24 && b != 0x5E && b != 0x60 && b != 0x7E => (char)b,
        0x24 => '¤',
        >= 0x80 and <= 0x9F => "áàéèíìóòúùÑÇŞβ¡Ĳâäêëîïôöûüñçşğıĳ"[b - 0x80],
        _ => ' ',
    };
}

/// <summary>A decoded RDS group (A, B, C or C', D); C is null when its block was damaged.</summary>
public readonly record struct RdsGroup(int A, int B, int? C, int D)
{
    public int Pi => A;
    public int Type => B >> 12;
    public bool VersionB => ((B >> 11) & 1) == 1;
    public int Pty => (B >> 5) & 0x1F;
}

/// <summary>
/// What a station's RDS says: PI (its code, the same as its DAB SId), the 8-character name (PS; some stations rotate
/// it, so the name is the complete one seen most), RadioText (with RT+ artist/title when sent), programme type.
/// </summary>
public sealed class RdsState
{
    private readonly char?[] _ps = new char?[8];
    private readonly char?[] _rt = new char?[64];
    private int _rtFlag = -1;
    private readonly Dictionary<string, int> _names = new(StringComparer.Ordinal);
    private int _rtPlusGroup = -1;
    private (int Type, int Start, int Length)[] _rtPlusTags = [];

    public int? Pi { get; private set; }
    public int? Pty { get; private set; }
    public int Groups { get; private set; }

    /// <summary>The complete RadioText last seen (shown as now playing).</summary>
    public string? RadioText { get; private set; }

    /// <summary>"Artist - Title" from RT+ when the station sends it.</summary>
    public string? Song { get; private set; }

    /// <summary>The name: the complete PS seen most often.</summary>
    public string? Name => _names.Count == 0 ? null : _names.MaxBy(kv => kv.Value).Key;

    /// <summary>The PS changes (the station scrolls text through it).</summary>
    public bool DynamicName => _names.Count > 3;

    public event Action<string>? NowPlaying;

    public void Add(RdsGroup g)
    {
        Groups++;
        Pi = g.Pi;
        Pty = g.Pty;
        switch (g.Type)
        {
            case 0:
            {
                // Segments arrive in turn; on a noisy signal some are lost, so they're kept until the text changes
                // (a segment arrives different: a scrolling name moved on) and the name counts once all 8 are known.
                var segment = g.B & 0x3;
                var a = RdsBlock.Char(g.D >> 8);
                var b = RdsBlock.Char(g.D & 0xFF);
                if ((_ps[segment * 2] is { } oldA && oldA != a) || (_ps[segment * 2 + 1] is { } oldB && oldB != b)) Array.Clear(_ps);
                _ps[segment * 2] = a;
                _ps[segment * 2 + 1] = b;
                if (_ps.All(c => c is not null))
                {
                    var name = new string([.. _ps.Select(c => c!.Value)]).Trim();
                    if (name.Length > 0) _names[name] = _names.GetValueOrDefault(name) + 1;
                }
                break;
            }
            case 2:
            {
                var flag = (g.B >> 4) & 1;
                if (flag != _rtFlag)
                {
                    Array.Clear(_rt);
                    _rtFlag = flag;
                }
                var segment = g.B & 0xF;
                if (!g.VersionB)
                {
                    if (g.C is not { } c) break;
                    Put(segment * 4, c >> 8, c & 0xFF, g.D >> 8, g.D & 0xFF);
                }
                else Put(segment * 2, g.D >> 8, g.D & 0xFF);
                TryCompleteText();
                break;
            }
            case 3 when !g.VersionB && g.D == 0x4BD7:
                _rtPlusGroup = g.B & 0x1F; // the group type (and version) that carries RT+
                break;
            default:
                if (_rtPlusGroup >= 0 && ((g.B >> 11) & 0x1F) == _rtPlusGroup && g.C is { } c2) ReadRtPlus(g.B, c2, g.D);
                break;
        }
    }

    private void Put(int at, params int[] bytes)
    {
        for (var i = 0; i < bytes.Length && at + i < _rt.Length; i++)
            _rt[at + i] = bytes[i] == 0x0D ? '\r' : RdsBlock.Char(bytes[i]);
    }

    private void TryCompleteText()
    {
        // Complete up to the carriage return, or all 64.
        var sb = new StringBuilder();
        foreach (var c in _rt)
        {
            if (c is null) return;
            if (c == '\r') break;
            sb.Append(c.Value);
        }
        var text = sb.ToString().Trim();
        if (text.Length == 0 || text == RadioText) return;
        RadioText = text;
        Song = TagsFrom(text);
        NowPlaying?.Invoke(Song ?? text);
    }

    private void ReadRtPlus(int b, int c, int d)
    {
        // B: …, toggle, running; C+D: type1 (6) start1 (6) length1 (6) type2 (6) start2 (6) length2 (5)
        var bits = ((long)(b & 0x7) << 32) | ((long)c << 16) | (uint)d;
        var type1 = (int)((bits >> 29) & 0x3F);
        var start1 = (int)((bits >> 23) & 0x3F);
        var length1 = (int)((bits >> 17) & 0x3F);
        var type2 = (int)((bits >> 11) & 0x3F);
        var start2 = (int)((bits >> 5) & 0x3F);
        var length2 = (int)(bits & 0x1F);
        _rtPlusTags = [(type1, start1, length1), (type2, start2, length2)];
        if (RadioText is { } text && TagsFrom(text) is { } song && song != Song)
        {
            Song = song;
            NowPlaying?.Invoke(song);
        }
    }

    /// <summary>RT+ ITEM.TITLE (1) and ITEM.ARTIST (4) cut from the text, as "Artist - Title".</summary>
    private string? TagsFrom(string text)
    {
        string? Cut(int type) => _rtPlusTags.Where(t => t.Type == type).Select(t =>
            t.Start < text.Length ? text.Substring(t.Start, Math.Min(t.Length + 1, text.Length - t.Start)).Trim() : null).FirstOrDefault(s => s is { Length: > 0 });
        var title = Cut(1);
        var artist = Cut(4);
        return title is null ? null : artist is null ? title : $"{artist} - {title}";
    }
}

/// <summary>
/// Turns demodulated RDS bits into groups: finds block sync from the offset words, then reads A, B, C/C', D every 26
/// bits; after a bad block it looks at every bit for the next one (bits slip when the timing moves). Groups with a
/// damaged A, B or D are dropped (no error correction).
/// </summary>
public sealed class RdsBlockSync
{
    private int _word;
    private int _bits;
    private bool _synced;
    private bool _hunting;
    private int _huntBits;
    private int _expected; // 0 = A, 1 = B, 2 = C, 3 = D
    private int _sinceBlock;
    private readonly int?[] _blocks = new int?[4];

    public event Action<RdsGroup>? Group;

    public int GoodBlocks { get; private set; }
    public int BadBlocks { get; private set; }

    public void Push(int bit)
    {
        _word = ((_word << 1) | (bit & 1)) & 0x3FFFFFF;
        if (++_bits < 26) return;
        if (!_synced)
        {
            var offset = RdsBlock.OffsetOf(_word);
            if (offset < 0) return;
            _synced = true;
            _expected = Position(offset);
            Array.Clear(_blocks);
            Accept(offset);
            return;
        }
        if (_hunting)
        {
            // After a bad block: a bit may have slipped, so look for the expected block (or the one after it) at every
            // bit for a while, rather than only every 26 bits.
            var offset = RdsBlock.OffsetOf(_word);
            if (offset >= 0 && (Position(offset) == _expected || Position(offset) == (_expected + 1) % 4))
            {
                _hunting = false;
                if (Position(offset) != _expected)
                {
                    _blocks[_expected] = null;
                    _expected = Position(offset);
                }
                Accept(offset);
                return;
            }
            if (++_huntBits > 26 * 6) _synced = _hunting = false; // lost: find any block again
            else if (_huntBits % 26 == 0) Advance(); // the cadence goes on while looking
            return;
        }
        if (++_sinceBlock < 26) return;
        var found = RdsBlock.OffsetOf(_word);
        if (found >= 0 && Position(found) == _expected)
        {
            Accept(found);
            return;
        }
        BadBlocks++;
        _blocks[_expected] = null;
        _hunting = true;
        _huntBits = 0;
    }

    /// <summary>Where a block with this offset sits in its group: A 0, B 1, C and C' 2, D 3.</summary>
    private static int Position(int offset) => offset == 3 ? 2 : offset == 4 ? 3 : offset;

    private void Accept(int offset)
    {
        GoodBlocks++;
        var index = Position(offset);
        _blocks[index] = _word >> 10;
        if (index == 3 && _blocks[0] is { } a && _blocks[1] is { } b)
            Group?.Invoke(new RdsGroup(a, b, _blocks[2], _word >> 10));
        Advance();
    }

    private void Advance()
    {
        _sinceBlock = 0;
        _expected = (_expected + 1) % 4;
        if (_expected == 0) Array.Clear(_blocks);
    }
}

/// <summary>Builds RDS groups and bits (for the simulator and tests): PS, RadioText, RT+.</summary>
public sealed class RdsEncoder(int pi, string name, int pty = 10)
{
    private string _text = "";
    private int _textFlag;
    private int _psSegment, _rtSegment, _turn;
    private (string Artist, string Title)? _song;

    public void SetText(string text, (string Artist, string Title)? song = null)
    {
        if (text == _text) return;
        _text = text.Length > 64 ? text[..64] : text;
        _textFlag ^= 1;
        _rtSegment = 0;
        _song = song;
    }

    /// <summary>The next group: PS and RadioText in turns, now and then the RT+ announcement and tags.</summary>
    public RdsGroup Next()
    {
        var turn = _turn++;
        if (_song is not null && turn % 10 == 9) return RtPlus();
        if (_song is not null && turn % 20 == 4) return new RdsGroup(pi, (3 << 12) | (pty << 5) | (11 << 1), 0, 0x4BD7); // RT+ in group 11A
        if (turn % 2 == 0 || _text.Length == 0)
        {
            var s = _psSegment++ % 4;
            var padded = name.PadRight(8)[..8];
            return new RdsGroup(pi, (0 << 12) | (pty << 5) | s, 0xE0CD, (Byte(padded[s * 2]) << 8) | Byte(padded[s * 2 + 1]));
        }
        var segments = (int)Math.Ceiling((_text.Length + 1) / 4.0);
        var seg = _rtSegment++ % Math.Min(16, segments);
        var full = (_text + "\r").PadRight(64);
        int B(int i) => Byte(full[seg * 4 + i]);
        return new RdsGroup(pi, (2 << 12) | (pty << 5) | (_textFlag << 4) | seg, (B(0) << 8) | B(1), (B(2) << 8) | B(3));
    }

    private RdsGroup RtPlus()
    {
        var (artist, title) = _song!.Value;
        var artistAt = Math.Max(0, _text.IndexOf(artist, StringComparison.Ordinal));
        var titleAt = Math.Max(0, _text.IndexOf(title, StringComparison.Ordinal));
        long bits = ((long)1 << 29) | ((long)titleAt << 23) | ((long)(title.Length - 1) << 17)
                    | ((long)4 << 11) | ((long)artistAt << 5) | (long)Math.Min(31, artist.Length - 1);
        var b = (11 << 12) | (pty << 5) | (int)((bits >> 32) & 0x7) | 0x10;
        return new RdsGroup(pi, b, (int)((bits >> 16) & 0xFFFF), (int)(bits & 0xFFFF));
    }

    private static int Byte(char c) => c is >= ' ' and < (char)0x7F ? c : c == '\r' ? 0x0D : ' ';

    /// <summary>A group as 104 bits (A, B, C or C', D with their check words), most significant first.</summary>
    public static IEnumerable<int> Bits(RdsGroup g)
    {
        var words = new[] { RdsBlock.Encode(g.A, 0), RdsBlock.Encode(g.B, 1), RdsBlock.Encode(g.C ?? 0, g.VersionB ? 3 : 2), RdsBlock.Encode(g.D, 4) };
        foreach (var w in words)
            for (var bit = 25; bit >= 0; bit--)
                yield return (w >> bit) & 1;
    }
}
