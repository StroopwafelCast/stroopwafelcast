using System.Security.Claims;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Metadata;
using StroopwafelCast.Core.Naming;
using StroopwafelCast.Core.Playback;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>Home, search and person pages.</summary>
public static class BrowseEndpoints
{
    private const int LatestPerLibrary = 16;

    public static void MapBrowseEndpoints(this IEndpointRouteBuilder api)
    {
        api.MapGet("/home", HomeAsync).WithTags("Browse").RequireAuthorization();
        api.MapGet("/search", SearchAsync).WithTags("Browse").RequireAuthorization();
        api.MapGet("/people/{id:guid}", PersonAsync).WithTags("Browse").RequireAuthorization();
    }

    /// <summary>Continue Watching, Next Up, then "Recently Added" per library: newest movies, and shows by their newest episode.</summary>
    private static async Task<Ok<HomeResponse>> HomeAsync(ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var userId = principal.GetUserId();
        var libraries = await db.Libraries.AsNoTracking().Where(l => l.Type != LibraryType.Recordings).OrderBy(l => l.SortOrder).ThenBy(l => l.Name)
            .ToListAsync(ct);
        var result = new List<HomeLibrary>();
        foreach (var library in libraries)
        {
            if (library.Type == LibraryType.Music)
            {
                // Music: its newest albums.
                var albums = await MusicQueries.AlbumsAsync(db, db.Items.AsNoTracking()
                    .Where(i => i.LibraryId == library.Id && i.Kind == ItemKind.Album)
                    .OrderByDescending(i => i.DateAdded).ThenBy(i => i.SortTitle).Take(LatestPerLibrary), userId, ct);
                result.Add(new HomeLibrary(library.Id, library.Name, library.Type, [], albums));
                continue;
            }
            var latest = library.Type == LibraryType.Shows
                ? await LatestShowsAsync(db, library.Id, userId, ct)
                : (await ItemQueries.SummariesAsync(db, db.Items.AsNoTracking()
                        .Where(i => i.LibraryId == library.Id && i.Kind == ItemKind.Movie && i.Files.Any(f => f.MissingSince == null))
                        .OrderByDescending(i => i.DateAdded).ThenBy(i => i.SortTitle).Take(LatestPerLibrary), userId, ct))
                    .Select(m => new LatestItem(m, 0, null)).ToList();
            result.Add(new HomeLibrary(library.Id, library.Name, library.Type, latest, []));
        }

        // Continue Watching: anything with a resume point (also a rewatch of something played), latest first.
        var resumable = await db.UserItemData.AsNoTracking()
            .Where(u => u.UserId == userId && u.PositionTicks > 0)
            .Join(db.Items.Where(i => (i.Kind == ItemKind.Movie || i.Kind == ItemKind.Episode || i.Kind == ItemKind.Recording)
                                      && i.Files.Any(f => f.MissingSince == null)),
                u => u.ItemId, i => i.Id, (u, i) => new { i.Id, u.LastPlayedAt })
            .OrderByDescending(x => x.LastPlayedAt).Take(LatestPerLibrary).Select(x => x.Id).ToListAsync(ct);

        // Next Up: per show, after the last played episode (one rule: EpisodeSequence), newest show first.
        var shows = await db.UserItemData.AsNoTracking()
            .Where(u => u.UserId == userId && u.Played && u.LastPlayedAt != null)
            .Join(db.Items.Where(i => i.Kind == ItemKind.Episode && i.SeasonNumber != 0 && i.SeriesId != null), u => u.ItemId, i => i.Id,
                (u, i) => new { SeriesId = i.SeriesId!.Value, u.LastPlayedAt })
            .GroupBy(x => x.SeriesId).Select(g => new { SeriesId = g.Key, Last = g.Max(x => x.LastPlayedAt) })
            .OrderByDescending(x => x.Last).Take(40).ToListAsync(ct);
        var nextUp = new List<Guid>();
        foreach (var show in shows)
        {
            if (nextUp.Count >= LatestPerLibrary) break;
            var next = EpisodeSequence.NextUp(EpisodeSequence.Sort(await ItemQueries.EpisodeRefsAsync(db, show.SeriesId, userId, ct)));
            if (next is not null && !resumable.Contains(next.Id)) nextUp.Add(next.Id);
        }

        // Played recently: the albums of the songs this user played last.
        var played = await db.UserItemData.AsNoTracking()
            .Where(u => u.UserId == userId && u.LastPlayedAt != null)
            .Join(db.Items.Where(i => i.Kind == ItemKind.Track && i.ParentId != null), u => u.ItemId, i => i.Id,
                (u, i) => new { AlbumId = i.ParentId!.Value, u.LastPlayedAt })
            .GroupBy(x => x.AlbumId).Select(g => new { AlbumId = g.Key, Last = g.Max(x => x.LastPlayedAt) })
            .OrderByDescending(x => x.Last).Take(LatestPerLibrary).Select(x => x.AlbumId).ToListAsync(ct);
        var playedAlbums = (await MusicQueries.AlbumsAsync(db, db.Items.AsNoTracking().Where(i => played.Contains(i.Id)), userId, ct))
            .OrderBy(a => played.IndexOf(a.Id)).ToList();

        return TypedResults.Ok(new HomeResponse(
            await EntriesAsync(db, resumable, userId, ct), await EntriesAsync(db, nextUp, userId, ct), result, playedAlbums));
    }

    /// <summary>Cards in the given order, each with a 16:9 picture: an episode's still, else the backdrop, else the poster.</summary>
    private static async Task<List<HomeEntry>> EntriesAsync(StroopwafelCastDbContext db, List<Guid> ids, Guid userId, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var summaries = (await ItemQueries.SummariesAsync(db, db.Items.AsNoTracking().Where(i => ids.Contains(i.Id)), userId, ct, withSeriesTitle: true))
            .ToDictionary(s => s.Id);
        var pictures = await db.Items.AsNoTracking().Where(i => ids.Contains(i.Id))
            .Select(i => new
            {
                i.Id, i.Kind, i.PrimaryImageId, i.PrimaryImageHash, i.BackdropImageId, i.BackdropImageHash,
                Series = db.Items.Where(s => s.Id == i.SeriesId)
                    .Select(s => new { s.BackdropImageId, s.BackdropImageHash, s.PrimaryImageId, s.PrimaryImageHash }).FirstOrDefault(),
            })
            .ToDictionaryAsync(i => i.Id, ct);
        return ids.Where(summaries.ContainsKey).Select(id =>
        {
            var p = pictures[id];
            var thumb = p.Kind == ItemKind.Episode
                ? ItemQueries.Ref(p.PrimaryImageId, p.PrimaryImageHash)
                    ?? ItemQueries.Ref(p.Series?.BackdropImageId, p.Series?.BackdropImageHash)
                    ?? ItemQueries.Ref(p.Series?.PrimaryImageId, p.Series?.PrimaryImageHash)
                : ItemQueries.Ref(p.BackdropImageId, p.BackdropImageHash) ?? ItemQueries.Ref(p.PrimaryImageId, p.PrimaryImageHash);
            return new HomeEntry(summaries[id], thumb);
        }).ToList();
    }

    /// <summary>
    /// Groups the library's episodes by series in memory (a slim projection: milliseconds even for tens of thousands),
    /// so one show adding hundreds of episodes can't push every other show off the row.
    /// </summary>
    private static async Task<List<LatestItem>> LatestShowsAsync(StroopwafelCastDbContext db, Guid libraryId, Guid userId, CancellationToken ct)
    {
        var episodes = await db.Items.AsNoTracking()
            .Where(i => i.LibraryId == libraryId && i.Kind == ItemKind.Episode && i.SeriesId != null && i.Files.Any(f => f.MissingSince == null))
            .Select(i => new { i.Id, SeriesId = i.SeriesId!.Value, i.DateAdded, i.SeasonNumber, i.EpisodeNumber })
            .ToListAsync(ct);
        var sortTitles = await db.Items.AsNoTracking().Where(i => i.LibraryId == libraryId && i.Kind == ItemKind.Series)
            .ToDictionaryAsync(i => i.Id, i => i.SortTitle, ct);

        var groups = episodes.GroupBy(e => e.SeriesId)
            .Select(g =>
            {
                var newest = g.OrderByDescending(e => e.DateAdded).ThenByDescending(e => e.SeasonNumber).ThenByDescending(e => e.EpisodeNumber).First();
                return new { SeriesId = g.Key, Newest = newest, New = g.Count(e => e.DateAdded >= newest.DateAdded.AddDays(-7)) };
            })
            .OrderByDescending(g => g.Newest.DateAdded).ThenBy(g => sortTitles.GetValueOrDefault(g.SeriesId))
            .Take(LatestPerLibrary)
            .ToList();

        var seriesIds = groups.Select(g => g.SeriesId).ToList();
        var episodeIds = groups.Select(g => g.Newest.Id).ToList();
        var series = (await ItemQueries.SummariesAsync(db, db.Items.AsNoTracking().Where(i => seriesIds.Contains(i.Id)), userId, ct)).ToDictionary(s => s.Id);
        var newestEpisodes = (await ItemQueries.SummariesAsync(db, db.Items.AsNoTracking().Where(i => episodeIds.Contains(i.Id)), userId, ct, withSeriesTitle: true))
            .ToDictionary(e => e.Id);
        return groups.Where(g => series.ContainsKey(g.SeriesId))
            .Select(g => new LatestItem(series[g.SeriesId], g.New, newestEpisodes.GetValueOrDefault(g.Newest.Id)))
            .ToList();
    }

    /// <summary>
    /// Every word of the query must be in the title; titles starting with the query come first, then titles with a word
    /// starting with it, then shorter titles. Ranked in SQL before the limit, so a short query keeps its best matches.
    /// </summary>
    private static async Task<Ok<SearchResponse>> SearchAsync(string? q, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var tokens = SearchText.Normalize(q ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var phrase = SearchText.Phrase(q ?? "");
        if (phrase.Length < 2 || tokens.Length == 0) return TypedResults.Ok(new SearchResponse([], [], [], [], [], [], [], []));
        var wordStart = " " + phrase;

        async Task<List<SearchHit>> ItemsAsync(ItemKind kind, int limit)
        {
            var query = db.Items.AsNoTracking().Where(i => i.Kind == kind);
            foreach (var token in tokens) query = query.Where(i => i.SearchTitle.Contains(token));
            return await query
                .OrderByDescending(i => i.SearchTitle.StartsWith(phrase))
                .ThenByDescending(i => (" " + i.SearchTitle).Contains(wordStart))
                .ThenBy(i => i.Title.Length).ThenBy(i => i.SortTitle)
                .Take(limit)
                .Select(i => new SearchHit(i.Id, i.Kind, i.Title, i.Year,
                    i.PrimaryImageId != null && i.PrimaryImageHash != null ? new ImageRef(i.PrimaryImageId.Value, i.PrimaryImageHash) : null,
                    i.Kind == ItemKind.Episode ? db.Items.Where(s => s.Id == i.SeriesId).Select(s => s.Title).FirstOrDefault() : null,
                    i.SeasonNumber, i.EpisodeNumber, i.EpisodeNumberEnd))
                .ToListAsync(ct);
        }

        var people = db.People.AsNoTracking().Where(p => db.Credits.Any(c => c.PersonId == p.Id));
        foreach (var token in tokens) people = people.Where(p => p.SearchName.Contains(token));
        var personHits = await people
            .OrderByDescending(p => p.SearchName.StartsWith(phrase))
            .ThenByDescending(p => (" " + p.SearchName).Contains(wordStart))
            .ThenByDescending(p => db.Credits.Count(c => c.PersonId == p.Id))
            .ThenBy(p => p.Name)
            .Take(6)
            .Select(p => new PersonHit(p.Id, p.Name, p.ImageId != null && p.ImageHash != null ? new ImageRef(p.ImageId.Value, p.ImageHash) : null))
            .ToListAsync(ct);

        var collections = CollectionRules.Shown(db);
        foreach (var token in tokens) collections = collections.Where(c => c.SearchName.Contains(token));
        var collectionHits = await collections
            .OrderByDescending(c => c.SearchName.StartsWith(phrase))
            .ThenByDescending(c => (" " + c.SearchName).Contains(wordStart))
            .ThenBy(c => c.Name)
            .Take(4)
            .Select(c => new CollectionHit(c.Id, c.Name,
                c.PosterImageId != null && c.PosterImageHash != null ? new ImageRef(c.PosterImageId.Value, c.PosterImageHash) : null,
                db.CollectionItems.Count(m => m.CollectionId == c.Id && !m.Removed)))
            .ToListAsync(ct);

        return TypedResults.Ok(new SearchResponse(
            await ItemsAsync(ItemKind.Movie, 6), await ItemsAsync(ItemKind.Series, 6), await ItemsAsync(ItemKind.Episode, 5), personHits,
            collectionHits, await MusicQueries.SearchAsync(db, ItemKind.Artist, tokens, phrase, 6, ct),
            await MusicQueries.SearchAsync(db, ItemKind.Album, tokens, phrase, 6, ct), await MusicQueries.SearchAsync(db, ItemKind.Track, tokens, phrase, 8, ct)));
    }

    /// <summary>A person with their bio (fetched from TMDB on the first visit) and what they're in, newest first.</summary>
    private static async Task<Results<Ok<PersonDetail>, NotFound>> PersonAsync(
        Guid id, ClaimsPrincipal principal, StroopwafelCastDbContext db, PersonDetailsService details, CancellationToken ct)
    {
        var person = await db.People.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (person is null) return TypedResults.NotFound();

        // Fetched only for someone in a library that fetches from the internet.
        var language = await db.Credits.Where(c => c.PersonId == id)
            .Join(db.Items, c => c.ItemId, i => i.Id, (c, i) => i.LibraryId)
            .Join(db.Libraries.Where(l => l.FetchFromInternet), libraryId => libraryId, l => l.Id, (_, l) => l.MetadataLanguage)
            .FirstOrDefaultAsync(ct);
        if (language is not null)
            await details.EnsureAsync(person.Id, person.TmdbId, person.DetailsRefreshedAt, language, ct);
        if (person.DetailsRefreshedAt is null)
        {
            person = await db.People.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
            if (person is null) return TypedResults.NotFound();
        }

        var credits = await db.Credits.AsNoTracking().Where(c => c.PersonId == id)
            .Select(c => new { c.ItemId, c.Kind, c.Role, c.Order })
            .ToListAsync(ct);
        // Only in films and shows they don't have: not someone they know of.
        if (credits.Count == 0 && !db.Access.IsEverything) return TypedResults.NotFound();
        var itemIds = credits.Select(c => c.ItemId).Distinct().ToList();
        var items = await ItemQueries.SummariesAsync(db, db.Items.AsNoTracking().Where(i => itemIds.Contains(i.Id))
            .OrderBy(i => i.Year == null).ThenByDescending(i => i.Year).ThenBy(i => i.SortTitle), principal.GetUserId(), ct);
        var roles = credits.GroupBy(c => c.ItemId).ToDictionary(g => g.Key, g => g
            .OrderBy(c => c.Kind != CreditKind.Actor).ThenBy(c => c.Kind).ThenBy(c => c.Order)
            .Select(c => c.Kind == CreditKind.Actor ? c.Role ?? "Actor" : c.Role ?? c.Kind.ToString())
            .Distinct()
            .ToList());

        return TypedResults.Ok(new PersonDetail(person.Id, person.Name,
            person.ImageId is { } imageId && person.ImageHash is not null ? new ImageRef(imageId, person.ImageHash) : null,
            person.Biography, person.Birthday, person.Deathday, person.Birthplace, person.TmdbId,
            items.Select(i => new PersonCredit(i, roles.GetValueOrDefault(i.Id) ?? [])).ToList()));
    }
}
