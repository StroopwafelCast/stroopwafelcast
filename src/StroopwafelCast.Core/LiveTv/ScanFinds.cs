using System.Collections.Concurrent;

namespace StroopwafelCast.Core.LiveTv;

/// <summary>
/// What each tuner's scan found (<typeparamref name="TFound"/>), until an admin added some of it or closed the list. Only in
/// memory: a list nobody looked at for <see cref="KeptFor"/> (a phone that locked and never came back) is gone.
/// </summary>
public abstract class ScanFinds<TFound>(TimeProvider time, TFound nothing) where TFound : class
{
    public static readonly TimeSpan KeptFor = TimeSpan.FromMinutes(15);

    private sealed record Entry(TFound Found, DateTimeOffset LookedAt);

    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();

    /// <summary>A scan starts, with an empty list.</summary>
    public void Start(Guid sourceId) => _entries[sourceId] = new Entry(nothing, time.GetUtcNow());

    /// <summary>What the scan has now; nothing when its list was closed.</summary>
    public void Update(Guid sourceId, TFound found)
    {
        while (_entries.TryGetValue(sourceId, out var entry) && !_entries.TryUpdate(sourceId, entry with { Found = found }, entry)) { }
    }

    /// <summary>The list for an admin who looks at it; null without one.</summary>
    /// <param name="scanning">A list doesn't get old while its scan runs.</param>
    public TFound? Look(Guid sourceId, bool scanning = false)
    {
        if (!_entries.TryGetValue(sourceId, out var entry)) return null;
        var now = time.GetUtcNow();
        if (!scanning && now - entry.LookedAt > KeptFor)
        {
            _entries.TryRemove(new KeyValuePair<Guid, Entry>(sourceId, entry));
            return null;
        }
        _entries.TryUpdate(sourceId, entry with { LookedAt = now }, entry);
        return entry.Found;
    }

    public void Drop(Guid sourceId) => _entries.TryRemove(sourceId, out _);
}
