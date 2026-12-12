using System.Security.Cryptography;
using StroopwafelCast.Core.LiveTv;

namespace StroopwafelCast.Core.Radio;

/// <summary>A now-playing text and when it started (UTC).</summary>
public sealed record NowPlayingEntry(DateTime At, string Text);

/// <summary>A slideshow picture a station sent (DAB+), with a hash of its contents (for its URL, and to tell pictures apart).</summary>
public sealed record RadioSlide(byte[] Bytes, string ContentType, string Hash, DateTime At)
{
    public static RadioSlide Of(byte[] bytes, string contentType, DateTime at) =>
        new(bytes, contentType, Convert.ToHexStringLower(SHA256.HashData(bytes).AsSpan(0, 4)), at);
}

/// <summary>
/// What a station says it plays (ICY StreamTitle, RDS RadioText, DAB+ DLS) over the last two hours, dated, so a player
/// that rewound shows what was on at that moment; and the last slide.
/// </summary>
public sealed class NowPlaying
{
    private static readonly TimeSpan Keep = TimeSpan.FromHours(2);
    private readonly Lock _gate = new();
    private readonly List<NowPlayingEntry> _entries = [];
    private RadioSlide? _slide;
    private (SignalLevel, DateTime)? _signal;

    public void Add(string? text, DateTime at)
    {
        text = Clean(text);
        if (text is null) return;
        lock (_gate)
        {
            if (_entries.Count > 0 && _entries[^1].Text == text) return;
            var entry = new NowPlayingEntry(at, text);
            _entries.Add(entry);
            _entries.RemoveAll(e => e != entry && at - e.At > Keep);
            if (_entries.Count > 200) _entries.RemoveRange(0, _entries.Count - 200);
        }
    }

    public IReadOnlyList<NowPlayingEntry> Entries
    {
        get
        {
            lock (_gate) return [.. _entries];
        }
    }

    public string? Latest
    {
        get
        {
            lock (_gate) return _entries.Count == 0 ? null : _entries[^1].Text;
        }
    }

    /// <summary>What was on at <paramref name="at"/>: the last text from before it, else the first (it came in a little after the sound it's about).</summary>
    public string? TextAt(DateTime at)
    {
        lock (_gate)
        {
            if (_entries.Count == 0) return null;
            var text = _entries[0].Text;
            foreach (var entry in _entries)
            {
                if (entry.At > at) break;
                text = entry.Text;
            }
            return text;
        }
    }

    public RadioSlide? Slide
    {
        get
        {
            lock (_gate) return _slide;
        }
    }

    /// <summary>The reception while a radio stick plays it (FM quality, DAB+ SNR), with when it was read; null for internet stations.</summary>
    public (SignalLevel Level, DateTime At)? Signal
    {
        get
        {
            lock (_gate) return _signal;
        }
    }

    public void SetSignal(SignalLevel level, DateTime at)
    {
        lock (_gate) _signal = (level, at);
    }

    /// <summary>A different picture came in (the station's logo comes from these: <see cref="RadioLogos"/>).</summary>
    public event Action<RadioSlide>? SlideChanged;

    public void SetSlide(byte[] bytes, string contentType, DateTime at)
    {
        var slide = RadioSlide.Of(bytes, contentType, at);
        lock (_gate)
        {
            if (_slide?.Hash == slide.Hash) return;
            _slide = slide;
        }
        SlideChanged?.Invoke(slide);
    }

    private static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var cleaned = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return cleaned.Length > 256 ? cleaned[..256] : cleaned;
    }
}
