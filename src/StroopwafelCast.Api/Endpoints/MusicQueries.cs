using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Music;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>
/// The music list queries every music endpoint shares, with one user's favourites and plays: albums, artists and tracks
/// for any query over items, in its order, each in a few SQL queries (correlated subqueries; never one per row).
/// </summary>
internal static class MusicQueries
{
    public static async Task<List<AlbumSummary>> AlbumsAsync(StroopwafelCastDbContext db, IQueryable<MediaItem> albums, Guid userId, CancellationToken ct)
    {
        var rows = await albums.Select(a => new
        {
            a.Id, a.LibraryId, a.Title, a.Year, a.AlbumType, a.RuntimeTicks, a.PrimaryImageId, a.PrimaryImageHash, a.DateAdded, a.Genres,
            ArtistId = a.ParentId,
            ArtistName = db.Items.Where(p => p.Id == a.ParentId).Select(p => p.Title).FirstOrDefault(),
            Tracks = db.Items.Count(t => t.ParentId == a.Id && t.Kind == ItemKind.Track),
            Favorite = db.UserItemData.Any(u => u.UserId == userId && u.ItemId == a.Id && u.IsFavorite),
        }).ToListAsync(ct);
        return rows.Select(r => new AlbumSummary(r.Id, r.LibraryId, r.Title, new ArtistRef(r.ArtistId ?? Guid.Empty, r.ArtistName ?? MusicNaming.UnknownArtist),
            r.Year, r.AlbumType ?? AlbumType.Album, r.Tracks, r.RuntimeTicks, ItemQueries.Ref(r.PrimaryImageId, r.PrimaryImageHash), r.DateAdded, r.Genres,
            r.Favorite)).ToList();
    }

    public static async Task<List<ArtistSummary>> ArtistsAsync(StroopwafelCastDbContext db, IQueryable<MediaItem> artists, Guid userId, CancellationToken ct)
    {
        var rows = await artists.Select(a => new
        {
            a.Id, a.LibraryId, a.Title, a.DateAdded, a.PrimaryImageId, a.PrimaryImageHash,
            Albums = db.Items.Count(x => x.ParentId == a.Id && x.Kind == ItemKind.Album),
            Tracks = db.TrackArtists.Count(l => l.ArtistId == a.Id),
            // Without a picture of their own: their newest album's cover, else one of an album they're on. (Scalar
            // subqueries: an object from an ordered subquery needs APPLY, which SQLite hasn't got.)
            OwnId = db.Items.Where(x => x.ParentId == a.Id && x.Kind == ItemKind.Album && x.PrimaryImageId != null)
                .OrderByDescending(x => x.Year).ThenByDescending(x => x.DateAdded).Select(x => x.PrimaryImageId).FirstOrDefault(),
            OwnHash = db.Items.Where(x => x.ParentId == a.Id && x.Kind == ItemKind.Album && x.PrimaryImageId != null)
                .OrderByDescending(x => x.Year).ThenByDescending(x => x.DateAdded).Select(x => x.PrimaryImageHash).FirstOrDefault(),
            OnId = db.Items.Where(x => x.Kind == ItemKind.Album && x.PrimaryImageId != null
                                       && db.Items.Any(t => t.ParentId == x.Id && db.TrackArtists.Any(l => l.TrackId == t.Id && l.ArtistId == a.Id)))
                .OrderByDescending(x => x.Year).ThenBy(x => x.Id).Select(x => x.PrimaryImageId).FirstOrDefault(),
            OnHash = db.Items.Where(x => x.Kind == ItemKind.Album && x.PrimaryImageId != null
                                         && db.Items.Any(t => t.ParentId == x.Id && db.TrackArtists.Any(l => l.TrackId == t.Id && l.ArtistId == a.Id)))
                .OrderByDescending(x => x.Year).ThenBy(x => x.Id).Select(x => x.PrimaryImageHash).FirstOrDefault(),
            Favorite = db.UserItemData.Any(u => u.UserId == userId && u.ItemId == a.Id && u.IsFavorite),
        }).ToListAsync(ct);
        return rows.Select(r => new ArtistSummary(r.Id, r.LibraryId, r.Title, r.Albums, r.Tracks,
            ItemQueries.Ref(r.PrimaryImageId, r.PrimaryImageHash) ?? ItemQueries.Ref(r.OwnId, r.OwnHash) ?? ItemQueries.Ref(r.OnId, r.OnHash),
            r.DateAdded, r.Favorite)).ToList();
    }

    public static async Task<List<TrackSummary>> TracksAsync(StroopwafelCastDbContext db, IQueryable<MediaItem> tracks, Guid userId, CancellationToken ct)
    {
        var rows = await tracks.Select(t => new
        {
            t.Id, t.Title, t.ParentId, t.DiscNumber, t.TrackNumber, t.RuntimeTicks, t.Year, t.Genres, t.DateAdded,
            File = t.Files.Select(f => new { f.Container, f.DefaultAudioCodec, f.MissingSince, f.TrackGain, f.TrackPeak, f.AlbumGain, f.AlbumPeak })
                .FirstOrDefault(),
            User = db.UserItemData.Where(u => u.UserId == userId && u.ItemId == t.Id).Select(u => new { u.IsFavorite, u.PlayCount, u.LastPlayedAt }).FirstOrDefault(),
        }).ToListAsync(ct);
        if (rows.Count == 0) return [];

        var trackIds = tracks.Select(t => t.Id);
        var links = (await db.TrackArtists.Where(l => trackIds.Contains(l.TrackId))
                .Join(db.Items, l => l.ArtistId, a => a.Id, (l, a) => new { l.TrackId, l.ArtistId, l.Order, a.Title })
                .ToListAsync(ct))
            .GroupBy(l => l.TrackId).ToDictionary(g => g.Key, g => g.OrderBy(l => l.Order).Select(l => new ArtistRef(l.ArtistId, l.Title)).ToList());
        var albumIds = tracks.Select(t => t.ParentId);
        var albums = await db.Items.Where(a => albumIds.Contains(a.Id))
            .Select(a => new
            {
                a.Id, a.Title, a.PrimaryImageId, a.PrimaryImageHash, a.ParentId,
                ArtistName = db.Items.Where(p => p.Id == a.ParentId).Select(p => p.Title).FirstOrDefault(),
            })
            .ToDictionaryAsync(a => a.Id, ct);

        return rows.Select(r =>
        {
            var album = r.ParentId is { } p ? albums.GetValueOrDefault(p) : null;
            return new TrackSummary(r.Id, r.Title, links.GetValueOrDefault(r.Id) ?? [], album?.Id ?? Guid.Empty, album?.Title ?? "",
                new ArtistRef(album?.ParentId ?? Guid.Empty, album?.ArtistName ?? MusicNaming.UnknownArtist),
                ItemQueries.Ref(album?.PrimaryImageId, album?.PrimaryImageHash), r.DiscNumber, r.TrackNumber, r.RuntimeTicks, r.Year, r.Genres,
                r.File?.Container, r.File?.DefaultAudioCodec, r.DateAdded, r.File?.MissingSince is not null, r.User?.IsFavorite == true,
                r.User?.PlayCount ?? 0, r.User?.LastPlayedAt, r.File?.TrackGain, r.File?.TrackPeak, r.File?.AlbumGain, r.File?.AlbumPeak);
        }).ToList();
    }

    /// <summary>An album's tracks in disc and track order.</summary>
    public static IQueryable<MediaItem> AlbumTracks(StroopwafelCastDbContext db, Guid albumId) =>
        db.Items.AsNoTracking().Where(t => t.ParentId == albumId && t.Kind == ItemKind.Track)
            .OrderBy(t => t.DiscNumber ?? 1).ThenBy(t => t.TrackNumber ?? int.MaxValue).ThenBy(t => t.SortTitle);

    /// <summary>Search hits for artists, albums or songs: every word in the title, best first (like the other kinds).</summary>
    public static async Task<List<SearchHit>> SearchAsync(StroopwafelCastDbContext db, ItemKind kind, string[] tokens, string phrase, int limit, CancellationToken ct)
    {
        var wordStart = " " + phrase;
        var query = db.Items.AsNoTracking().Where(i => i.Kind == kind);
        foreach (var token in tokens) query = query.Where(i => i.SearchTitle.Contains(token));
        var rows = await query
            .OrderByDescending(i => i.SearchTitle.StartsWith(phrase))
            .ThenByDescending(i => (" " + i.SearchTitle).Contains(wordStart))
            .ThenByDescending(i => kind == ItemKind.Artist ? db.TrackArtists.Count(l => l.ArtistId == i.Id) : 0)
            .ThenBy(i => i.Title.Length).ThenBy(i => i.SortTitle)
            .Take(limit)
            .Select(i => new
            {
                i.Id, i.Kind, i.Title, i.Year, i.PrimaryImageId, i.PrimaryImageHash, i.ParentId,
                ParentTitle = db.Items.Where(p => p.Id == i.ParentId).Select(p => p.Title).FirstOrDefault(),
                ParentImageId = db.Items.Where(p => p.Id == i.ParentId).Select(p => p.PrimaryImageId).FirstOrDefault(),
                ParentImageHash = db.Items.Where(p => p.Id == i.ParentId).Select(p => p.PrimaryImageHash).FirstOrDefault(),
                Artist = db.TrackArtists.Where(l => l.TrackId == i.Id).OrderBy(l => l.Order)
                    .Select(l => db.Items.Where(a => a.Id == l.ArtistId).Select(a => a.Title).FirstOrDefault()).FirstOrDefault(),
                CoverId = db.Items.Where(x => x.ParentId == i.Id && x.Kind == ItemKind.Album && x.PrimaryImageId != null)
                    .OrderByDescending(x => x.Year).ThenBy(x => x.Id).Select(x => x.PrimaryImageId).FirstOrDefault(),
                CoverHash = db.Items.Where(x => x.ParentId == i.Id && x.Kind == ItemKind.Album && x.PrimaryImageId != null)
                    .OrderByDescending(x => x.Year).ThenBy(x => x.Id).Select(x => x.PrimaryImageHash).FirstOrDefault(),
            })
            .ToListAsync(ct);
        return rows.Select(r => r.Kind switch
        {
            ItemKind.Album => new SearchHit(r.Id, r.Kind, r.Title, r.Year, ItemQueries.Ref(r.PrimaryImageId, r.PrimaryImageHash), null, null, null, null,
                r.ParentTitle),
            ItemKind.Track => new SearchHit(r.Id, r.Kind, r.Title, r.Year, ItemQueries.Ref(r.ParentImageId, r.ParentImageHash), null, null, null, null,
                r.Artist, r.ParentId),
            _ => new SearchHit(r.Id, r.Kind, r.Title, null,
                ItemQueries.Ref(r.PrimaryImageId, r.PrimaryImageHash) ?? ItemQueries.Ref(r.CoverId, r.CoverHash), null, null, null, null),
        }).ToList();
    }
}
