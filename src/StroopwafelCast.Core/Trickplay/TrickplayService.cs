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

/// <summary>What the player gets: a video's previews so far, and the stamp its sheet URLs carry.</summary>
public sealed record TrickplayState(TrickplayManifest Manifest, string Version);

/// <summary>
/// Makes seek previews (trickplay) in the background: per video a thumbnail every <c>IntervalSeconds</c>, 10 × 10 to a
/// WebP sheet (<see cref="TrickplayStore"/>). Scan fast, prepare later: a scan only asks (<see cref="Request"/>); the pass
/// takes one video at a time, newest first, one thumbnail at a time (<see cref="TrickplayPlan"/>), and slows down while
/// someone watches. A video someone plays before the pass got to it is done next (<see cref="Prefer"/>): the video in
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

    /// <summary>How much of a disc title is fed to ffmpeg for one thumbnail before it counts as giving none.</summary>
    private const int MaxDiscFeed = 8 * 1024 * 1024;

    /// <summary>The pause between thumbnails while someone watches (tests shorten it).</summary>
    public static TimeSpan GiveWayDelay { get; set; } = TimeSpan.FromSeconds(1);

    private static readonly ItemKind[] Kinds = [ItemKind.Movie, ItemKind.Episode, ItemKind.Extra, ItemKind.Recording];

    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly ConcurrentQueue<(Guid File, DvdTitleRef? Title)> _preferred = new();
    private volatile bool _busy;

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
        if (Enabled) _requests.Writer.TryWrite(true);
    }

    /// <summary>Someone plays this video (a disc: this title): it's done next (and a pass starts if none runs).</summary>
    public void Prefer(Guid fileId, DvdTitleRef? title = null)
    {
        if (!Enabled) return;
        if (_preferred.Count < MaxPreferred && !_preferred.Contains((fileId, title))) _preferred.Enqueue((fileId, title));
        Request();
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
        if (manifest is { Complete: true }) return new TrickplayState(Measured(dir, manifest), version);

        var makes = row.On && video is not null && duration > 0 && row.MissingSince is null && row.ProbeError is null &&
                    !row.IsOffline && locator.FfmpegPath is not null && !TrickplayStore.FailedLately(dir, DateTime.UtcNow);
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
        if (file is null || version != TrickplayStore.Stamp(file.Size, file.ModifiedAt)) return null;
        if (file.Container != "dvd" && title is not null) return null;
        if (file.Container == "dvd" && title is null)
            title = DiscTitles(Path.Combine(file.Folder, file.RelativePath), file.Size, file.ModifiedAt).Select(t => (DvdTitleRef?)t.Title).FirstOrDefault();
        if (file.Container == "dvd" && title is null) return null;
        var path = TrickplayStore.SheetPath(store.DirOf(fileId, file.Size, file.ModifiedAt, title), sheet);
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

    /// <summary>A video to make previews of; a disc's <see cref="Title"/> is one of its own.</summary>
    private sealed record Candidate(Guid Id, string FullPath, long Size, DateTime Modified, double Duration, ProbeStream Video, string? Container,
        DvdTitleRef? Title = null)
    {
        public (Guid, DvdTitleRef?) Key => (Id, Title);

        public bool IsBluray => Container == "bluray";

        /// <summary>Read by our own disc readers, which feed ffmpeg's stdin.</summary>
        public bool Piped => Title is not null || IsBluray;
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
        var now = DateTime.UtcNow;
        var todo = new LinkedList<Candidate>((await CandidatesAsync(null, ct)).Where(c => NeedsWork(c, now)));
        if (todo.Count == 0 && _preferred.IsEmpty) return false;

        using var run = board?.Begin(TaskKey);
        int done = 0, made = 0, failed = 0, failedInRow = 0;
        var stopped = false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            // Takes turns with intros and credits, a video each; one someone plays doesn't wait.
            using var turn = _preferred.IsEmpty && todo.Count > 0 ? await gate.EnterAsync(() => !_preferred.IsEmpty, () => run?.Wait(), ct) : null;
            var (next, preferred) = await NextAsync(todo, ct);
            if (next is null) break;
            if (turn is null && !preferred)
            {
                todo.AddFirst(next); // nothing played after all: wait for a turn
                continue;
            }
            run?.Report(done, done + todo.Count + 1);
            var outcome = await MakeAsync(next, preferred, ct);
            if (outcome == Outcome.SetAside)
            {
                todo.AddFirst(next);
                continue;
            }
            done++;
            if (outcome == Outcome.Made)
            {
                made++;
                failedInRow = 0;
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
        var summary = (made > 0 ? $"{made} videos got seek previews" : "Nothing new to make") +
                      (failed > 0 ? $"; {failed} failed" : "") + (stopped ? "; stopped after failures in a row" : "");
        run?.Finish(stopped ? TaskResult.Failed : failed > 0 ? TaskResult.Partial : TaskResult.Ok, summary);
        return stopped;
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
            if ((await CandidatesAsync(key.File, ct)).FirstOrDefault(c => c.Title == key.Title || key.Title is null) is { } found && NeedsWork(found, now))
                return (found, true);
        }
        if (todo.First is not { } first) return (null, false);
        todo.RemoveFirst();
        return (first.Value, false);
    }

    private bool NeedsWork(Candidate c, DateTime now)
    {
        var dir = store.DirOf(c.Id, c.Size, c.Modified, c.Title);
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
            select new { f.Id, Folder = folder.Path, f.RelativePath, f.Size, f.ModifiedAt, f.DurationTicks, f.StreamsJson, f.Container, f.Item.DateAdded };
        if (only is { } id) query = query.Where(f => f.Id == id);
        var rows = await query.OrderByDescending(f => f.DateAdded).ToListAsync(ct);
        List<Candidate> candidates = [];
        foreach (var f in rows)
        {
            var path = Path.Combine(f.Folder, f.RelativePath);
            if (f.Container == "dvd")
                candidates.AddRange(DiscTitles(path, f.Size, f.ModifiedAt)
                    .Select(t => new Candidate(f.Id, path, f.Size, f.ModifiedAt, t.Duration, t.Video, f.Container, t.Title)));
            else if (VideoOf(f.StreamsJson) is { } video)
                candidates.Add(new Candidate(f.Id, path, f.Size, f.ModifiedAt, f.DurationTicks!.Value / (double)TimeSpan.TicksPerSecond, video, f.Container));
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

    private async Task<Outcome> MakeAsync(Candidate c, bool preferred, CancellationToken ct)
    {
        var trickplay = options.Value.Trickplay;
        var dir = store.DirOf(c.Id, c.Size, c.Modified, c.Title);
        if (TrickplayStore.FailedLately(dir, DateTime.UtcNow)) return Outcome.Skipped;
        var (width, height) = TrickplayPlan.Size(c.Video, trickplay.Width);
        var interval = trickplay.IntervalSeconds;
        var total = TrickplayPlan.Count(c.Duration, interval);
        var manifest = store.Read(dir);
        if (manifest is { Complete: true }) return Outcome.Skipped;
        if (manifest is null || manifest.Interval != interval || manifest.Width != width || manifest.Height != height || manifest.Total != total)
        {
            TrickplayStore.Reset(dir); // made with other settings, or a failure that's due again
            manifest = new TrickplayManifest(interval, width, height, TrickplayPlan.Columns, TrickplayPlan.Rows, 0, total);
            store.Write(dir, manifest);
        }

        var ffmpeg = locator.FfmpegPath!;
        var filters = TrickplayPlan.Filters(c.Video, width, height);
        var frame = new byte[width * height * 4];
        byte[]? last = null;
        var misses = 0;
        var quick = c.Title is null && TrickplayPlan.QuickOpen(c.Container);
        var from = manifest.Count;
        var started = Stopwatch.GetTimestamp();
        for (var sheet = manifest.Count / TrickplayPlan.PerSheet; !manifest.Complete; sheet++)
        {
            var tiles = TrickplayPlan.TilesIn(sheet, total);
            var rows = (tiles + TrickplayPlan.Columns - 1) / TrickplayPlan.Columns;
            using var bitmap = new SKBitmap(new SKImageInfo(TrickplayPlan.Columns * width, rows * height, SKColorType.Rgba8888, SKAlphaType.Opaque));
            bitmap.Erase(SKColors.Black);
            for (var i = 0; i < tiles; i++)
            {
                if (!preferred) await GiveWayAsync(ct);
                var at = TrickplayPlan.PointAt(sheet * TrickplayPlan.PerSheet + i, interval, c.Duration);
                var (ok, error) = await GrabAsync(ffmpeg, c, at, filters, quick, frame, ct);
                if (!ok && quick)
                {
                    // Its header didn't tell ffmpeg enough after all: the usual open, for the rest of this video too.
                    (ok, error) = await GrabAsync(ffmpeg, c, at, filters, false, frame, ct);
                    if (ok) quick = false;
                }
                if (ok)
                {
                    misses = 0;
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
                if (last is not null) Paste(bitmap, last, i % TrickplayPlan.Columns * width, i / TrickplayPlan.Columns * height, width, height);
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
            if (!manifest.Complete && _preferred.Any(key => key != c.Key)) return Outcome.SetAside;
        }
        logger.LogInformation("Made {Count} seek previews of {Path}{Title} in {Seconds:0.0} s", manifest.Count - from, c.FullPath,
            c.Title is { } title ? $" (title {title})" : "", Stopwatch.GetElapsedTime(started).TotalSeconds);
        return Outcome.Made;
    }

    /// <summary>Copies a thumbnail's RGBA rows into the sheet at (<paramref name="x"/>, <paramref name="y"/>).</summary>
    private static void Paste(SKBitmap sheet, byte[] tile, int x, int y, int width, int height)
    {
        var pixels = sheet.GetPixels();
        var rowBytes = sheet.RowBytes;
        for (var row = 0; row < height; row++)
            Marshal.Copy(tile, row * width * 4, pixels + (y + row) * rowBytes + x * 4, width * 4);
    }

    /// <summary>While someone watches a video or TV, or anything is being converted, a pause before each thumbnail.</summary>
    private async Task GiveWayAsync(CancellationToken ct)
    {
        if (GiveWay.Needed(activity, slots)) await Task.Delay(GiveWayDelay, ct);
    }

    /// <summary>One thumbnail into <paramref name="frame"/> (RGBA); false with ffmpeg's error when there's no picture.</summary>
    private async Task<(bool Ok, string Error)> GrabAsync(string ffmpeg, Candidate c, double at, string filters, bool quick,
        byte[] frame, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(ffmpeg)
        {
            RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = c.Piped, UseShellExecute = false,
        };
        foreach (var arg in !c.Piped ? TrickplayPlan.Arguments(c.FullPath, c.Video, at, filters, quick) : TrickplayPlan.DiscArguments(filters, c.IsBluray ? "mpegts" : "mpeg"))
            psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi.Utf8()) ?? throw new InvalidOperationException("Could not start ffmpeg.");
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(GrabTimeout);
        var feed = c.Piped ? Task.Run(() => FeedDisc(process, c, at, timeout.Token), CancellationToken.None) : Task.FromResult<string?>(null);
        try
        {
            var read = await process.StandardOutput.BaseStream.ReadAtLeastAsync(frame, frame.Length, throwOnEndOfStream: false, timeout.Token);
            await process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            var discError = await feed;
            if (read == frame.Length) return (true, "");
            var error = (await errors).Trim();
            return (false, discError ?? (error.Length > 0 ? error : $"ffmpeg gave no picture at {at:0.#} s."));
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            await feed;
            ct.ThrowIfCancellationRequested();
            return (false, $"ffmpeg took too long at {at:0.#} s.");
        }
    }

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

    /// <summary>
    /// Feeds ffmpeg a disc title from the VOBU at or before <paramref name="at"/> (of a Blu-ray, that one picture) until it has its picture (it exits) or
    /// <see cref="MaxDiscFeed"/> went in; the disc reader's error when it couldn't be read.
    /// </summary>
    private string? FeedDisc(Process process, Candidate c, double at, CancellationToken ct)
    {
        var input = process.StandardInput.BaseStream;
        try
        {
            using var stream = OpenDisc(c, at);
            var buffer = new byte[64 * 1024];
            for (var fed = 0; fed < MaxDiscFeed && !ct.IsCancellationRequested;)
            {
                var n = stream.Read(buffer);
                if (n == 0) break;
                try
                {
                    input.Write(buffer, 0, n);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                {
                    return null; // ffmpeg has its picture and went
                }
                fed += n;
            }
            return null;
        }
        catch (Exception ex) when (ex is DvdException or IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
        finally
        {
            try { input.Close(); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        }
    }
}
