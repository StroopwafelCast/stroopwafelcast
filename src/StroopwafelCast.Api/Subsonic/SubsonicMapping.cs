using StroopwafelCast.Api.Endpoints;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Music;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Subsonic;

/// <summary>
/// The music summaries every list shares (<see cref="MusicQueries"/>, with this person's favourites and plays) as
/// Subsonic elements: songs (<c>song</c>, <c>child</c>, <c>entry</c>), albums and artists, with OpenSubsonic's extra
/// fields. Ids are the items' GUIDs; a cover's id is its album's (or artist's) id.
/// </summary>
public static class SubsonicMapping
{
    /// <summary>A music library's number for apps (older ones read folder ids as numbers): stable, from its GUID.</summary>
    public static int FolderId(Guid libraryId) => BitConverter.ToInt32(libraryId.ToByteArray(), 0) & 0x7FFFFFFF;

    /// <summary>Containers and codecs phones don't play: a music app gets them converted.</summary>
    public static bool NeedsConversion(string? container, string? codec) =>
        container is "wma" or "ape" or "wv" or "mpc" || codec is "wmav1" or "wmav2" or "wmapro" or "wmalossless" or "ape" or "wavpack";

    public static int? Seconds(long? ticks) => ticks is { } t ? (int)Math.Round(t / (double)TimeSpan.TicksPerSecond) : null;

    private sealed record FileRow(Guid ItemId, long Size, long? Bitrate, string? Container, string? Codec, string RelativePath,
        double? TrackGain, double? TrackPeak, double? AlbumGain, double? AlbumPeak);

    private static async Task<Dictionary<Guid, DateTime>> StarredAsync(SubsonicRequest r, IReadOnlyCollection<Guid> ids) =>
        ids.Count == 0
            ? []
            : (await r.Db.UserItemData.AsNoTracking().Where(u => u.UserId == r.UserId && u.IsFavorite && ids.Contains(u.ItemId))
                .Select(u => new { u.ItemId, u.UpdatedAt }).ToListAsync(r.Ct))
            .ToDictionary(u => u.ItemId, u => u.UpdatedAt);

    private static SubsonicNode Ref(string element, ArtistRef a) => new SubsonicNode(element).Attr("id", a.Id).Attr("name", a.Name);

    private static SubsonicNode Genres(SubsonicNode node, IReadOnlyList<string> genres) =>
        node.List("genres", genres.Select(g => new SubsonicNode("genres").Attr("name", g)));

    // ---- Songs ---------------------------------------------------------------------------------

    /// <summary>The songs of a query, in its order, as elements named <paramref name="element"/>.</summary>
    public static async Task<List<SubsonicNode>> SongsAsync(SubsonicRequest r, IQueryable<MediaItem> tracks, string element) =>
        await SongsAsync(r, await MusicQueries.TracksAsync(r.Db, tracks, r.UserId, r.Ct), element);

    /// <summary>Songs by id in the order given (one can come twice; gone ones are left out).</summary>
    public static async Task<List<SubsonicNode>> SongsByIdAsync(SubsonicRequest r, IReadOnlyList<Guid> ids, string element)
    {
        var distinct = ids.Distinct().ToList();
        var found = (await SongsAsync(r, r.Db.Items.AsNoTracking().Where(i => i.Kind == ItemKind.Track && distinct.Contains(i.Id)), element))
            .ToDictionary(n => n.Id);
        return ids.Where(found.ContainsKey).Select(id => found[id]).ToList();
    }

    public static async Task<List<SubsonicNode>> SongsAsync(SubsonicRequest r, IReadOnlyList<TrackSummary> tracks, string element)
    {
        var ids = tracks.Select(t => t.Id).Distinct().ToList();
        var files = (await r.Db.MediaFiles.AsNoTracking().Where(f => ids.Contains(f.ItemId))
                .Select(f => new FileRow(f.ItemId, f.Size, f.Bitrate, f.Container, f.DefaultAudioCodec, f.RelativePath,
                    f.TrackGain, f.TrackPeak, f.AlbumGain, f.AlbumPeak)).ToListAsync(r.Ct))
            .GroupBy(f => f.ItemId).ToDictionary(g => g.Key, g => g.First());
        var starred = await StarredAsync(r, ids);
        return tracks.Select(t => Song(t, files.GetValueOrDefault(t.Id), starred.TryGetValue(t.Id, out var s) ? s : null, element)).ToList();
    }

    private static SubsonicNode Song(TrackSummary t, FileRow? f, DateTime? starred, string element)
    {
        var artists = t.Artists.Count > 0 ? t.Artists : [t.AlbumArtist];
        var display = string.Join(", ", artists.Select(a => a.Name));
        var converts = f is not null && NeedsConversion(f.Container, f.Codec);
        var fileName = f is null ? null : Path.GetFileName(f.RelativePath);
        var node = new SubsonicNode(element)
            .Attr("id", t.Id).Attr("parent", t.AlbumId).Attr("isDir", false).Attr("title", t.Title)
            .Attr("album", t.AlbumTitle).Attr("artist", display).Attr("track", t.TrackNumber).Attr("year", t.Year)
            .Attr("genre", t.Genres.FirstOrDefault()).Attr("coverArt", t.Cover is null ? null : t.AlbumId)
            .Attr("size", f?.Size).Attr("contentType", f is null ? null : TagReader.MimeOf(f.RelativePath))
            .Attr("suffix", f?.Container ?? (fileName is null ? null : Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant()))
            .Attr("transcodedContentType", converts ? "audio/mp4" : null).Attr("transcodedSuffix", converts ? "m4a" : null)
            .Attr("duration", Seconds(t.DurationTicks)).Attr("bitRate", f?.Bitrate is { } b ? (int)(b / 1000) : null)
            .Attr("path", fileName is null ? null : $"{t.AlbumArtist.Name}/{t.AlbumTitle}/{fileName}")
            .Attr("isVideo", false).Attr("playCount", t.PlayCount).Attr("played", t.LastPlayedAt)
            .Attr("discNumber", t.DiscNumber).Attr("created", t.DateAdded).Attr("starred", starred)
            .Attr("albumId", t.AlbumId).Attr("artistId", artists[0].Id).Attr("type", "music").Attr("mediaType", "song")
            .Attr("displayArtist", display).Attr("displayAlbumArtist", t.AlbumArtist.Name)
            .List("artists", artists.Select(a => Ref("artists", a))).List("albumArtists", [Ref("albumArtists", t.AlbumArtist)])
            .Add(ReplayGain(f));
        node.Id = t.Id;
        return Genres(node, t.Genres);
    }

    /// <summary>
    /// OpenSubsonic's replayGain (apps like Amperfy apply it): from the song's tags or measured. Left out until something
    /// is known (never zeros: that would say the song is exactly at the reference).
    /// </summary>
    private static SubsonicNode? ReplayGain(FileRow? f) =>
        f is { TrackGain: not null } or { AlbumGain: not null }
            ? new SubsonicNode("replayGain").Attr("trackGain", f.TrackGain).Attr("albumGain", f.AlbumGain)
                .Attr("trackPeak", f.TrackGain is null ? null : f.TrackPeak).Attr("albumPeak", f.AlbumGain is null ? null : f.AlbumPeak)
            : null;

    // ---- Albums and artists --------------------------------------------------------------------

    /// <summary>The albums of a query, in its order.</summary>
    public static async Task<List<SubsonicNode>> AlbumsAsync(SubsonicRequest r, IQueryable<MediaItem> albums, string element = "album") =>
        await AlbumsAsync(r, await MusicQueries.AlbumsAsync(r.Db, albums, r.UserId, r.Ct), element);

    public static async Task<List<SubsonicNode>> AlbumsAsync(SubsonicRequest r, IReadOnlyList<AlbumSummary> albums, string element = "album")
    {
        var ids = albums.Select(a => a.Id).ToList();
        var starred = await StarredAsync(r, ids);
        // This person's plays of each album's songs.
        var plays = ids.Count == 0
            ? []
            : (await r.Db.UserItemData.AsNoTracking().Where(u => u.UserId == r.UserId && u.PlayCount > 0)
                .Join(r.Db.Items.Where(t => t.Kind == ItemKind.Track && t.ParentId != null && ids.Contains(t.ParentId.Value)),
                    u => u.ItemId, t => t.Id, (u, t) => new { AlbumId = t.ParentId!.Value, u.PlayCount, u.LastPlayedAt })
                .ToListAsync(r.Ct))
            .GroupBy(p => p.AlbumId).ToDictionary(g => g.Key, g => (Count: g.Sum(p => p.PlayCount), Last: g.Max(p => p.LastPlayedAt)));
        return albums.Select(a =>
        {
            var (count, last) = plays.GetValueOrDefault(a.Id);
            var node = new SubsonicNode(element)
                .Attr("id", a.Id).Attr("parent", a.Artist.Id).Attr("isDir", true).Attr("title", a.Title).Attr("name", a.Title).Attr("album", a.Title)
                .Attr("artist", a.Artist.Name).Attr("artistId", a.Artist.Id).Attr("coverArt", a.Cover is null ? null : a.Id)
                .Attr("songCount", a.TrackCount).Attr("duration", Seconds(a.DurationTicks) ?? 0).Attr("playCount", count).Attr("played", last)
                .Attr("created", a.DateAdded).Attr("starred", starred.TryGetValue(a.Id, out var s) ? s : null).Attr("year", a.Year)
                .Attr("genre", a.Genres.FirstOrDefault()).Attr("isCompilation", a.Type == AlbumType.Compilation)
                .Attr("displayArtist", a.Artist.Name).Attr("mediaType", "album")
                .List("artists", [Ref("artists", a.Artist)]).Values("releaseTypes", [a.Type.ToString()]);
            node.Id = a.Id;
            return Genres(node, a.Genres);
        }).ToList();
    }

    /// <summary>The artists of a query, in its order.</summary>
    public static async Task<List<SubsonicNode>> ArtistsAsync(SubsonicRequest r, IQueryable<MediaItem> artists, string element = "artist") =>
        await ArtistsAsync(r, await MusicQueries.ArtistsAsync(r.Db, artists, r.UserId, r.Ct), element);

    public static async Task<List<SubsonicNode>> ArtistsAsync(SubsonicRequest r, IReadOnlyList<ArtistSummary> artists, string element = "artist")
    {
        var starred = await StarredAsync(r, artists.Select(a => a.Id).ToList());
        return artists.Select(a =>
        {
            var node = new SubsonicNode(element).Attr("id", a.Id).Attr("name", a.Name).Attr("coverArt", a.Image is null ? null : a.Id)
                .Attr("albumCount", a.AlbumCount).Attr("starred", starred.TryGetValue(a.Id, out var s) ? s : null).Attr("mediaType", "artist");
            node.Id = a.Id;
            return node;
        }).ToList();
    }
}
