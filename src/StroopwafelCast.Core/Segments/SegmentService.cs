using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using StroopwafelCast.Core.Activity;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Core.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Segments;

/// <summary>What the player gets: a file's intro and credits so far, and whether the pass is done with it.</summary>
public sealed record SegmentState(FileSegments Segments, bool Complete);

/// <summary>
/// Finds episodes' intros and end credits in the background (M18): per season, each episode's head and tail are
/// fingerprinted once (<see cref="SegmentPlan"/>, kept by <see cref="SegmentStore"/>), compared with the season's other
/// episodes (<see cref="SeasonSegments"/>), and an episode whose credits the sound didn't give gets them from its dark
/// keyframes (<see cref="DarkCredits"/>), as do credits that roll well before the part the episodes share
/// (<see cref="DarkCredits.Lead"/>). Scan fast, prepare later: a scan only asks (<see cref="Request"/>); the pass
/// takes one season at a time, newest first, one ffmpeg at a time, and slows down while someone watches. A season
/// someone plays before the pass got to it is done next (<see cref="Prefer"/>): the season in hand is set aside after
/// its current episode (its fingerprints are kept), and the player asks again until it's done.
/// </summary>
public sealed class SegmentService(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    SegmentStore store,
    FfmpegLocator locator,
    MediaWorkGate gate, ActivityTracker activity,
    TranscodeSlots slots,
    IOptions<StroopwafelCastOptions> options,
    ILogger<SegmentService> logger,
    TaskBoard? board = null)
{
    private const int FailuresBeforeStopping = 5;
    private const int MaxPreferred = 20;
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(30);

    /// <summary>One ffmpeg run's limit: a 10-minute head of a 35 Mbps remux over SMB is ~2.6 GB (~1 minute here).</summary>
    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(3);

    /// <summary>Episodes shorter than this get nothing (a quarter of it is less than the shortest intro, with room).</summary>
    public static readonly TimeSpan MinDuration = TimeSpan.FromMinutes(1);

    /// <summary>The pause before each ffmpeg run while someone watches (tests shorten it).</summary>
    public static TimeSpan GiveWayDelay { get; set; } = TimeSpan.FromSeconds(5);

    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly ConcurrentQueue<Guid> _preferred = new();
    private volatile bool _busy;

    /// <summary>The <see cref="TaskBoard"/>'s name for it.</summary>
    public const string TaskKey = "segments";

    public bool Enabled => options.Value.Segments.Enabled;

    /// <summary>Whether a pass runs or is asked for.</summary>
    public bool Busy => _busy || _requests.Reader.Count > 0;

    /// <summary>When it tries again after failures ended the last pass; null when it waits to be asked.</summary>
    public DateTime? RetryAt { get; private set; }

    /// <summary>What <see cref="MediaFile.SegmentsKey"/> says once a file's season was decided with it as it is now.</summary>
    public static string KeyOf(long size, DateTime modified) => $"{SeasonSegments.Version}:{SegmentStore.Stamp(size, modified)}";

    /// <summary>Asks for a pass over every show; returns at once.</summary>
    public void Request()
    {
        if (Enabled) _requests.Writer.TryWrite(true);
    }

    /// <summary>Someone plays this episode: its season is done next (and a pass starts if none runs).</summary>
    public void Prefer(Guid fileId)
    {
        if (!Enabled) return;
        if (_preferred.Count < MaxPreferred && !_preferred.Contains(fileId)) _preferred.Enqueue(fileId);
        Request();
    }

    // ---- For the player and progress -----------------------------------------------------------

    /// <summary>
    /// A file's intro and credits so far, or null when there's no such file. Only episodes have them (films, extras,
    /// recordings and discs: none, complete). Asking about an episode the pass hasn't done moves its season to the front.
    /// </summary>
    public async Task<SegmentState?> StateAsync(Guid fileId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var row = await (
                from f in db.MediaFiles.AsNoTracking()
                where f.Id == fileId
                join folder in db.LibraryFolders on f.LibraryFolderId equals folder.Id
                join library in db.Libraries on folder.LibraryId equals library.Id
                select new
                {
                    f.Size, f.ModifiedAt, f.DurationTicks, f.ChaptersJson, f.StreamsJson, f.Container, f.MissingSince, f.ProbeError,
                    f.SegmentsKey, f.Item.Kind, f.Item.SeriesId, folder.IsOffline, library.Type, library.FindIntros,
                })
            .FirstOrDefaultAsync(ct);
        if (row is null) return null;
        if (row.Kind != ItemKind.Episode) return new SegmentState(FileSegments.None, true);

        var segments = await ResolveAsync(db, fileId, row.ChaptersJson, row.DurationTicks, ct);
        var looks = Enabled && row.SeriesId is not null && row.Type == LibraryType.Shows && row.FindIntros && row.Container != "dvd" && row.Container != "bluray" &&
                    row.DurationTicks >= MinDuration.Ticks && row.MissingSince is null && row.ProbeError is null && !row.IsOffline &&
                    Streams(row.StreamsJson).Audio is not null && locator.FfmpegPath is not null &&
                    !SegmentStore.FailedLately(store.DirOf(fileId, row.Size, row.ModifiedAt), DateTime.UtcNow);
        var complete = !looks || row.SegmentsKey == KeyOf(row.Size, row.ModifiedAt);
        if (!complete) Prefer(fileId);
        return new SegmentState(segments, complete);
    }

    /// <summary>A file's intro and credits as the player and progress see them (<see cref="SegmentRules.Resolve"/>).</summary>
    public static async Task<FileSegments> ForFileAsync(StroopwafelCastDbContext db, Guid fileId, CancellationToken ct)
    {
        var file = await db.MediaFiles.AsNoTracking().Where(f => f.Id == fileId).Select(f => new { f.ChaptersJson, f.DurationTicks })
            .FirstOrDefaultAsync(ct);
        return file is null ? FileSegments.None : await ResolveAsync(db, fileId, file.ChaptersJson, file.DurationTicks, ct);
    }

    private static async Task<FileSegments> ResolveAsync(StroopwafelCastDbContext db, Guid fileId, string? chaptersJson, long? durationTicks,
        CancellationToken ct)
    {
        var stored = await db.MediaSegments.AsNoTracking().Where(s => s.MediaFileId == fileId).ToListAsync(ct);
        List<Chapter> chapters;
        try
        {
            chapters = chaptersJson is { Length: > 0 } json ? JsonSerializer.Deserialize<List<Chapter>>(json) ?? [] : [];
        }
        catch (JsonException)
        {
            chapters = [];
        }
        return SegmentRules.Resolve(chapters, (durationTicks ?? 0) / (double)TimeSpan.TicksPerSecond, stored);
    }

    // ---- In the background ---------------------------------------------------------------------

    /// <summary>Runs passes as they're asked for until <paramref name="stoppingToken"/> fires.</summary>
    public async Task RunAsync(CancellationToken stoppingToken)
    {
        if (!Enabled) return;
        var retry = false;
        try
        {
            while (true)
            {
                using (var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
                {
                    if (retry) wait.CancelAfter(RetryAfter);
                    try
                    {
                        await _requests.Reader.WaitToReadAsync(wait.Token);
                    }
                    catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                    {
                        // Time to try again after the failures that ended the last pass.
                    }
                }
                _busy = true; // before the request leaves the channel, so WaitForIdleAsync never sees neither
                _requests.Reader.TryRead(out _);
                try
                {
                    retry = await PassAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Finding intros and credits failed");
                    board?.Fail(TaskKey, ex.Message);
                    retry = true;
                }
                finally
                {
                    _busy = false;
                }
                RetryAt = retry ? DateTime.UtcNow + RetryAfter : null;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    /// <summary>For tests: waits until no pass is running or asked for.</summary>
    public async Task WaitForIdleAsync(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while ((_busy || _requests.Reader.Count > 0) && DateTime.UtcNow < until) await Task.Delay(50);
    }

    private sealed record Candidate(Guid Id, string FullPath, long Size, DateTime Modified, double Duration, int Audio, int? Video,
        string? Container, string? Key, Guid SeriesId, string Series, int Season, DateTime DateAdded)
    {
        public bool Decided => Key == KeyOf(Size, Modified);
    }

    /// <summary>A season's episodes in episode order.</summary>
    private sealed record Season(Guid SeriesId, string Series, int Number, List<Candidate> Episodes);

    private sealed class Pass
    {
        public int Found, Failed, FailedInRow;
        public bool Stopped;
    }

    private enum Outcome { Decided, SetAside, Stopped }

    /// <summary>Finds what's missing; true when failures ended the pass (so it tries again later).</summary>
    private async Task<bool> PassAsync(CancellationToken ct)
    {
        if (locator.FfmpegPath is null)
        {
            logger.LogWarning("No intros or credits: ffmpeg isn't available");
            return false;
        }
        await SweepAsync(ct);
        var seasons = await SeasonsAsync(ct);
        var todo = new LinkedList<Season>(seasons.Where(Pending).OrderByDescending(s => s.Episodes.Max(e => e.DateAdded)));
        if (todo.Count == 0 && _preferred.IsEmpty) return false;

        using var run = board?.Begin(TaskKey);
        var pass = new Pass();
        var total = todo.Sum(s => s.Episodes.Count);
        var done = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            // Takes turns with seek previews, a season each; one someone plays doesn't wait.
            using var turn = _preferred.IsEmpty && todo.Count > 0 ? await gate.EnterAsync(() => !_preferred.IsEmpty, () => run?.Wait(), ct) : null;
            var (next, preferred, reloaded) = await NextAsync(todo, seasons, ct);
            if (reloaded is not null) seasons = reloaded;
            if (next is null) break;
            if (turn is null && !preferred)
            {
                todo.AddFirst(next); // nothing played after all: wait for a turn
                continue;
            }
            run?.Report(done, Math.Max(total, done + next.Episodes.Count));
            var outcome = await SeasonAsync(next, seasons, preferred, pass, run, ct);
            if (outcome == Outcome.SetAside)
            {
                todo.AddFirst(next);
                continue;
            }
            done += next.Episodes.Count;
            if (outcome == Outcome.Stopped) break;
        }
        var summary = (pass.Found > 0 ? $"{pass.Found} episodes got intros or credits" : "Nothing new to find") +
                      (pass.Failed > 0 ? $"; {pass.Failed} couldn't be read" : "") + (pass.Stopped ? "; stopped after failures in a row" : "");
        run?.Finish(pass.Stopped ? TaskResult.Failed : pass.Failed > 0 ? TaskResult.Partial : TaskResult.Ok, summary);
        return pass.Stopped;
    }

    /// <summary>A season with an episode that wasn't decided as it is now (and didn't fail lately).</summary>
    private bool Pending(Season season)
    {
        var now = DateTime.UtcNow;
        return season.Episodes.Any(e => !e.Decided && !SegmentStore.FailedLately(store.DirOf(e.Id, e.Size, e.Modified), now));
    }

    /// <summary>The next season: one someone plays first, else the next newest.</summary>
    private async Task<(Season? Season, bool Preferred, List<Season>? Reloaded)> NextAsync(LinkedList<Season> todo, List<Season> seasons,
        CancellationToken ct)
    {
        List<Season>? reloaded = null;
        while (_preferred.TryDequeue(out var id))
        {
            for (var node = todo.First; node is not null; node = node.Next)
                if (node.Value.Episodes.Any(e => e.Id == id))
                {
                    todo.Remove(node);
                    return (node.Value, true, reloaded);
                }
            if (seasons.Any(s => s.Episodes.Any(e => e.Id == id))) continue; // its season is done already
            // Added since the pass began (a new episode someone plays at once).
            reloaded = seasons = await SeasonsAsync(ct);
            if (seasons.FirstOrDefault(s => s.Episodes.Any(e => e.Id == id)) is { } found && Pending(found))
            {
                for (var node = todo.First; node is not null; node = node.Next)
                    if (node.Value.SeriesId == found.SeriesId && node.Value.Number == found.Number)
                    {
                        todo.Remove(node);
                        break;
                    }
                return (found, true, reloaded);
            }
        }
        if (todo.First is not { } first) return (null, false, reloaded);
        todo.RemoveFirst();
        return (first.Value, false, reloaded);
    }

    /// <summary>Episodes that get intros and credits, by season: in shows libraries with the switch on, on a disk that's there.</summary>
    private async Task<List<Season>> SeasonsAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await (
                from f in db.MediaFiles.AsNoTracking()
                join folder in db.LibraryFolders on f.LibraryFolderId equals folder.Id
                join library in db.Libraries on folder.LibraryId equals library.Id
                join series in db.Items on f.Item.SeriesId equals (Guid?)series.Id
                where f.MissingSince == null && f.ProbeError == null && !folder.IsOffline && f.Container != "dvd" && f.Container != "bluray" &&
                      f.DurationTicks >= MinDuration.Ticks && f.StreamsJson != null && f.Item.Kind == ItemKind.Episode &&
                      library.Type == LibraryType.Shows && library.FindIntros
                select new
                {
                    f.Id, Folder = folder.Path, f.RelativePath, f.Size, f.ModifiedAt, f.DurationTicks, f.StreamsJson, f.Container, f.SegmentsKey,
                    SeriesId = series.Id, Series = series.Title, f.Item.SeasonNumber, f.Item.EpisodeNumber, f.Item.SortTitle, f.Item.DateAdded,
                })
            .ToListAsync(ct);
        return rows
            .Select(r => (Row: r, Streams: Streams(r.StreamsJson)))
            .Where(x => x.Streams.Audio is not null)
            .GroupBy(x => (x.Row.SeriesId, Season: x.Row.SeasonNumber ?? -1))
            .Select(g => new Season(g.Key.SeriesId, g.First().Row.Series, g.Key.Season, g
                .OrderBy(x => x.Row.EpisodeNumber is null).ThenBy(x => x.Row.EpisodeNumber).ThenBy(x => x.Row.SortTitle, StringComparer.Ordinal)
                .Select(x => new Candidate(x.Row.Id, Path.Combine(x.Row.Folder, x.Row.RelativePath), x.Row.Size, x.Row.ModifiedAt,
                    x.Row.DurationTicks!.Value / (double)TimeSpan.TicksPerSecond, x.Streams.Audio!.Value, x.Streams.Video, x.Row.Container,
                    x.Row.SegmentsKey, x.Row.SeriesId, x.Row.Series, g.Key.Season, x.Row.DateAdded))
                .ToList()))
            .ToList();
    }

    /// <summary>The stream indexes to read: the default sound (what the player plays), and the picture.</summary>
    private static (int? Audio, int? Video) Streams(string? streamsJson)
    {
        if (streamsJson is not { Length: > 0 }) return (null, null);
        try
        {
            var streams = JsonSerializer.Deserialize<List<ProbeStream>>(streamsJson) ?? [];
            var audio = streams.FirstOrDefault(s => s.Type == "audio" && s.Default) ?? streams.FirstOrDefault(s => s.Type == "audio");
            return (audio?.Index, streams.FirstOrDefault(s => s.Type == "video")?.Index);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    /// <summary>Removes the fingerprints of files whose row is gone or whose file changed (offline disks keep theirs).</summary>
    private async Task SweepAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var files = await db.MediaFiles.AsNoTracking().Select(f => new { f.Id, f.Size, f.ModifiedAt }).ToListAsync(ct);
        store.Sweep(files.Select(f => Path.GetFileName(store.DirOf(f.Id, f.Size, f.ModifiedAt))).ToHashSet(StringComparer.Ordinal));
    }

    // ---- One season ----------------------------------------------------------------------------

    private async Task<Outcome> SeasonAsync(Season season, List<Season> seasons, bool preferred, Pass pass, TaskRun? run, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var others = seasons.Where(s => s.SeriesId == season.SeriesId && s.Number != season.Number).ToList();
        var needed = new List<Candidate>(season.Episodes);
        if (season.Episodes.Count < 1 + SeasonSegments.Agreeing) needed.AddRange(Neighbours(season, others));

        // Its sound is read first, then the picture where the intros and credits are, then the dark parts of the credits.
        var step = 0;
        var steps = needed.Count + 2 * season.Episodes.Count;
        var name = season.Number < 0 ? season.Series : $"{season.Series} S{season.Number:00}";
        foreach (var c in needed)
        {
            run?.Item(name, step++, steps);
            var dir = store.DirOf(c.Id, c.Size, c.Modified);
            if (SegmentStore.FailedLately(dir, DateTime.UtcNow)) continue;
            if (SegmentStore.ReadPrint(dir, "head") is not null && SegmentStore.ReadPrint(dir, "tail") is not null) continue;
            if (!preferred) await GiveWayAsync(ct);
            if (await FingerprintAsync(c, dir, ct) is { } error)
            {
                logger.LogWarning("No intro or credits for {Path}: {Error}", c.FullPath, error);
                SegmentStore.Fail(dir, error);
                pass.Failed++;
                if (++pass.FailedInRow >= FailuresBeforeStopping)
                {
                    pass.Stopped = true;
                    return Outcome.Stopped;
                }
            }
            else pass.FailedInRow = 0;
            if (SetAside(season)) return Outcome.SetAside;
        }

        var prints = season.Episodes.Select((c, i) => Print(c, i)).OfType<EpisodePrint>().ToList();
        var otherPrints = others.SelectMany(s => s.Episodes.Select((c, i) => Print(c, i))).OfType<EpisodePrint>().ToList();
        var decided = SeasonSegments.Decide(prints, otherPrints);

        // Scene cuts around what the sound found, read once (every frame of ~13 s an edge), for SceneSnap.
        var everyone = season.Episodes.Concat(others.SelectMany(s => s.Episodes)).ToDictionary(e => e.Id);
        var cuts = new Dictionary<Guid, SceneCuts>();
        SceneCuts CutsOf(Guid id) => cuts.TryGetValue(id, out var known) ? known
            : cuts[id] = everyone.TryGetValue(id, out var e) ? SegmentStore.ReadCuts(store.DirOf(e.Id, e.Size, e.Modified)) ?? SceneCuts.None : SceneCuts.None;
        foreach (var d in decided)
        {
            run?.Item(name, step++, steps);
            var c = season.Episodes.First(e => e.Id == d.FileId);
            if (c.Video is not { } video) continue;
            var dir = store.DirOf(c.Id, c.Size, c.Modified);
            var read = CutsOf(c.Id);
            var around = (d.Intro is { } i ? SceneSnap.Needed(i, true, c.Duration) : [])
                .Concat(d.Credits is { } cr ? SceneSnap.Needed(cr, false, c.Duration) : []);
            foreach (var range in around.Where(r => !read.Covers(r)).ToList())
            {
                if (!preferred) await GiveWayAsync(ct);
                if (await SceneCutsAsync(c, video, range, ct) is not { } newCuts) continue;
                cuts[c.Id] = read = read.With(range, newCuts);
                SegmentStore.WriteCuts(dir, read);
                if (SetAside(season)) return Outcome.SetAside;
            }
        }
        List<(SceneCuts, double)> Partners(IReadOnlyList<Partner>? partners) =>
            (partners ?? []).Select(p => (CutsOf(p.FileId), p.Offset)).ToList();

        var rows = new List<MediaSegment>();
        step = needed.Count + season.Episodes.Count; // an episode that couldn't be read isn't decided
        foreach (var d in decided)
        {
            run?.Item(name, step++, steps);
            var c = season.Episodes.First(e => e.Id == d.FileId);
            if (d.Intro is { } intro)
                rows.Add(Row(c.Id, SegmentKind.Intro, SceneSnap.Snap(intro, CutsOf(c.Id), Partners(d.IntroPartners), end: true,
                    SegmentRules.MinIntroSeconds, SegmentRules.MaxIntroSeconds), SegmentSource.Audio));
            var dir = store.DirOf(c.Id, c.Size, c.Modified);
            var tail = SegmentPlan.TailStart(c.Duration);
            if (d.Credits is { } credits)
            {
                var snapped = SceneSnap.Snap(credits, CutsOf(c.Id), Partners(d.CreditsPartners), end: false,
                    SeasonSegments.MinCreditsSeconds, double.MaxValue);
                // The dark keyframes leading into them, read once (from up to five minutes before, or the tail's start).
                var from = Math.Max(0, Math.Min(tail, snapped.Start - DarkCredits.MaxLeadSeconds));
                var lead = SegmentStore.ReadDark(dir);
                if ((lead is null || lead.Count > 0 && lead[0].Time > from + DarkCredits.LeadGapSeconds) && c.Video is { } leadVideo)
                {
                    if (!preferred) await GiveWayAsync(ct);
                    lead = await DarknessAsync(c, leadVideo, from, ct) ?? lead;
                    if (lead is not null) SegmentStore.WriteDark(dir, lead);
                    if (SetAside(season)) return Outcome.SetAside;
                }
                rows.Add(lead is not null && DarkCredits.Lead(lead, snapped.Start) is { } leadStart
                    ? Row(c.Id, SegmentKind.Credits, new SegmentRange(leadStart, snapped.End), SegmentSource.Dark)
                    : Row(c.Id, SegmentKind.Credits, snapped, SegmentSource.Audio));
                continue;
            }
            // No credits in the sound: the tail's dark keyframes, read once.
            var dark = SegmentStore.ReadDark(dir);
            if (dark is null && c.Video is { } video)
            {
                if (!preferred) await GiveWayAsync(ct);
                dark = await DarknessAsync(c, video, tail, ct);
                if (dark is not null) SegmentStore.WriteDark(dir, dark);
                if (SetAside(season)) return Outcome.SetAside;
            }
            if (dark is not null && DarkCredits.Find(dark, c.Duration) is { } start)
                rows.Add(Row(c.Id, SegmentKind.Credits, new SegmentRange(start, c.Duration), SegmentSource.Dark));
        }

        await WriteAsync(season.Episodes, decided.Select(d => season.Episodes.First(e => e.Id == d.FileId)).ToList(), rows, ct);
        var found = rows.Select(r => r.MediaFileId).Distinct().Count();
        pass.Found += found;
        logger.LogInformation("Found intros in {Intros} and credits in {Credits} of {Count} episodes of {Series} season {Season} in {Seconds:0.0} s",
            rows.Count(r => r.Kind == SegmentKind.Intro), rows.Count(r => r.Kind == SegmentKind.Credits), season.Episodes.Count,
            season.Series, season.Number, Stopwatch.GetElapsedTime(started).TotalSeconds);
        return Outcome.Decided;
    }

    /// <summary>Whether someone plays an episode of another season (then this one waits, its fingerprints kept).</summary>
    private bool SetAside(Season season) => _preferred.Any(id => season.Episodes.All(e => e.Id != id));

    /// <summary>For a season too small to agree on its own: the nearest two episodes of the seasons around it.</summary>
    private static IEnumerable<Candidate> Neighbours(Season season, List<Season> others)
    {
        var before = others.Where(s => s.Number < season.Number).MaxBy(s => s.Number);
        var after = others.Where(s => s.Number > season.Number).MinBy(s => s.Number);
        return (before?.Episodes.TakeLast(2) ?? []).Concat(after?.Episodes.Take(2) ?? []);
    }

    private EpisodePrint? Print(Candidate c, int position)
    {
        var dir = store.DirOf(c.Id, c.Size, c.Modified);
        return SegmentStore.ReadPrint(dir, "head") is { } head && SegmentStore.ReadPrint(dir, "tail") is { } tail
            ? new EpisodePrint(c.Id, c.Season, position, c.Duration, head, tail)
            : null;
    }

    private static MediaSegment Row(Guid fileId, SegmentKind kind, SegmentRange range, SegmentSource source) => new()
    {
        MediaFileId = fileId,
        Kind = kind,
        StartTicks = (long)(range.Start * TimeSpan.TicksPerSecond),
        EndTicks = (long)(range.End * TimeSpan.TicksPerSecond),
        Source = source,
    };

    /// <summary>
    /// Replaces the season's segments (an episode that couldn't be read loses what an older state of it had) and marks
    /// the episodes it was decided with as done (unless a file changed meanwhile).
    /// </summary>
    private async Task WriteAsync(List<Candidate> season, List<Candidate> decided, List<MediaSegment> rows, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var ids = season.Select(c => c.Id).ToList();
        var existing = (await db.MediaFiles.Where(f => ids.Contains(f.Id)).Select(f => f.Id).ToListAsync(ct)).ToHashSet();
        await db.MediaSegments.Where(s => ids.Contains(s.MediaFileId)).ExecuteDeleteAsync(ct);
        db.MediaSegments.AddRange(rows.Where(r => existing.Contains(r.MediaFileId)));
        await db.SaveChangesAsync(ct);
        foreach (var c in decided.Where(c => existing.Contains(c.Id)))
        {
            var key = KeyOf(c.Size, c.Modified);
            await db.MediaFiles.Where(f => f.Id == c.Id && f.Size == c.Size && f.ModifiedAt == c.Modified)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.SegmentsKey, key), ct);
        }
        await tx.CommitAsync(ct);
    }

    // ---- ffmpeg --------------------------------------------------------------------------------

    /// <summary>Makes the head and tail fingerprints that are missing; an error, or null when both are there.</summary>
    private async Task<string?> FingerprintAsync(Candidate c, string dir, CancellationToken ct)
    {
        if (SegmentStore.ReadPrint(dir, "head") is null)
        {
            var (head, error) = await PrintAsync(c, 0, SegmentPlan.HeadSeconds(c.Duration), ct);
            if (head is null) return error;
            SegmentStore.WritePrint(dir, "head", head);
        }
        if (SegmentStore.ReadPrint(dir, "tail") is null)
        {
            var start = SegmentPlan.TailStart(c.Duration);
            var (tail, error) = await PrintAsync(c, start, c.Duration - start, ct);
            if (tail is null) return error;
            SegmentStore.WritePrint(dir, "tail", tail);
        }
        return null;
    }

    private async Task<(uint[]? Points, string Error)> PrintAsync(Candidate c, double start, double length, CancellationToken ct)
    {
        var quick = SegmentPlan.QuickOpen(c.Container);
        var (exit, output, error) = await RunFfmpegAsync(SegmentPlan.Fingerprint(c.FullPath, c.Audio, start, length, quick), ct);
        if ((exit != 0 || output.Length < 4) && quick)
            (exit, output, error) = await RunFfmpegAsync(SegmentPlan.Fingerprint(c.FullPath, c.Audio, start, length, false), ct);
        if (exit == 0 && output.Length >= 4) return (SegmentPlan.Points(output), "");
        return (null, error.Length > 0 ? error : $"ffmpeg gave no fingerprint from {start:0.#} s.");
    }

    /// <summary>The keyframes from <paramref name="start"/> to the end and how dark they are; null when ffmpeg couldn't read them.</summary>
    private async Task<List<DarkSample>?> DarknessAsync(Candidate c, int video, double start, CancellationToken ct)
    {
        var quick = SegmentPlan.QuickOpen(c.Container);
        var (exit, _, log) = await RunFfmpegAsync(SegmentPlan.Darkness(c.FullPath, video, start, quick), ct);
        if (exit != 0 && quick) (exit, _, log) = await RunFfmpegAsync(SegmentPlan.Darkness(c.FullPath, video, start, false), ct);
        if (exit == 0) return SegmentPlan.ParseDark(log, start);
        logger.LogDebug("No dark frames read from {Path}: {Error}", c.FullPath, log.Trim());
        return null;
    }

    /// <summary>The scene cuts in a stretch; null when ffmpeg couldn't read it.</summary>
    private async Task<List<SceneCut>?> SceneCutsAsync(Candidate c, int video, double[] range, CancellationToken ct)
    {
        var quick = SegmentPlan.QuickOpen(c.Container);
        var length = range[1] - range[0];
        var (exit, _, log) = await RunFfmpegAsync(SegmentPlan.SceneCuts(c.FullPath, video, range[0], length, quick), ct);
        if (exit != 0 && quick) (exit, _, log) = await RunFfmpegAsync(SegmentPlan.SceneCuts(c.FullPath, video, range[0], length, false), ct);
        if (exit == 0) return SegmentPlan.ParseCuts(log, range[0]);
        logger.LogDebug("No scene cuts read from {Path}: {Error}", c.FullPath, log.Trim());
        return null;
    }

    /// <summary>While someone watches a video or TV, or anything is being converted, a pause before each ffmpeg run.</summary>
    private async Task GiveWayAsync(CancellationToken ct)
    {
        if (GiveWay.Needed(activity, slots)) await Task.Delay(GiveWayDelay, ct);
    }

    /// <summary>One ffmpeg run at low priority: its exit code, its output and its log (or why it was stopped).</summary>
    private async Task<(int Exit, byte[] Output, string Log)> RunFfmpegAsync(List<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(locator.FfmpegPath!) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi.Utf8()) ?? throw new InvalidOperationException("Could not start ffmpeg.");
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        var log = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RunTimeout);
        try
        {
            using var output = new MemoryStream();
            await process.StandardOutput.BaseStream.CopyToAsync(output, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return (process.ExitCode, output.ToArray(), (await log).Trim());
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            ct.ThrowIfCancellationRequested();
            return (-1, [], "ffmpeg took too long.");
        }
    }
}
