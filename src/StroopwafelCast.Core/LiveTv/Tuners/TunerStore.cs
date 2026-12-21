using System.Globalization;
using System.Text.Json;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Core.LiveTv.Tuners;

/// <summary>What the last scan of a tuner found, shown in admin.</summary>
public sealed record TunerScanSummary(DateTime At, int Tried, int Channels, int Encrypted, int Radio, bool Cancelled, IReadOnlyList<ScanSummaryMux> Muxes);

public sealed record ScanSummaryMux(string Label, DeliverySystem System, long FrequencyHz, double? SignalDbm, double? SignalPercent, double? CnrDb,
    int Channels, string? Network)
{
    public SignalLevel Signal => SignalBars.Tuner(new SignalReading(SignalDbm, SignalPercent, CnrDb, null), lost: false);
}

/// <summary>
/// The database side of tuners, run as <see cref="LiveTvQueue"/> jobs: applying a scan (multiplexes, channels that keep
/// their ids and settings, the guide-from-the-air's channels) and writing guide events received from the air.
/// </summary>
public sealed class TunerStore(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    LiveTvRefresher refresher,
    TunerInbox inbox,
    IOptions<StroopwafelCastOptions> options,
    TimeProvider time,
    ILogger<TunerStore> logger)
{
    public const string NoChannelsMessage = "No channels found. Check that the antenna is connected and powered: the stick doesn't power active antennas.";
    private static readonly TimeSpan PastWindow = TimeSpan.FromHours(6);
    private static readonly TimeSpan FutureWindow = TimeSpan.FromDays(7);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string GuideLocation(Guid sourceId) => $"tuner:{sourceId:N}";

    public static string GuideName(string tunerName) => $"Over the air · {tunerName}";

    public static TunerScanSummary? Summary(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<TunerScanSummary>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Creates the tuner's guide (programmes from the air) if it doesn't have one yet.</summary>
    public static async Task<EpgSource> EnsureGuideAsync(StroopwafelCastDbContext db, TunerSource source, double guideHours, CancellationToken ct)
    {
        var guide = await db.EpgSources.FirstOrDefaultAsync(g => g.TunerSourceId == source.Id, ct);
        if (guide is not null) return guide;
        var last = await db.EpgSources.Select(s => (int?)s.SortOrder).MaxAsync(ct) ?? 0;
        guide = new EpgSource
        {
            Name = GuideName(source.Name),
            Location = GuideLocation(source.Id),
            Kind = EpgSourceKind.OverTheAir,
            TunerSourceId = source.Id,
            RefreshHours = Math.Max(1, (int)Math.Round(guideHours)),
            SortOrder = Math.Max(last + 1, 1000), // after the XMLTV guides
        };
        db.EpgSources.Add(guide);
        return guide;
    }

    public async Task ApplyScanAsync(Guid sourceId, CancellationToken ct)
    {
        if (!inbox.TakeScan(sourceId, out var result)) return;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var source = await db.TunerSources.FirstOrDefaultAsync(s => s.Id == sourceId, ct);
        if (source is null) return;
        var now = time.GetUtcNow().UtcDateTime;
        var channelCount = result.Muxes.Sum(m => m.Services.Count);
        source.ScanSummaryJson = JsonSerializer.Serialize(new TunerScanSummary(now, result.Tried, channelCount, result.Encrypted, result.Radio, result.Cancelled,
            result.Muxes.Select(m => new ScanSummaryMux(TunerScanner.Label(new TuneRequest(m.System, m.FrequencyHz)), m.System, m.FrequencyHz,
                m.Signal.StrengthDbm, m.Signal.StrengthPercent, m.Signal.CnrDb, m.Services.Count, m.NetworkName)).ToList()), Json);
        source.LastScanAt = now;
        if (result.Cancelled || channelCount == 0)
        {
            // Keep the channels there were: an unplugged antenna or a stopped scan shouldn't empty Live TV.
            source.LastError = result.Cancelled ? "The scan was stopped; the channels found before were kept." : NoChannelsMessage;
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Tuner {Name}: {Message}", source.Name, source.LastError);
            return;
        }

        // Multiplexes: same system and frequency, else same network and transport stream (moved to another frequency).
        var muxes = await db.TunerMuxes.Where(m => m.TunerSourceId == sourceId).ToListAsync(ct);
        var keptMuxes = new Dictionary<ScannedMux, TunerMux>();
        foreach (var scanned in result.Muxes)
        {
            var mux = muxes.FirstOrDefault(m => !keptMuxes.ContainsValue(m) && m.System == scanned.System && m.FrequencyHz == scanned.FrequencyHz)
                      ?? muxes.FirstOrDefault(m => !keptMuxes.ContainsValue(m) && m.OriginalNetworkId == scanned.OriginalNetworkId && m.TransportStreamId == scanned.TransportStreamId);
            if (mux is null)
            {
                mux = new TunerMux { TunerSourceId = sourceId };
                db.TunerMuxes.Add(mux);
            }
            mux.System = scanned.System;
            mux.FrequencyHz = scanned.FrequencyHz;
            mux.BandwidthHz = scanned.BandwidthHz;
            mux.TransportStreamId = scanned.TransportStreamId;
            mux.OriginalNetworkId = scanned.OriginalNetworkId;
            mux.NetworkName = Limit(scanned.NetworkName, 256);
            mux.SignalDbm = scanned.Signal.StrengthDbm;
            mux.CnrDb = scanned.Signal.CnrDb;
            mux.LastSeenAt = now;
            keptMuxes[scanned] = mux;
        }

        // Channels keep their ids and settings: by tvg-id (the triplet), then the stream key (moved multiplex), then name.
        var entries = result.Muxes
            .SelectMany(m => m.Services.Select(s => (Mux: m, Service: s)))
            .OrderBy(e => e.Service.Lcn ?? int.MaxValue).ThenBy(e => e.Service.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var existing = await db.TvChannels.Where(c => c.TunerSourceId == sourceId).ToListAsync(ct);
        // The same triplet on two frequencies (the scan already merged the same channel from two masts): other channels
        // (regional slots), so their ids, and their guide channels, carry the frequency.
        var repeated = entries.GroupBy(e => DvbIds.Triplet(e.Mux.OriginalNetworkId, e.Mux.TransportStreamId, e.Service.ServiceId))
            .Where(g => g.Select(e => e.Mux.FrequencyHz).Distinct().Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        var identities = entries.Select(e =>
        {
            var triplet = DvbIds.Triplet(e.Mux.OriginalNetworkId, e.Mux.TransportStreamId, e.Service.ServiceId);
            var streamKey = DvbIds.StreamKey(e.Mux.OriginalNetworkId, e.Service.ServiceId);
            return repeated.Contains(triplet)
                ? new ChannelIdentity(DvbIds.OnFrequency(triplet, e.Mux.FrequencyHz), DvbIds.OnFrequency(streamKey, e.Mux.FrequencyHz), e.Service.Name)
                : new ChannelIdentity(triplet, streamKey, e.Service.Name);
        }).ToList();
        var matches = ChannelMatcher.Match(existing.Select(c => (c.Id, new ChannelIdentity(c.TvgId, c.StreamUrl, c.SourceName ?? c.Name))).ToList(), identities);
        var byId = existing.ToDictionary(c => c.Id);
        var kept = new HashSet<Guid>();
        for (var i = 0; i < entries.Count; i++)
        {
            var (mux, service) = entries[i];
            TvChannel channel;
            if (matches[i] is { } id) channel = byId[id];
            else
            {
                channel = new TvChannel { TunerSourceId = sourceId, Name = service.Name, StreamUrl = identities[i].StreamUrl };
                db.TvChannels.Add(channel);
            }
            kept.Add(channel.Id);
            channel.TunerMuxId = keptMuxes[mux].Id;
            channel.ServiceId = service.ServiceId;
            channel.StreamUrl = identities[i].StreamUrl;
            channel.TvgId = identities[i].TvgId;
            channel.TvgName = null;
            channel.SourceName = Limit(service.Name, 256)!;
            if (!channel.NameLocked) channel.Name = channel.SourceName;
            channel.Position = i;
            channel.SourceNumber = service.Lcn?.ToString(CultureInfo.InvariantCulture); // the number shown is set by RemapAsync
            channel.SourceGroup = Limit(service.Provider, 256);
            if (!channel.GroupLocked) channel.Group = channel.SourceGroup;
            channel.Kind = ChannelKind.Hls;
            channel.LogoUrl = null;
        }
        db.TvChannels.RemoveRange(existing.Where(c => !kept.Contains(c.Id)));
        db.TunerMuxes.RemoveRange(muxes.Where(m => !keptMuxes.ContainsValue(m)));

        var guide = await EnsureGuideAsync(db, source, options.Value.LiveTv.Tuners.GuideHours, ct);
        await db.EpgChannels.Where(c => c.EpgSourceId == guide.Id).ExecuteDeleteAsync(ct);
        db.EpgChannels.AddRange(entries.Select((e, i) => new EpgChannel
        {
            EpgSourceId = guide.Id,
            XmltvId = identities[i].TvgId!,
            DisplayName = Limit(e.Service.Name, 256),
        }).DistinctBy(c => c.XmltvId));
        guide.ChannelCount = entries.Count;

        source.ChannelCount = entries.Count;
        source.LastError = null;
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Tuner {Name}: {Count} channels on {Muxes} frequencies", source.Name, entries.Count, result.Muxes.Count);
        await refresher.RemapAsync([], ct);
    }

    /// <summary>
    /// Writes events from the air into the tuner's guide: for each service, programmes overlapping the received events
    /// are replaced by them (safe for a partial carousel); programmes that ended over 6 hours ago go.
    /// </summary>
    public async Task WriteGuideAsync(Guid sourceId, CancellationToken ct)
    {
        var services = inbox.TakeGuide(sourceId);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var guide = await db.EpgSources.FirstOrDefaultAsync(g => g.TunerSourceId == sourceId && g.Kind == EpgSourceKind.OverTheAir, ct);
        if (guide is null) return;
        var now = time.GetUtcNow().UtcDateTime;
        var from = now - PastWindow;
        var to = now + FutureWindow;
        var known = (await db.EpgChannels.AsNoTracking().Where(c => c.EpgSourceId == guide.Id).Select(c => c.XmltvId).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        // A service's events go to its guide channel: the one on the frequency they came from when its ids repeat on
        // other frequencies (then other multiplexes' events about it are left out: they can't say which one they mean).
        string? Target(ServiceEvents s) =>
            s.FrequencyHz is { } f && known.Contains(DvbIds.OnFrequency(s.XmltvId, f)) ? DvbIds.OnFrequency(s.XmltvId, f)
            : known.Contains(s.XmltvId) ? s.XmltvId
            : null;
        var targets = services.Select(s => (XmltvId: Target(s), Service: s)).Where(t => t.XmltvId is not null)
            .GroupBy(t => t.XmltvId!)
            .Select(g => new ServiceEvents(g.Key, g.OrderBy(t => t.Service.FrequencyHz is null ? 1 : 0) // the multiplex's own first
                .SelectMany(t => t.Service.Events).DistinctBy(e => e.EventId).OrderBy(e => e.StartUtc).ToList()))
            .ToList();
        var written = 0;
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            foreach (var service in targets)
            {
                var events = service.Events.Where(e => e.EndUtc > from && e.StartUtc < to && e.Title is not null).ToList();
                if (events.Count == 0) continue;
                // Programmes overlapping any received event make way (one delete per contiguous span).
                foreach (var (spanStart, spanEnd) in Spans(events))
                    await db.Programmes.Where(p => p.EpgSourceId == guide.Id && p.XmltvId == service.XmltvId && p.StartUtc < spanEnd && p.EndUtc > spanStart)
                        .ExecuteDeleteAsync(ct);
                db.Programmes.AddRange(events.Select(e => new Programme
                {
                    EpgSourceId = guide.Id,
                    XmltvId = service.XmltvId,
                    StartUtc = e.StartUtc,
                    EndUtc = e.EndUtc,
                    Title = Limit(e.Title, 512)!,
                    Description = Limit(Description(e), 4000),
                    CategoriesJson = e.Genres.Select(EitCollector.Genre).OfType<string>().Distinct().ToList() is { Count: > 0 } genres
                        ? JsonSerializer.Serialize(genres)
                        : null,
                }));
                written += events.Count;
            }
            await db.SaveChangesAsync(ct);
            await db.Programmes.Where(p => p.EpgSourceId == guide.Id && p.EndUtc < from).ExecuteDeleteAsync(ct);
            var count = await db.Programmes.CountAsync(p => p.EpgSourceId == guide.Id, ct);
            var start = await db.Programmes.Where(p => p.EpgSourceId == guide.Id).MinAsync(p => (DateTime?)p.StartUtc, ct);
            var end = await db.Programmes.Where(p => p.EpgSourceId == guide.Id).MaxAsync(p => (DateTime?)p.EndUtc, ct);
            await db.EpgSources.Where(s => s.Id == guide.Id).ExecuteUpdateAsync(u => u
                .SetProperty(s => s.ProgrammeCount, count)
                .SetProperty(s => s.CoverageStartUtc, start)
                .SetProperty(s => s.CoverageEndUtc, end)
                .SetProperty(s => s.LastAttemptAt, now)
                .SetProperty(s => s.LastRefreshAt, now)
                .SetProperty(s => s.LastError, (string?)null), ct);
            await transaction.CommitAsync(ct);
        }
        if (written > 0) logger.LogInformation("Guide {Name}: {Count} programmes from the air for {Services} channels", guide.Name, written, services.Count);
    }

    /// <summary>The time spans the events cover, merged where they touch.</summary>
    private static List<(DateTime Start, DateTime End)> Spans(List<Si.EitEvent> events)
    {
        var spans = new List<(DateTime Start, DateTime End)>();
        foreach (var e in events.OrderBy(e => e.StartUtc))
        {
            if (spans.Count > 0 && e.StartUtc <= spans[^1].End) spans[^1] = (spans[^1].Start, e.EndUtc > spans[^1].End ? e.EndUtc : spans[^1].End);
            else spans.Add((e.StartUtc, e.EndUtc));
        }
        return spans;
    }

    /// <summary>The short text and the extended text, without repeating one inside the other.</summary>
    private static string? Description(Si.EitEvent e)
    {
        var shortText = e.ShortText;
        var extended = e.ExtendedText;
        if (extended is null) return shortText;
        if (shortText is null || extended.StartsWith(shortText, StringComparison.Ordinal)) return extended;
        return shortText + "\n\n" + extended;
    }

    private static string? Limit(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}
