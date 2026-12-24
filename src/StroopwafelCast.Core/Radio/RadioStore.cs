using System.Collections.Concurrent;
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
/// What a radio scan does with a tuner's stations (<see cref="FoundStation"/>). It updates the ones the tuner has: they keep their
/// id across rescans (by code, then frequency or service, then name), so an admin's edits and logo stay. New ones wait in
/// <see cref="RadioFinds"/> until an admin adds them. A scan never removes a station. Slideshow pictures go to <see cref="RadioLogos"/>.
/// </summary>
public sealed class RadioStore(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    RadioInbox inbox,
    RadioFinds finds,
    RadioLogos logos,
    RadioPool pool,
    TimeProvider time,
    ILogger<RadioStore> logger)
{
    /// <summary>DAB+ this clean plays well: the sound breaks up under about 5.5 dB, and reception varies.</summary>
    public const double GoodSnr = 7;

    public const string Stopped = "The scan was stopped before it found a station.";

    public const string NothingFound =
        "No stations found. Check that the antenna is connected, or try it in another place.";

    public async Task ApplyScanAsync(Guid sourceId, CancellationToken ct)
    {
        if (inbox.Take(sourceId) is not { } result) return;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var source = await db.RadioTunerSources.FirstOrDefaultAsync(s => s.Id == sourceId, ct);
        if (source is null) return;
        var now = time.GetUtcNow().UtcDateTime;
        if (result.CorrectionPpm is { } ppm) source.FrequencyCorrectionPpm = ppm;

        var entries = FoundStation.Of(result);
        if (entries.Count == 0)
        {
            // Nothing (a stopped scan, no antenna): the stations stay.
            source.LastScanAt = now;
            source.LastError = result.Problem ?? (result.Cancelled ? Stopped : NothingFound);
            await db.SaveChangesAsync(ct);
            finds.Update(sourceId, new RadioFound([], true, source.LastError));
            return;
        }

        var existing = await db.RadioStations.Where(s => s.RadioTunerSourceId == sourceId).ToListAsync(ct);
        var matches = Match(existing, entries);
        var byId = existing.ToDictionary(s => s.Id);
        var known = new List<(RadioStation Station, FoundStation Found)>();
        for (var i = 0; i < entries.Count; i++)
            if (matches[i] is { } id) known.Add((byId[id], entries[i]));
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var (station, entry) in known) Fill(station, entry, now);

        // Only what this scan could judge is replaced: receptions on an ensemble it decoded (or FM, if it heard any).
        var decoded = result.Dab.Select(d => d.Channel).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var heardFm = result.Fm.Count > 0;
        bool Judged(RadioReception r) => !result.Cancelled && (r.Band == RadioBand.Dab ? decoded.Contains(r.Label) : heardFm);
        var existingIds = existing.Select(e => e.Id).ToList();
        var old = (await db.RadioReceptions.Where(r => existingIds.Contains(r.StationId)).ToListAsync(ct)).ToLookup(r => r.StationId);
        foreach (var (station, entry) in known)
        {
            db.RadioReceptions.RemoveRange(old[station.Id].Where(r => Judged(r)
                || entry.Receptions.Any(n => n.Band == r.Band && (n.Band == RadioBand.Fm || n.Label == r.Label))));
            db.RadioReceptions.AddRange(entry.Receptions.Select(r => r.ToEntity(station.Id, now)));
        }

        // A station it didn't hear stays: someone chose it, and reception varies.
        var missed = existing.Except(known.Select(k => k.Station)).ToList();
        var missedOn = missed.SelectMany(s => old[s.Id]).Where(r => !Judged(r)).Select(r => r.Band == RadioBand.Dab ? "DAB+ " + r.Label : "FM").Distinct().Order().ToList();
        var missedNames = missed.Where(s => old[s.Id].All(Judged)).Select(s => s.Name).Order().ToList();

        var both = entries.Count(e => e.Receptions.Any(r => r.Band == RadioBand.Fm) && e.Receptions.Any(r => r.Band == RadioBand.Dab));
        var summary = new RadioScanSummary(now, entries.Count, entries.Count(e => e.Receptions.Any(r => r.Band == RadioBand.Fm)),
            entries.Count(e => e.Receptions.Any(r => r.Band == RadioBand.Dab)), both, result.Cancelled,
            result.Dab.Select(d => new RadioScanEnsemble(d.Channel, d.Label, d.Snr, d.Snr >= GoodSnr ? ReceptionQuality.Good : ReceptionQuality.Weak,
                d.Services.Count)).ToList());
        source.ScanSummaryJson = JsonSerializer.Serialize(summary);
        source.LastScanAt = now;
        source.LastError = result.Problem ?? (result.Cancelled ? "The scan was stopped before it was done."
            : missedOn.Count > 0 ? $"{string.Join(", ", missedOn)} didn't come in at the last scan."
            : missedNames.Count > 0 ? $"Not heard at the last scan: {string.Join(", ", missedNames.Take(3))}{(missedNames.Count > 3 ? $" and {missedNames.Count - 3} more" : "")}."
            : null);
        await db.SaveChangesAsync(ct);
        source.StationCount = await db.RadioStations.CountAsync(s => s.RadioTunerSourceId == sourceId, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        finds.Update(sourceId, new RadioFound(entries, true, result.Problem));
        logger.LogInformation("Radio scan of {Tuner}: {Stations} stations (FM {Fm}, DAB+ {Dab}, both {Both})",
            source.Name, entries.Count, summary.Fm, summary.Dab, both);

        // Logos from the slideshow pictures the scan saw (we are the writer: applied now).
        foreach (var (station, entry) in known)
            foreach (var slide in entry.Slides) logos.Saw(station.Id, slide, queue: false);
        await logos.ApplyAsync(ct);
    }

    /// <summary>Which of the tuner's stations each found one is; null for a new one.</summary>
    public static IReadOnlyList<Guid?> Match(IReadOnlyList<RadioStation> existing, IReadOnlyList<FoundStation> found) => ChannelMatcher.Match(
        existing.Select(s => (s.Id, new ChannelIdentity(s.TvgId, s.StreamUrl, s.SourceName ?? s.Name))).ToList(), found.Select(f => f.Identity).ToList());

    private static void Fill(RadioStation station, FoundStation found, DateTime now)
    {
        station.SourceName = found.Name;
        if (!station.NameLocked) station.Name = found.Name;
        station.StreamUrl = found.Key;
        station.TvgId = found.ServiceId is null ? null : found.Key;
        station.ServiceId = found.ServiceId;
        station.SourceGroup = found.Group;
        if (!station.GroupLocked) station.Group = found.Group;
        station.LastSeenAt = now;
    }

    /// <summary>
    /// Adds the stations an admin picked from the last scan's list (<see cref="RadioFinds"/>), with their logos; ones the tuner
    /// has already are left alone. False when there is no list any more.
    /// </summary>
    public async Task<bool> AddAsync(Guid sourceId, IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        if (finds.Look(sourceId) is not { } list) return false;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await db.RadioTunerSources.FirstOrDefaultAsync(s => s.Id == sourceId, ct) is not { } source) return false;
        var existing = await db.RadioStations.Where(s => s.RadioTunerSourceId == sourceId).ToListAsync(ct);
        var matches = Match(existing, list.Stations);
        var now = time.GetUtcNow().UtcDateTime;
        var added = new List<(RadioStation Station, FoundStation Found)>();
        for (var i = 0; i < list.Stations.Count; i++)
        {
            var found = list.Stations[i];
            if (matches[i] is not null || !keys.Contains(found.Key)) continue;
            var station = new RadioStation { RadioTunerSourceId = sourceId, Name = found.Name, StreamUrl = found.Key };
            Fill(station, found, now);
            db.RadioStations.Add(station);
            db.RadioReceptions.AddRange(found.Receptions.Select(r => r.ToEntity(station.Id, now)));
            added.Add((station, found));
        }
        source.StationCount = existing.Count + added.Count;
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Radio: {Count} stations of {Tuner} added", added.Count, source.Name);
        foreach (var (station, found) in added)
            foreach (var slide in found.Slides) logos.Saw(station.Id, slide);
        return true;
    }

    /// <summary>Removes a tuner's station for good; the next scan lists it again.</summary>
    public async Task DeleteAsync(Guid stationId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await db.RadioStations.FirstOrDefaultAsync(s => s.Id == stationId && s.RadioTunerSourceId != null, ct) is not { } station) return;
        // Its receptions, hearts and logo go with it through database cascades.
        db.RadioStations.Remove(station);
        await db.SaveChangesAsync(ct);
        await db.RadioTunerSources.Where(t => t.Id == station.RadioTunerSourceId).ExecuteUpdateAsync(t => t.SetProperty(x => x.StationCount,
            x => db.RadioStations.Count(s => s.RadioTunerSourceId == x.Id)), ct);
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
}
