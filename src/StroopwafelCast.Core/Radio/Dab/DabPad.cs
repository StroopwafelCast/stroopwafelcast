namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>
/// What comes beside a station's sound (PAD; ETSI EN 300 401, clause 7.4): the running text and the slideshow. Each access unit
/// carries a few bytes, some of a longer block (a data group) with a checksum.
/// </summary>
public sealed class DabPad
{
    private static ReadOnlySpan<byte> Lengths => [4, 6, 8, 12, 16, 24, 32, 48];
    private const int LengthType = 1, TextStart = 2, TextMore = 3;

    private readonly DabSlideshow _slides = new();
    private readonly List<byte> _text = [];
    private readonly List<byte> _length = [];
    private readonly List<byte> _slide = [];
    private int _slideLength; // of the data group that is coming in; 0 when it isn't known
    private int _announced; // the length for the next one
    private (int Type, int Length) _last; // what the unit before ended with, which this one may just go on with
    private readonly DabLabelSegments _segments = new();

    /// <summary>Which type the slideshow's blocks have; the next type up is for the rest of a block.</summary>
    public int SlideshowType { get; set; } = 12;

    /// <summary>The running text ("" when the station took it away), or null before the first.</summary>
    public string? Text { get; private set; }

    /// <summary>The last complete picture, and how many came.</summary>
    public (byte[] Bytes, string ContentType)? Slide => _slides.Picture;

    public int Slides => _slides.Count;

    /// <summary>Takes a DAB+ access unit: the PAD is in a data element at its start.</summary>
    public void AddUnit(ReadOnlySpan<byte> unit)
    {
        if (unit.Length < 3 || unit[0] >> 5 != 4)
        {
            Add([], 0, 0);
            return;
        }
        var (start, length) = unit[1] == 255 ? (3, 255 + unit[2]) : (2, unit[1]);
        if (length < 2 || unit.Length < start + length) return;
        var pad = unit.Slice(start, length);
        Add(pad[..^2], pad[^2], pad[^1]);
    }

    /// <summary>Takes a classic DAB frame (MP2): the PAD is at its end, before and after the sound's own checksums.</summary>
    public void AddFrame(ReadOnlySpan<byte> frame, int checksumBytes)
    {
        // Longer ones don't exist: four blocks of 48 bytes and what says so.
        var before = frame[..Math.Max(0, frame.Length - 2 - checksumBytes)];
        Add(before[Math.Max(0, before.Length - 196)..], frame[^2], frame[^1]);
    }

    private void Add(ReadOnlySpan<byte> reversed, int first, int second)
    {
        Span<byte> data = stackalloc byte[Math.Min(reversed.Length, 512)];
        for (var i = 0; i < data.Length; i++) data[i] = reversed[^(i + 1)];

        // Which blocks are in it: a list at the start, or the same as the unit before.
        Span<(int Type, int Length)> parts = stackalloc (int, int)[4];
        var count = 0;
        var at = 0;
        var kind = first >> 4 & 3; // 1: always 4 bytes, 2: any length
        var last = _last;
        _last = default;
        if (first >> 6 != 0 || kind is 0 or 3 || data.IsEmpty)
        {
            _last = last; // some encoders go on after a unit without any
            return;
        }
        if ((second & 2) == 0)
        {
            if (last.Length == 0) return;
            parts[count++] = last;
        }
        else if (kind == 1)
        {
            at = 1;
            if ((data[0] & 0x1F) != 0) parts[count++] = (data[0] & 0x1F, 3);
        }
        else
        {
            while (count < 4 && at < data.Length)
            {
                var entry = data[at++];
                if ((entry & 0x1F) == 0) break;
                parts[count++] = (entry & 0x1F, Lengths[entry >> 5]);
            }
        }
        var all = data.Length;
        foreach (var (type, length) in parts[..count])
        {
            if (at + length > all) return;
            Part(type, data.Slice(at, length));
            at += length;
            // Going on means the last part's kind, as long as this whole unit.
            _last = (type == LengthType ? 0 : type == TextStart ? TextMore : type == SlideshowType ? SlideshowType + 1 : type, 0);
        }
        _last = _last.Type == 0 ? default : (_last.Type, at);
    }

    private void Part(int type, ReadOnlySpan<byte> data)
    {
        if (type == LengthType)
        {
            _length.Clear();
            _length.AddRange(data);
            if (_length.Count >= 4 && Crc16.Ccitt.Matches(data[..4])) _announced = (data[0] & 0x3F) << 8 | data[1];
        }
        else if (type is TextStart or TextMore)
        {
            if (type == TextStart) _text.Clear();
            else if (_text.Count == 0) return;
            _text.AddRange(data);
            ReadText();
        }
        else if (type == SlideshowType || type == SlideshowType + 1)
        {
            if (type == SlideshowType)
            {
                _slide.Clear();
                _slideLength = _announced;
                _announced = 0;
            }
            else if (_slide.Count == 0) return;
            if (_slideLength == 0) return;
            _slide.AddRange(data);
            if (_slide.Count < _slideLength) return;
            var group = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_slide)[.._slideLength];
            if (Crc16.Ccitt.Matches(group)) _slides.Add(group[..^2]);
            _slide.Clear();
        }
    }

    private void ReadText()
    {
        if (_text.Count < 2) return;
        // A command (take the text away, or tags for its parts) or a piece of up to 16 characters.
        var command = (_text[0] & 0x10) != 0;
        var code = _text[0] & 0x0F;
        var length = 2 + (command ? code == 2 ? (_text[1] & 0x0F) + 1 : 0 : code + 1);
        if (_text.Count < length + 2) return;
        var group = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_text)[..(length + 2)];
        if (Crc16.Ccitt.Matches(group))
        {
            if (command && code == 1) Text = "";
            else if (!command && _segments.Add(group[..^2]) is { } text) Text = text;
        }
        _text.Clear();
    }
}

/// <summary>A running text from its pieces (up to eight of 16 characters).</summary>
internal sealed class DabLabelSegments
{
    private readonly byte[]?[] _pieces = new byte[8][];
    private int _toggle = -1; // changes when a new text starts
    private int _last = -1;
    private int _charset;

    /// <summary>The whole text once every piece is there.</summary>
    public string? Add(ReadOnlySpan<byte> piece)
    {
        var toggle = piece[0] >> 7;
        var first = (piece[0] & 0x40) != 0;
        var number = first ? 0 : piece[1] >> 4 & 7;
        if (toggle != _toggle)
        {
            Array.Clear(_pieces);
            _last = -1;
            _toggle = toggle;
        }
        if (first) _charset = piece[1] >> 4;
        if ((piece[0] & 0x20) != 0) _last = number;
        _pieces[number] = piece[2..].ToArray();
        if (_last < 0) return null;
        var text = new List<byte>();
        for (var i = 0; i <= _last; i++)
        {
            if (_pieces[i] is not { } part) return null;
            text.AddRange(part);
        }
        return DabText.Decode(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(text), _charset);
    }
}

/// <summary>
/// The slideshow's pictures (MOT; ETSI EN 301 234 and TS 101 499): each one an object of numbered pieces, a header first and
/// then the file.
/// </summary>
internal sealed class DabSlideshow
{
    private const int MostPieces = 1024;
    private const int MostBytes = 1 << 20;

    private int _object = -1;
    private readonly Pieces _header = new();
    private readonly Pieces _body = new();
    private int _size; // the file's, from the header; -1 before it came
    private string? _type;
    private bool _shown;

    public (byte[] Bytes, string ContentType)? Picture { get; private set; }
    public int Count { get; private set; }

    private sealed class Pieces
    {
        private readonly Dictionary<int, byte[]> _all = [];
        private int _last = -1;
        private int _bytes;

        public void Clear()
        {
            _all.Clear();
            _last = -1;
            _bytes = 0;
        }

        public void Add(int number, bool last, ReadOnlySpan<byte> data)
        {
            if (last) _last = number;
            if (number >= MostPieces || _bytes + data.Length > MostBytes || !_all.TryAdd(number, data.ToArray())) return;
            _bytes += data.Length;
        }

        public byte[]? Whole()
        {
            if (_last < 0 || _all.Count <= _last) return null;
            var whole = new List<byte>(_bytes);
            for (var i = 0; i <= _last; i++)
            {
                if (!_all.TryGetValue(i, out var piece)) return null;
                whole.AddRange(piece);
            }
            return [.. whole];
        }
    }

    /// <summary>Takes a data group without its checksum.</summary>
    public void Add(ReadOnlySpan<byte> group)
    {
        if (group.Length < 2) return;
        var (extension, segmented, addressed) = ((group[0] & 0x80) != 0, (group[0] & 0x20) != 0, (group[0] & 0x10) != 0);
        var kind = group[0] & 0x0F; // 3: the header, 4: the file
        if (!segmented || !addressed || kind is not (3 or 4)) return;
        var at = extension ? 4 : 2;
        if (group.Length < at + 3) return;
        var number = group[at] << 8 | group[at + 1];
        var last = (number & 0x8000) != 0;
        number &= 0x7FFF;
        var hasObject = (group[at + 2] & 0x10) != 0;
        var addressLength = group[at + 2] & 0x0F;
        at += 3;
        if (!hasObject || addressLength < 2 || group.Length < at + addressLength + 2) return;
        var id = group[at] << 8 | group[at + 1];
        at += addressLength;
        // The piece's own length (and how often it's repeated).
        var length = (group[at] & 0x1F) << 8 | group[at + 1];
        at += 2;
        if (group.Length < at + length) return;

        if (id != _object)
        {
            _object = id;
            _header.Clear();
            _body.Clear();
            _size = -1;
            _type = null;
            _shown = false;
        }
        if (_shown) return;
        (kind == 3 ? _header : _body).Add(number, last, group.Slice(at, length));
        if (_size < 0 && _header.Whole() is { } header) ReadHeader(header);
        if (_size < 0 || _type is null || _body.Whole() is not { } file || file.Length != _size) return;
        _shown = true;
        _body.Clear();
        Picture = (file, _type);
        Count++;
    }

    private void ReadHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < 7) return;
        var size = header[0] << 20 | header[1] << 12 | header[2] << 4 | header[3] >> 4;
        var kind = header[5] >> 1 & 0x3F; // 2: a picture
        var subtype = (header[5] & 1) << 8 | header[6];
        if (size > MostBytes) return;
        _size = size;
        _type = (kind, subtype) switch
        {
            (2, 1) => "image/jpeg",
            (2, 3) => "image/png",
            _ => null,
        };
    }
}
