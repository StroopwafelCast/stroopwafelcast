using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.Metadata.Tmdb;
using StroopwafelCast.Core.Naming;
using StroopwafelCast.Core.Scanning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Core.Metadata;

public enum RefreshOutcome
{
    Updated,
    NoMatch,
    NotFound,
}

/// <summary>A TMDB entry offered by Identify.</summary>
public sealed record IdentifyCandidate(int TmdbId, string Title, string? OriginalTitle, int? Year, string? Overview, string? PosterPath, bool IsCurrent);

/// <summary>The Identify input can't be used (bad id, wrong kind); shown to the admin as a 400.</summary>
public sealed class IdentifyException(string message) : Exception(message);

/// <summary>An alternative episode order offered for a series.</summary>
public sealed record EpisodeOrder(string Id, string Name, int Type, int Seasons, int Episodes);

/// <summary>Counts of one scan's metadata pass.</summary>
public sealed record MetadataPassResult(int Pending, int Updated, int Unmatched, int Failed, string? StoppedBecause);

/// <summary>
/// The last TMDB problem, for the admin: <see cref="TmdbClient"/> reports every failure (scans, Identify, person bios)
/// and clears it with the next answer.
/// </summary>
public sealed class TmdbStatus
{
    public string? LastError { get; private set; }
    public DateTime? LastErrorAt { get; private set; }

    /// <summary>TMDB rejected the key (401): revoked or wrong, so the admin is told how to set another.</summary>
    public bool KeyRejected { get; private set; }

    public void Failed(string message, bool keyRejected = false)
    {
        LastError = message;
        LastErrorAt = DateTime.UtcNow;
        KeyRejected = keyRejected;
    }

    public void Succeeded()
    {
        if (LastError is null) return;
        LastError = null;
        LastErrorAt = null;
        KeyRejected = false;
    }
}

/// <summary>
/// Matches movies and series to TMDB and applies what it finds: text in the library language (English for gaps), cast,
/// and one TMDB image per kind. Fetches happen outside any transaction; each item is then written in one short
/// transaction behind a single write gate. A lock per item keeps the scan, Identify and Refresh from overlapping.
/// </summary>
public sealed partial class MetadataService(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    TmdbClient tmdb,
    ArtworkPrefetcher prefetcher,
    IOptions<StroopwafelCastOptions> options,
    ILogger<MetadataService> logger)
{
    private readonly TmdbMatcher _matcher = new(tmdb);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _itemLocks = new();

    public bool IsConfigured => tmdb.IsConfigured;

    // ---- Scan pass -----------------------------------------------------------------------------

    /// <summary>
    /// Fetches the library's pending movies and series: never tried, due for a refresh, or a series with new seasons or
    /// episodes. One failing item is logged and skipped; TMDB being unavailable stops the pass (nothing is marked tried).
    /// </summary>
    public async Task<MetadataPassResult> RefreshPendingAsync(Guid libraryId, Action<int, int>? progress, CancellationToken ct)
    {
        if (!IsConfigured) return new MetadataPassResult(0, 0, 0, 0, "not configured");
        var cutoff = DateTime.UtcNow.AddDays(-options.Value.Tmdb.RefreshDays);
        List<Guid> pending;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            pending = await db.Items.Where(i => i.LibraryId == libraryId && (i.Kind == ItemKind.Movie || i.Kind == ItemKind.Series) && !i.MetadataLocked &&
                    (i.MatchAttemptedAt == null
                     || (i.MetadataRefreshedAt != null && i.MetadataRefreshedAt < cutoff)
                     || (i.MetadataRefreshedAt == null && i.MatchAttemptedAt < cutoff)
                     || (i.Kind == ItemKind.Series && db.Items.Any(c => c.SeriesId == i.Id && (c.Kind == ItemKind.Season || c.Kind == ItemKind.Episode) && c.MatchAttemptedAt == null))))
                .OrderBy(i => i.SortTitle).Select(i => i.Id).ToListAsync(ct);
        }
        if (pending.Count == 0) return new MetadataPassResult(0, 0, 0, 0, null);

        var done = 0;
        var updated = 0;
        var unmatched = 0;
        var failed = 0;
        string? stopped = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        progress?.Invoke(0, pending.Count);
        try
        {
            await Parallel.ForEachAsync(pending, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.Value.Tmdb.Concurrency), CancellationToken = stop.Token },
                async (id, token) =>
                {
                    try
                    {
                        var outcome = await UpdateAsync(id, null, manual: false, token);
                        if (outcome == RefreshOutcome.Updated) Interlocked.Increment(ref updated);
                        else if (outcome == RefreshOutcome.NoMatch) Interlocked.Increment(ref unmatched);
                    }
                    catch (TmdbUnavailableException ex)
                    {
                        stopped ??= ex.Message;
                        await stop.CancelAsync();
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Interlocked.Increment(ref failed);
                        logger.LogWarning(ex, "Metadata for item {Id} failed", id);
                        await MarkAttemptedAsync(id, CancellationToken.None);
                    }
                    progress?.Invoke(Interlocked.Increment(ref done), pending.Count);
                });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && stopped is not null)
        {
            // TMDB went away: the rest stays pending for the next scan.
        }
        if (stopped is not null) logger.LogWarning("Metadata pass stopped: {Reason}", stopped);
        return new MetadataPassResult(pending.Count, updated, unmatched, failed, stopped);
    }

    // ---- Admin actions -------------------------------------------------------------------------

    /// <summary>Fetches again with the item's TMDB id, or searches when it has none.</summary>
    public async Task<RefreshOutcome> RefreshAsync(Guid itemId, CancellationToken ct) => Prefetch(await UpdateAsync(itemId, null, manual: false, ct));

    /// <summary>Ties the item to this TMDB entry (MatchState Manual: scans never change it) and fetches it.</summary>
    public async Task<RefreshOutcome> IdentifyAsync(Guid itemId, int tmdbId, CancellationToken ct) => Prefetch(await UpdateAsync(itemId, tmdbId, manual: true, ct));

    /// <summary>New artwork from an admin action downloads in the background (the scan asks after it's done).</summary>
    private RefreshOutcome Prefetch(RefreshOutcome outcome)
    {
        if (outcome == RefreshOutcome.Updated) prefetcher.Request();
        return outcome;
    }

    /// <summary>
    /// Candidates for Identify. A TMDB id or an IMDb id wins over the name; a <c>tt…</c> id or an IMDb/TMDB link pasted as
    /// the name is recognised. The name defaults to the item's title.
    /// </summary>
    public async Task<List<IdentifyCandidate>> SearchCandidatesAsync(Guid itemId, string? name, int? year, string? imdbId, int? tmdbId, CancellationToken ct)
    {
        var (item, library, _) = await LoadAsync(itemId, ct) ?? throw new KeyNotFoundException("Item not found.");
        var kind = KindOf(item);
        var lang = library.MetadataLanguage;

        name = name?.Trim();
        if (!string.IsNullOrEmpty(name))
        {
            if (ImdbIdRegex().Match(name) is { Success: true } imdb)
            {
                imdbId ??= imdb.Value;
                name = null;
            }
            else if (TmdbLinkRegex().Match(name) is { Success: true } link)
            {
                var linkKind = link.Groups["type"].Value == "movie" ? MatchKind.Movie : MatchKind.Series;
                if (linkKind != kind)
                    throw new IdentifyException(kind == MatchKind.Movie ? "That's a TMDB TV link; this is a movie." : "That's a TMDB movie link; this is a TV show.");
                tmdbId ??= int.Parse(link.Groups["id"].Value, System.Globalization.CultureInfo.InvariantCulture);
                name = null;
            }
        }
        if (imdbId is not null && !ImdbIdRegex().IsMatch(imdbId))
            throw new IdentifyException("An IMDb id looks like tt0110413.");
        imdbId = imdbId is null ? null : ImdbIdRegex().Match(imdbId).Value;

        var candidates = new List<IdentifyCandidate>();
        if (tmdbId is { } id)
        {
            if (kind == MatchKind.Movie && await tmdb.GetMovieAsync(id, lang, ct) is { } m)
            {
                var mapped = TmdbMapper.Movie(m, lang);
                candidates.Add(new(m.Id, mapped.Title, m.OriginalTitle, m.ReleaseDate?.Year, mapped.Overview, m.PosterPath, m.Id == item.TmdbId));
            }
            else if (kind == MatchKind.Series && await tmdb.GetTvAsync(id, lang, [], ct) is { } t)
            {
                var mapped = TmdbMapper.Series(t, lang);
                candidates.Add(new(t.Id, mapped.Title, t.OriginalName, t.FirstAirDate?.Year, mapped.Overview, t.PosterPath, t.Id == item.TmdbId));
            }
            return candidates;
        }

        if (imdbId is not null)
        {
            var find = await tmdb.FindByImdbIdAsync(imdbId, lang, ct);
            if (kind == MatchKind.Movie)
                candidates.AddRange((find?.MovieResults ?? []).Select(m => new IdentifyCandidate(m.Id, m.Title ?? m.OriginalTitle ?? "", m.OriginalTitle, m.ReleaseDate?.Year, m.Overview, m.PosterPath, m.Id == item.TmdbId)));
            else
                candidates.AddRange((find?.TvResults ?? []).Select(t => new IdentifyCandidate(t.Id, t.Name ?? t.OriginalName ?? "", t.OriginalName, t.FirstAirDate?.Year, t.Overview, t.PosterPath, t.Id == item.TmdbId)));
            return candidates;
        }

        var text = string.IsNullOrWhiteSpace(name) ? item.LocalTitle ?? item.Title : name;
        if (kind == MatchKind.Movie)
        {
            var results = await tmdb.SearchMoviesAsync(text, year, lang, ct);
            if (results.Count == 0 && year is not null) results = await tmdb.SearchMoviesAsync(text, null, lang, ct);
            candidates.AddRange(results.Select(m => new IdentifyCandidate(m.Id, m.Title ?? m.OriginalTitle ?? "", m.OriginalTitle, m.ReleaseDate?.Year, m.Overview, m.PosterPath, m.Id == item.TmdbId)));
        }
        else
        {
            var results = await tmdb.SearchTvAsync(text, year, lang, ct);
            if (results.Count == 0 && year is not null) results = await tmdb.SearchTvAsync(text, null, lang, ct);
            candidates.AddRange(results.Select(t => new IdentifyCandidate(t.Id, t.Name ?? t.OriginalName ?? "", t.OriginalName, t.FirstAirDate?.Year, t.Overview, t.PosterPath, t.Id == item.TmdbId)));
        }
        return candidates;
    }

    // ---- Fetch and apply -----------------------------------------------------------------------

    private async Task<RefreshOutcome> UpdateAsync(Guid itemId, int? forcedTmdbId, bool manual, CancellationToken ct)
    {
        var gate = _itemLocks.GetOrAdd(itemId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var loaded = await LoadAsync(itemId, ct);
            if (loaded is null) return RefreshOutcome.NotFound;
            var (item, library, fileTitle) = loaded.Value;
            var kind = KindOf(item);
            var lang = library.MetadataLanguage;
            // Identify forces an id; Manual items keep theirs; others use a known id, else search.
            var keepId = manual || item.MatchState == MatchState.Manual;
            var tmdbId = forcedTmdbId ?? item.TmdbId;
            var how = forcedTmdbId is not null ? "identify" : tmdbId is not null ? "tmdb id" : null;

            if (tmdbId is null)
            {
                var match = await _matcher.MatchAsync(kind, QueryFor(item, fileTitle), item.ImdbId, lang, ct);
                if (match is null)
                {
                    await MarkAttemptedAsync(itemId, ct);
                    logger.LogInformation("No TMDB match for {Kind} {Title}", item.Kind, item.Title);
                    return RefreshOutcome.NoMatch;
                }
                (tmdbId, how) = (match.TmdbId, match.How);
            }

            if (kind == MatchKind.Movie)
            {
                var movie = await tmdb.GetMovieAsync(tmdbId.Value, lang, ct);
                if (movie is null && !keepId && forcedTmdbId is null && how == "tmdb id")
                {
                    // A stale local id (TMDB removed or merged it): search by name instead.
                    var match = await _matcher.MatchAsync(kind, QueryFor(item, fileTitle), item.ImdbId, lang, ct);
                    movie = match is null ? null : await tmdb.GetMovieAsync(match.TmdbId, lang, ct);
                    how = match?.How;
                }
                if (movie is null)
                {
                    if (forcedTmdbId is not null) throw new IdentifyException($"TMDB has no movie {forcedTmdbId}.");
                    await MarkAttemptedAsync(itemId, ct);
                    return RefreshOutcome.NoMatch;
                }
                await WriteAsync(itemId, movie.Id, TmdbMapper.Movie(movie, lang), null, null, manual, ct);
            }
            else
            {
                // The files may follow another of TMDB's episode orders (an anime by stage); otherwise TMDB's own seasons.
                var group = forcedTmdbId is null || forcedTmdbId == item.TmdbId ? item.TmdbEpisodeGroupId : null;
                var seasons = group is null ? await SeasonNumbersAsync(itemId, ct) : [];
                var tv = await tmdb.GetTvAsync(tmdbId.Value, lang, seasons, ct);
                if (tv is null && !keepId && forcedTmdbId is null && how == "tmdb id")
                {
                    var match = await _matcher.MatchAsync(kind, QueryFor(item, fileTitle), item.ImdbId, lang, ct);
                    tv = match is null ? null : await tmdb.GetTvAsync(match.TmdbId, lang, seasons, ct);
                    how = match?.How;
                }
                if (tv is null)
                {
                    if (forcedTmdbId is not null) throw new IdentifyException($"TMDB has no TV show {forcedTmdbId}.");
                    await MarkAttemptedAsync(itemId, ct);
                    return RefreshOutcome.NoMatch;
                }
                if (group is not null && tv.Id == item.TmdbId)
                    tv.SeasonDetails = await tmdb.GetEpisodeGroupSeasonsAsync(group, lang, ct)
                                       ?? throw new IdentifyException("TMDB no longer has this episode order; pick another one.");
                Dictionary<int, TmdbSeason>? english = null;
                if (!TmdbMatcher.IsEnglish(lang))
                {
                    var needs = tv.SeasonDetails.Where(s => TmdbMapper.NeedsEnglish(s.Value)).Select(s => s.Key).ToList();
                    if (needs.Count > 0)
                        english = group is not null && tv.Id == item.TmdbId
                            ? await tmdb.GetEpisodeGroupSeasonsAsync(group, "en-US", ct)
                            : await tmdb.GetSeasonsAsync(tv.Id, "en-US", needs, ct);
                }
                await WriteAsync(itemId, tv.Id, TmdbMapper.Series(tv, lang), tv, english, manual, ct);
            }
            logger.LogDebug("Metadata for {Title} from TMDB {Id} ({How})", item.Title, tmdbId, how);
            return RefreshOutcome.Updated;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<(MediaItem Item, Library Library, string? FileTitle)?> LoadAsync(Guid itemId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var item = await db.Items.AsNoTracking().FirstOrDefaultAsync(i => i.Id == itemId, ct);
        if (item is null) return null;
        var library = await db.Libraries.AsNoTracking().FirstAsync(l => l.Id == item.LibraryId, ct);
        string? fileTitle = null;
        if (item.Kind == ItemKind.Movie)
        {
            var file = await db.MediaFiles.AsNoTracking().Where(f => f.ItemId == itemId).OrderByDescending(f => f.Size).Select(f => f.RelativePath).FirstOrDefaultAsync(ct);
            if (file is not null) fileTitle = NameParser.Parse(Path.GetFileNameWithoutExtension(file)).Title;
        }
        return (item, library, fileTitle);
    }

    private static MatchKind KindOf(MediaItem item) => item.Kind switch
    {
        ItemKind.Movie => MatchKind.Movie,
        ItemKind.Series => MatchKind.Series,
        _ => throw new IdentifyException("Only movies and TV shows can be identified."),
    };

    private static MatchQuery QueryFor(MediaItem item, string? fileTitle)
    {
        var title = item.LocalTitle ?? item.Title;
        return new MatchQuery(title, item.OriginalTitle, item.Year, item.AltYear,
            fileTitle is not null && TitleMatcher.Normalize(fileTitle) != TitleMatcher.Normalize(title) ? fileTitle : null);
    }

    private async Task<List<int>> SeasonNumbersAsync(Guid seriesId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Items.Where(i => i.SeriesId == seriesId && i.Kind == ItemKind.Season && i.SeasonNumber != null)
            .Select(i => i.SeasonNumber!.Value).ToListAsync(ct);
    }

    /// <summary>Records an attempt on the item and its seasons and episodes, so they aren't pending again until due.</summary>
    private async Task MarkAttemptedAsync(Guid itemId, CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var now = DateTime.UtcNow;
            await db.Items.Where(i => i.Id == itemId || i.SeriesId == itemId).ExecuteUpdateAsync(s => s.SetProperty(i => i.MatchAttemptedAt, now), ct);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task WriteAsync(Guid itemId, int tmdbId, MappedItem mapped, TmdbTv? tv, Dictionary<int, TmdbSeason>? english,
        bool manual, CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var now = DateTime.UtcNow;
            var item = await db.Items.FirstAsync(i => i.Id == itemId, ct);
            var library = await db.Libraries.AsNoTracking().FirstAsync(l => l.Id == item.LibraryId, ct);
            var lang = library.MetadataLanguage;

            SetTitle(item, mapped.Title, lang);
            item.OriginalTitle = mapped.OriginalTitle;
            item.Overview = mapped.Overview;
            item.Tagline = mapped.Tagline;
            item.Year = mapped.Year ?? item.Year;
            item.PremiereDate = mapped.PremiereDate;
            item.EndDate = mapped.EndDate;
            item.Status = mapped.Status;
            if (mapped.RuntimeTicks is { } runtime) item.RuntimeTicks = runtime;
            item.CommunityRating = mapped.CommunityRating;
            item.OfficialRating = mapped.OfficialRating;
            item.Genres = mapped.Genres;
            item.Studios = mapped.Studios;
            var identified = manual || item.TmdbId != tmdbId;
            if (item.TmdbId != tmdbId) item.TmdbEpisodeGroupId = null; // another show's episode order means nothing here
            item.TmdbId = tmdbId;
            item.ImdbId = mapped.ImdbId ?? (identified ? null : item.ImdbId);
            if (item.Kind == ItemKind.Series) item.TvdbId = mapped.TvdbId ?? (identified ? null : item.TvdbId);
            item.MetadataSource = MetadataSource.Tmdb;
            item.MatchState = manual || item.MatchState == MatchState.Manual ? MatchState.Manual : MatchState.Matched;
            item.MetadataRefreshedAt = now;
            item.MatchAttemptedAt = now;
            item.UpdatedAt = now;

            await SyncCreditsAsync(db, item.Id, mapped.Credits, ct);
            await SyncTmdbArtAsync(db, item, mapped.Images, library.PreferLocalArt, ct);
            if (item.Kind == ItemKind.Movie) await SyncCollectionAsync(db, item, mapped.Collection, library.AutoCollections, ct);

            if (tv is not null)
                await WriteSeasonsAsync(db, item, tv, english, library, now, ct);

            await db.SaveChangesAsync(ct);
            await AgeRatings.SyncAsync(db, itemId, ct);
            await tx.CommitAsync(ct);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private static async Task WriteSeasonsAsync(StroopwafelCastDbContext db, MediaItem series, TmdbTv tv, Dictionary<int, TmdbSeason>? english,
        Library library, DateTime now, CancellationToken ct)
    {
        var children = await db.Items.Where(i => i.SeriesId == series.Id && (i.Kind == ItemKind.Season || i.Kind == ItemKind.Episode)).ToListAsync(ct);

        // A season whose files mostly aren't in TMDB's season is numbered differently (an anime whose film counts as
        // season 3 on disk, not on TMDB). Its episodes would get other episodes' titles, so it keeps the file data.
        var mismatched = new HashSet<int>();
        foreach (var group in children.Where(c => c.Kind == ItemKind.Episode && c.EpisodeNumber != null).GroupBy(c => c.SeasonNumber ?? 0))
        {
            if (!tv.SeasonDetails.TryGetValue(group.Key, out var data)) continue;
            var known = data.Episodes.Select(e => e.EpisodeNumber).ToHashSet();
            var missing = group.Count(e => !known.Contains(e.EpisodeNumber!.Value));
            if (missing > Math.Max(1, group.Count() / 5)) mismatched.Add(group.Key);
        }

        foreach (var season in children.Where(c => c.Kind == ItemKind.Season))
        {
            var number = season.SeasonNumber ?? 0;
            if (tv.SeasonDetails.TryGetValue(number, out var data) && !mismatched.Contains(number))
            {
                var mapped = TmdbMapper.Season(data, number);
                SetTitle(season, mapped.Title ?? season.Title, library.MetadataLanguage);
                season.Overview = mapped.Overview;
                season.PremiereDate = mapped.AirDate;
                season.Year = mapped.AirDate?.Year;
                season.MetadataSource = MetadataSource.Tmdb;
                season.MetadataRefreshedAt = now;
                await SyncTmdbArtAsync(db, season, mapped.Poster is { } p ? [p] : [], library.PreferLocalArt, ct);
            }
            else if (season.MetadataSource == MetadataSource.Tmdb)
            {
                await ResetToLocalAsync(db, season, number == 0 ? "Specials" : $"Season {number}", library, ct);
            }
            season.MatchAttemptedAt = now;
        }

        foreach (var episode in children.Where(c => c.Kind == ItemKind.Episode))
        {
            MappedEpisode? mapped = null;
            if (episode.EpisodeNumber is { } number && !mismatched.Contains(episode.SeasonNumber ?? 0)
                && tv.SeasonDetails.TryGetValue(episode.SeasonNumber ?? 0, out var data))
                mapped = TmdbMapper.Episode(data, english?.GetValueOrDefault(episode.SeasonNumber ?? 0), number, episode.EpisodeNumberEnd);

            if (mapped is not null)
            {
                SetTitle(episode, mapped.Title ?? episode.LocalTitle ?? episode.Title, library.MetadataLanguage);
                episode.Overview = mapped.Overview;
                episode.PremiereDate = mapped.AirDate;
                episode.Year = mapped.AirDate?.Year;
                episode.CommunityRating = mapped.CommunityRating;
                episode.RuntimeTicks ??= mapped.RuntimeTicks;
                episode.MetadataSource = MetadataSource.Tmdb;
                episode.MetadataRefreshedAt = now;
                await SyncTmdbArtAsync(db, episode, mapped.Still is { } s ? [s] : [], library.PreferLocalArt, ct);
            }
            else if (episode.MetadataSource == MetadataSource.Tmdb)
            {
                // TMDB no longer lists it (or the series was identified as another show): back to the file/NFO data.
                await ResetToLocalAsync(db, episode, episode.Title, library, ct);
            }
            episode.MatchAttemptedAt = now;
        }
    }

    /// <summary>Drops TMDB data from a season or episode; the next scan fills in the NFO/file data again.</summary>
    private static async Task ResetToLocalAsync(StroopwafelCastDbContext db, MediaItem item, string fallbackTitle, Library library, CancellationToken ct)
    {
        SetTitle(item, item.LocalTitle ?? fallbackTitle, library.MetadataLanguage);
        item.Overview = null;
        item.Tagline = null;
        item.PremiereDate = null;
        item.CommunityRating = null;
        item.MetadataSource = MetadataSource.None;
        item.MetadataRefreshedAt = null;
        await SyncTmdbArtAsync(db, item, [], library.PreferLocalArt, ct);
    }

    private static void SetTitle(MediaItem item, string title, string language)
    {
        item.Title = title;
        item.SortTitle = NameParser.SortTitle(title, language);
        item.SearchTitle = NameParser.SearchTitle(title);
    }

    /// <summary>One TMDB row per kind, updated in place (stable ids keep cached renders), then the pointers re-chosen.</summary>
    private static async Task SyncTmdbArtAsync(StroopwafelCastDbContext db, MediaItem item, IReadOnlyCollection<MappedImage> images, bool preferLocal, CancellationToken ct)
    {
        var rows = await db.Artwork.Where(a => a.ItemId == item.Id).ToListAsync(ct);
        foreach (var kind in new[] { ArtKind.Primary, ArtKind.Backdrop, ArtKind.Logo })
        {
            var wanted = images.FirstOrDefault(i => i.Kind == kind);
            var row = rows.FirstOrDefault(r => r.Source == ArtworkSource.Tmdb && r.Kind == kind);
            if (wanted is null)
            {
                if (row is not null)
                {
                    db.Artwork.Remove(row);
                    rows.Remove(row);
                }
                continue;
            }
            if (row is null)
            {
                row = new Artwork { ItemId = item.Id, Kind = kind, Source = ArtworkSource.Tmdb, Hash = "" };
                db.Artwork.Add(row);
                rows.Add(row);
            }
            if (row.RemotePath != wanted.Path)
            {
                row.RemotePath = wanted.Path;
                row.Hash = ArtworkSelector.TmdbHash(wanted.Path);
                row.ModifiedAt = DateTime.UtcNow;
                row.Width = wanted.Width > 0 ? wanted.Width : null;
                row.Height = wanted.Height > 0 ? wanted.Height : null;
            }
            row.Language = wanted.Language;
        }
        ArtworkSelector.Apply(item, rows, preferLocal);
    }

    /// <summary>
    /// A movie's TMDB collection: remembered on the film, the collection made or updated (TMDB's name unless an admin
    /// renamed it, the art), and the film put in it when its library adds films automatically. A film an admin added
    /// by hand or took out stays as it is. Automatic memberships of another TMDB collection go (identified as another
    /// film, or TMDB moved it). Collections are shared; empty ones go after a scan (<see cref="RemoveOrphanCollectionsAsync"/>).
    /// </summary>
    private static async Task SyncCollectionAsync(StroopwafelCastDbContext db, MediaItem item, MappedCollection? wanted, bool auto, CancellationToken ct)
    {
        item.TmdbCollectionId = wanted?.TmdbId;
        Collection? collection = null;
        if (wanted is not null)
        {
            collection = db.Collections.Local.FirstOrDefault(c => c.TmdbId == wanted.TmdbId)
                         ?? await db.Collections.FirstOrDefaultAsync(c => c.TmdbId == wanted.TmdbId, ct);
            var name = wanted.Name.Length > 256 ? wanted.Name[..256] : wanted.Name;
            if (collection is null)
            {
                collection = new Collection { TmdbId = wanted.TmdbId, Name = name };
                db.Collections.Add(collection);
            }
            if (!collection.NameLocked) collection.Name = name;
            collection.UpdatedAt = DateTime.UtcNow;
            await SyncCollectionArtAsync(db, collection, wanted, ct);
        }

        var memberships = await db.CollectionItems.Where(m => m.ItemId == item.Id).ToListAsync(ct);
        foreach (var stale in memberships.Where(m => m.Source == CollectionSource.Auto && !m.Removed && m.CollectionId != collection?.Id))
            db.CollectionItems.Remove(stale);
        if (collection is null || !auto || memberships.Any(m => m.CollectionId == collection.Id)) return;
        db.CollectionItems.Add(new CollectionItem { CollectionId = collection.Id, ItemId = item.Id, Source = CollectionSource.Auto });
    }

    /// <summary>
    /// A TMDB collection's poster and backdrop: one row per kind, updated in place. An image an admin chose stays the
    /// poster (<see cref="ArtworkSource.Stored"/>).
    /// </summary>
    private static async Task SyncCollectionArtAsync(StroopwafelCastDbContext db, Collection collection, MappedCollection wanted, CancellationToken ct)
    {
        var rows = await db.Artwork.Where(a => a.CollectionId == collection.Id).ToListAsync(ct);
        Artwork? Art(ArtKind kind, string? path)
        {
            var row = rows.FirstOrDefault(r => r.Kind == kind && r.Source == ArtworkSource.Tmdb);
            if (path is not { Length: > 0 })
            {
                if (row is not null) db.Artwork.Remove(row);
                return null;
            }
            if (row is null)
            {
                row = new Artwork { CollectionId = collection.Id, Kind = kind, Source = ArtworkSource.Tmdb, Hash = "" };
                db.Artwork.Add(row);
            }
            if (row.RemotePath != path)
            {
                row.RemotePath = path;
                row.Hash = ArtworkSelector.TmdbHash(path);
                row.ModifiedAt = DateTime.UtcNow;
            }
            return row;
        }
        var poster = rows.FirstOrDefault(r => r.Kind == ArtKind.Primary && r.Source == ArtworkSource.Stored)
                     ?? Art(ArtKind.Primary, wanted.PosterPath);
        var backdrop = Art(ArtKind.Backdrop, wanted.BackdropPath);
        collection.PosterImageId = poster?.Id;
        collection.PosterImageHash = poster?.Hash;
        collection.BackdropImageId = backdrop?.Id;
        collection.BackdropImageHash = backdrop?.Hash;
    }

    /// <summary>Replaces the item's credits. People are shared: looked up by TMDB id, created when new.</summary>
    private static async Task SyncCreditsAsync(StroopwafelCastDbContext db, Guid itemId, List<MappedCredit> credits, CancellationToken ct)
    {
        var tmdbIds = credits.Select(c => c.TmdbId).Distinct().ToList();
        var people = await db.People.Where(p => tmdbIds.Contains(p.TmdbId)).ToDictionaryAsync(p => p.TmdbId, ct);
        var personIds = people.Values.Select(p => (Guid?)p.Id).ToList();
        var images = await db.Artwork.Where(a => a.PersonId != null && personIds.Contains(a.PersonId)).ToDictionaryAsync(a => a.PersonId!.Value, ct);

        foreach (var credit in credits.DistinctBy(c => c.TmdbId))
        {
            if (!people.TryGetValue(credit.TmdbId, out var person))
            {
                person = new Person { TmdbId = credit.TmdbId, Name = credit.Name };
                db.People.Add(person);
                people[credit.TmdbId] = person;
            }
            person.Name = credit.Name;
            images.TryGetValue(person.Id, out var image);
            if (credit.ProfilePath is not { Length: > 0 } path)
            {
                if (image is not null) db.Artwork.Remove(image);
                person.ImageId = null;
                person.ImageHash = null;
                continue;
            }
            if (image is null)
            {
                image = new Artwork { PersonId = person.Id, Kind = ArtKind.Primary, Source = ArtworkSource.Tmdb, Hash = "" };
                db.Artwork.Add(image);
            }
            if (image.RemotePath != path)
            {
                image.RemotePath = path;
                image.Hash = ArtworkSelector.TmdbHash(path);
                image.ModifiedAt = DateTime.UtcNow;
                image.Width = null;
                image.Height = null;
            }
            person.ImageId = image.Id;
            person.ImageHash = image.Hash;
            person.UpdatedAt = DateTime.UtcNow;
        }

        await db.Credits.Where(c => c.ItemId == itemId).ExecuteDeleteAsync(ct);
        db.Credits.AddRange(credits.Select(c => new Credit
        {
            ItemId = itemId, PersonId = people[c.TmdbId].Id, Kind = c.Kind, Role = c.Role, Order = c.Order,
        }));
    }

    /// <summary>TMDB's alternative episode orders for a matched series, and the one in use (null = TMDB's default).</summary>
    public async Task<(string? Current, List<EpisodeOrder> Orders)> GetEpisodeOrdersAsync(Guid itemId, CancellationToken ct)
    {
        var (item, _, _) = await LoadAsync(itemId, ct) ?? throw new KeyNotFoundException("Item not found.");
        if (item.Kind != ItemKind.Series) throw new IdentifyException("Only TV shows have an episode order.");
        if (item.TmdbId is not { } tvId) throw new IdentifyException("Identify the TV show first.");
        var groups = await tmdb.GetEpisodeGroupsAsync(tvId, ct);
        return (item.TmdbEpisodeGroupId, groups.Where(g => g.EpisodeCount > 0)
            .Select(g => new EpisodeOrder(g.Id, g.Name, g.Type, g.GroupCount, g.EpisodeCount)).ToList());
    }

    /// <summary>Switches the series to another episode order (null = TMDB's default) and fetches it again.</summary>
    public async Task<RefreshOutcome> SetEpisodeOrderAsync(Guid itemId, string? groupId, CancellationToken ct)
    {
        var (current, orders) = await GetEpisodeOrdersAsync(itemId, ct);
        if (groupId is not null && orders.All(o => o.Id != groupId)) throw new IdentifyException("TMDB has no such episode order for this TV show.");
        if (groupId != current)
        {
            await _writeGate.WaitAsync(ct);
            try
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                await db.Items.Where(i => i.Id == itemId).ExecuteUpdateAsync(s => s.SetProperty(i => i.TmdbEpisodeGroupId, groupId), ct);
            }
            finally
            {
                _writeGate.Release();
            }
        }
        return Prefetch(await UpdateAsync(itemId, null, manual: false, ct));
    }

    /// <summary>Re-chooses every item's images after the library's PreferLocalArt changed. No scan or download needed.</summary>
    public async Task ApplyArtPreferenceAsync(Guid libraryId, bool preferLocal, CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var items = await db.Items.Where(i => i.LibraryId == libraryId && i.Kind != ItemKind.Extra).ToListAsync(ct);
            var art = (await db.Artwork.Where(a => a.ItemId != null && db.Items.Any(i => i.Id == a.ItemId && i.LibraryId == libraryId)).ToListAsync(ct))
                .ToLookup(a => a.ItemId!.Value);
            foreach (var item in items)
                ArtworkSelector.Apply(item, art[item.Id].ToList(), preferLocal);
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            _writeGate.Release();
        }
        prefetcher.Request(); // TMDB pictures that now show instead of local ones
    }

    /// <summary>Deletes people no longer credited anywhere (their photos go with them).</summary>
    public async Task RemoveOrphanPeopleAsync(CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            await db.People.Where(p => !db.Credits.Any(c => c.PersonId == p.Id)).ExecuteDeleteAsync(ct);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>
    /// Puts the library's films in their TMDB collections (when it's switched to adding them automatically): from what
    /// each film says, no TMDB calls. A film an admin took out stays out.
    /// </summary>
    public async Task AddToTmdbCollectionsAsync(Guid libraryId, CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO CollectionItems (CollectionId, ItemId, Source, Removed, AddedAt)
                SELECT c.Id, i.Id, 'Auto', 0, {DateTime.UtcNow}
                FROM Items i JOIN Collections c ON c.TmdbId = i.TmdbCollectionId
                WHERE i.LibraryId = {libraryId} AND i.Kind = 'Movie'
                ON CONFLICT (CollectionId, ItemId) DO NOTHING
                """, ct);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>
    /// Deletes collections without films (their art and an admin's removals go with them), except a TMDB collection a
    /// film here still belongs to: a library that doesn't add films automatically keeps it for when it does.
    /// </summary>
    public async Task RemoveOrphanCollectionsAsync(CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            await db.Collections
                .Where(c => !db.CollectionItems.Any(m => m.CollectionId == c.Id && !m.Removed)
                            && (c.TmdbId == null || !db.Items.Any(i => i.TmdbCollectionId == c.TmdbId)))
                .ExecuteDeleteAsync(ct);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    [GeneratedRegex(@"tt\d{7,9}")]
    private static partial Regex ImdbIdRegex();

    [GeneratedRegex(@"themoviedb\.org/(?<type>movie|tv)/(?<id>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex TmdbLinkRegex();
}
