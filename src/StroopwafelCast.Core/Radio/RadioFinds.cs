using System.Collections.Concurrent;
using System.Globalization;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;

namespace StroopwafelCast.Core.Radio;

/// <summary>Where a scan heard a station.</summary>
/// <param name="NoSound">DAB+: the station is in the ensemble's list, but its sound didn't come through.</param>
public sealed record FoundReception(RadioBand Band, long FrequencyHz, string Label, int? EnsembleId, string? EnsembleLabel, double SignalDb,
    ReceptionQuality Quality, bool NoSound)
{
    public RadioReception ToEntity(Guid stationId, DateTime now) => new()
    {
        StationId = stationId, Band = Band, FrequencyHz = FrequencyHz, Label = Label, EnsembleId = EnsembleId, EnsembleLabel = EnsembleLabel,
        SignalDb = SignalDb, Quality = Quality, LastSeenAt = now,
    };
}

/// <summary>
/// A station a scan found: FM and DAB+ merged by their code (RDS PI = DAB SId). The DAB+ label (16 characters, steady) wins
/// over a scrolling FM name.
/// </summary>
public sealed class FoundStation
{
    private static readonly string[] Pty =
    [
        "", "News", "Current Affairs", "Information", "Sport", "Education", "Drama", "Culture", "Science", "Varied", "Pop Music",
        "Rock Music", "Easy Listening", "Light Classical", "Serious Classical", "Other Music", "Weather", "Finance", "Children's", "Social Affairs",
        "Religion", "Phone-in", "Travel", "Leisure", "Jazz", "Country", "National Music", "Oldies", "Folk", "Documentary", "", "",
    ];

    private string? _dabName, _fmName;
    private long? _fmFrequency;

    public int? ServiceId { get; private init; }
    public string? Group { get; private set; }
    public List<FoundReception> Receptions { get; } = [];
    public List<RadioSlide> Slides { get; } = [];

    /// <summary>What the station is known by over scans, also in the list to pick from: <c>pi:8201</c> or <c>fm:98900000</c>.</summary>
    public string Key => ServiceId is { } sid ? $"pi:{sid:X4}" : $"fm:{_fmFrequency}";

    public string Name => Limit(_dabName ?? _fmName ?? (_fmFrequency is { } f ? "FM " + Mhz(f) : $"Station {ServiceId:X4}"), 256)!;
    public ChannelIdentity Identity => new(ServiceId is null ? null : Key, Key, Name);

    /// <summary>It's only on DAB+, and its sound came through nowhere.</summary>
    public bool NoSound => Receptions.Count > 0 && Receptions.All(r => r.NoSound);

    public static List<FoundStation> Of(RadioScanResult result)
    {
        var found = new Dictionary<string, FoundStation>();
        FoundStation Get(int? code, long? frequency) => found.TryGetValue(code is { } c ? $"pi:{c:X4}" : $"fm:{frequency}", out var station) ? station
            : found[code is { } n ? $"pi:{n:X4}" : $"fm:{frequency}"] = new FoundStation { ServiceId = code, _fmFrequency = frequency };

        foreach (var ensemble in result.Dab)
            foreach (var service in ensemble.Services)
            {
                var station = Get(service.Sid & 0xFFFF, null);
                station._dabName ??= service.Label;
                station.Group ??= Limit(service.Pty, 256);
                station.Slides.AddRange(service.Slides ?? []);
                station.Receptions.Add(new FoundReception(RadioBand.Dab, ensemble.FrequencyHz, ensemble.Channel, ensemble.Id, Limit(ensemble.Label, 64),
                    ensemble.Snr, ensemble.Snr >= RadioStore.GoodSnr ? ReceptionQuality.Good : ReceptionQuality.Weak, service.NoSound));
            }
        foreach (var fm in result.Fm)
        {
            var station = Get(fm.Pi, fm.FrequencyHz);
            station._fmFrequency ??= fm.FrequencyHz;
            if (!fm.DynamicName) station._fmName ??= fm.Name;
            if (fm.Pty is { } pty and > 0 and < 30) station.Group ??= Pty[pty];
            // The same station on two FM frequencies (two masts): the stronger one.
            var earlier = station.Receptions.FirstOrDefault(r => r.Band == RadioBand.Fm);
            if (earlier is not null && earlier.SignalDb >= fm.SignalDb) continue;
            if (earlier is not null) station.Receptions.Remove(earlier);
            station.Receptions.Add(new FoundReception(RadioBand.Fm, fm.FrequencyHz, Mhz(fm.FrequencyHz) + " MHz", null, null, fm.SignalDb, ReceptionQuality.Good, false));
        }
        return [.. found.Values];
    }

    private static string Mhz(long hz) => (hz / 1e6).ToString("0.0#", CultureInfo.InvariantCulture);
    private static string? Limit(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}

/// <summary>What a tuner's scan found so far, for the admin to pick from.</summary>
/// <param name="Complete">Every channel was looked at: only logos are still coming in.</param>
public sealed record RadioFound(IReadOnlyList<FoundStation> Stations, bool Complete, string? Problem);

/// <summary>
/// The stations each tuner's scan found, until an admin added some or closed the list. Only in memory: a list nobody looked
/// at for <see cref="KeptFor"/> (a phone that locked and never came back) is gone.
/// </summary>
public sealed class RadioFinds(TimeProvider time)
{
    public static readonly TimeSpan KeptFor = TimeSpan.FromMinutes(15);

    private sealed record Entry(RadioFound Found, DateTimeOffset LookedAt);

    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();

    /// <summary>A scan starts, with an empty list.</summary>
    public void Start(Guid sourceId) => _entries[sourceId] = new Entry(new RadioFound([], false, null), time.GetUtcNow());

    /// <summary>What the scan has now; nothing when its list was closed.</summary>
    public void Update(Guid sourceId, RadioFound found)
    {
        while (_entries.TryGetValue(sourceId, out var entry) && !_entries.TryUpdate(sourceId, entry with { Found = found }, entry)) { }
    }

    /// <summary>The list for an admin who looks at it; null without one.</summary>
    /// <param name="scanning">A list doesn't get old while its scan runs.</param>
    public RadioFound? Look(Guid sourceId, bool scanning = false)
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
