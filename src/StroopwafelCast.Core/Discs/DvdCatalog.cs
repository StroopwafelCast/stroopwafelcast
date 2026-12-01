using System.Collections.Concurrent;

namespace StroopwafelCast.Core.Discs;

/// <summary>
/// Opened discs by path and stamp (size and time): reading the info files costs ~10 ms locally but more over a NAS,
/// and playback, the menu and its preparation all ask for the same disc. A changed copy gets a new stamp.
/// </summary>
public sealed class DvdCatalog
{
    private const int Keep = 16;

    private sealed record Entry(string Stamp, DvdSource Source, DvdDisc Disc, DateTime UsedAt);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>The disc at <paramref name="path"/>; throws <see cref="DvdException"/> or an I/O exception.</summary>
    public (DvdSource Source, DvdDisc Disc) Get(string path, long size, DateTime modified)
    {
        var stamp = Stamp(size, modified);
        if (_entries.TryGetValue(path, out var cached) && cached.Stamp == stamp)
        {
            _entries[path] = cached with { UsedAt = DateTime.UtcNow };
            return (cached.Source, cached.Disc);
        }
        var source = DvdSource.Open(path);
        var disc = IfoReader.Read(source);
        _entries[path] = new Entry(stamp, source, disc, DateTime.UtcNow);
        if (_entries.Count > Keep)
            foreach (var old in _entries.OrderBy(e => e.Value.UsedAt).Take(_entries.Count - Keep).ToList())
                _entries.TryRemove(old);
        return (source, disc);
    }

    /// <summary>A short stamp of a disc's size and time: names its prepared files.</summary>
    public static string Stamp(long size, DateTime modified) => $"{size:x}-{modified.Ticks:x}";
}
