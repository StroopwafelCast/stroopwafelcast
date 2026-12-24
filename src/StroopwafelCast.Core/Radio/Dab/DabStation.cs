namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>
/// One station of an ensemble, from its 24 ms pieces: the sound, the running text and the slideshow. DAB+ becomes 16-bit stereo at
/// 48 kHz; classic DAB stays the MP2 it is (ffmpeg plays that).
/// </summary>
/// <param name="onSound">Gets the sound (bytes to keep); null when only the text and pictures are wanted, which saves the decoding.</param>
public sealed class DabStation(Action<byte[]>? onSound) : IDisposable
{
    private const int Smallest = 24; // bytes of 24 ms: 8 kbit/s

    private readonly DabPad _pad = new();
    private readonly List<byte> _pcm = [];
    private DabSuperFrame? _frames;
    private DabSound? _sound;
    private bool? _plus;

    /// <summary>The slideshow's type, from the ensemble.</summary>
    public int SlideshowType { get => _pad.SlideshowType; set => _pad.SlideshowType = value; }

    public string? Text => _pad.Text;
    public (byte[] Bytes, string ContentType)? Slide => _pad.Slide;

    /// <summary>How many pictures came.</summary>
    public int Slides => _pad.Slides;

    /// <summary>Whether it's DAB+ (true) or classic DAB, once data came.</summary>
    public bool? Plus => _plus;

    /// <summary>Access units (or MP2 frames) that were right and that were damaged.</summary>
    public (long Good, long Bad) Units => _frames is { } f ? (f.UnitsGood, f.UnitsBad) : (_good, _bad);

    /// <summary>
    /// How much of the sound so far was right (0 to 1), damaged or never found; null in its first 0.6 s, when there is too
    /// little to say.
    /// </summary>
    public double? SoundRight
    {
        get
        {
            if (_pieces < 25) return null;
            // A super frame is five pieces of 24 ms; one that can't even be found isn't counted as damaged.
            if (_frames is { } f) return f.Format is { } format ? Math.Min(1, (double)f.UnitsGood / format.Units / (_pieces / 5.0)) : 0;
            return (double)_good / (_good + _bad);
        }
    }

    private long _pieces, _good, _bad;
    private bool _halfRate, _secondHalf;

    public void Add(bool plus, ReadOnlyMemory<byte> data)
    {
        _plus = plus;
        _pieces++;
        if (!plus)
        {
            AddFrame(data.Span);
            return;
        }
        _frames ??= new DabSuperFrame(Unit);
        _frames.Add(data.Span);
        if (_pcm.Count == 0) return;
        onSound!([.. _pcm]);
        _pcm.Clear();
    }

    private void Unit(DabSoundFormat format, ReadOnlyMemory<byte> unit)
    {
        if (!unit.IsEmpty) _pad.AddUnit(unit.Span);
        if (onSound is not null) (_sound ??= new DabSound()).Decode(format, unit.Span, _pcm);
    }

    /// <summary>A classic DAB frame, when its header is right (it has no checksum over the sound).</summary>
    private void AddFrame(ReadOnlySpan<byte> frame)
    {
        // Sync, layer II; at half the rate (24 kHz) a frame takes two pieces, of which the second has no header.
        var header = frame.Length >= Smallest && frame[0] == 0xFF && (frame[1] & 0xF6) == 0xF4 && frame[2] >> 4 is > 0 and < 15;
        var half = frame.Length >= Smallest && _good > 0 && _halfRate && !_secondHalf;
        if (header) (_halfRate, _secondHalf) = ((frame[1] & 0x08) == 0, false);
        else if (half) _secondHalf = true;
        else
        {
            _bad++;
            return;
        }
        _good++;
        onSound?.Invoke(frame.ToArray());
        if (_halfRate && !_secondHalf) return; // the PAD is at the end of the whole
        // The sound's own checksums before it: two bytes under 56 kbit/s a channel at 48 kHz, else four.
        var channels = !_halfRate && frame[3] >> 6 == 3 ? 1 : 2;
        _pad.AddFrame(frame, !_halfRate && frame.Length / 3 / channels < 56 ? 2 : 4);
    }

    public void Dispose() => _sound?.Dispose();
}
