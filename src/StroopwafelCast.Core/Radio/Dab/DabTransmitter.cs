using StroopwafelCast.Core.Radio.Dsp;

namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>A made-up station for <see cref="DabTransmitter"/>.</summary>
public sealed class DabTestStation
{
    public required uint Sid { get; init; }
    public required string Label { get; init; }

    /// <summary>In kbit/s: a multiple of 8 (32 with <see cref="ProfileB"/>).</summary>
    public int Bitrate { get; init; } = 64;

    /// <summary>The equal protection: 1 (strongest) to 4, of profile A or B.</summary>
    public int Level { get; init; } = 3;

    public bool ProfileB { get; init; }
    public int ProgrammeType { get; init; } = 10;
    public DabSoundFormat Format { get; init; } = new(48000, true, true, false);

    /// <summary>The tones, left and right (the left one when it's mono).</summary>
    public (double Left, double Right) Tones { get; init; } = (440, 660);

    /// <summary>Access units to send in turn instead of the tones (without PAD and checksum; they must fit).</summary>
    public IReadOnlyList<byte[]>? Units { get; init; }

    public string? Text { get; set; }
    public (byte[] Bytes, string ContentType)? Slide { get; set; }
}

/// <summary>
/// A made-up DAB+ ensemble on the air, for the tests and the radio simulator: everything <see cref="DabReceiver"/> reads, the other way
/// around, as samples at 2.048 MHz. welle-cli (welle.io) plays it too, so it's not only our own idea of DAB.
/// </summary>
public sealed class DabTransmitter
{
    private const int Depth = 16;
    private static ReadOnlySpan<byte> Delays => [0, 8, 4, 12, 2, 10, 6, 14, 1, 9, 5, 13, 3, 11, 7, 15];

    /// <summary>A carrier that isn't there, then one at each eighth of a turn; all together have a power of 1.</summary>
    private static readonly (float Re, float Im)[] Points =
    [
        (0, 0), .. Enumerable.Range(0, 8).Select(eighth => MathF.SinCos(eighth * MathF.PI / 4)).Select(at => (at.Cos / MathF.Sqrt(DabMode.Carriers), at.Sin / MathF.Sqrt(DabMode.Carriers))),
    ];

    private readonly int _id;
    private readonly string _label;
    private readonly FftPlan _fft = new(DabMode.Useful);
    private readonly byte[] _cifs = new byte[Depth * DabMode.CifBits]; // the coming sixteen, one bit per byte
    private readonly float[] _re = new float[DabMode.Useful];
    private readonly float[] _im = new float[DabMode.Useful];
    private List<Encoder> _stations = [];
    private long _cif;
    private int _nextFig;

    private sealed class Encoder(DabTestStation station, int subchannel, int start, int units, Protection protection)
    {
        public DabTestStation Station => station;
        public int Subchannel => subchannel;
        public int Start => start;
        public int Units => units;
        public Protection Protection => protection;
        public DabTestSound Sound { get; } = new(station);
        public byte[] SuperFrame = [];
        public int Part;
    }

    public DabTransmitter(int id, string label, params IEnumerable<DabTestStation> stations)
    {
        _id = id;
        _label = label;
        Change(stations);
    }

    /// <summary>Sends other stations from the next frame on (or the same with other settings).</summary>
    public void Change(params IEnumerable<DabTestStation> stations)
    {
        _stations = [];
        var start = 0;
        foreach (var station in stations)
        {
            int[] steps = station.ProfileB ? [27, 21, 18, 15] : [12, 8, 6, 4];
            var units = station.Bitrate / (station.ProfileB ? 32 : 8) * steps[station.Level - 1];
            var protection = Protection.Equal(station.ProfileB, station.Level, units) ?? throw new ArgumentException($"{station.Label}: no such protection.");
            _stations.Add(new Encoder(station, _stations.Count + 1, start, units, protection));
            start += units;
        }
        if (start > DabMode.Units) throw new ArgumentException("The stations don't fit in an ensemble.");
        _nextFig = 0;
    }

    /// <summary>Goes on as if this many CIFs were sent already (0–4999), as a transmitter that has been on for a while.</summary>
    public void SkipTo(int cif) => _cif = cif;

    /// <summary>
    /// The next 96 ms (<see cref="DabMode.Frame"/> samples), a null symbol first. The signal's power is about 1.
    /// </summary>
    public void Frame(Span<float> i, Span<float> q)
    {
        var bits = new byte[DabMode.DataSymbols * DabMode.SymbolBits];
        for (var n = 0; n < DabMode.Cifs; n++)
        {
            var fibs = Fibs(n);
            EnergyDispersal.Apply(fibs);
            ConvolutionalCode.Encode(fibs, Protection.Fic).CopyTo(bits, n * Protection.Fic.Positions.Length);
        }
        for (var n = 0; n < DabMode.Cifs; n++)
            NextCif(bits.AsSpan(DabMode.FicSymbols * DabMode.SymbolBits + n * DabMode.CifBits, DabMode.CifBits));

        i[..DabMode.Null].Clear();
        q[..DabMode.Null].Clear();
        // Phases in eighths of a turn: the reference symbol's quarters, then each symbol turns them on by an odd eighth.
        var phases = new int[DabMode.Useful];
        for (var bin = 0; bin < phases.Length; bin++) phases[bin] = DabMode.Reference[bin] < 0 ? -1 : 2 * DabMode.Reference[bin];
        for (var s = 0; s < DabMode.Symbols; s++)
        {
            if (s > 0)
            {
                var symbol = bits.AsSpan((s - 1) * DabMode.SymbolBits, DabMode.SymbolBits);
                for (var n = 0; n < DabMode.Carriers; n++)
                {
                    // 00, 10, 11 and 01 are at 45, 135, 225 and 315 degrees.
                    var turn = symbol[n + DabMode.Carriers] == 0 ? 1 + 2 * symbol[n] : 7 - 2 * symbol[n];
                    ref var phase = ref phases[DabMode.Bins[n]];
                    phase = (phase + turn) & 7;
                }
            }
            for (var bin = 0; bin < phases.Length; bin++) (_re[bin], _im[bin]) = Points[phases[bin] + 1];
            _fft.Inverse(_re, _im);
            var at = DabMode.Null + s * DabMode.Symbol;
            _re.AsSpan(DabMode.Useful - DabMode.Guard).CopyTo(i[at..]);
            _im.AsSpan(DabMode.Useful - DabMode.Guard).CopyTo(q[at..]);
            _re.CopyTo(i[(at + DabMode.Guard)..]);
            _im.CopyTo(q[(at + DabMode.Guard)..]);
        }
        _cif += DabMode.Cifs;
    }

    private long _sent; // CIFs in the ring

    private void NextCif(Span<byte> bits)
    {
        foreach (var e in _stations)
        {
            if (e.Part == 0) e.SuperFrame = e.Sound.Next();
            var frame = e.SuperFrame.AsSpan(e.Part * e.SuperFrame.Length / 5, e.SuperFrame.Length / 5).ToArray();
            e.Part = (e.Part + 1) % 5;
            EnergyDispersal.Apply(frame);
            var sent = ConvolutionalCode.Encode(frame, e.Protection);
            for (var d = 0; d < Depth; d++)
            {
                var place = _cifs.AsSpan((int)((_sent + Delays[d]) % Depth) * DabMode.CifBits + e.Start * DabMode.UnitBits, sent.Length);
                for (var b = d; b < sent.Length; b += Depth) place[b] = sent[b];
            }
        }
        var now = _cifs.AsSpan((int)(_sent % Depth) * DabMode.CifBits, DabMode.CifBits);
        now.CopyTo(bits);
        now.Clear();
        _sent++;
    }

    // ---- The FIC ----------------------------------------------------------------------------------------------------

    /// <summary>The three FIBs of a CIF: the ensemble's number in the first, then in turn everything there is to say.</summary>
    private byte[] Fibs(int cif)
    {
        var fibs = new byte[96];
        var figs = Figs();
        for (var n = 0; n < 3; n++)
        {
            var fib = fibs.AsSpan(n * 32, 32);
            var at = 0;
            if (n == 0 && cif == 0)
            {
                var count = (int)(_cif % 5000);
                byte[] first = [0x05, 0x00, (byte)(_id >> 8), (byte)_id, (byte)(count / 250), (byte)(count % 250)];
                first.CopyTo(fib);
                at = first.Length;
            }
            for (var tried = 0; tried < figs.Count && at + figs[_nextFig % figs.Count].Length <= 30; tried++)
            {
                var fig = figs[_nextFig++ % figs.Count];
                fig.CopyTo(fib[at..]);
                at += fig.Length;
            }
            if (at < 30) fib[at..30].Fill(0xFF); // the end
            Crc16.Ccitt.Append(fib);
        }
        return fibs;
    }

    private List<byte[]> Figs()
    {
        var figs = new List<byte[]> { Fig(1, [0x00, .. Id(_id), .. Name(_label)]) };
        foreach (var part in _stations.Chunk(5))
        {
            // Where the stations are, which service has which, what kind it is.
            figs.Add(Fig(0, [0x01, .. part.SelectMany(e =>
            {
                var value = (uint)e.Subchannel << 26 | (uint)e.Start << 16 | 0x8000 | (e.Station.ProfileB ? 0x1000u : 0) | (uint)(e.Station.Level - 1) << 10 | (uint)e.Units;
                return new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value };
            })]));
            figs.Add(Fig(0, [0x02, .. part.SelectMany(IEnumerable<byte> (e) => [.. Id((int)e.Station.Sid), 0x01, 63, (byte)(e.Subchannel << 2 | 2)])]));
            figs.Add(Fig(0, [0x11, .. part.SelectMany(IEnumerable<byte> (e) => [.. Id((int)e.Station.Sid), 0x00, (byte)e.Station.ProgrammeType])]));
        }
        foreach (var e in _stations)
        {
            figs.Add(Fig(1, [0x01, .. Id((int)e.Station.Sid), .. Name(e.Station.Label)]));
            // The slideshow (type 2) beside the sound, as blocks of type 12.
            if (e.Station.Slide is not null) figs.Add(Fig(0, [0x0D, .. Id((int)e.Station.Sid), 0x01, 0x00, 0x42, 0x0C, 0x3C]));
        }
        return figs;

        static byte[] Fig(int type, byte[] data) => [(byte)(type << 5 | data.Length), .. data];
        static byte[] Id(int id) => [(byte)(id >> 8), (byte)id];
        static byte[] Name(string text) => [.. DabText.ToLatin(text.PadRight(16)[..16]), 0xFF, 0x00];
    }
}

/// <summary>A made-up station's super frames: its tones or units, its text and picture.</summary>
internal sealed class DabTestSound
{
    private readonly DabTestStation _station;
    private readonly AacTone _tone;
    private readonly DabTestPad _pad;
    private int _unit;

    public DabTestSound(DabTestStation station)
    {
        _station = station;
        _tone = new AacTone(station.Format, station.Tones);
        _pad = new DabTestPad(station);
    }

    /// <summary>The next 120 ms.</summary>
    public byte[] Next()
    {
        var format = _station.Format;
        var words = _station.Bitrate / 8;
        var frame = new byte[words * ReedSolomon.Length];
        var end = words * ReedSolomon.Data;
        var at = 3 + (12 * (format.Units - 1) + 7) / 8;
        frame[2] = (byte)((format.Rate == 48000 ? 0x40 : 0) | (format.Sbr ? 0x20 : 0) | (format.Stereo ? 0x10 : 0) | (format.ParametricStereo ? 0x08 : 0));
        for (var u = 0; u < format.Units; u++)
        {
            if (u > 0)
            {
                var bit = 24 + 12 * (u - 1);
                for (var b = 0; b < 12; b++)
                    if ((at >> (11 - b) & 1) != 0) frame[(bit + b) / 8] |= (byte)(0x80 >> (bit + b) % 8);
            }
            var length = u == format.Units - 1 ? end - at : (end - at) / (format.Units - u);
            var unit = frame.AsSpan(at, length);
            var pad = _pad.Next(Math.Min(196, length / 2));
            byte[] head = [0x80, (byte)pad.Length, .. pad]; // a data element
            head.CopyTo(unit);
            var body = unit[head.Length..^2];
            if (_station.Units is { } units)
            {
                units[_unit].CopyTo(body);
                _unit = (_unit + 1) % units.Count;
            }
            else _tone.Next(body);
            Crc16.Ccitt.Append(unit);
            at += length;
        }
        var fire = Crc16.Fire.Of(frame.AsSpan(2, 9));
        (frame[0], frame[1]) = ((byte)(fire >> 8), (byte)fire);
        Span<byte> word = stackalloc byte[ReedSolomon.Length];
        for (var w = 0; w < words; w++)
        {
            for (var k = 0; k < word.Length; k++) word[k] = frame[k * words + w];
            ReedSolomon.Encode(word);
            for (var k = 0; k < word.Length; k++) frame[k * words + w] = word[k];
        }
        return frame;
    }
}

/// <summary>A made-up station's text and picture as PAD, over and over.</summary>
internal sealed class DabTestPad(DabTestStation station)
{
    private static ReadOnlySpan<byte> Lengths => [4, 6, 8, 12, 16, 24, 32, 48];
    private readonly Queue<(bool Slide, byte[] Group)> _queue = [];
    private (bool Slide, byte[] Group) _now;
    private int _at = -1;
    private string? _text;
    private int _toggle;
    private int _object;

    /// <summary>The PAD of an access unit: some of the current block, in the order it's sent (backwards).</summary>
    public byte[] Next(int most)
    {
        if (_at < 0)
        {
            if (_queue.Count == 0) Fill();
            if (_queue.Count == 0) return [0x00, 0x00];
            _now = _queue.Dequeue();
            _at = 0;
        }
        // Up to four parts: for a picture's block first how long it is, then as much of the block as fits.
        var list = new List<byte>();
        var data = new List<byte>();
        if (_at == 0 && _now.Slide)
        {
            byte[] length = [(byte)(_now.Group.Length >> 8), (byte)_now.Group.Length, 0, 0];
            Crc16.Ccitt.Append(length);
            list.Add(0 << 5 | 1);
            data.AddRange(length);
        }
        while (list.Count < 4 && _at >= 0)
        {
            var room = most - 2 - data.Count - list.Count - 2;
            if (room < Lengths[0]) break;
            var left = _now.Group.Length - _at;
            var size = 0;
            while (size < Lengths.Length - 1 && Lengths[size] < left && Lengths[size + 1] <= room) size++;
            list.Add((byte)(size << 5 | (_now.Slide ? 12 : 2) + (_at == 0 ? 0 : 1)));
            var part = new byte[Lengths[size]];
            var count = Math.Min(left, part.Length);
            _now.Group.AsSpan(_at, count).CopyTo(part);
            data.AddRange(part);
            _at = count == left ? -1 : _at + count;
        }
        if (list.Count < 4) list.Add(0); // the end of the list
        data.InsertRange(0, list);
        data.Reverse();
        return [.. data, 0x20, 0x02]; // any length, with a list
    }

    private void Fill()
    {
        if (station.Text is { } text)
        {
            if (text != _text) _toggle ^= 0x80;
            _text = text;
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            var pieces = bytes.Chunk(16).Take(8).ToList();
            for (var i = 0; i < pieces.Count; i++)
            {
                byte[] group = [(byte)(_toggle | (i == 0 ? 0x40 : 0) | (i == pieces.Count - 1 ? 0x20 : 0) | (pieces[i].Length - 1)), (byte)(i == 0 ? 0xF0 : i << 4), .. pieces[i], 0, 0];
                Crc16.Ccitt.Append(group);
                _queue.Enqueue((false, group));
            }
        }
        if (station.Slide is not { } slide) return;
        _object = _object % 0xFFFF + 1;
        var type = slide.ContentType == "image/png" ? 3 : 1;
        var size = slide.Bytes.Length;
        byte[] more = [0x05 | 0x80, 0, 0, 0, 0, 0x0C | 0xC0, 0x06, 0xF0, .. "slide"u8]; // to be shown at once, and its name
        var headerSize = 7 + more.Length;
        byte[] header = [(byte)(size >> 20), (byte)(size >> 12), (byte)(size >> 4), (byte)(size << 4 | headerSize >> 9), (byte)(headerSize >> 1), (byte)(headerSize << 7 | 2 << 1 | type >> 8), (byte)type, .. more];
        Pieces(3, header);
        Pieces(4, slide.Bytes);

        void Pieces(int kind, byte[] bytes)
        {
            var pieces = bytes.Chunk(400).ToList();
            for (var i = 0; i < pieces.Count; i++)
            {
                var number = i | (i == pieces.Count - 1 ? 0x8000 : 0);
                byte[] group =
                [
                    (byte)(0x70 | kind), (byte)(i % 16 << 4), (byte)(number >> 8), (byte)number, 0x12, (byte)(_object >> 8), (byte)_object,
                    (byte)(pieces[i].Length >> 8), (byte)pieces[i].Length, .. pieces[i], 0, 0,
                ];
                Crc16.Ccitt.Append(group);
                _queue.Enqueue((true, group));
            }
        }
    }
}
