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
/// The database side of tuners, run as <see cref="LiveTvQueue"/> jobs: applying a scan and adding what an admin picked from it
/// (multiplexes, channels that keep their ids and settings, the guide-from-the-air's channels), and writing guide events
/// received from the air.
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
    public const string StoppedMessage = "The scan was stopped before it was done.";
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

    /// <summary>
    /// A finished scan, or the channels an admin picked from it. It updates the channels the tuner has, and adds only the
    /// picked ones. It never removes a channel: someone chose it, and reception varies.
    /// </summary>
    public async Task ApplyScanAsync(Guid sourceId, CancellationToken ct)
    {
        if (!inbox.TakeScan(sourceId, out var scan)) return;
        var (result, add) = scan;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var source = await db.TunerSources.FirstOrDefaultAsync(s => s.Id == sourceId, ct);
        if (source is null) return;
        var now = time.GetUtcNow().UtcDateTime;
        var found = FoundChannel.Of(result.Muxes);
        var existing = await db.TvChannels.Where(c => c.TunerSourceId == sourceId).ToListAsync(ct);
        var matches = Match(existing, found);
        if (add.Count == 0)
        {
            source.ScanSummaryJson = JsonSerializer.Serialize(new TunerScanSummary(now, result.Tried, found.Count, result.Encrypted, result.Radio, result.Cancelled,
                result.Muxes.Select(m => new ScanSummaryMux(Label(m), m.System, m.FrequencyHz,
                    m.Signal.StrengthDbm, m.Signal.StrengthPercent, m.Signal.CnrDb, m.Services.Count, m.NetworkName)).ToList()), Json);
            source.LastScanAt = now;
            var missed = existing.Where(c => !matches.Contains(c.Id)).Select(c => c.Name).Order().ToList();
            source.LastError = result.Cancelled ? StoppedMessage : found.Count == 0 ? NoChannelsMessage
                : missed.Count > 0 ? $"Not found at the last scan: {string.Join(", ", missed.Take(3))}{(missed.Count > 3 ? $" and {missed.Count - 3} more" : "")}."
                : null;
            logger.LogInformation("Tuner {Name}: {Count} channels on {Muxes} frequencies. {Message}", source.Name, found.Count, result.Muxes.Count, source.LastError ?? "All its own were found.");
        }
        if (found.Count == 0 || (result.Cancelled && add.Count == 0))
        {
            // An unplugged antenna or a stopped scan changes nothing.
            await db.SaveChangesAsync(ct);
            return;
        }

        // Multiplexes: same system and frequency, else same network and transport stream (moved to another frequency).
        var muxes = await db.TunerMuxes.Where(m => m.TunerSourceId == sourceId).ToListAsync(ct);
        bool Heard(TunerMux m) => result.Muxes.Any(s => s.System == m.System && s.FrequencyHz == m.FrequencyHz);
        var heard = muxes.Where(Heard).ToHashSet();
        var used = new Dictionary<ScannedMux, TunerMux>();
        TunerMux MuxOf(ScannedMux scanned)
        {
            if (used.TryGetValue(scanned, out var mux)) return mux;
            mux = muxes.FirstOrDefault(m => heard.Contains(m) && m.System == scanned.System && m.FrequencyHz == scanned.FrequencyHz)
                  ?? muxes.FirstOrDefault(m => !heard.Contains(m) && !used.ContainsValue(m)
                                               && m.OriginalNetworkId == scanned.OriginalNetworkId && m.TransportStreamId == scanned.TransportStreamId);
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
            return used[scanned] = mux;
        }

        // Channels keep their ids and settings: by tvg-id (the triplet), then the stream key (moved multiplex), then name.
        var byId = existing.ToDictionary(c => c.Id);
        var added = 0;
        for (var i = 0; i < found.Count; i++)
        {
            var (mux, service, identity) = found[i];
            TvChannel channel;
            if (matches[i] is { } id)
            {
                // Half a scan doesn't know which ids repeat on another frequency.
                if (result.Cancelled) continue;
                channel = byId[id];
            }
            else if (add.Contains(found[i].Key))
            {
                channel = new TvChannel { TunerSourceId = sourceId, Name = service.Name, StreamUrl = identity.StreamUrl };
                db.TvChannels.Add(channel);
                added++;
            }
            else continue;
            channel.TunerMuxId = MuxOf(mux).Id;
            channel.ServiceId = service.ServiceId;
            channel.StreamUrl = identity.StreamUrl;
            channel.TvgId = identity.TvgId;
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
        source.ChannelCount = existing.Count + added;
        if (added > 0) logger.LogInformation("Tuner {Name}: {Count} channels added", source.Name, added);

        // The guide from the air has every channel of the broadcast, so a playlist's channel can use it too.
        var guide = await EnsureGuideAsync(db, source, options.Value.LiveTv.Tuners.GuideHours, ct);
        var guideChannels = await db.EpgChannels.Where(c => c.EpgSourceId == guide.Id).ToDictionaryAsync(c => c.XmltvId, StringComparer.Ordinal, ct);
        var wanted = found.Select(f => (Id: f.Identity.TvgId!, f.Service.Name))
            .Concat(existing.Where(c => c.TvgId is not null && !matches.Contains(c.Id)).Select(c => (Id: c.TvgId!, Name: c.SourceName ?? c.Name)))
            .DistinctBy(c => c.Id).ToDictionary(c => c.Id, c => Limit(c.Name, 256), StringComparer.Ordinal);
        if (!result.Cancelled) db.EpgChannels.RemoveRange(guideChannels.Values.Where(c => !wanted.ContainsKey(c.XmltvId)));
        foreach (var (id, name) in wanted)
            if (guideChannels.TryGetValue(id, out var known)) known.DisplayName = name;
            else db.EpgChannels.Add(new EpgChannel { EpgSourceId = guide.Id, XmltvId = id, DisplayName = name });

        await db.SaveChangesAsync(ct);
        var guideCount = await db.EpgChannels.CountAsync(c => c.EpgSourceId == guide.Id, ct);
        await db.EpgSources.Where(g => g.Id == guide.Id).ExecuteUpdateAsync(u => u.SetProperty(g => g.ChannelCount, guideCount), ct);
        await db.TunerMuxes.Where(m => m.TunerSourceId == sourceId && !db.TvChannels.Any(c => c.TunerMuxId == m.Id)).ExecuteDeleteAsync(ct);
        await refresher.RemapAsync([], ct);
    }

    /// <summary>Which of the tuner's channels each found one is; null for a new one.</summary>
    public static IReadOnlyList<Guid?> Match(IReadOnlyList<TvChannel> existing, IReadOnlyList<FoundChannel> found) => ChannelMatcher.Match(
        existing.Select(c => (c.Id, new ChannelIdentity(c.TvgId, c.StreamUrl, c.SourceName ?? c.Name))).ToList(), found.Select(f => f.Identity).ToList());

    /// <summary>"UHF 34 · 578 MHz"</summary>
    public static string Label(ScannedMux mux) => TunerScanner.Label(new TuneRequest(mux.System, mux.FrequencyHz));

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
