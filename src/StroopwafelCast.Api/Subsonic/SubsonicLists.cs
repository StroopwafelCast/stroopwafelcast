using StroopwafelCast.Core.Activity;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Naming;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Subsonic;

/// <summary>
/// Lists: albums by kind of list, random songs, songs of a genre, favourites, what's playing, an artist's top songs,
/// similar songs, and search (an empty search is every artist, album and song, paged: how apps sync a library).
/// </summary>
public static class SubsonicLists
{
    private static IQueryable<MediaItem> Items(SubsonicRequest r, ItemKind kind, Guid? library) =>
        r.Db.Items.AsNoTracking().Where(i => i.Kind == kind && (library == null || i.LibraryId == library));

    public static async Task<IResult> AlbumListAsync(SubsonicRequest r, string element)
    {
        var type = r.Required("type");
        var size = r.Count("size", 10);
        var offset = r.Offset("offset");
        var albums = Items(r, ItemKind.Album, await r.FolderAsync());
        var userId = r.UserId;
        var db = r.Db;
        IQueryable<MediaItem> ordered = type switch
        {
            "random" => albums.OrderBy(_ => EF.Functions.Random()),
            "newest" => albums.OrderByDescending(a => a.DateAdded).ThenBy(a => a.SortTitle),
            "frequent" or "highest" => albums
                .Select(a => new
                {
                    Album = a,
                    Plays = db.UserItemData.Where(u => u.UserId == userId && db.Items.Any(t => t.Id == u.ItemId && t.ParentId == a.Id)).Sum(u => (int?)u.PlayCount) ?? 0,
                })
                .Where(x => x.Plays > 0).OrderByDescending(x => x.Plays).ThenBy(x => x.Album.SortTitle).Select(x => x.Album),
            "recent" => albums
                .Select(a => new
                {
                    Album = a,
                    Last = db.UserItemData.Where(u => u.UserId == userId && u.LastPlayedAt != null && db.Items.Any(t => t.Id == u.ItemId && t.ParentId == a.Id))
                        .Max(u => u.LastPlayedAt),
                })
                .Where(x => x.Last != null).OrderByDescending(x => x.Last).Select(x => x.Album),
            "alphabeticalByName" => albums.OrderBy(a => a.SortTitle).ThenBy(a => a.Id),
            "alphabeticalByArtist" => albums.OrderBy(a => db.Items.Where(p => p.Id == a.ParentId).Select(p => p.SortTitle).FirstOrDefault())
                .ThenBy(a => a.Year).ThenBy(a => a.SortTitle),
            "starred" => albums.Where(a => db.UserItemData.Any(u => u.UserId == userId && u.ItemId == a.Id && u.IsFavorite))
                .OrderByDescending(a => db.UserItemData.Where(u => u.UserId == userId && u.ItemId == a.Id).Select(u => u.UpdatedAt).FirstOrDefault()),
            "byYear" => ByYear(albums, r.P.Int("fromYear") ?? throw new SubsonicException(10, "Required parameter is missing: fromYear"),
                r.P.Int("toYear") ?? throw new SubsonicException(10, "Required parameter is missing: toYear")),
            "byGenre" => GenreOf(albums, r.Required("genre")).OrderBy(a => a.SortTitle),
            _ => throw new SubsonicException(0, $"Unknown list: {type}"),
        };
        var page = ordered.Skip(offset).Take(size);
        var nodes = type == "random"
            ? await ByIdAsync(r, await page.Select(a => a.Id).ToListAsync(r.Ct)) // the same random page for the summaries
            : await SubsonicMapping.AlbumsAsync(r, page);
        return SubsonicResult.Ok(new SubsonicNode(element).List("album", nodes));
    }

    private static async Task<List<SubsonicNode>> ByIdAsync(SubsonicRequest r, List<Guid> ids)
    {
        var found = (await SubsonicMapping.AlbumsAsync(r, r.Db.Items.AsNoTracking().Where(i => ids.Contains(i.Id)))).ToDictionary(n => n.Id);
        return ids.Where(found.ContainsKey).Select(id => found[id]).ToList();
    }

    private static IQueryable<MediaItem> ByYear(IQueryable<MediaItem> items, int from, int to) =>
        from <= to
            ? items.Where(i => i.Year >= from && i.Year <= to).OrderBy(i => i.Year).ThenBy(i => i.SortTitle)
            : items.Where(i => i.Year >= to && i.Year <= from).OrderByDescending(i => i.Year).ThenBy(i => i.SortTitle);

    /// <summary>Items with a genre (as written, any case).</summary>
    private static IQueryable<MediaItem> GenreOf(IQueryable<MediaItem> items, string genre)
    {
        var lower = genre.ToLower();
        return items.Where(i => i.Genres.Any(g => g.ToLower() == lower));
    }

    public static async Task<IResult> RandomSongsAsync(SubsonicRequest r)
    {
        var tracks = Items(r, ItemKind.Track, await r.FolderAsync());
        if (r.P.Get("genre") is { Length: > 0 } genre) tracks = GenreOf(tracks, genre);
        if (r.P.Int("fromYear") is { } from) tracks = tracks.Where(t => t.Year >= from);
        if (r.P.Int("toYear") is { } to) tracks = tracks.Where(t => t.Year <= to);
        var ids = await tracks.OrderBy(_ => EF.Functions.Random()).Take(r.Count("size", 10)).Select(t => t.Id).ToListAsync(r.Ct);
        return SubsonicResult.Ok(new SubsonicNode("randomSongs").List("song", await SubsonicMapping.SongsByIdAsync(r, ids, "song")));
    }

    public static async Task<IResult> SongsByGenreAsync(SubsonicRequest r)
    {
        var tracks = GenreOf(Items(r, ItemKind.Track, await r.FolderAsync()), r.Required("genre"))
            .OrderBy(t => t.SortTitle).ThenBy(t => t.Id).Skip(r.Offset("offset")).Take(r.Count("count", 10));
        return SubsonicResult.Ok(new SubsonicNode("songsByGenre").List("song", await SubsonicMapping.SongsAsync(r, tracks, "song")));
    }

    /// <summary>This person's favourite artists, albums and songs, latest first.</summary>
    public static async Task<IResult> StarredAsync(SubsonicRequest r, string element)
    {
        var library = await r.FolderAsync();
        var userId = r.UserId;
        IQueryable<MediaItem> Favourites(ItemKind kind) => Items(r, kind, library)
            .Where(i => r.Db.UserItemData.Any(u => u.UserId == userId && u.ItemId == i.Id && u.IsFavorite))
            .OrderByDescending(i => r.Db.UserItemData.Where(u => u.UserId == userId && u.ItemId == i.Id).Select(u => u.UpdatedAt).FirstOrDefault());
        return SubsonicResult.Ok(new SubsonicNode(element)
            .List("artist", await SubsonicMapping.ArtistsAsync(r, Favourites(ItemKind.Artist)))
            .List("album", await SubsonicMapping.AlbumsAsync(r, Favourites(ItemKind.Album)))
            .List("song", await SubsonicMapping.SongsAsync(r, Favourites(ItemKind.Track), "song")));
    }

    /// <summary>The songs people are playing now (music apps and the web's music player).</summary>
    public static async Task<IResult> NowPlayingAsync(SubsonicRequest r)
    {
        var now = DateTime.UtcNow;
        var sessions = r.Service<ActivityTracker>().Sessions().Where(s => s.Kind == ActivityKind.Music && s.ItemId is not null && !s.Paused).ToList();
        var userIds = sessions.Select(s => s.UserId).Distinct().ToList();
        var names = await r.Db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Username, r.Ct);
        var entries = new List<SubsonicNode>();
        foreach (var s in sessions)
        {
            if ((await SubsonicMapping.SongsByIdAsync(r, [s.ItemId!.Value], "entry")).FirstOrDefault() is not { } entry) continue;
            entries.Add(entry.Attr("username", names.GetValueOrDefault(s.UserId, "")).Attr("minutesAgo", (int)(now - s.StartedAt).TotalMinutes)
                .Attr("playerId", s.Player.GetHashCode() & 0x7FFFFFFF)
                .Attr("playerName", s.Player.StartsWith("subsonic:", StringComparison.Ordinal) ? s.Player[9..] : "StroopwafelCast"));
        }
        return SubsonicResult.Ok(new SubsonicNode("nowPlaying").List("entry", entries));
    }

    /// <summary>An artist's songs (by name), the ones this person played most first.</summary>
    public static async Task<IResult> TopSongsAsync(SubsonicRequest r)
    {
        var name = r.Required("artist").ToLower();
        var userId = r.UserId;
        var artistIds = r.Db.Items.Where(i => i.Kind == ItemKind.Artist && i.Title.ToLower() == name).Select(i => i.Id);
        var tracks = r.Db.Items.AsNoTracking()
            .Where(t => t.Kind == ItemKind.Track && r.Db.TrackArtists.Any(l => l.TrackId == t.Id && artistIds.Contains(l.ArtistId)))
            .OrderByDescending(t => r.Db.UserItemData.Where(u => u.UserId == userId && u.ItemId == t.Id).Select(u => u.PlayCount).FirstOrDefault())
            .ThenByDescending(t => t.Year).ThenBy(t => t.SortTitle)
            .Take(r.Count("count", 50));
        return SubsonicResult.Ok(new SubsonicNode("topSongs").List("song", await SubsonicMapping.SongsAsync(r, tracks, "song")));
    }

    /// <summary>
    /// Songs like a song, album or artist: theirs and others of the same genres, shuffled (no listening data from the
    /// internet here; apps use it for "radio" from a song).
    /// </summary>
    public static async Task<IResult> SimilarSongsAsync(SubsonicRequest r, string element)
    {
        var id = r.RequiredId();
        var item = await r.Db.Items.AsNoTracking().Where(i => i.Id == id).Select(i => new { i.Kind, i.ParentId, i.Genres }).FirstOrDefaultAsync(r.Ct)
                   ?? throw new SubsonicException(70, "Not found.");
        List<Guid> artists = item.Kind switch
        {
            ItemKind.Track => await r.Db.TrackArtists.Where(l => l.TrackId == id).Select(l => l.ArtistId).ToListAsync(r.Ct),
            ItemKind.Album => item.ParentId is { } p ? [p] : [],
            ItemKind.Artist => [id],
            _ => throw new SubsonicException(70, "Not found."),
        };
        var genres = item.Kind == ItemKind.Artist
            ? (await r.Db.Items.AsNoTracking().Where(t => t.Kind == ItemKind.Track && r.Db.TrackArtists.Any(l => l.TrackId == t.Id && l.ArtistId == id))
                .Select(t => t.Genres).ToListAsync(r.Ct)).SelectMany(g => g).GroupBy(g => g).OrderByDescending(g => g.Count()).Take(3).Select(g => g.Key).ToList()
            : item.Genres.ToList();
        var ids = await r.Db.Items.AsNoTracking()
            .Where(t => t.Kind == ItemKind.Track && t.Id != id
                        && (r.Db.TrackArtists.Any(l => l.TrackId == t.Id && artists.Contains(l.ArtistId)) || t.Genres.Any(g => genres.Contains(g))))
            .OrderBy(_ => EF.Functions.Random()).Take(r.Count("count", 50)).Select(t => t.Id).ToListAsync(r.Ct);
        return SubsonicResult.Ok(new SubsonicNode(element).List("song", await SubsonicMapping.SongsByIdAsync(r, ids, "song")));
    }

    /// <summary>
    /// Artists, albums and songs matching every word (best first, as the web's search), each kind paged on its own. An
    /// empty query (or "" or *) is all of them in name order: how Amperfy and Symfonium sync a whole library.
    /// </summary>
    public static async Task<IResult> SearchAsync(SubsonicRequest r, string element)
    {
        var query = (r.P.Get("query") ?? "").Trim().Trim('"', '\'').Trim();
        if (query == "*") query = "";
        var library = await r.FolderAsync();
        var tokens = SearchText.Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var phrase = SearchText.Phrase(query);
        var wordStart = " " + phrase;

        IQueryable<MediaItem> Matching(ItemKind kind, string count, string offset, int fallback = 20)
        {
            var items = Items(r, kind, library);
            if (tokens.Length == 0) return items.OrderBy(i => i.SortTitle).ThenBy(i => i.Id).Skip(r.Offset(offset)).Take(r.Count(count, fallback));
            foreach (var token in tokens) items = items.Where(i => i.SearchTitle.Contains(token));
            return items.OrderByDescending(i => i.SearchTitle.StartsWith(phrase)).ThenByDescending(i => (" " + i.SearchTitle).Contains(wordStart))
                .ThenBy(i => i.Title.Length).ThenBy(i => i.SortTitle).ThenBy(i => i.Id)
                .Skip(r.Offset(offset)).Take(r.Count(count, fallback));
        }

        return SubsonicResult.Ok(new SubsonicNode(element)
            .List("artist", await SubsonicMapping.ArtistsAsync(r, Matching(ItemKind.Artist, "artistCount", "artistOffset")))
            .List("album", await SubsonicMapping.AlbumsAsync(r, Matching(ItemKind.Album, "albumCount", "albumOffset")))
            .List("song", await SubsonicMapping.SongsAsync(r, Matching(ItemKind.Track, "songCount", "songOffset"), "song")));
    }
}
