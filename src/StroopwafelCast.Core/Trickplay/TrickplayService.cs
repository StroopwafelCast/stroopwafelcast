using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Channels;
using StroopwafelCast.Core.Activity;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Discs;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Core.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SkiaSharp;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Trickplay;

/// <summary>
/// What the player gets: a video's previews so far, and the stamp its sheet URLs carry. <c>Finer</c>: these are the first
/// round's, all made, and the second round's are still to come.
/// </summary>
public sealed record TrickplayState(TrickplayManifest Manifest, string Version, bool Finer = false);

/// <summary>
/// Makes seek previews (trickplay) in the background: per video a thumbnail every <c>IntervalSeconds</c>, 10 × 10 to a
/// WebP sheet (<see cref="TrickplayStore"/>). Scan fast, prepare later: a scan only asks (<see cref="Request"/>); the pass
/// takes one video at a time, newest first, a few thumbnails at a time (<see cref="TrickplayPlan.AtOnce"/>), and only one, with
/// pauses, while someone watches. Two rounds: every video gets a few thumbnails first, and only then more of them
/// (<c>FineIntervalSeconds</c>); players get the second round's once they're all made. While anything is converted it stops.
/// A video someone plays before the pass got to it is done next (<see cref="Prefer"/>): the video in
/// hand is set aside after its current sheet (its manifest keeps its place), and the viewer's previews come sheet by sheet.
/// A DVD's main title and its extras (the titles its item page lists) are videos of their own, read through the disc
/// reader (<see cref="DvdTitleStream"/>) into ffmpeg's stdin.
/// </summary>
public sealed class TrickplayService(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    TrickplayStore store,
    FfmpegLocator locator,
    MediaWorkGate gate, ActivityTracker activity,
    TranscodeSlots slots,
    DvdCatalog discs,
    BlurayCatalog blurays,
    IOptions<StroopwafelCastOptions> options,
    ILogger<TrickplayService> logger,
    TaskBoard? board = null)
{
    private const int Quality = 80;
    private const int MissesBeforeFailing = 10;
    private const int FailuresBeforeStopping = 5;
    private const int MaxPreferred = 20;
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan GrabTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The pause between thumbnails while someone watches (tests shorten it).</summary>
    public static TimeSpan GiveWayDelay { get; set; } = TimeSpan.FromSeconds(1);

    private static readonly ItemKind[] Kinds = [ItemKind.Movie, ItemKind.Episode, ItemKind.Extra, ItemKind.Recording];

    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly ConcurrentQueue<(Guid File, DvdTitleRef? Title)> _preferred = new();
    private volatile bool _busy;

    /// <summary>There may be new videos: a pass in its second round looks again, so they don't wait hours for their first.</summary>
    private volatile bool _added;

    /// <summary>The <see cref="TaskBoard"/>'s name for it.</summary>
    public const string TaskKey = "trickplay";

    public bool Enabled => options.Value.Trickplay.Enabled;

    /// <summary>Whether a pass runs or is asked for.</summary>
    public bool Busy => _busy || _requests.Reader.Count > 0;

    /// <summary>When it tries again after failures ended the last pass; null when it waits to be asked.</summary>
    public DateTime? RetryAt { get; private set; }

    /// <summary>Asks for a pass over every video; returns at once.</summary>
    public void Request()
    {
        if (!Enabled) return;
        _added = true;
        _requests.Writer.TryWrite(true);
    }

    /// <summary>Someone plays this video (a disc: this title): it's done next (and a pass starts if none runs).</summary>
    public void Prefer(Guid fileId, DvdTitleRef? title = null)
    {
        if (!Enabled) return;
        if (_preferred.Count < MaxPreferred && !_preferred.Contains((fileId, title))) _preferred.Enqueue((fileId, title));
        _requests.Writer.TryWrite(true);
    }

    // ---- For the player ------------------------------------------------------------------------

    /// <summary>
    /// A video's previews so far, or null when it gets none (a song, a disc's title that isn't its main title or an
    /// extra, the feature or its library's switch off with nothing made, a video that failed). Asking about a video whose
    /// previews aren't done moves it to the front. <paramref name="title"/>: a disc's title (null: its main title).
    /// </summary>
    public async Task<TrickplayState?> StateAsync(Guid fileId, CancellationToken ct, DvdTitleRef? title = null)
    {
        if (!Enabled) return null;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var row = await (
                from f in db.MediaFiles.AsNoTracking()
                where f.Id == fileId
                join folder in db.LibraryFolders on f.LibraryFolderId equals folder.Id
                join library in db.Libraries on folder.LibraryId equals library.Id
                select new
                {
                    f.Size, f.ModifiedAt, f.DurationTicks, f.StreamsJson, f.Container, f.MissingSince, f.ProbeError, f.Item.Kind,
                    folder.IsOffline, On = library.SeekPreviews || library.Type == LibraryType.Recordings, Folder = folder.Path, f.RelativePath,
                })
            .FirstOrDefaultAsync(ct);
        if (row is null || !Kinds.Contains(row.Kind)) return null;
        var isDisc = row.Container == "dvd";
        if (!isDisc && title is not null) return null;

        var video = VideoOf(row.StreamsJson);
        var duration = row.DurationTicks / (double)TimeSpan.TicksPerSecond ?? 0;
        if (isDisc)
        {
            // The disc tells which title is which (the main title is the file's duration and streams).
            var titles = row.MissingSince is null && !row.IsOffline ? DiscTitles(Path.Combine(row.Folder, row.RelativePath), row.Size, row.ModifiedAt) : [];
            var found = title is null ? titles.FirstOrDefault() : titles.FirstOrDefault(t => t.Title == title);
            if (found.Video is null) return null;
            (title, video, duration) = found;
        }
        var dir = store.DirOf(fileId, row.Size, row.ModifiedAt, title);
        var version = TrickplayStore.Stamp(row.Size, row.ModifiedAt);
        var manifest = store.Read(dir);
        var complete = manifest is { Complete: true };
        if (complete)
        {
            manifest = Measured(dir, manifest!);
            if (store.Read(TrickplayStore.FineDirOf(dir)) is { Complete: true } fine)
                return new TrickplayState(fine with { Picture = manifest.Picture }, TrickplayStore.FineStamp(version, fine));
        }

        var makes = row.On && video is not null && duration > 0 && row.MissingSince is null && row.ProbeError is null &&
                    !row.IsOffline && locator.FfmpegPath is not null && !TrickplayStore.FailedLately(dir, DateTime.UtcNow);
        if (complete)
        {
            var finer = makes && WantsFine(dir, manifest!, DateTime.UtcNow);
            if (finer) Prefer(fileId, title);
            return new TrickplayState(manifest!, version, finer);
        }
        if (!makes) return manifest is { Count: > 0 } ? new TrickplayState(manifest, version) : null;

        Prefer(fileId, title);
        if (manifest is not null) return new TrickplayState(manifest, version);
        var trickplay = options.Value.Trickplay;
        var (width, height) = TrickplayPlan.Size(video!, trickplay.Width);
        var total = TrickplayPlan.Count(duration, trickplay.IntervalSeconds);
        return new TrickplayState(
            new TrickplayManifest(trickplay.IntervalSeconds, width, height, TrickplayPlan.Columns, TrickplayPlan.Rows, 0, total), version);
    }

    private readonly Lock _measuring = new();

    /// <summary>
    /// The manifest with where the picture is inside black bars: measured once, when someone first asks (so videos whose
    /// previews are older get it too), from the sheets (~0.1 s for a film).
    /// </summary>
    private TrickplayManifest Measured(string dir, TrickplayManifest manifest)
    {
        if (manifest.Picture is not null) return manifest;
        lock (_measuring)
        {
            if (store.Read(dir) is { Picture: not null } done) return done;
            try
            {
                if (BlackBars.Measure(dir, manifest) is not { } picture) return manifest;
                manifest = manifest with { Picture = picture };
                store.Write(dir, manifest);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug("Couldn't keep where the picture is in {Dir}: {Error}", dir, ex.Message);
            }
            return manifest;
        }
    }

    /// <summary>
    /// A sheet's file, when <paramref name="version"/> is the video's current stamp and the sheet is made
    /// (<paramref name="title"/>: a disc's title; its main title's when null).
    /// </summary>
    public async Task<string?> SheetAsync(Guid fileId, int sheet, string? version, CancellationToken ct, DvdTitleRef? title = null)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var file = await (
                from f in db.MediaFiles.AsNoTracking()
                where f.Id == fileId
                join folder in db.LibraryFolders on f.LibraryFolderId equals folder.Id
                select new { f.Size, f.ModifiedAt, f.Container, Folder = folder.Path, f.RelativePath })
            .FirstOrDefaultAsync(ct);
        if (file is null || version is null) return null;
        var stamp = TrickplayStore.Stamp(file.Size, file.ModifiedAt);
        if (version != stamp && !version.StartsWith(stamp + "-", StringComparison.Ordinal)) return null;
        if (file.Container != "dvd" && title is not null) return null;
        if (file.Container == "dvd" && title is null)
            title = DiscTitles(Path.Combine(file.Folder, file.RelativePath), file.Size, file.ModifiedAt).Select(t => (DvdTitleRef?)t.Title).FirstOrDefault();
        if (file.Container == "dvd" && title is null) return null;
        var dir = store.DirOf(fileId, file.Size, file.ModifiedAt, title);
        if (version != stamp)
        {
            dir = TrickplayStore.FineDirOf(dir);
            if (store.Read(dir) is not { } fine || version != TrickplayStore.FineStamp(stamp, fine)) return null;
        }
        var path = TrickplayStore.SheetPath(dir, sheet);
        return File.Exists(path) ? path : null;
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
                    logger.LogWarning(ex, "Making seek previews failed");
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

    /// <summary>
    /// A video to make previews of, in the first round or the second (<see cref="Fine"/>); a disc's <see cref="Title"/> is
    /// one of its own.
    /// </summary>
    private sealed record Candidate(Guid Id, string Name, string FullPath, long Size, DateTime Modified, double Duration, ProbeStream Video, string? Container,
        DateTime Added, DvdTitleRef? Title = null, bool Fine = false)
    {
        public (Guid, DvdTitleRef?) Key => (Id, Title);

        public bool IsBluray => Container == "bluray";

        /// <summary>Read by our own disc readers, which feed ffmpeg's stdin.</summary>
        public bool Piped => Title is not null || IsBluray;
    }

    /// <summary>The pass's turn at the <see cref="MediaWorkGate"/>, which it gives back while it stands still.</summary>
    private sealed class Turn(IDisposable? held) : IDisposable
    {
        public IDisposable? Held { get; set; } = held;

        public void Dispose() => Held?.Dispose();
    }

    private enum Outcome { Made, Skipped, Failed, SetAside }

    /// <summary>Makes what's missing; true when failures ended the pass (so it tries again later).</summary>
    private async Task<bool> PassAsync(CancellationToken ct)
    {
        if (locator.FfmpegPath is null)
        {
            logger.LogWarning("No seek previews: ffmpeg isn't available");
            return false;
        }
        await SweepAsync(ct);
        var todo = await TodoAsync(ct);
        if (todo.Count == 0 && _preferred.IsEmpty) return false;

        using var run = board?.Begin(TaskKey);
        int done = 0, made = 0, finer = 0, failed = 0, failedInRow = 0;
        var stopped = false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (_added) todo = await TodoAsync(ct);
            // Takes turns with intros and credits, a video each; one someone plays doesn't wait.
            using var turn = new Turn(_preferred.IsEmpty && todo.Count > 0 ? await gate.EnterAsync(() => !_preferred.IsEmpty, () => run?.Wait(), ct) : null);
            var (next, preferred) = await NextAsync(todo, ct);
            if (next is null) break;
            if (turn.Held is null && !preferred)
            {
                todo.AddFirst(next); // nothing played after all: wait for a turn
                continue;
            }
            // A video in the first round comes back in the second: counted from the start, so the total does not grow.
            var total = done + todo.Prepend(next).Sum(c => TwoRounds && !c.Fine ? 2 : 1);
            run?.Report(done, total);
            var outcome = await MakeAsync(next, preferred, run, () => StandStillAsync(turn, run, done, total, ct), ct);
            if (outcome == Outcome.SetAside)
            {
                todo.AddFirst(next);
                continue;
            }
            done++;
            if (outcome == Outcome.Made)
            {
                failedInRow = 0;
                if (next.Fine) finer++;
                else
                {
                    made++;
                    if (RoundOf(next, DateTime.UtcNow) is { } second)
                    {
                        AddSecond(todo, second);
                        if (preferred) Prefer(second.Id, second.Title); // someone plays it: the rest goes first too
                    }
                }
            }
            else if (outcome == Outcome.Failed)
            {
                failed++;
                if (++failedInRow >= FailuresBeforeStopping)
                {
                    stopped = true;
                    break;
                }
            }
        }
        var summary = (made > 0 ? $"{made} videos got seek previews" + (finer > 0 ? $"; {finer} got more of them" : "")
                          : finer > 0 ? $"{finer} videos got more seek previews" : "Nothing new to make") +
                      (failed > 0 ? $"; {failed} failed" : "") + (stopped ? "; stopped after failures in a row" : "");
        run?.Finish(stopped ? TaskResult.Failed : failed > 0 ? TaskResult.Partial : TaskResult.Ok, summary);
        return stopped;
    }

    /// <summary>What's left to do: the first round newest first, then the second.</summary>
    private async Task<LinkedList<Candidate>> TodoAsync(CancellationToken ct)
    {
        _added = false; // before looking, so what's added meanwhile makes it look again
        var now = DateTime.UtcNow;
        return new LinkedList<Candidate>((await CandidatesAsync(null, ct)).Select(c => RoundOf(c, now)).OfType<Candidate>().OrderBy(c => c.Fine));
    }

    /// <summary>Puts a video whose first round is done in the second, which is newest first too.</summary>
    private static void AddSecond(LinkedList<Candidate> todo, Candidate second)
    {
        for (var node = todo.First; node is not null; node = node.Next)
            if (node.Value.Fine && node.Value.Added < second.Added)
            {
                todo.AddBefore(node, second);
                return;
            }
        todo.AddLast(second);
    }

    /// <summary>While anything is converted, nothing is made: a small server needs all it has. Its turn goes to others.</summary>
    private async Task StandStillAsync(Turn turn, TaskRun? run, int done, int total, CancellationToken ct)
    {
        if (slots.Running == 0) return;
        run?.Wait();
        var held = turn.Held;
        turn.Held = null;
        held?.Dispose();
        while (slots.Running > 0) await Task.Delay(GiveWayDelay, ct);
        if (held is not null) turn.Held = await gate.EnterAsync(() => !_preferred.IsEmpty, null, ct);
        run?.Report(done, total);
    }

    /// <summary>The next video: one someone plays first, else the next newest.</summary>
    private async Task<(Candidate? Candidate, bool Preferred)> NextAsync(LinkedList<Candidate> todo, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        while (_preferred.TryDequeue(out var key))
        {
            for (var node = todo.First; node is not null; node = node.Next)
                if (node.Value.Key == key)
                {
                    todo.Remove(node);
                    return (node.Value, true);
                }
            if ((await CandidatesAsync(key.File, ct)).FirstOrDefault(c => c.Title == key.Title || key.Title is null) is { } found && RoundOf(found, now) is { } needed)
                return (needed, true);
        }
        if (todo.First is not { } first) return (null, false);
        todo.RemoveFirst();
        return (first.Value, false);
    }

    /// <summary>The video in the round it needs next; null when it's done, or failed lately.</summary>
    private Candidate? RoundOf(Candidate c, DateTime now)
    {
        var dir = store.DirOf(c.Id, c.Size, c.Modified, c.Title);
        if (store.Read(dir) is { Complete: true } first) return WantsFine(dir, first, now) ? c with { Fine = true } : null;
        return TrickplayStore.FailedLately(dir, now) ? null : c with { Fine = false };
    }

    private bool TwoRounds => options.Value.Trickplay is { FineIntervalSeconds: > 0 } t && t.FineIntervalSeconds < t.IntervalSeconds;

    /// <summary>Whether a video whose first round is done still needs the second.</summary>
    private bool WantsFine(string dir, TrickplayManifest first, DateTime now)
    {
        var interval = options.Value.Trickplay.FineIntervalSeconds;
        if (interval <= 0 || interval >= first.Interval) return false;
        dir = TrickplayStore.FineDirOf(dir);
        return store.Read(dir) is not { Complete: true } && !TrickplayStore.FailedLately(dir, now);
    }

    /// <summary>
    /// Videos that get previews (one, or all newest first): films, episodes, extras and recordings on a disk that's there;
    /// a disc's main title and extras.
    /// </summary>
    private async Task<List<Candidate>> CandidatesAsync(Guid? only, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var query =
            from f in db.MediaFiles.AsNoTracking()
            join folder in db.LibraryFolders on f.LibraryFolderId equals folder.Id
            join library in db.Libraries on folder.LibraryId equals library.Id
            where f.MissingSince == null && f.ProbeError == null && !folder.IsOffline &&
                  f.DurationTicks > 0 && f.StreamsJson != null && Kinds.Contains(f.Item.Kind) &&
                  (library.SeekPreviews || library.Type == LibraryType.Recordings)
            select new
            {
                f.Id, Folder = folder.Path, f.RelativePath, f.Size, f.ModifiedAt, f.DurationTicks, f.StreamsJson, f.Container, f.Item.DateAdded,
                f.Item.Title, f.Item.SeasonNumber, f.Item.EpisodeNumber,
                Series = db.Items.Where(s => s.Id == f.Item.SeriesId).Select(s => s.Title).FirstOrDefault(),
            };
        if (only is { } id) query = query.Where(f => f.Id == id);
        var rows = await query.OrderByDescending(f => f.DateAdded).ToListAsync(ct);
        List<Candidate> candidates = [];
        foreach (var f in rows)
        {
            var path = Path.Combine(f.Folder, f.RelativePath);
            var name = TaskItem.NameOf(f.Title, f.Series, f.SeasonNumber, f.EpisodeNumber);
            if (f.Container == "dvd")
                candidates.AddRange(DiscTitles(path, f.Size, f.ModifiedAt)
                    .Select(t => new Candidate(f.Id, name, path, f.Size, f.ModifiedAt, t.Duration, t.Video, f.Container, f.DateAdded, t.Title)));
            else if (VideoOf(f.StreamsJson) is { } video)
                candidates.Add(new Candidate(f.Id, name, path, f.Size, f.ModifiedAt, f.DurationTicks!.Value / (double)TimeSpan.TicksPerSecond, video, f.Container, f.DateAdded));
        }
        return candidates;
    }

    /// <summary>
    /// A disc's titles that get previews, as the player plays them: the main title first, then the extras its item page
    /// lists. None when the disc can't be read (the scan says why).
    /// </summary>
    private List<(DvdTitleRef Title, ProbeStream Video, double Duration)> DiscTitles(string path, long size, DateTime modified)
    {
        try
        {
            var (_, disc) = discs.Get(path, size, modified);
            if (DvdProbe.MainTitle(disc) is not { } main) return [];
            List<(DvdTitleRef, ProbeStream, double)> titles = [];
            foreach (var title in DvdExtras.Of(disc, options.Value.Discs.MinExtraSeconds).Select(e => e.Title).Prepend(main))
            {
                var probe = DvdProbe.ForTitle(disc, title);
                if (probe.Video is { } video && probe.DurationTicks > 0)
                    titles.Add((title, video, probe.DurationTicks.Value / (double)TimeSpan.TicksPerSecond));
            }
            return titles;
        }
        catch (Exception ex) when (ex is DvdException or IOException or UnauthorizedAccessException)
        {
            logger.LogDebug("No seek previews for the disc {Path}: {Error}", path, ex.Message);
            return [];
        }
    }

    internal static ProbeStream? VideoOf(string? streamsJson)
    {
        if (streamsJson is not { Length: > 0 }) return null;
        try
        {
            return JsonSerializer.Deserialize<List<ProbeStream>>(streamsJson)?.FirstOrDefault(s => s.Type == "video");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Removes the previews of videos whose row is gone or whose file changed (offline disks keep theirs).</summary>
    private async Task SweepAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var files = await db.MediaFiles.AsNoTracking().Select(f => new { f.Id, f.Size, f.ModifiedAt }).ToListAsync(ct);
        store.Sweep(files.Select(f => Path.GetFileName(store.DirOf(f.Id, f.Size, f.ModifiedAt))).ToHashSet(StringComparer.Ordinal));
    }

    // ---- One video -----------------------------------------------------------------------------

    private async Task<Outcome> MakeAsync(Candidate c, bool preferred, TaskRun? run, Func<Task> standStill, CancellationToken ct)
    {
        var trickplay = options.Value.Trickplay;
        var firstDir = store.DirOf(c.Id, c.Size, c.Modified, c.Title);
        var dir = c.Fine ? TrickplayStore.FineDirOf(firstDir) : firstDir;
        if (TrickplayStore.FailedLately(dir, DateTime.UtcNow)) return Outcome.Skipped;
        var (width, height) = TrickplayPlan.Size(c.Video, trickplay.Width);
        var interval = c.Fine ? trickplay.FineIntervalSeconds : trickplay.IntervalSeconds;
        var total = TrickplayPlan.Count(c.Duration, interval);
        var manifest = store.Read(dir);
        if (manifest is { Complete: true }) return Outcome.Skipped;
        if (manifest is null || manifest.Interval != interval || manifest.Width != width || manifest.Height != height || manifest.Total != total)
        {
            TrickplayStore.Reset(dir); // made with other settings, or a failure that's due again
            manifest = new TrickplayManifest(interval, width, height, TrickplayPlan.Columns, TrickplayPlan.Rows, 0, total);
            store.Write(dir, manifest);
        }

        using var first = c.Fine && store.Read(firstDir) is { Complete: true } made && made.Width == width && made.Height == height
            ? new MadeThumbnails(firstDir, made) : null;
        var ffmpeg = locator.FfmpegPath!;
        var filters = TrickplayPlan.Filters(c.Video, width, height);
        // A buffer for each thumbnail made at the same time.
        var frames = Enumerable.Range(0, c.Piped ? 1 : TrickplayPlan.AtOnce(Environment.ProcessorCount)).Select(_ => new byte[width * height * 4]).ToArray();
        byte[]? last = null;
        var misses = 0;
        var way = c.Piped || !TrickplayPlan.QuickOpen(c.Container) ? Way.Usual : TrickplayPlan.OneFrame(c.Container, c.Video) ? Way.OneFrame : Way.Quick;
        var from = manifest.Count;
        var started = Stopwatch.GetTimestamp();
        for (var sheet = manifest.Count / TrickplayPlan.PerSheet; !manifest.Complete; sheet++)
        {
            var tiles = TrickplayPlan.TilesIn(sheet, total);
            var rows = (tiles + TrickplayPlan.Columns - 1) / TrickplayPlan.Columns;
            using var bitmap = new SKBitmap(new SKImageInfo(TrickplayPlan.Columns * width, rows * height, SKColorType.Rgba8888, SKAlphaType.Opaque));
            bitmap.Erase(SKColors.Black);
            for (var next = 0; next < tiles;)
            {
                await standStill();
                run?.Item(c.Name, sheet * TrickplayPlan.PerSheet + next, total);
                if (!preferred || c.Fine) await GiveWayAsync(ct);
                var atOnce = GiveWay.Needed(activity, slots) ? 1 : frames.Length;
                // The next few to make. The first round's thumbnails between them are read back instead.
                List<(int Tile, Task<(bool Ok, string Error, Way Way)>? Grab, byte[] Frame)> batch = [];
                for (var grabs = 0; next < tiles && grabs < atOnce; next++)
                {
                    var index = sheet * TrickplayPlan.PerSheet + next;
                    if (first is not null && TrickplayPlan.FromFirstRound(index, interval, first.Interval, c.Duration) is { } same)
                    {
                        var copy = new byte[width * height * 4];
                        if (first.Read(same, copy))
                        {
                            batch.Add((next, null, copy));
                            continue;
                        }
                    }
                    var frame = frames[grabs++];
                    batch.Add((next, GrabAsync(ffmpeg, c, TrickplayPlan.PointAt(index, interval, c.Duration), filters, way, frame, ct), frame));
                }
                await Task.WhenAll(batch.Select(b => b.Grab ?? Task.CompletedTask));
                foreach (var (tile, grab, frame) in batch)
                {
                    var (ok, error, used) = grab is null ? (true, "", way) : await grab;
                    if (ok)
                    {
                        // A way that gave no picture isn't tried again for this video.
                        if (used > way) way = used;
                        if (grab is not null) misses = 0;
                        last ??= new byte[frame.Length];
                        Buffer.BlockCopy(frame, 0, last, 0, frame.Length);
                    }
                    else if (++misses >= MissesBeforeFailing)
                    {
                        logger.LogWarning("No seek previews for {Path}{Title}: {Error}", c.FullPath, c.Title is { } t ? $" (title {t})" : "", error);
                        TrickplayStore.Fail(dir, error);
                        return Outcome.Failed;
                    }
                    // A moment that gives no picture shows the one before.
                    if (last is not null) Paste(bitmap, last, tile % TrickplayPlan.Columns * width, tile / TrickplayPlan.Columns * height, width, height);
                }
            }

            using (var image = SKImage.FromBitmap(bitmap))
            using (var webp = image.Encode(SKEncodedImageFormat.Webp, Quality))
            {
                if (webp is null)
                {
                    TrickplayStore.Fail(dir, "Couldn't encode a sheet.");
                    return Outcome.Failed;
                }
                TrickplayStore.WriteSheet(dir, sheet, webp.SaveTo);
            }
            manifest = manifest with { Count = sheet * TrickplayPlan.PerSheet + tiles };
            store.Write(dir, manifest);
            if (!manifest.Complete && (_preferred.Any(key => key != c.Key) || c.Fine && !preferred && _added)) return Outcome.SetAside;
        }
        logger.LogInformation("Made {Count} seek previews of {Path}{Title} in {Seconds:0.0} s", manifest.Count - from, c.FullPath,
            c.Title is { } title ? $" (title {title})" : "", Stopwatch.GetElapsedTime(started).TotalSeconds);
        return Outcome.Made;
    }

    /// <summary>The first round's thumbnails of a video, read back from its sheets (one decoded at a time).</summary>
    private sealed class MadeThumbnails(string dir, TrickplayManifest manifest) : IDisposable
    {
        private SKBitmap? _sheet;
        private int _number = -1;

        public double Interval => manifest.Interval;

        /// <summary>Thumbnail <paramref name="index"/> as RGBA rows; false when it can't be read.</summary>
        public bool Read(int index, byte[] frame)
        {
            if (index < 0 || index >= manifest.Count) return false;
            var perSheet = manifest.Columns * manifest.Rows;
            var (number, tile) = (index / perSheet, index % perSheet);
            if (number != _number)
            {
                _sheet?.Dispose();
                var rows = (Math.Min(perSheet, manifest.Total - number * perSheet) + manifest.Columns - 1) / manifest.Columns;
                _sheet = SKBitmap.Decode(TrickplayStore.SheetPath(dir, number),
                    new SKImageInfo(manifest.Columns * manifest.Width, rows * manifest.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
                _number = number;
            }
            var (x, y) = (tile % manifest.Columns * manifest.Width, tile / manifest.Columns * manifest.Height);
            if (_sheet is null || _sheet.Width < x + manifest.Width || _sheet.Height < y + manifest.Height) return false;
            var pixels = _sheet.GetPixelSpan();
            for (var row = 0; row < manifest.Height; row++)
                pixels.Slice((y + row) * _sheet.RowBytes + x * 4, manifest.Width * 4).CopyTo(frame.AsSpan(row * manifest.Width * 4));
            return true;
        }

        public void Dispose() => _sheet?.Dispose();
    }

    /// <summary>Copies a thumbnail's RGBA rows into the sheet at (<paramref name="x"/>, <paramref name="y"/>).</summary>
    private static void Paste(SKBitmap sheet, byte[] tile, int x, int y, int width, int height)
    {
        var pixels = sheet.GetPixels();
        var rowBytes = sheet.RowBytes;
        for (var row = 0; row < height; row++)
            Marshal.Copy(tile, row * width * 4, pixels + (y + row) * rowBytes + x * 4, width * 4);
    }

    /// <summary>While someone watches a video or TV, a pause before each thumbnail.</summary>
    private async Task GiveWayAsync(CancellationToken ct)
    {
        if (GiveWay.Needed(activity, slots)) await Task.Delay(GiveWayDelay, ct);
    }

    /// <summary>How a thumbnail is read, the quickest first: its keyframe alone, from the file without reading into it, the usual way.</summary>
    private enum Way { OneFrame, Quick, Usual }

    /// <summary>
    /// One thumbnail into <paramref name="frame"/> (RGBA), the usual way when <paramref name="way"/> gives none; the way that
    /// worked, or ffmpeg's error when there's no picture.
    /// </summary>
    private async Task<(bool Ok, string Error, Way Way)> GrabAsync(string ffmpeg, Candidate c, double at, string filters, Way way, byte[] frame, CancellationToken ct)
    {
        for (;; way++)
        {
            var (ok, error) = await GrabOnceAsync(ffmpeg, c, at, filters, way, frame, ct);
            if (ok || way == Way.Usual) return (ok, error, way);
        }
    }

    private async Task<(bool Ok, string Error)> GrabOnceAsync(string ffmpeg, Candidate c, double at, string filters, Way way, byte[] frame, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(GrabTimeout);
        try
        {
            string? error;
            int read;
            if (c.Piped)
                (read, error) = await RunAsync(ffmpeg, TrickplayPlan.DiscArguments(filters, c.IsBluray ? "mpegts" : "mpeg"), () => OpenDisc(c, at), frame, timeout.Token);
            else if (way == Way.OneFrame)
            {
                using var key = new MemoryStream();
                error = await CopyKeyframeAsync(ffmpeg, TrickplayPlan.CopyArguments(c.FullPath, c.Video, at), key, timeout.Token);
                if (key.Length == 0) return (false, error ?? $"ffmpeg gave no picture at {at:0.#} s.");
                key.Position = 0;
                (read, error) = await RunAsync(ffmpeg, TrickplayPlan.FrameArguments(filters), () => key, frame, timeout.Token);
            }
            else
                (read, error) = await RunAsync(ffmpeg, TrickplayPlan.Arguments(c.FullPath, c.Video, at, filters, way == Way.Quick), null, frame, timeout.Token);
            return read == frame.Length ? (true, "") : (false, error ?? $"ffmpeg gave no picture at {at:0.#} s.");
        }
        catch (OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return (false, $"ffmpeg took too long at {at:0.#} s.");
        }
    }

    /// <summary>Runs ffmpeg for one picture: how much of <paramref name="frame"/> it filled, and what went wrong.</summary>
    private static async Task<(int Read, string? Error)> RunAsync(string ffmpeg, List<string> args, Func<Stream>? input, byte[] frame, CancellationToken ct)
    {
        using var process = Start(ffmpeg, args, input is not null);
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var feed = input is null ? Task.FromResult<string?>(null) : Task.Run(() => DiscFeed.Run(process, input, ct), CancellationToken.None);
        try
        {
            var read = await process.StandardOutput.BaseStream.ReadAtLeastAsync(frame, frame.Length, throwOnEndOfStream: false, ct);
            await process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, ct);
            await process.WaitForExitAsync(ct);
            return (read, await feed ?? ((await errors).Trim() is { Length: > 0 } error ? error : null));
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            await feed;
            throw;
        }
    }

    /// <summary>Copies one keyframe into <paramref name="key"/>; ffmpeg's error, if any.</summary>
    private static async Task<string?> CopyKeyframeAsync(string ffmpeg, List<string> args, MemoryStream key, CancellationToken ct)
    {
        using var process = Start(ffmpeg, args, input: false);
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.StandardOutput.BaseStream.CopyToAsync(key, ct);
            await process.WaitForExitAsync(ct);
            return (await errors).Trim() is { Length: > 0 } error ? error : null;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
    }

    private static Process Start(string ffmpeg, List<string> args, bool input)
    {
        var psi = new ProcessStartInfo(ffmpeg) { RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = input, UseShellExecute = false };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        var process = Process.Start(psi.Utf8()) ?? throw new InvalidOperationException("Could not start ffmpeg.");
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return process;
    }

    /// <summary>A disc title from the VOBU at or before <paramref name="at"/>; of a Blu-ray, that one picture.</summary>
    private Stream OpenDisc(Candidate c, double at)
    {
        if (c.Title is not { } title)
        {
            var film = blurays.Get(c.FullPath, c.Size, c.Modified);
            return new BlurayStream(film, [film.Tracks[0]], at, onePicture: true);
        }
        var (source, disc) = discs.Get(c.FullPath, c.Size, c.Modified);
        return new DvdTitleStream(source, disc.TitleSet(title.Vts), title.Pgcn, 0, at);
    }
}
