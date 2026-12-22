using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Discs;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.Metadata;
using StroopwafelCast.Core.Naming;
using StroopwafelCast.Core.Nfo;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Core.Scanning;

/// <summary>
/// Scans one library: per folder an online check, a full walk, then resolve-and-save per top-level entry (one
/// transaction each, so items appear while the scan runs), then the missing pass, then ffprobe for new or changed
/// files. Media folders are only ever read.
/// </summary>
public sealed partial class LibraryScanner(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    ScanProgress progress,
    FfprobeService ffprobe,
    MetadataService metadata,
    ImageStore images,
    ArtworkPrefetcher prefetcher,
    VideoFrames frames,
    SubtitleService subtitles,
    DvdMenuPreparer discMenus,
    Music.AudioConversions conversions,
    Music.Online.MusicInfoService musicInfo,
    Trickplay.TrickplayService trickplay,
    Segments.SegmentService segments,
    Music.LoudnessService loudness,
    IOptions<StroopwafelCastOptions> options,
    ILogger<LibraryScanner> logger)
{
    /// <summary>Files missing in this many consecutive scans of an online folder are removed.</summary>
    public const int MissingScansBeforeRemoval = 2;

    private const int ProbeBatchSize = 25;

    public async Task ScanAsync(Guid libraryId, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var state = progress.Start(libraryId);
        Library? library;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
            library = await db.Libraries.AsNoTracking().Include(l => l.Folders).FirstOrDefaultAsync(l => l.Id == libraryId, ct);
        // Recordings aren't scanned: the recorder writes their rows (a scan would treat a file being written as an orphan).
        if (library is null || library.Type == LibraryType.Recordings) return;

        logger.LogInformation("Scanning {Library}", library.Name);
        var stats = new ScanStats();
        var status = ScanStatus.Ok;
        try
        {
            status = library.Type == LibraryType.Music
                ? await ScanMusicAsync(library, state, stats, ct) // tags, not names: LibraryScanner.Music.cs
                : await ScanVideoAsync(library, state, stats, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await FinishAsync(libraryId, ScanStatus.Cancelled, stats, stopwatch, CancellationToken.None);
            logger.LogInformation("Scan of {Library} cancelled", library.Name);
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Scan of {Library} failed", library.Name);
            await FinishAsync(libraryId, ScanStatus.Failed, stats, stopwatch, CancellationToken.None);
            return;
        }

        await images.SweepAsync(ct);
        await SweepSubtitlesAsync(ct);
        var summary = await FinishAsync(libraryId, status, stats, stopwatch, ct);
        logger.LogInformation("Scanned {Library} in {Seconds:0.0} s: {Summary}", library.Name, stopwatch.Elapsed.TotalSeconds, summary);

        // Artwork downloads after the scan, in the background: pages already work (images download on first view
        // meanwhile), and the scan never waits for TMDB's image server.
        prefetcher.Request();
        discMenus.Request(); // DVD menus too, the same way
        if (library.Type != LibraryType.Music) trickplay.Request(); // and seek previews
        if (library.Type == LibraryType.Shows && library.FindIntros) segments.Request(); // and episodes' intros and credits
        if (library.Type == LibraryType.Music && library.FetchFromInternet) musicInfo.Request(); // and artists' pictures and info
        if (library.Type == LibraryType.Music) loudness.Request(); // and songs' loudness (tags count even with measuring off)
    }

    private async Task<ScanStatus> ScanVideoAsync(Library library, ScanProgress.State state, ScanStats stats, CancellationToken ct)
    {
        var status = ScanStatus.Ok;
        var libraryId = library.Id;
        var online = 0;
        foreach (var folder in library.Folders)
        {
            ct.ThrowIfCancellationRequested();
            var folderStatus = await ScanFolderAsync(library, folder, state, stats, ct);
            if (folderStatus == ScanStatus.Ok) online++;
            else status = ScanStatus.Partial;
        }
        if (online == 0 && library.Folders.Count > 0) status = ScanStatus.Offline;

        // TMDB problems never fail the scan: the pass stops, its items stay pending, and probing still runs. A library
        // that doesn't fetch from the internet skips it.
        var fetch = metadata.IsConfigured && library.FetchFromInternet;
        if (fetch)
        {
            state.Phase(ScanPhase.Metadata);
            var pass = await metadata.RefreshPendingAsync(libraryId, state.Metadata, ct);
            stats.MetadataUpdated = pass.Updated;
            stats.Unmatched = pass.Unmatched;
        }

        // After the metadata pass, so a movie or show that came back under a new name already has its TMDB id and
        // its played state can move over before the old item goes.
        await CarryOverUserDataAsync(ct);
        await RemoveOrphansAsync(libraryId, ct);
        if (metadata.IsConfigured) // people and collections a removed film was the last to hold
        {
            await metadata.RemoveOrphanPeopleAsync(ct);
            await metadata.RemoveOrphanCollectionsAsync(ct);
        }

        if (options.Value.Scan.Probe && ffprobe.IsAvailable)
            await ProbeAsync(library, state, stats, ct);
        if (library.Type is LibraryType.Shows or LibraryType.Movies && frames.Available) // after TMDB and the probe: which have no picture, and a video to take it from
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            await EpisodeFrames.SyncAsync(db, libraryId, ct);
        }
        return status;
    }

    // ---- Folder ------------------------------------------------------------------------------

    private async Task<ScanStatus> ScanFolderAsync(Library library, LibraryFolder folder, ScanProgress.State state, ScanStats stats, CancellationToken ct)
    {
        state.Phase(ScanPhase.Walking);
        var (isOnline, reason) = await Task.Run(() => FolderCheck.Check(folder.Path), ct);
        if (!isOnline)
        {
            await SetFolderStateAsync(library.Id, folder.Id, offline: true,
                [new ResolvedIssue(ScanIssueKind.Offline, "", $"{folder.Path}: {reason} Nothing was changed for this folder.")], ct);
            return ScanStatus.Offline;
        }

        var tree = await Task.Run(() => LibraryWalker.Walk(folder.Path, ct, state.Walking), ct);
        if (tree.Unreadable)
        {
            await SetFolderStateAsync(library.Id, folder.Id, offline: true,
                [new ResolvedIssue(ScanIssueKind.Unreadable, "", $"{folder.Path} could not be listed. Nothing was changed for this folder.")], ct);
            return ScanStatus.Offline;
        }
        await SetFolderStateAsync(library.Id, folder.Id, offline: false, [], ct);

        NfoSource readNfo = file => NfoReader.ReadFile(Path.Combine(folder.Path, file.RelativePath));
        var entries = tree.Files.Where(f => f.IsVideo).Select(f => (Path: f.RelativePath, File: (FsFile?)f, Dir: (FsDir?)null))
            .Concat(tree.Dirs.Where(d => !NamingRules.SidecarFolders.Contains(d.Name)).Select(d => (Path: d.RelativePath, File: (FsFile?)null, Dir: (FsDir?)d)))
            .ToList();

        state.Phase(ScanPhase.Saving, entries.Count);
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            var result = await Task.Run(() => Resolve(library.Type, tree, entry.File, entry.Dir, readNfo), ct);
            if (entry.Dir is { } dir)
            {
                foreach (var unreadable in dir.AllDirs().Prepend(dir).Where(d => d.Unreadable))
                    result.Issues.Add(new(ScanIssueKind.Unreadable, unreadable.RelativePath, "Could not be listed; its files were left alone."));
                if (dir.Unreadable) result.Issues.RemoveAll(i => i.Kind == ScanIssueKind.EmptyFolder);
            }
            var (newFiles, changedFiles) = await SaveEntryAsync(library, folder, tree, result, ct);
            stats.NewFiles += newFiles;
            stats.ChangedFiles += changedFiles;
            state.FolderSaved(entry.Path, newFiles, changedFiles);
        }

        // Only a complete walk may decide that files are gone.
        await MissingPassAsync(folder, tree, entries.Select(e => e.Path).ToHashSet(StringComparer.Ordinal), state, stats, ct);
        return ScanStatus.Ok;
    }

    private static TopLevelResult Resolve(LibraryType type, FsDir root, FsFile? file, FsDir? dir, NfoSource readNfo) => type switch
    {
        LibraryType.Movies when file is not null => MovieResolver.ResolveLooseFile(root, file, readNfo),
        LibraryType.Movies => MovieResolver.ResolveEntry(dir!, readNfo),
        _ when file is not null => ShowResolver.ResolveRoot(new FsDir("", "") { Files = { file } }, readNfo)[0],
        _ => ShowResolver.ResolveEntry(dir!, readNfo),
    };

    private async Task SetFolderStateAsync(Guid libraryId, Guid folderId, bool offline, List<ResolvedIssue> issues, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var folder = await db.LibraryFolders.FirstAsync(f => f.Id == folderId, ct);
        folder.IsOffline = offline;
        if (!offline) folder.LastSeenAt = DateTime.UtcNow;
        await db.ScanIssues.Where(i => i.LibraryFolderId == folderId && i.TopLevelPath == "").ExecuteDeleteAsync(ct);
        db.ScanIssues.AddRange(issues.Select(i => new ScanIssue
        {
            LibraryId = libraryId, LibraryFolderId = folderId, TopLevelPath = "", RelativePath = i.RelativePath, Kind = i.Kind, Message = i.Message,
        }));
        await db.SaveChangesAsync(ct);
    }

    // ---- Saving one top-level entry --------------------------------------------------------

    private async Task<(int New, int Changed)> SaveEntryAsync(Library library, LibraryFolder folder, FsDir tree, TopLevelResult result, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var top = result.TopLevelPath;
        var prefix = top + "/";
        var files = await db.MediaFiles.Where(f => f.LibraryFolderId == folder.Id && (f.RelativePath == top || f.RelativePath.StartsWith(prefix)))
            .ToDictionaryAsync(f => f.RelativePath, StringComparer.Ordinal, ct);
        var session = new SaveSession(db, library, folder, tree, files);

        foreach (var movie in result.Movies)
            await session.SaveMovieAsync(movie, ct);
        if (result.Series is { } series)
            await session.SaveSeriesAsync(series, ct);

        await db.ScanIssues.Where(i => i.LibraryFolderId == folder.Id && i.TopLevelPath == top).ExecuteDeleteAsync(ct);
        foreach (var issue in result.Issues)
        {
            db.ScanIssues.Add(new ScanIssue
            {
                LibraryId = library.Id,
                LibraryFolderId = folder.Id,
                TopLevelPath = top,
                RelativePath = issue.RelativePath,
                Kind = issue.Kind,
                Message = issue.Message,
                ItemId = session.ItemIdForPath(issue.RelativePath),
            });
        }

        await db.SaveChangesAsync(ct);
        // New episodes and changed NFO ratings, before anyone can see them.
        foreach (var root in db.ChangeTracker.Entries<MediaItem>().Select(e => e.Entity.SeriesId ?? e.Entity.ParentId ?? e.Entity.Id).Distinct().ToList())
            await AgeRatings.SyncAsync(db, root, ct);
        await tx.CommitAsync(ct);
        return (session.NewFiles, session.ChangedFiles);
    }

    /// <summary>The state of one entry's save: existing files by path, and the items they belong to.</summary>
    private sealed class SaveSession(StroopwafelCastDbContext db, Library library, LibraryFolder folder, FsDir tree, Dictionary<string, MediaFile> files)
    {
        private readonly Dictionary<Guid, MediaItem?> _items = [];
        private readonly Dictionary<string, Guid> _itemByPath = new(StringComparer.Ordinal);
        public int NewFiles { get; private set; }
        public int ChangedFiles { get; private set; }

        public Guid? ItemIdForPath(string path) => _itemByPath.TryGetValue(path, out var id) ? id : null;

        private async Task<MediaItem?> ItemAsync(Guid id, CancellationToken ct)
        {
            if (!_items.TryGetValue(id, out var item))
                _items[id] = item = await db.Items.FirstOrDefaultAsync(i => i.Id == id, ct);
            return item;
        }

        private async Task<MediaItem?> ItemOfFilesAsync(IEnumerable<FsFile> fsFiles, ItemKind kind, CancellationToken ct)
        {
            foreach (var f in fsFiles)
            {
                if (files.TryGetValue(f.RelativePath, out var existing) && await ItemAsync(existing.ItemId, ct) is { } item && item.Kind == kind)
                    return item;
            }
            return null;
        }

        /// <summary>An existing item whose files are all gone from disk can be taken over (renamed folder, upgraded file).</summary>
        private async Task<bool> AllFilesAbsentAsync(Guid itemId, CancellationToken ct)
        {
            var paths = await db.MediaFiles.Where(f => f.ItemId == itemId).Select(f => new { f.LibraryFolderId, f.RelativePath }).ToListAsync(ct);
            // Files in another folder of the library can't be checked from this walk: never take those over.
            return paths.Count > 0 && paths.All(p => p.LibraryFolderId == folder.Id && !FileExists(p.RelativePath));
        }

        private bool FileExists(string relativePath)
        {
            var parts = relativePath.Split('/');
            var dir = tree;
            foreach (var part in parts[..^1])
            {
                dir = dir.Dirs.FirstOrDefault(d => d.Name == part);
                if (dir is null) return false;
                if (dir.Unreadable) return true; // can't tell: treat as present
            }
            return dir.Files.Any(f => f.Name == parts[^1]);
        }

        private MediaItem NewItem(ItemKind kind, string title, IEnumerable<FsFile> fsFiles, DateTime? dateAdded)
        {
            var item = new MediaItem
            {
                Kind = kind,
                LibraryId = library.Id,
                Title = title,
                SortTitle = NameParser.SortTitle(title, library.MetadataLanguage),
                SearchTitle = NameParser.SearchTitle(title),
                DateAdded = dateAdded ?? fsFiles.Select(f => (DateTime?)f.ModifiedUtc).Min() ?? DateTime.UtcNow,
            };
            db.Items.Add(item);
            _items[item.Id] = item;
            return item;
        }

        // ---- Movies ----

        public async Task SaveMovieAsync(ResolvedMovie movie, CancellationToken ct)
        {
            var item = await ItemOfFilesAsync(movie.Files, ItemKind.Movie, ct);
            if (item is null && movie.FolderPath is { } folderPath)
                item = await db.Items.FirstOrDefaultAsync(i => i.Kind == ItemKind.Movie && i.LibraryFolderId == folder.Id && i.RelativePath == folderPath, ct);
            if (item is null && !movie.Ids.IsEmpty)
            {
                var ids = movie.Ids;
                var candidates = await db.Items.Where(i => i.LibraryId == library.Id && i.Kind == ItemKind.Movie &&
                    ((ids.ImdbId != null && i.ImdbId == ids.ImdbId) || (ids.TmdbId != null && i.TmdbId == ids.TmdbId))).ToListAsync(ct);
                foreach (var candidate in candidates)
                {
                    if (!await AllFilesAbsentAsync(candidate.Id, ct)) continue;
                    item = candidate;
                    await db.MediaFiles.Where(f => f.ItemId == candidate.Id).ExecuteDeleteAsync(ct); // replaced by the new files
                    break;
                }
            }
            item ??= NewItem(ItemKind.Movie, movie.Title, movie.Files, movie.Nfo?.DateAddedUtc);

            item.LibraryFolderId = folder.Id;
            item.RelativePath = movie.FolderPath ?? movie.Files[0].RelativePath;
            item.AltYear = movie.AltYear;
            ApplyMetadata(item, movie.Nfo, movie.Title, movie.Year, movie.Ids, movie.ResolvedBy);
            foreach (var f in movie.Files) SyncFile(item, f);
            await SaveExtrasAsync(item.Id, null, movie.Extras, ct);
            await SyncArtAsync(item, movie.Art, ct);
        }

        // ---- Series ----

        public async Task SaveSeriesAsync(ResolvedSeries series, CancellationToken ct)
        {
            var item = await db.Items.FirstOrDefaultAsync(i => i.Kind == ItemKind.Series && i.LibraryFolderId == folder.Id && i.RelativePath == series.FolderPath, ct);
            if (item is null && !series.Ids.IsEmpty)
            {
                // A renamed show folder: same ids, and its old folder is gone.
                var ids = series.Ids;
                var candidates = await db.Items.Where(i => i.LibraryId == library.Id && i.Kind == ItemKind.Series &&
                    ((ids.TvdbId != null && i.TvdbId == ids.TvdbId) || (ids.TmdbId != null && i.TmdbId == ids.TmdbId) || (ids.ImdbId != null && i.ImdbId == ids.ImdbId)))
                    .ToListAsync(ct);
                item = candidates.FirstOrDefault(c => c.LibraryFolderId == folder.Id && c.RelativePath is not null && tree.Dirs.All(d => d.RelativePath != c.RelativePath));
            }
            item ??= NewItem(ItemKind.Series, series.Title, series.Episodes.Select(e => e.File), series.Nfo?.DateAddedUtc);
            item.LibraryFolderId = folder.Id;
            item.RelativePath = series.FolderPath;
            ApplyMetadata(item, series.Nfo, series.Title, series.Year, series.Ids, series.ResolvedBy);
            await SyncArtAsync(item, series.Art, ct);

            var seasons = await db.Items.Where(i => i.SeriesId == item.Id && i.Kind == ItemKind.Season).ToDictionaryAsync(i => i.SeasonNumber ?? -1, ct);
            var episodesBySeason = series.Episodes.ToLookup(e => e.Season);
            foreach (var resolvedSeason in series.Seasons.Values)
            {
                var number = resolvedSeason.Number;
                var defaultTitle = number == 0 ? "Specials" : $"Season {number}";
                if (!seasons.TryGetValue(number, out var season))
                {
                    season = NewItem(ItemKind.Season, defaultTitle, episodesBySeason[number].Select(e => e.File), resolvedSeason.Nfo?.DateAddedUtc);
                    seasons[number] = season;
                }
                season.ParentId = item.Id;
                season.SeriesId = item.Id;
                season.SeasonNumber = number;
                ApplyMetadata(season, resolvedSeason.Nfo, defaultTitle, null, resolvedSeason.Nfo?.Ids ?? ProviderIds.None, "folder");
                await SyncArtAsync(season, resolvedSeason.Art, ct);
            }

            foreach (var episode in series.Episodes)
                await SaveEpisodeAsync(item, seasons[episode.Season], episode, ct);

            foreach (var group in series.Extras.GroupBy(x => x.SeasonNumber))
                await SaveExtrasAsync(group.Key is { } n && seasons.TryGetValue(n, out var s) ? s.Id : item.Id, item.Id, group.ToList(), ct);
        }

        private async Task SaveEpisodeAsync(MediaItem series, MediaItem season, ResolvedEpisode episode, CancellationToken ct)
        {
            var item = await ItemOfFilesAsync([episode.File], ItemKind.Episode, ct);
            if (item is null && episode.Episode is { } number)
            {
                // Same episode under a new file name (upgrade, rename): take over the old item when its file is gone.
                var candidates = await db.Items.Where(i => i.SeriesId == series.Id && i.Kind == ItemKind.Episode &&
                    i.SeasonNumber == episode.Season && i.EpisodeNumber == number).ToListAsync(ct);
                foreach (var candidate in candidates)
                {
                    if (!await AllFilesAbsentAsync(candidate.Id, ct)) continue;
                    item = candidate;
                    await db.MediaFiles.Where(f => f.ItemId == candidate.Id).ExecuteDeleteAsync(ct);
                    break;
                }
            }
            item ??= NewItem(ItemKind.Episode, episode.Title, [episode.File], episode.Nfo?.DateAddedUtc);

            // New numbers (an edited NFO) make it another episode: drop the TMDB data and fetch it again.
            if (db.Entry(item).State != EntityState.Added &&
                (item.SeasonNumber, item.EpisodeNumber, item.EpisodeNumberEnd) != (episode.Season, episode.Episode, episode.EpisodeEnd))
            {
                if (item.MetadataSource == MetadataSource.Tmdb)
                {
                    item.MetadataSource = MetadataSource.None;
                    item.MetadataRefreshedAt = null;
                    db.Artwork.RemoveRange(await db.Artwork.Where(a => a.ItemId == item.Id && a.Source == ArtworkSource.Tmdb).ToListAsync(ct));
                }
                item.MatchAttemptedAt = null;
            }
            item.ParentId = season.Id;
            item.SeriesId = series.Id;
            item.LibraryFolderId = null;
            item.RelativePath = null;
            item.SeasonNumber = episode.Season;
            item.EpisodeNumber = episode.Episode;
            item.EpisodeNumberEnd = episode.EpisodeEnd;
            ApplyMetadata(item, episode.Nfo, episode.Title, null, episode.Nfo?.Ids ?? ProviderIds.None, episode.ResolvedBy);
            SyncFile(item, episode.File);
            await SyncArtAsync(item, episode.Art, ct);
        }

        private async Task SaveExtrasAsync(Guid ownerId, Guid? seriesId, List<ResolvedExtra> extras, CancellationToken ct)
        {
            foreach (var extra in extras)
            {
                var item = await ItemOfFilesAsync([extra.File], ItemKind.Extra, ct)
                           ?? NewItem(ItemKind.Extra, extra.Title, [extra.File], null);
                item.ParentId = ownerId;
                item.SeriesId = seriesId;
                item.ExtraType = extra.Type;
                item.SeasonNumber = extra.SeasonNumber;
                item.ResolvedBy = "extra";
                SetTitle(item, extra.Title);
                SyncFile(item, extra.File);
            }
        }

        // ---- Metadata, files and art ----

        /// <summary>
        /// Applies the NFO/file data. Items with TMDB (or manual) metadata keep their text; the scanner only records the
        /// local title and ids, and a change in the local ids (a replaced NFO) sends an automatically matched item back
        /// to matching. Ids are compared local against local (<see cref="MediaItem.LocalIdsKey"/>), never against TMDB's.
        /// </summary>
        private void ApplyMetadata(MediaItem item, NfoData? nfo, string fallbackTitle, int? fallbackYear, ProviderIds ids, string resolvedBy)
        {
            var isNew = db.Entry(item).State == EntityState.Added;
            var idsKey = ids.IsEmpty ? null : $"{ids.TmdbId}|{ids.ImdbId}|{ids.TvdbId}";
            var idsChanged = !isNew && item.LocalIdsKey != idsKey;
            item.LocalTitle = nfo?.Title ?? fallbackTitle;
            item.LocalIdsKey = idsKey;
            item.ResolvedBy = resolvedBy;
            item.MetadataLocked = nfo?.Locked ?? false;
            var manual = item.MatchState == MatchState.Manual;

            if (item.MetadataSource is MetadataSource.Tmdb or MetadataSource.Manual)
            {
                if (idsChanged && !manual)
                {
                    item.ImdbId = ids.ImdbId;
                    item.TmdbId = ids.TmdbId;
                    item.TvdbId = ids.TvdbId;
                    item.MatchState = ids.IsEmpty ? MatchState.Unmatched : MatchState.Matched;
                    item.MatchAttemptedAt = null;
                }
                return;
            }

            var before = (item.Title, item.Year);
            SetTitle(item, nfo?.Title ?? fallbackTitle, nfo?.SortTitle);
            item.OriginalTitle = nfo?.OriginalTitle;
            item.Overview = nfo?.Plot;
            item.Tagline = nfo?.Tagline;
            item.Year = nfo?.Year ?? fallbackYear;
            item.PremiereDate = nfo?.Premiered;
            item.EndDate = nfo?.EndDate;
            item.Status = nfo?.Status;
            if (nfo?.RuntimeMinutes is { } minutes) item.RuntimeTicks = TimeSpan.FromMinutes(minutes).Ticks;
            item.CommunityRating = nfo?.Rating;
            item.OfficialRating = nfo?.Mpaa;
            item.Genres = nfo?.Genres.ToList() ?? [];
            item.Studios = nfo?.Studios.ToList() ?? [];
            if (!manual)
            {
                item.ImdbId = ids.ImdbId;
                item.TmdbId = ids.TmdbId;
                item.TvdbId = ids.TvdbId;
                item.MatchState = ids.IsEmpty ? MatchState.Unmatched : MatchState.Matched;
            }
            item.MetadataSource = nfo is null ? MetadataSource.None : MetadataSource.Nfo;
            // Another name, year or id than last time: worth asking TMDB again.
            if (!isNew && (idsChanged || before != (item.Title, item.Year))) item.MatchAttemptedAt = null;
        }

        private void SetTitle(MediaItem item, string title, string? sortTitle = null)
        {
            item.Title = title;
            item.SortTitle = NameParser.SortTitle(sortTitle ?? title, library.MetadataLanguage);
            item.SearchTitle = NameParser.SearchTitle(title);
        }

        private void SyncFile(MediaItem item, FsFile f)
        {
            _itemByPath[f.RelativePath] = item.Id;
            if (files.TryGetValue(f.RelativePath, out var existing))
            {
                existing.ItemId = item.Id;
                existing.MissingSince = null;
                existing.MissingScans = 0;
                if (existing.Size != f.Size || existing.ModifiedAt != f.ModifiedUtc)
                {
                    existing.Size = f.Size;
                    existing.ModifiedAt = f.ModifiedUtc;
                    existing.LastProbedAt = null; // re-probe
                    ChangedFiles++;
                }
                return;
            }
            var created = new MediaFile
            {
                ItemId = item.Id,
                LibraryFolderId = folder.Id,
                RelativePath = f.RelativePath,
                Size = f.Size,
                ModifiedAt = f.ModifiedUtc,
                Container = PlayabilityRules.ContainerOf(f.Name),
            };
            db.MediaFiles.Add(created);
            files[f.RelativePath] = created;
            NewFiles++;
        }

        private async Task SyncArtAsync(MediaItem item, List<FoundArt> art, CancellationToken ct)
        {
            var all = db.Entry(item).State == EntityState.Added
                ? []
                : (await db.Artwork.Where(a => a.ItemId == item.Id).ToListAsync(ct)).Where(a => db.Entry(a).State != EntityState.Deleted).ToList();
            var existing = all.Where(a => a.Source == ArtworkSource.Local).ToList();
            var wanted = art.GroupBy(a => (a.Kind, a.File.RelativePath)).Select(g => g.First()).ToList();
            var kept = new List<Artwork>();
            for (var i = 0; i < wanted.Count; i++)
            {
                var a = wanted[i];
                var row = existing.FirstOrDefault(e => e.Kind == a.Kind && e.RelativePath == a.File.RelativePath && e.LibraryFolderId == folder.Id);
                var hash = ArtHash(folder.Id, a.File);
                if (row is null)
                {
                    row = new Artwork { ItemId = item.Id, Kind = a.Kind, Source = ArtworkSource.Local, LibraryFolderId = folder.Id, RelativePath = a.File.RelativePath, Hash = hash };
                    db.Artwork.Add(row);
                }
                if (row.Hash != hash) (row.Width, row.Height) = (null, null);
                row.Hash = hash;
                row.Size = a.File.Size;
                row.ModifiedAt = a.File.ModifiedUtc;
                row.SortOrder = i;
                kept.Add(row);
            }
            db.Artwork.RemoveRange(existing.Except(kept));

            // Local and TMDB art together: the scanner must not wipe a TMDB poster just because there's no folder.jpg.
            ArtworkSelector.Apply(item, kept.Concat(all.Where(a => a.Source != ArtworkSource.Local)).ToList(), library.PreferLocalArt);
        }
    }

    /// <summary>8 hex characters of the image's identity, size and mtime: a new hash means a new URL.</summary>
    public static string ArtHash(Guid folderId, FsFile file)
    {
        var key = $"{folderId:N}|{file.RelativePath}|{file.Size}|{file.ModifiedUtc.Ticks}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 4));
    }

    // ---- Missing files and orphans ----------------------------------------------------------

    private async Task MissingPassAsync(LibraryFolder folder, FsDir tree, HashSet<string> entryPaths, ScanProgress.State state, ScanStats stats, CancellationToken ct)
    {
        var seen = tree.AllFiles().Where(f => f.IsVideo).Select(f => f.RelativePath).ToHashSet(StringComparer.Ordinal);
        var unreadable = tree.AllDirs().Where(d => d.Unreadable).Select(d => d.RelativePath + "/").ToList();
        bool Absent(string path) => !seen.Contains(path) && !unreadable.Any(u => path.StartsWith(u, StringComparison.Ordinal));

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var all = await db.MediaFiles.Where(f => f.LibraryFolderId == folder.Id).ToListAsync(ct);
        var now = DateTime.UtcNow;
        var missing = 0;
        foreach (var file in all.Where(f => Absent(f.RelativePath)))
        {
            file.MissingSince ??= now;
            file.MissingScans++;
            if (file.MissingScans >= MissingScansBeforeRemoval)
            {
                db.MediaFiles.Remove(file);
                stats.RemovedFiles++;
            }
            else
            {
                missing++;
            }
        }
        stats.MissingFiles += missing;
        state.Missing(missing);

        // Issues of entries that no longer exist.
        var issueScopes = await db.ScanIssues.Where(i => i.LibraryFolderId == folder.Id && i.TopLevelPath != "").Select(i => i.TopLevelPath).Distinct().ToListAsync(ct);
        var gone = issueScopes.Where(p => !entryPaths.Contains(p)).ToList();
        if (gone.Count > 0)
            await db.ScanIssues.Where(i => i.LibraryFolderId == folder.Id && gone.Contains(i.TopLevelPath)).ExecuteDeleteAsync(ct);

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Removes items left without files, then empty seasons and series.</summary>
    /// <summary>
    /// Moves user data (played, favourite, resume point, a show's subtitles) from items about to be removed to the item that replaced them:
    /// a movie with the same TMDB id (else IMDb id, else the same local title and year), a show with the same TMDB id,
    /// an episode of a show with the same TMDB id and the same season and episode. Any library. Merged: played and
    /// favourite stay set, the highest play count and latest play win, an existing resume point is kept.
    /// </summary>
    public async Task CarryOverUserDataAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        const string insert = "INSERT INTO UserItemData (UserId, ItemId, Played, PlayCount, LastPlayedAt, PositionTicks, IsFavorite, SubtitleChoice, WatchChangedAt, UpdatedAt) "
            + "SELECT u.UserId, t.Id, u.Played, u.PlayCount, u.LastPlayedAt, u.PositionTicks, u.IsFavorite, u.SubtitleChoice, u.WatchChangedAt, u.UpdatedAt "
            + "FROM UserItemData u JOIN Items o ON o.Id = u.ItemId ";
        const string merge = """

            ON CONFLICT (UserId, ItemId) DO UPDATE SET
                Played = Played OR excluded.Played,
                IsFavorite = IsFavorite OR excluded.IsFavorite,
                PlayCount = max(PlayCount, excluded.PlayCount),
                LastPlayedAt = CASE WHEN LastPlayedAt IS NULL OR excluded.LastPlayedAt > LastPlayedAt THEN excluded.LastPlayedAt ELSE LastPlayedAt END,
                PositionTicks = CASE WHEN PositionTicks > 0 THEN PositionTicks ELSE excluded.PositionTicks END,
                SubtitleChoice = coalesce(SubtitleChoice, excluded.SubtitleChoice),
                WatchChangedAt = CASE WHEN WatchChangedAt IS NULL OR excluded.WatchChangedAt > WatchChangedAt THEN excluded.WatchChangedAt ELSE WatchChangedAt END
            """;
        const string present = "EXISTS (SELECT 1 FROM MediaFiles f WHERE f.ItemId = t.Id AND f.MissingSince IS NULL)";
        const string gone = "NOT EXISTS (SELECT 1 FROM MediaFiles f WHERE f.ItemId = o.Id)";

        // Movies.
        const string sameMovie = """
            JOIN Items t ON t.Id <> o.Id AND t.Kind = 'Movie' AND (
                (o.TmdbId IS NOT NULL AND t.TmdbId = o.TmdbId)
                OR (o.ImdbId IS NOT NULL AND t.ImdbId = o.ImdbId)
                OR (o.TmdbId IS NULL AND o.ImdbId IS NULL AND o.LocalTitle IS NOT NULL AND t.LocalTitle = o.LocalTitle AND t.Year IS o.Year))
            """;
        await db.Database.ExecuteSqlRawAsync(insert + sameMovie + "\n" + $"""
            WHERE o.Kind = 'Movie' AND {gone} AND {present}
            """ + merge, ct);
        // And what an admin did with its collections (added by hand, taken out); automatic ones come from the metadata pass.
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO CollectionItems (CollectionId, ItemId, Source, Removed, AddedAt)
            SELECT m.CollectionId, t.Id, m.Source, m.Removed, m.AddedAt
            FROM CollectionItems m JOIN Items o ON o.Id = m.ItemId
            """ + "\n" + sameMovie + "\n" + $"""
            WHERE o.Kind = 'Movie' AND (m.Source = 'Manual' OR m.Removed) AND {gone} AND {present}
            ON CONFLICT (CollectionId, ItemId) DO UPDATE SET
                Source = CASE WHEN excluded.Source = 'Manual' THEN 'Manual' ELSE Source END,
                Removed = Removed OR excluded.Removed
            """, ct);
        // And the age an admin chose, for a film and for a show.
        await db.Database.ExecuteSqlRawAsync("UPDATE Items SET ChosenAge = c.Age FROM (SELECT t.Id AS Id, max(o.ChosenAge) AS Age FROM Items o " + sameMovie + $"""

            WHERE o.Kind = 'Movie' AND o.ChosenAge IS NOT NULL AND {gone} AND {present} GROUP BY t.Id) c
            WHERE Items.Id = c.Id AND Items.ChosenAge IS NULL
            """, ct);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE Items SET ChosenAge = c.Age
            FROM (SELECT t.Id AS Id, max(o.ChosenAge) AS Age
                  FROM Items o JOIN Items t ON t.Id <> o.Id AND t.Kind = 'Series' AND t.TmdbId = o.TmdbId
                  WHERE o.Kind = 'Series' AND o.ChosenAge IS NOT NULL
                    AND NOT EXISTS (SELECT 1 FROM Items e JOIN MediaFiles f ON f.ItemId = e.Id WHERE e.SeriesId = o.Id)
                  GROUP BY t.Id) c
            WHERE Items.Id = c.Id AND Items.ChosenAge IS NULL
            """, ct);
        await AgeRatings.SyncAsync(db, null, ct);
        // Episodes: same show (by TMDB id), same season and number.
        await db.Database.ExecuteSqlRawAsync(insert + $"""
            JOIN Items os ON os.Id = o.SeriesId
            JOIN Items ts ON ts.Id <> os.Id AND ts.Kind = 'Series' AND ts.TmdbId = os.TmdbId
            JOIN Items t ON t.SeriesId = ts.Id AND t.Kind = 'Episode' AND t.SeasonNumber = o.SeasonNumber AND t.EpisodeNumber = o.EpisodeNumber
            WHERE o.Kind = 'Episode' AND os.TmdbId IS NOT NULL AND {gone} AND {present}
            """ + merge, ct);
        // Shows (favourites): every episode of the old one is gone, the new one has files.
        await db.Database.ExecuteSqlRawAsync(insert + """
            JOIN Items t ON t.Id <> o.Id AND t.Kind = 'Series' AND t.TmdbId = o.TmdbId
            WHERE o.Kind = 'Series' AND o.TmdbId IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM Items e JOIN MediaFiles f ON f.ItemId = e.Id WHERE e.SeriesId = o.Id)
              AND EXISTS (SELECT 1 FROM Items e JOIN MediaFiles f ON f.ItemId = e.Id WHERE e.SeriesId = t.Id AND f.MissingSince IS NULL)
            """ + merge, ct);
    }

    public async Task RemoveOrphansAsync(Guid libraryId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.Items.Where(i => i.LibraryId == libraryId && (i.Kind == ItemKind.Movie || i.Kind == ItemKind.Episode || i.Kind == ItemKind.Extra)
                                  && !db.MediaFiles.Any(f => f.ItemId == i.Id)).ExecuteDeleteAsync(ct);
        await db.Items.Where(i => i.LibraryId == libraryId && i.Kind == ItemKind.Season && !db.Items.Any(c => c.ParentId == i.Id)).ExecuteDeleteAsync(ct);
        await db.Items.Where(i => i.LibraryId == libraryId && i.Kind == ItemKind.Series && !db.Items.Any(c => c.ParentId == i.Id)).ExecuteDeleteAsync(ct);
    }

    /// <summary>Subtitle extractions of files that are gone or changed.</summary>
    private async Task SweepSubtitlesAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var live = (await db.MediaFiles.AsNoTracking().Select(f => new { f.Id, f.Size, f.ModifiedAt }).ToListAsync(ct))
            .Select(f => SubtitleService.DirName(f.Id, f.Size, f.ModifiedAt)).ToHashSet();
        subtitles.Sweep(live);
    }

    // ---- Probing ----------------------------------------------------------------------------

    private async Task ProbeAsync(Library library, ScanProgress.State state, ScanStats stats, CancellationToken ct)
    {
        var roots = library.Folders.ToDictionary(f => f.Id, f => f.Path);
        List<(Guid Id, Guid FolderId, string Path)> pending;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var offline = await db.LibraryFolders.Where(f => f.LibraryId == library.Id && f.IsOffline).Select(f => f.Id).ToListAsync(ct);
            pending = (await db.MediaFiles
                    .Where(f => f.Item.LibraryId == library.Id && f.LastProbedAt == null && f.MissingSince == null && !offline.Contains(f.LibraryFolderId))
                    .Select(f => new { f.Id, f.LibraryFolderId, f.RelativePath }).ToListAsync(ct))
                .Select(f => (f.Id, f.LibraryFolderId, f.RelativePath)).ToList();
        }
        if (pending.Count == 0) return;

        state.Phase(ScanPhase.Probing, pending.Count);
        var results = new List<(Guid Id, string Name, ProbeResult? Result, string? Error)>();
        var flushLock = new SemaphoreSlim(1, 1);

        async Task FlushAsync(bool force)
        {
            List<(Guid Id, string Name, ProbeResult? Result, string? Error)> batch;
            lock (results)
            {
                if (results.Count == 0 || (!force && results.Count < ProbeBatchSize)) return;
                batch = [.. results];
                results.Clear();
            }
            await flushLock.WaitAsync(CancellationToken.None);
            try
            {
                await SaveProbesAsync(batch);
            }
            finally
            {
                flushLock.Release();
            }
        }

        await Parallel.ForEachAsync(pending, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.Value.Scan.ProbeConcurrency), CancellationToken = ct },
            async (file, token) =>
            {
                var fullPath = Path.Combine(roots[file.FolderId], file.Path);
                ProbeResult? result = null;
                string? error = null;
                if (DvdProbe.IsDisc(file.Path))
                {
                    // A DVD (an ISO image or a VIDEO_TS folder) is read from its info files: the main title. A Blu-ray
                    // image: its main film.
                    try
                    {
                        result = await ProbeDiscAsync(fullPath, token);
                    }
                    catch (Exception ex) when (ex is DvdException or ProbeException or IOException or UnauthorizedAccessException or JsonException
                        or System.ComponentModel.Win32Exception)
                    {
                        error = ex.Message;
                    }
                }
                else
                {
                    try
                    {
                        result = await ffprobe.ProbeAsync(fullPath, token);
                    }
                    catch (ProbeException ex)
                    {
                        error = ex.Message;
                    }
                    catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or JsonException)
                    {
                        error = ex.Message;
                    }
                }
                lock (results) results.Add((file.Id, Path.GetFileName(file.Path), result, error));
                state.Probed(file.Path);
                Interlocked.Increment(ref stats.Probed);
                await FlushAsync(force: false);
            });
        await FlushAsync(force: true);
    }

    private async Task<ProbeResult> ProbeDiscAsync(string fullPath, CancellationToken ct)
    {
        try
        {
            return DvdProbe.Probe(DvdSource.Open(fullPath)).Result;
        }
        catch (BlurayImageException)
        {
            return await BlurayDisc.Open(fullPath).ProbeAsync(ffprobe, ct);
        }
    }

    private async Task SaveProbesAsync(List<(Guid Id, string Name, ProbeResult? Result, string? Error)> batch)
    {
        // Probe results are kept even when the scan gets cancelled halfway.
        await using var db = await dbFactory.CreateDbContextAsync(CancellationToken.None);
        var ids = batch.Select(b => b.Id).ToList();
        var files = await db.MediaFiles.Include(f => f.Item).Where(f => ids.Contains(f.Id)).ToDictionaryAsync(f => f.Id);
        var now = DateTime.UtcNow;
        foreach (var (id, name, result, error) in batch)
        {
            if (!files.TryGetValue(id, out var file)) continue;
            file.LastProbedAt = now;
            file.ProbeError = error;
            if (result is null)
            {
                file.Playability = Playability.Unknown;
                continue;
            }
            ProbeResults.Apply(file, name, result);
            if (file.Item.RuntimeTicks is null && result.DurationTicks is { } ticks)
                file.Item.RuntimeTicks = ticks;
        }
        await db.SaveChangesAsync(CancellationToken.None);
    }

    // ---- Finish -------------------------------------------------------------------------------

    private async Task<ScanSummary> FinishAsync(Guid libraryId, ScanStatus status, ScanStats stats, Stopwatch stopwatch, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var counts = await db.Items.Where(i => i.LibraryId == libraryId).GroupBy(i => i.Kind)
            .Select(g => new { Kind = g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Kind, g => g.Count, ct);
        var issues = await db.ScanIssues.CountAsync(i => i.LibraryId == libraryId, ct);
        var summary = new ScanSummary(
            counts.GetValueOrDefault(ItemKind.Movie), counts.GetValueOrDefault(ItemKind.Series), counts.GetValueOrDefault(ItemKind.Episode),
            counts.GetValueOrDefault(ItemKind.Extra), stats.NewFiles, stats.ChangedFiles, stats.MissingFiles, stats.RemovedFiles,
            stats.Probed, issues, stopwatch.ElapsedMilliseconds, stats.MetadataUpdated, stats.Unmatched,
            counts.GetValueOrDefault(ItemKind.Artist), counts.GetValueOrDefault(ItemKind.Album), counts.GetValueOrDefault(ItemKind.Track));
        var json = JsonSerializer.Serialize(summary);
        await db.Libraries.Where(l => l.Id == libraryId).ExecuteUpdateAsync(s => s
            .SetProperty(l => l.LastScanAt, DateTime.UtcNow)
            .SetProperty(l => l.LastScanStatus, status)
            .SetProperty(l => l.LastScanSummary, json), ct);
        return summary;
    }

    private sealed class ScanStats
    {
        public int NewFiles;
        public int ChangedFiles;
        public int MissingFiles;
        public int RemovedFiles;
        public int Probed;
        public int MetadataUpdated;
        public int Unmatched;
    }
}
