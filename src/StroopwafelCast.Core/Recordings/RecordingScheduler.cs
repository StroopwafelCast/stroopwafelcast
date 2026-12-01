using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv.Tuners;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Recordings;

/// <summary>A programme of the guide as following sees it.</summary>
public sealed record GuideSlot(long Id, string TitleKey, DateTime Start, DateTime End);

/// <summary>A recording waiting for (or in) its programme.</summary>
public sealed record FollowedRecording(Guid Id, string TitleKey, DateTime Start);

/// <summary>
/// Plans recordings as the guide changes (a <see cref="LiveTv.LiveTvJobKind.PlanRecordings"/> job after every guide
/// import, hourly, and when a series rule is made or changed), one plan at a time:
/// <list type="bullet">
/// <item><b>Following:</b> guide rows are replaced on every import, so a recording carries a copy of its programme and
/// finds it again on its channel by title, at the same start or the nearest one within an hour (a programme moved). A
/// recording that started follows the programme's end (a match running late), never ending before now. A series'
/// recording whose programme is gone (something else is on then) goes; a one-off keeps its times.</item>
/// <item><b>Series:</b> each rule schedules its title's airings over the next <see cref="Ahead"/> on its channel or on
/// any visible one (<see cref="SeriesPlan.Choose"/>: each episode once, an airing that fits first).</item>
/// </list>
/// </summary>
public sealed class RecordingScheduler(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    RecorderSettingsStore settingsStore,
    TunerPool pool,
    TimeProvider time,
    ILogger<RecordingScheduler> logger)
{
    private static readonly TimeSpan Reach = TimeSpan.FromHours(1);

    /// <summary>How far ahead series rules schedule (guides reach about a week).</summary>
    public static readonly TimeSpan Ahead = TimeSpan.FromDays(7);

    private readonly SemaphoreSlim _gate = new(1, 1);

    public Task PlanAsync(CancellationToken ct) => PlanAsync(null, ct);

    /// <param name="prefer">A rule just made from this programme: of its episode's airings, this one is recorded.</param>
    public async Task PlanAsync((Guid RuleId, long ProgrammeId)? prefer, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var now = time.GetUtcNow().UtcDateTime;
            await FollowAsync(db, now, ct);
            await PlanSeriesAsync(db, now, prefer, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---- Following ---------------------------------------------------------------------------------------------------

    private async Task FollowAsync(StroopwafelCastDbContext db, DateTime now, CancellationToken ct)
    {
        var active = await db.Recordings.Where(r => (r.Status == RecordingStatus.Scheduled || r.Status == RecordingStatus.Recording) && r.ChannelId != null)
            .ToListAsync(ct);
        if (active.Count == 0) return;
        var channelIds = active.Select(r => r.ChannelId!.Value).Distinct().ToList();
        var channels = await db.TvChannels.AsNoTracking().Where(c => channelIds.Contains(c.Id) && c.EpgSourceId != null && c.XmltvId != null)
            .Select(c => new { c.Id, c.EpgSourceId, c.XmltvId }).ToListAsync(ct);
        int moved = 0, gone = 0;
        foreach (var channel in channels)
        {
            var recordings = active.Where(r => r.ChannelId == channel.Id).ToList();
            var from = recordings.Min(r => r.ProgrammeStartUtc) - Reach;
            var to = recordings.Max(r => r.ProgrammeStartUtc) + Reach;
            var programmes = await db.Programmes.AsNoTracking()
                .Where(p => p.EpgSourceId == channel.EpgSourceId && p.XmltvId == channel.XmltvId && p.EndUtc > from && p.StartUtc <= to)
                .Select(p => new { p.Id, p.Title, p.StartUtc, p.EndUtc })
                .ToListAsync(ct);
            var slots = programmes.Select(p => new GuideSlot(p.Id, RecordingRules.TitleKey(p.Title), p.StartUtc, p.EndUtc)).ToList();
            var matches = Follow(recordings.Select(r => new FollowedRecording(r.Id, r.TitleKey, r.ProgrammeStartUtc)).ToList(), slots);
            foreach (var recording in recordings)
            {
                if (!matches.TryGetValue(recording.Id, out var slot))
                {
                    // A series' airing the guide replaced with something else: it goes (the series finds the show's airings itself).
                    if (recording is { Status: RecordingStatus.Scheduled, RuleId: not null }
                        && slots.Any(s => s.Start <= recording.ProgrammeStartUtc && recording.ProgrammeStartUtc < s.End))
                    {
                        db.Recordings.Remove(recording);
                        gone++;
                    }
                    continue;
                }
                if (recording.Status == RecordingStatus.Scheduled)
                {
                    if (recording.ProgrammeStartUtc == slot.Start && recording.ProgrammeEndUtc == slot.End) continue;
                    recording.ProgrammeStartUtc = slot.Start;
                    recording.ProgrammeEndUtc = slot.End;
                    moved++;
                }
                else if (slot.Start == recording.ProgrammeStartUtc && slot.End != recording.ProgrammeEndUtc)
                {
                    // Running: only the end moves (a programme running late, or cut short), and never into the past.
                    recording.ProgrammeEndUtc = slot.End > now ? slot.End : now;
                    moved++;
                }
            }
        }
        if (moved == 0 && gone == 0) return;
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Recordings: {Moved} followed the guide, {Gone} no longer in it", moved, gone);
    }

    /// <summary>
    /// Which programme each recording is now: one with its title on its channel, the same start first, else the
    /// nearest start within an hour that no other recording took. Recordings with no match keep their times.
    /// </summary>
    public static Dictionary<Guid, GuideSlot> Follow(IReadOnlyList<FollowedRecording> recordings, IReadOnlyList<GuideSlot> slots)
    {
        var result = new Dictionary<Guid, GuideSlot>();
        var taken = new HashSet<long>();
        foreach (var recording in recordings)
        {
            var exact = slots.FirstOrDefault(s => s.TitleKey == recording.TitleKey && s.Start == recording.Start && !taken.Contains(s.Id));
            if (exact is null) continue;
            result[recording.Id] = exact;
            taken.Add(exact.Id);
        }
        foreach (var recording in recordings.Where(r => !result.ContainsKey(r.Id)).OrderBy(r => r.Start))
        {
            var nearest = slots.Where(s => s.TitleKey == recording.TitleKey && !taken.Contains(s.Id) && (s.Start - recording.Start).Duration() <= Reach)
                .OrderBy(s => (s.Start - recording.Start).Duration())
                .FirstOrDefault();
            if (nearest is null) continue;
            result[recording.Id] = nearest;
            taken.Add(nearest.Id);
        }
        return result;
    }

    // ---- Series ------------------------------------------------------------------------------------------------------

    private async Task PlanSeriesAsync(StroopwafelCastDbContext db, DateTime now, (Guid RuleId, long ProgrammeId)? prefer, CancellationToken ct)
    {
        var rules = await db.RecordingRules.AsNoTracking().OrderBy(r => r.CreatedAt).ToListAsync(ct);
        if (rules.Count == 0) return;
        var until = now + Ahead;
        var keys = rules.Select(r => r.TitleKey).ToHashSet();
        // Titles first (few), then only the programmes of the rules' titles; with the hours the guide keeps of what ended
        // (they tell an edition looping since this afternoon from tomorrow's).
        var titles = await db.Programmes.AsNoTracking().Where(p => p.EndUtc > now && p.StartUtc < until).Select(p => p.Title).Distinct().ToListAsync(ct);
        var wanted = titles.Where(t => keys.Contains(RecordingRules.TitleKey(t))).ToList();
        if (wanted.Count == 0) return;
        var since = now - TimeSpan.FromDays(1);
        var programmes = await db.Programmes.AsNoTracking().Where(p => wanted.Contains(p.Title) && p.EndUtc > since && p.StartUtc < until)
            .ToListAsync(ct);
        var programmeKeys = programmes.ToDictionary(p => p.Id, p => RecordingRules.TitleKey(p.Title));

        // Channels that can be recorded, in the order everyone sees them (a simulcast is recorded on the first).
        var channels = (await db.TvChannels.AsNoTracking().Where(c => c.EpgSourceId != null && c.XmltvId != null)
                .Select(c => new
                {
                    c.Id, c.Name, c.Hidden, EpgSourceId = c.EpgSourceId!.Value, XmltvId = c.XmltvId!, c.DisplayOrder, c.SortNumber, c.Position,
                    Recordable = c.TunerSourceId != null || (c.SniffedKind ?? c.Kind) != ChannelKind.Unsupported,
                })
                .ToListAsync(ct))
            .Where(c => c.Recordable)
            .OrderBy(c => c.DisplayOrder == null).ThenBy(c => c.DisplayOrder).ThenBy(c => c.SortNumber).ThenBy(c => c.Position)
            .ToList();
        var order = channels.Select((c, i) => (c.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var byId = channels.ToDictionary(c => c.Id);
        var byGuide = channels.ToLookup(c => (c.EpgSourceId, c.XmltvId));

        var known = (await db.Recordings.AsNoTracking().Where(r => keys.Contains(r.TitleKey))
                .Select(r => new { r.RuleId, r.TitleKey, r.EpisodeKey, r.Description, r.ProgrammeStartUtc, r.Status, r.Complete })
                .ToListAsync(ct))
            .Select(r => new KnownRecording(r.RuleId, new AiringKey(r.TitleKey, r.EpisodeKey, r.Description, r.ProgrammeStartUtc), r.Status, r.Complete))
            .ToList();

        // What's planned already, for conflicts (programme times: padding never wins over a programme).
        var active = await db.Recordings.AsNoTracking()
            .Where(r => (r.Status == RecordingStatus.Scheduled || r.Status == RecordingStatus.Recording) && r.ChannelId != null
                        && r.ProgrammeEndUtc > now && r.ProgrammeStartUtc < until)
            .Select(r => new { r.Id, r.ChannelId, r.ProgrammeStartUtc, r.ProgrammeEndUtc })
            .ToListAsync(ct);
        var resourceChannels = active.Select(a => a.ChannelId!.Value).Concat(channels.Select(c => c.Id)).ToHashSet();
        var resources = await RecordingResources.LoadAsync(db, pool, resourceChannels, ct);
        var planned = active.Select(a => RecordingResources.Item(a.Id, a.ChannelId, a.ProgrammeStartUtc, a.ProgrammeEndUtc, resources))
            .OfType<ConflictItem>().ToList();

        bool Conflicts(SeriesAiring airing, IReadOnlyList<SeriesAiring> chosen)
        {
            var probe = Guid.NewGuid();
            if (RecordingResources.Item(probe, airing.ChannelId, airing.Start, airing.End, resources) is not { } item) return false;
            var items = planned.Concat(chosen.Select(c => RecordingResources.Item(Guid.NewGuid(), c.ChannelId, c.Start, c.End, resources)).OfType<ConflictItem>())
                .Append(item).ToList();
            return RecordingConflicts.Find(items).Contains(probe);
        }

        var settings = await settingsStore.GetAsync(ct);
        var added = 0;
        foreach (var rule in rules)
        {
            if (!rule.AnyChannel && rule.ChannelId is null) continue; // its channel is gone
            var airings = new List<SeriesAiring>();
            foreach (var p in programmes.Where(p => programmeKeys[p.Id] == rule.TitleKey))
            {
                var key = new AiringKey(rule.TitleKey, RecordingRules.EpisodeKey(p.Season, p.Episode, p.SubTitle), p.Description, p.StartUtc);
                foreach (var c in byGuide[(p.EpgSourceId, p.XmltvId)])
                {
                    if (rule.AnyChannel ? c.Hidden && c.Id != rule.ChannelId : c.Id != rule.ChannelId) continue;
                    airings.Add(new SeriesAiring(p.Id, c.Id, p.StartUtc, p.EndUtc, key));
                }
            }
            if (airings.Count == 0) continue;
            var ordered = airings.OrderBy(a => a.Start).ThenBy(a => a.ChannelId != rule.ChannelId).ThenBy(a => order[a.ChannelId]).ToList();
            var chosen = SeriesPlan.Choose(rule.Id, rule.SkipRepeats, ordered, known, now, Conflicts,
                prefer is { } pr && pr.RuleId == rule.Id ? pr.ProgrammeId : null);
            var programmeById = programmes.ToDictionary(p => p.Id);
            foreach (var airing in chosen)
            {
                var channel = byId[airing.ChannelId];
                var row = RecordingRows.From(programmeById[airing.ProgrammeId], channel.Id, channel.Name, settings.Format, rule.CreatedByUserId, now, rule);
                db.Recordings.Add(row);
                known.Add(new KnownRecording(rule.Id, airing.Key with { StartUtc = airing.Start }, RecordingStatus.Scheduled, false));
                if (RecordingResources.Item(row.Id, row.ChannelId, row.ProgrammeStartUtc, row.ProgrammeEndUtc, resources) is { } item) planned.Add(item);
                added++;
            }
        }
        if (added == 0) return;
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Recordings: {Count} scheduled by series", added);
    }
}
