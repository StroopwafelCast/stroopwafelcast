using System.Collections.Concurrent;
using System.Globalization;
using StroopwafelCast.Core.LiveTv.Tuners.Si;

namespace StroopwafelCast.Core.LiveTv.Tuners;

/// <summary>The guide channel id of a tuner service: its DVB triplet (the tuner channel's tvg-id).</summary>
public static class DvbIds
{
    public static string Triplet(int originalNetworkId, int transportStreamId, int serviceId) => $"{originalNetworkId}.{transportStreamId}.{serviceId}";

    /// <summary>The stable identity of a tuner channel across rescans (a multiplex can move and change its TSID).</summary>
    public static string StreamKey(int originalNetworkId, int serviceId) => $"dvb:{originalNetworkId}.{serviceId}";

    /// <summary>
    /// An id made unique by the multiplex's frequency ("8720.2310.740@618"): for services whose ids repeat on another
    /// frequency with other programmes (KPN's regional slots carry each region's own broadcaster under the same ids).
    /// </summary>
    public static string OnFrequency(string id, long frequencyHz) =>
        id + "@" + (frequencyHz / 1e6).ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>
/// Programmes of one service from the air, keyed by its triplet; <c>FrequencyHz</c>: the multiplex they were received
/// on when they describe its own services (EIT actual), null for other multiplexes' (EIT other).
/// </summary>
public sealed record ServiceEvents(string XmltvId, IReadOnlyList<EitEvent> Events, long? FrequencyHz = null);

/// <summary>
/// Collects EIT sections (present/following and schedule, this and other multiplexes) from a multiplex's packets:
/// events per service, newest version wins, an event id seen again replaces the old one. <see cref="LastNew"/> says
/// when a section not seen before last arrived, so a guide grab can stop once the carousel only repeats. Events about
/// the multiplex's own services are kept apart from other multiplexes' (the same ids can mean another channel there).
/// </summary>
public sealed class EitCollector(long frequencyHz)
{
    private readonly SectionAssembler _assembler = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<(string Triplet, bool Actual), Dictionary<int, EitEvent>> _events = new();
    private readonly HashSet<(string, byte, int, int)> _seen = new();
    private readonly HashSet<(string, bool)> _changed = new();

    public DateTime LastNew { get; private set; } = DateTime.UtcNow;

    public int Sections { get; private set; }

    /// <summary>Feed one packet of PID 0x12.</summary>
    public void Push(ReadOnlySpan<byte> packet) => _assembler.Push(packet, Section);

    private void Section(ReadOnlyMemory<byte> memory)
    {
        var s = memory.Span;
        if (!Eit.IsEit(s[0])) return;
        Eit eit;
        try
        {
            eit = Eit.Parse(s);
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            return;
        }
        var triplet = DvbIds.Triplet(eit.OriginalNetworkId, eit.TransportStreamId, eit.ServiceId);
        var key = (triplet, eit.IsActual);
        lock (_gate)
        {
            Sections++;
            if (_seen.Add((triplet, eit.TableId, eit.Version, eit.SectionNumber))) LastNew = DateTime.UtcNow;
            if (!_events.TryGetValue(key, out var events)) _events[key] = events = new Dictionary<int, EitEvent>();
            foreach (var e in eit.Events)
            {
                if (e.Title is null || e.Duration <= TimeSpan.Zero) continue;
                if (events.TryGetValue(e.EventId, out var old) && old.StartUtc == e.StartUtc && old.Duration == e.Duration && old.Title == e.Title
                    && old.ShortText == e.ShortText && old.ExtendedText == e.ExtendedText) continue;
                events[e.EventId] = e;
                _changed.Add(key);
            }
        }
    }

    /// <summary>The services whose events changed since the last take, with all their events.</summary>
    public IReadOnlyList<ServiceEvents> TakeChanged()
    {
        lock (_gate)
        {
            var result = _changed.Select(k => new ServiceEvents(k.Item1, _events[k].Values.OrderBy(e => e.StartUtc).ToList(),
                k.Item2 ? frequencyHz : null)).ToList();
            _changed.Clear();
            return result;
        }
    }

    /// <summary>The content descriptor's first level as a category, like XMLTV guides name them.</summary>
    public static string? Genre(int nibbles) => (nibbles >> 4) switch
    {
        0x1 => "Movie / Drama",
        0x2 => "News",
        0x3 => "Show",
        0x4 => "Sports",
        0x5 => "Children",
        0x6 => "Music",
        0x7 => "Arts / Culture",
        0x8 => "Social / Political",
        0x9 => "Education / Science",
        0xA => "Leisure",
        _ => null,
    };
}

/// <summary>
/// Results the tuner side hands to <see cref="LiveTvQueue"/> jobs, which do every database write (one writer, so a
/// tuner never races a remap): a finished scan, and guide events waiting to be written, per tuner source.
/// </summary>
public sealed class TunerInbox
{
    private readonly ConcurrentDictionary<Guid, (TunerScanResult Result, IReadOnlySet<string> Add)> _scans = new();
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, ServiceEvents>> _guides = new();

    /// <param name="add">The channels an admin picked from it (<see cref="FoundChannel.Key"/>); without any, it updates the ones there are.</param>
    public void PutScan(Guid sourceId, TunerScanResult result, IReadOnlySet<string>? add = null) => _scans[sourceId] = (result, add ?? new HashSet<string>());

    public bool TakeScan(Guid sourceId, out (TunerScanResult Result, IReadOnlySet<string> Add) scan) => _scans.TryRemove(sourceId, out scan);

    public bool HasScan(Guid sourceId) => _scans.ContainsKey(sourceId);

    /// <summary>Adds events; a service's newer list replaces an older one that hasn't been written yet.</summary>
    public void PutGuide(Guid sourceId, IEnumerable<ServiceEvents> events)
    {
        var pending = _guides.GetOrAdd(sourceId, _ => new ConcurrentDictionary<string, ServiceEvents>());
        foreach (var e in events) pending[e.XmltvId + "@" + e.FrequencyHz] = e;
    }

    public IReadOnlyList<ServiceEvents> TakeGuide(Guid sourceId) =>
        _guides.TryRemove(sourceId, out var pending) ? [.. pending.Values] : [];
}
