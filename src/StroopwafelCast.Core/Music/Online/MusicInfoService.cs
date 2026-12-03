using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Scanning;
using StroopwafelCast.Core.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Core.Music.Online;

/// <summary>
/// Artists' pictures and info from the internet, for music libraries that fetch from it (<c>Library.FetchFromInternet</c>):
/// MusicBrainz (who they are: aliases, genres, country, years; matched by name and a release titled like ours), Wikidata
/// and Wikipedia (a picture, the bio), Deezer (a picture, matched the same way), and the Cover Art Archive for albums
/// without a cover. "Scan fast, prepare later": a pass runs in the background after a music scan, most played artists
/// first, one artist at a time (MusicBrainz takes one request a second); a first visit to an artist page looks them up
/// at once and waits a few seconds. Names MusicBrainz says are one artist merge at the rescan a pass asks for.
/// </summary>
public sealed class MusicInfoService(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    MusicInfoClients clients,
    ScanQueue scans,
    IOptions<StroopwafelCastOptions> options,
    TimeProvider time,
    ILogger<MusicInfoService> logger,
    TaskBoard? board = null) : IDisposable
{
    public const int FailuresBeforeStopping = 5;
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(30);

    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly ConcurrentDictionary<Guid, Lazy<Task<bool>>> _inFlight = new();
    private readonly CancellationTokenSource _stopping = new();

    private MusicInfoOptions Options => options.Value.MusicInfo;

    public bool Enabled => Options.Enabled;

    /// <summary>The <see cref="TaskBoard"/>'s name for it.</summary>
    public const string TaskKey = "music-info";

    /// <summary>Whether a pass runs or is asked for.</summary>
    public bool Busy => _busy || _requests.Reader.Count > 0;

    private volatile bool _busy;

    /// <summary>When it tries again after failures ended the last pass; null when it waits to be asked.</summary>
    public DateTime? RetryAt { get; private set; }

    /// <summary>Asks for a pass (after a music scan); returns at once.</summary>
    public void Request()
    {
        if (Enabled) _requests.Writer.TryWrite(true);
    }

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
                _busy = true;
                _requests.Reader.TryRead(out _);
                try
                {
                    retry = await PassAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Looking up music info failed");
                    board?.Fail(TaskKey, ex.Message);
                    retry = true;
                }
                finally
                {
                    _busy = false;
                }
                RetryAt = retry ? time.GetUtcNow().UtcDateTime + RetryAfter : null;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    /// <summary>One pass over the artists due; true when failures ended it (try again later).</summary>
    private async Task<bool> PassAsync(CancellationToken ct)
    {
        var cutoff = time.GetUtcNow().UtcDateTime.AddDays(-Options.RefreshDays);
        List<(Guid Id, Guid LibraryId)> due;
        Dictionary<Guid, Dictionary<string, string>> before;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var libraries = db.Libraries.Where(l => l.Type == LibraryType.Music && l.FetchFromInternet).Select(l => l.Id);
            due = (await db.Items.AsNoTracking()
                    .Where(i => i.Kind == ItemKind.Artist && libraries.Contains(i.LibraryId)
                                && i.Title != MusicNaming.VariousArtists && i.Title != MusicNaming.UnknownArtist
                                && (i.MatchAttemptedAt == null || i.MatchAttemptedAt < cutoff))
                    .OrderByDescending(i => db.TrackArtists.Count(l => l.ArtistId == i.Id)).ThenBy(i => i.SortTitle)
                    .Select(i => new { i.Id, i.LibraryId }).ToListAsync(ct))
                .Select(i => (i.Id, i.LibraryId)).ToList();
            before = await RedirectsAsync(db, due.Select(d => d.LibraryId).Distinct().ToList(), ct);
        }
        using var run = board?.Begin(TaskKey);
        if (due.Count == 0)
        {
            run?.Finish(TaskResult.Ok, "Nothing to look up");
            return false;
        }
        logger.LogInformation("Looking up {Count} artists online", due.Count);

        var failures = 0;
        var matched = 0;
        var done = 0;
        foreach (var (id, _) in due)
        {
            ct.ThrowIfCancellationRequested();
            run?.Report(done++, due.Count);
            try
            {
                if (await LookupOnceAsync(id).WaitAsync(ct)) matched++;
                failures = 0;
            }
            catch (MusicInfoUnavailableException ex)
            {
                if (++failures >= FailuresBeforeStopping)
                {
                    logger.LogWarning("Music info lookups stopped after {Count} failures in a row ({Message}); trying again in {Minutes} minutes",
                        failures, ex.Message, RetryAfter.TotalMinutes);
                    run?.Finish(TaskResult.Failed, $"Stopped after {failures} failures in a row: {ex.Message}");
                    return true;
                }
            }
        }
        logger.LogInformation("Looked up {Count} artists online: {Matched} found", due.Count, matched);
        run?.Finish(TaskResult.Ok, $"{due.Count} artists looked up, {matched} found");

        // Names that are one artist now (MusicBrainz's aliases): those libraries merge them at a rescan.
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var after = await RedirectsAsync(db, before.Keys.ToList(), ct);
            foreach (var (libraryId, redirects) in after)
            {
                var artists = await db.Items.Where(i => i.LibraryId == libraryId && i.Kind == ItemKind.Artist).Select(i => i.Title).ToListAsync(ct);
                var merges = artists.Any(t => redirects.TryGetValue(MusicNaming.Key(t), out var name) && name != t);
                var earlier = before.GetValueOrDefault(libraryId) ?? [];
                var changed = redirects.Count != earlier.Count || redirects.Any(r => !earlier.TryGetValue(r.Key, out var name) || name != r.Value);
                if (merges && changed)
                    scans.Enqueue(libraryId);
            }
        }
        return false;
    }

    /// <summary>
    /// For an artist page: looks a never-looked-up artist up now and waits up to <see cref="MusicInfoOptions.ArtistTimeoutSeconds"/>;
    /// does nothing when they were, the service is off or their library doesn't fetch from the internet.
    /// </summary>
    public async Task EnsureAsync(Guid artistId, CancellationToken ct)
    {
        if (!Enabled) return;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var due = await db.Items.AnyAsync(i => i.Id == artistId && i.Kind == ItemKind.Artist && i.MatchAttemptedAt == null
                                                   && i.Title != MusicNaming.VariousArtists && i.Title != MusicNaming.UnknownArtist
                                                   && db.Libraries.Any(l => l.Id == i.LibraryId && l.FetchFromInternet), ct);
            if (!due) return;
        }
        try
        {
            await LookupOnceAsync(artistId).WaitAsync(TimeSpan.FromSeconds(Options.ArtistTimeoutSeconds), ct);
        }
        catch (Exception ex) when (ex is TimeoutException or MusicInfoUnavailableException)
        {
            // The page shows what's there; the lookup carries on (or the next pass tries again).
        }
    }

    /// <summary>One lookup per artist at a time, on the service's own token (a page closing doesn't cancel it).</summary>
    private Task<bool> LookupOnceAsync(Guid artistId)
    {
        var lookup = _inFlight.GetOrAdd(artistId, id => new Lazy<Task<bool>>(async () =>
        {
            try
            {
                await Task.Yield();
                return await LookupAsync(id, _stopping.Token);
            }
            finally
            {
                _inFlight.TryRemove(id, out _);
            }
        }));
        return lookup.Value;
    }

    /// <summary>Looks one artist up and writes what was found; true when MusicBrainz or Deezer knew them.</summary>
    private async Task<bool> LookupAsync(Guid artistId, CancellationToken ct)
    {
        string name;
        string language;
        List<string> titles;
        List<(Guid Id, string Title)> coverless;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var artist = await db.Items.AsNoTracking().Where(i => i.Id == artistId && i.Kind == ItemKind.Artist)
                .Select(i => new { i.Title, Language = db.Libraries.Where(l => l.Id == i.LibraryId).Select(l => l.MetadataLanguage).FirstOrDefault() })
                .FirstOrDefaultAsync(ct);
            if (artist is null || !ArtistMatcher.IsLookedUp(artist.Title)) return false;
            name = artist.Title;
            language = (artist.Language ?? "en").Split('-')[0].ToLowerInvariant();
            // Our titles for this artist, to recognise them by: their albums and singles, then songs that name them.
            var albums = await db.Items.AsNoTracking().Where(a => a.Kind == ItemKind.Album && a.ParentId == artistId)
                .Select(a => new
                {
                    a.Id, a.Title, a.PrimaryImageId,
                    RemotePrimary = db.Artwork.Any(w => w.Id == a.PrimaryImageId && w.Source == ArtworkSource.Remote),
                }).ToListAsync(ct);
            var songs = await db.TrackArtists.Where(l => l.ArtistId == artistId).Join(db.Items, l => l.TrackId, t => t.Id, (l, t) => t.Title)
                .Distinct().OrderBy(t => t).Take(40).ToListAsync(ct);
            titles = albums.Select(a => a.Title).Concat(songs).Select(MusicNaming.CleanTitle).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            // No cover of their own: none at all, or the Cover Art Archive's from an earlier look (checked again).
            coverless = albums.Where(a => a.PrimaryImageId == null || a.RemotePrimary).Select(a => (a.Id, a.Title)).ToList();
        }

        // MusicBrainz: the artist called this who has an album, single or song titled like ours.
        MbArtist? mb = null;
        foreach (var candidate in ArtistMatcher.ByName(name, await clients.SearchArtistsAsync(name, ct)).Take(3))
        {
            if (!await clients.KnowsAsync(candidate.Id, titles, ct)) continue;
            mb = await clients.ArtistAsync(candidate.Id, ct) ?? candidate;
            break;
        }

        // Wikidata and Wikipedia (from MusicBrainz's link): the picture and the bio, in the library's language else English.
        WikiInfo? wiki = mb?.WikidataId is { } q ? await clients.WikidataAsync(q, ct) : null;
        WikiSummary? summary = null;
        if (wiki is not null)
        {
            foreach (var lang in new[] { language, "en" }.Distinct())
            {
                if (!wiki.Sitelinks.TryGetValue($"{lang}wiki", out var title)) continue;
                summary = await clients.WikipediaSummaryAsync(lang, title, ct);
                if (summary is not null) break;
            }
        }

        // Deezer: the picture, from the artist called this who has an album, single or top song titled like ours.
        string? picture = null;
        foreach (var candidate in ArtistMatcher.ByName(name, await clients.DeezerArtistsAsync(name, ct)).Take(3))
        {
            if (!ArtistMatcher.IsPicture(candidate.Picture)) continue;
            if (!ArtistMatcher.Overlaps(await clients.DeezerAlbumTitlesAsync(candidate.Id, ct), titles)
                && !ArtistMatcher.Overlaps(await clients.DeezerTopTitlesAsync(candidate.Id, ct), titles)) continue;
            picture = candidate.Picture;
            break;
        }
        picture ??= wiki?.ImageFile is { } file ? clients.CommonsImageUrl(file) : null;

        // Albums without a cover of their own: the Cover Art Archive's front of the first release group titled like
        // theirs that the archive has a front for. Null: it has none for any of them, so an earlier one goes. Left alone
        // when MusicBrainz finds no release group or the archive can't say. MusicBrainz's searches go one a second; the
        // archive's checks (a second or two through archive.org) run meanwhile and are awaited after the last search.
        var checks = new List<(Guid AlbumId, Task<(string? Front, bool Unsure)> Check)>();
        if (mb is not null)
            foreach (var (albumId, title) in coverless)
            {
                var groups = await clients.ReleaseGroupsAsync(mb.Id, title, ct);
                if (groups.Count > 0) checks.Add((albumId, FrontCoverAsync(groups, ct)));
            }
        var covers = new List<(Guid AlbumId, string? ReleaseGroup)>();
        foreach (var (albumId, check) in checks)
        {
            var (front, unsure) = await check;
            if (front is not null || !unsure) covers.Add((albumId, front));
        }

        await SaveAsync(artistId, mb, summary, picture, covers, ct);
        return mb is not null || picture is not null;
    }

    /// <summary>
    /// The first of these release groups (at most three, in MusicBrainz's order) the Cover Art Archive has a front for,
    /// and whether it couldn't say for one of those before it.
    /// </summary>
    private async Task<(string? Front, bool Unsure)> FrontCoverAsync(IReadOnlyList<string> groups, CancellationToken ct)
    {
        var unsure = false;
        foreach (var rg in groups.Take(3))
        {
            var has = await clients.HasFrontCoverAsync(rg, ct);
            if (has is true) return (rg, unsure);
            unsure |= has is null;
        }
        return (null, unsure);
    }

    private async Task SaveAsync(Guid artistId, MbArtist? mb, WikiSummary? summary, string? picture, List<(Guid AlbumId, string? ReleaseGroup)> covers,
        CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var artist = await db.Items.FirstOrDefaultAsync(i => i.Id == artistId, ct);
        if (artist is null) return; // removed by a scan meanwhile
        var now = time.GetUtcNow().UtcDateTime;
        artist.MatchAttemptedAt = now;
        if (mb is not null || picture is not null) artist.MetadataRefreshedAt = now;
        artist.MusicBrainzId = mb?.Id;
        artist.Country = mb?.Country is { Length: <= 8 } country ? country : null;
        artist.Year = mb?.BeginYear;
        artist.EndYear = mb?.EndYear;
        artist.Genres = mb is null ? [] : ArtistMatcher.TopGenres(mb.Genres);
        artist.AliasesJson = mb is null ? null : JsonSerializer.Serialize(new[] { mb.Name }.Concat(mb.Aliases).Distinct().Take(100).ToList());
        artist.Overview = summary?.Extract;
        artist.InfoUrl = summary?.Url;

        await SetRemoteArtAsync(db, artist, picture, ct);
        foreach (var (albumId, rg) in covers)
        {
            var album = await db.Items.FirstOrDefaultAsync(i => i.Id == albumId, ct);
            if (album is null) continue;
            // A cover of its own, found by a scan meanwhile, wins.
            if (album.PrimaryImageId is { } primary && !await db.Artwork.AnyAsync(w => w.Id == primary && w.Source == ArtworkSource.Remote, ct))
                continue;
            if (rg is not null) album.MusicBrainzId = rg;
            await SetRemoteArtAsync(db, album, rg is null ? null : new Uri(new Uri(Options.CoverArtUrl), $"release-group/{rg}/front-500").ToString(), ct);
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The item's picture from the internet (one Remote row, replaced or removed), and its Primary when it has no picture
    /// of its own (an image in its folder, an embedded cover: those always win).
    /// </summary>
    private static async Task SetRemoteArtAsync(StroopwafelCastDbContext db, MediaItem item, string? url, CancellationToken ct)
    {
        var rows = await db.Artwork.Where(a => a.ItemId == item.Id && a.Kind == ArtKind.Primary).ToListAsync(ct);
        var remote = rows.FirstOrDefault(a => a.Source == ArtworkSource.Remote);
        if (url is null)
        {
            if (remote is null) return;
            db.Artwork.Remove(remote);
            if (item.PrimaryImageId == remote.Id) (item.PrimaryImageId, item.PrimaryImageHash) = (null, null);
            return;
        }
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("remote|" + url)).AsSpan(0, 4));
        if (remote is null)
        {
            remote = new Artwork { ItemId = item.Id, Kind = ArtKind.Primary, Source = ArtworkSource.Remote, RemoteUrl = url, Hash = hash, SortOrder = 100 };
            db.Artwork.Add(remote);
        }
        else if (remote.RemoteUrl != url)
        {
            remote.RemoteUrl = url;
            remote.Hash = hash;
            (remote.Width, remote.Height) = (null, null);
        }
        if (!rows.Any(a => a.Source is ArtworkSource.Local or ArtworkSource.Embedded))
            (item.PrimaryImageId, item.PrimaryImageHash) = (remote.Id, remote.Hash);
    }

    /// <summary>The name merges (<see cref="ArtistMatcher.Redirects"/>) of these libraries, as stored now.</summary>
    public static async Task<Dictionary<Guid, Dictionary<string, string>>> RedirectsAsync(StroopwafelCastDbContext db, IReadOnlyList<Guid> libraryIds, CancellationToken ct)
    {
        var rows = await db.Items.AsNoTracking()
            .Where(i => libraryIds.Contains(i.LibraryId) && i.Kind == ItemKind.Artist)
            .Select(i => new { i.LibraryId, i.Title, i.MusicBrainzId, i.AliasesJson }).ToListAsync(ct);
        return libraryIds.ToDictionary(id => id, id => ArtistMatcher.Redirects(rows.Where(r => r.LibraryId == id)
            .Select(r => new ArtistMatcher.Known(r.Title, r.MusicBrainzId, ParseNames(r.AliasesJson)))));
    }

    private static List<string> ParseNames(string? json)
    {
        if (json is null) return [];
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public void Dispose()
    {
        _stopping.Cancel();
        _stopping.Dispose();
    }
}
