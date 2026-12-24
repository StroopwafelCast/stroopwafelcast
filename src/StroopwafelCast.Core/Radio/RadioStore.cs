using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Radio;

public sealed record RadioScanEnsemble(string Channel, string Label, double Snr, ReceptionQuality Quality, int Stations)
{
    public SignalLevel Signal => SignalBars.Dab(Snr);
}

/// <summary>What a radio scan found, kept on the tuner source (JSON) for the admin.</summary>
public sealed record RadioScanSummary(DateTime At, int Stations, int Fm, int Dab, int Both, bool Cancelled, IReadOnlyList<RadioScanEnsemble> Ensembles);

/// <summary>Finished scans waiting for the database writer (<see cref="LiveTvQueue"/>, one writer).</summary>
public sealed class RadioInbox
{
    private readonly ConcurrentDictionary<Guid, RadioScanResult> _scans = new();

    public void Put(Guid sourceId, RadioScanResult result) => _scans[sourceId] = result;
    public RadioScanResult? Take(Guid sourceId) => _scans.TryRemove(sourceId, out var r) ? r : null;
}

/// <summary>
/// Writes a radio scan: FM and DAB+ merged into stations by their code (RDS PI = DAB SId; the DAB+ label wins over a
/// scrolling FM name), each with its receptions. Stations keep their id across rescans (by code, then frequency or
/// service, then name), so Hidden, Prefer FM, an admin's name and the logo stay. Slideshow pictures go to <see cref="RadioLogos"/>. Only what the scan could judge goes: an ensemble
/// (or FM) that didn't come in this time keeps its stations. Nothing found keeps everything.
/// </summary>
public sealed class RadioStore(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    RadioInbox inbox,
    RadioLogos logos,
    RadioPool pool,
    TimeProvider time,
    ILogger<RadioStore> logger)
{
    /// <summary>DAB+ this clean plays well: the sound breaks up under about 5.5 dB, and reception varies.</summary>
    public const double GoodSnr = 7;

    public const string Stopped = "The scan was stopped; the previous stations were kept.";

    public const string NothingFound =
        "No stations found. Check that the antenna is connected, or try it in another place.";

    private static readonly string[] Pty =
    [
        "", "News", "Current Affairs", "Information", "Sport", "Education", "Drama", "Culture", "Science", "Varied", "Pop Music",
        "Rock Music", "Easy Listening", "Light Classical", "Serious Classical", "Other Music", "Weather", "Finance", "Children's", "Social Affairs",
        "Religion", "Phone-in", "Travel", "Leisure", "Jazz", "Country", "National Music", "Oldies", "Folk", "Documentary", "", "",
    ];

    private sealed class Found
    {
        public int? ServiceId;
        public string? DabName;
        public string? FmName;
        public string? Group;
        public long? FmFrequency;
        public readonly List<RadioReception> Receptions = [];
        public readonly List<RadioSlide> Slides = [];
        public string Identity => ServiceId is { } sid ? $"pi:{sid:X4}" : $"fm:{FmFrequency}";
    }

    public async Task ApplyScanAsync(Guid sourceId, CancellationToken ct)
    {
        if (inbox.Take(sourceId) is not { } result) return;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var source = await db.RadioTunerSources.FirstOrDefaultAsync(s => s.Id == sourceId, ct);
        if (source is null) return;
        var now = time.GetUtcNow().UtcDateTime;
        if (result.CorrectionPpm is { } ppm) source.FrequencyCorrectionPpm = ppm;

        var found = new Dictionary<string, Found>();
        foreach (var ensemble in result.Dab)
        {
            var quality = ensemble.Snr >= GoodSnr ? ReceptionQuality.Good : ReceptionQuality.Weak;
            foreach (var service in ensemble.Services)
            {
                var key = $"pi:{service.Sid & 0xFFFF:X4}";
                var entry = found.TryGetValue(key, out var e) ? e : found[key] = new Found { ServiceId = service.Sid & 0xFFFF };
                entry.DabName ??= service.Label;
                entry.Group ??= service.Pty;
                entry.Slides.AddRange(service.Slides ?? []);
                entry.Receptions.Add(new RadioReception
                {
                    Band = RadioBand.Dab, FrequencyHz = ensemble.FrequencyHz, Label = ensemble.Channel, EnsembleId = ensemble.Id,
                    EnsembleLabel = Limit(ensemble.Label, 64), SignalDb = ensemble.Snr, Quality = quality, LastSeenAt = now,
                });
            }
        }
        foreach (var fm in result.Fm)
        {
            var key = fm.Pi is { } pi ? $"pi:{pi:X4}" : $"fm:{fm.FrequencyHz}";
            var entry = found.TryGetValue(key, out var e) ? e : found[key] = new Found { ServiceId = fm.Pi, FmFrequency = fm.FrequencyHz };
            entry.FmFrequency ??= fm.FrequencyHz;
            if (!fm.DynamicName) entry.FmName ??= fm.Name;
            if (fm.Pty is { } pty and > 0 and < 30) entry.Group ??= Pty[pty];
            // The same station on two FM frequencies (two masts): the stronger one.
            var earlier = entry.Receptions.FirstOrDefault(r => r.Band == RadioBand.Fm);
            if (earlier is not null && (earlier.SignalDb ?? 0) >= fm.SignalDb) continue;
            if (earlier is not null) entry.Receptions.Remove(earlier);
            entry.Receptions.Add(new RadioReception
            {
                Band = RadioBand.Fm, FrequencyHz = fm.FrequencyHz, Label = (fm.FrequencyHz / 1e6).ToString("0.0#", CultureInfo.InvariantCulture) + " MHz",
                SignalDb = fm.SignalDb, Quality = ReceptionQuality.Good, LastSeenAt = now,
            });
        }

        if (found.Count == 0)
        {
            // Nothing (a stopped scan, no antenna): the stations stay.
            source.LastScanAt = now;
            source.LastError = result.Problem ?? (result.Cancelled ? Stopped : NothingFound);
            await db.SaveChangesAsync(ct);
            return;
        }

        var existing = await db.RadioStations.Where(s => s.RadioTunerSourceId == sourceId).ToListAsync(ct);
        var entries = found.Values.ToList();
        var matches = ChannelMatcher.Match(
            existing.Select(s => (s.Id, new ChannelIdentity(s.TvgId, s.StreamUrl, s.SourceName ?? s.Name))).ToList(),
            entries.Select(e => new ChannelIdentity(e.ServiceId is null ? null : e.Identity, e.Identity, Name(e))).ToList());
        var byId = existing.ToDictionary(s => s.Id);
        var kept = new HashSet<Guid>();
        var slides = new List<(Guid Station, RadioSlide Slide)>();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            RadioStation station;
            if (matches[i] is { } id) station = byId[id];
            else
            {
                station = new RadioStation { RadioTunerSourceId = sourceId, Name = Name(entry), StreamUrl = entry.Identity };
                db.RadioStations.Add(station);
            }
            kept.Add(station.Id);
            station.SourceName = Limit(Name(entry), 256)!;
            if (!station.NameLocked) station.Name = station.SourceName;
            station.StreamUrl = entry.Identity;
            station.TvgId = entry.ServiceId is null ? null : entry.Identity;
            station.ServiceId = entry.ServiceId;
            station.SourceGroup = Limit(entry.Group, 256);
            if (!station.GroupLocked) station.Group = station.SourceGroup;
            station.LastSeenAt = now;
            foreach (var r in entry.Receptions) r.StationId = station.Id;
            slides.AddRange(entry.Slides.Select(s => (station.Id, s)));
        }
        await db.SaveChangesAsync(ct);

        // Only what this scan could judge is replaced: receptions on an ensemble it decoded (or FM, if it heard any).
        // An ensemble that didn't come in this time (reception varies) keeps its stations and their receptions.
        var decoded = result.Dab.Select(d => d.Channel).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var heardFm = result.Fm.Count > 0;
        bool Judged(RadioReception r) => !result.Cancelled && (r.Band == RadioBand.Dab ? decoded.Contains(r.Label) : heardFm);
        var existingIds = existing.Select(e => e.Id).ToList();
        var old = await db.RadioReceptions.Where(r => existingIds.Contains(r.StationId)).ToListAsync(ct);
        var replaced = old.Where(r => kept.Contains(r.StationId) && (Judged(r) || entries.Any(e => e.Receptions.Any(n => n.StationId == r.StationId
            && n.Band == r.Band && (n.Band == RadioBand.Fm || n.Label == r.Label))))).ToList();
        db.RadioReceptions.RemoveRange(replaced);
        db.RadioReceptions.AddRange(entries.SelectMany(e => e.Receptions));
        var gone = existing.Where(s => !kept.Contains(s.Id)).ToList();
        var missed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var station in gone)
        {
            var receptions = old.Where(r => r.StationId == station.Id).ToList();
            if (receptions.Count > 0 && receptions.All(Judged)) db.RadioStations.Remove(station);
            else foreach (var r in receptions.Where(r => !Judged(r))) missed.Add(r.Band == RadioBand.Dab ? "DAB+ " + r.Label : "FM");
        }

        var both = entries.Count(e => e.Receptions.Any(r => r.Band == RadioBand.Fm) && e.Receptions.Any(r => r.Band == RadioBand.Dab));
        var summary = new RadioScanSummary(now, entries.Count, entries.Count(e => e.Receptions.Any(r => r.Band == RadioBand.Fm)),
            entries.Count(e => e.Receptions.Any(r => r.Band == RadioBand.Dab)), both, result.Cancelled,
            result.Dab.Select(d => new RadioScanEnsemble(d.Channel, d.Label, d.Snr, d.Snr >= GoodSnr ? ReceptionQuality.Good : ReceptionQuality.Weak,
                d.Services.Count)).ToList());
        source.ScanSummaryJson = JsonSerializer.Serialize(summary);
        source.LastScanAt = now;
        source.LastError = result.Problem ?? (result.Cancelled ? "The scan was stopped; what it found so far was added."
            : missed.Count > 0 ? $"{string.Join(", ", missed.Order())} didn't come in this time; its stations were kept." : null);
        await db.SaveChangesAsync(ct);
        source.StationCount = await db.RadioStations.CountAsync(s => s.RadioTunerSourceId == sourceId, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        logger.LogInformation("Radio scan of {Tuner}: {Stations} stations (FM {Fm}, DAB+ {Dab}, both {Both})",
            source.Name, entries.Count, summary.Fm, summary.Dab, both);

        // Logos from the slideshow pictures the scan saw (we are the writer: applied now).
        foreach (var (station, slide) in slides) logos.Saw(station, slide, queue: false);
        if (slides.Count > 0) await logos.ApplyAsync(ct);
    }

    /// <summary>Stores the frequency corrections the sticks learned while listening (the writer runs this).</summary>
    public async Task SaveCorrectionsAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        foreach (var source in await db.RadioTunerSources.ToListAsync(ct))
            if (pool.CorrectionOf(source.DeviceKey) is { } ppm && ppm != source.FrequencyCorrectionPpm)
                source.FrequencyCorrectionPpm = ppm;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The DAB+ label (16 characters, steady), else the FM name, else "FM 98.9".</summary>
    private static string Name(Found e) =>
        e.DabName ?? e.FmName ?? (e.FmFrequency is { } f ? "FM " + (f / 1e6).ToString("0.0#", CultureInfo.InvariantCulture) : $"Station {e.ServiceId:X4}");

    public static RadioScanSummary? Summary(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<RadioScanSummary>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Limit(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}
