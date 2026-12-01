using System.Globalization;
using System.Text;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Music.Online;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Subsonic;

/// <summary>
/// Browsing: the music libraries as music folders, album artists by first letter (the ID3 way, and the same as
/// pseudo-folders for apps that browse folders: artist → albums → songs, never the file tree), an artist, an album, a
/// song, genres, and what the internet says about an artist.
/// </summary>
public static class SubsonicBrowse
{
    /// <summary>What sorting leaves out at the start of a name (the scan's sort names drop "The").</summary>
    private const string IgnoredArticles = "The";

    public static async Task<IResult> MusicFoldersAsync(SubsonicRequest r)
    {
        var libraries = await r.Db.Libraries.AsNoTracking().Where(l => l.Type == LibraryType.Music).OrderBy(l => l.SortOrder)
            .Select(l => new { l.Id, l.Name }).ToListAsync(r.Ct);
        return SubsonicResult.Ok(new SubsonicNode("musicFolders").List("musicFolder",
            libraries.Select(l => new SubsonicNode("musicFolder").Attr("id", SubsonicMapping.FolderId(l.Id)).Attr("name", l.Name))));
    }

    /// <summary>Artists with albums of their own, A–Z by sort name.</summary>
    private static IQueryable<MediaItem> AlbumArtists(SubsonicRequest r, Guid? library) =>
        r.Db.Items.AsNoTracking()
            .Where(i => i.Kind == ItemKind.Artist && (library == null || i.LibraryId == library)
                        && r.Db.Items.Any(a => a.ParentId == i.Id && a.Kind == ItemKind.Album))
            .OrderBy(i => i.SortTitle).ThenBy(i => i.Id);

    /// <summary>A name's index letter: its first letter without accents, "#" for anything else.</summary>
    public static string IndexOf(string sortTitle)
    {
        var first = sortTitle.Normalize(NormalizationForm.FormD).FirstOrDefault(c => !char.IsWhiteSpace(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark);
        return char.IsAsciiLetter(first) ? char.ToUpperInvariant(first).ToString() : "#";
    }

    private static async Task<List<SubsonicNode>> IndexAsync(SubsonicRequest r)
    {
        var query = AlbumArtists(r, await r.FolderAsync());
        var sortNames = await query.Select(a => new { a.Id, a.SortTitle }).ToDictionaryAsync(a => a.Id, a => a.SortTitle, r.Ct);
        var artists = await SubsonicMapping.ArtistsAsync(r, query);
        return artists.GroupBy(a => IndexOf(sortNames[a.Id]))
            .OrderBy(g => g.Key == "#" ? 1 : 0).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new SubsonicNode("index").Attr("name", g.Key).List("artist", g)).ToList();
    }

    public static async Task<IResult> ArtistsAsync(SubsonicRequest r) =>
        SubsonicResult.Ok(new SubsonicNode("artists").Attr("ignoredArticles", IgnoredArticles).List("index", await IndexAsync(r)));

    public static async Task<IResult> IndexesAsync(SubsonicRequest r)
    {
        var latest = await r.Db.Items.Where(i => i.Kind == ItemKind.Track).MaxAsync(i => (DateTime?)i.DateAdded, r.Ct) ?? DateTime.UnixEpoch;
        return SubsonicResult.Ok(new SubsonicNode("indexes").Attr("lastModified", new DateTimeOffset(latest, TimeSpan.Zero).ToUnixTimeMilliseconds())
            .Attr("ignoredArticles", IgnoredArticles).List("index", await IndexAsync(r)));
    }

    /// <summary>An artist's own albums, oldest first; one only on others' albums gets those.</summary>
    private static async Task<List<SubsonicNode>> ArtistAlbumsAsync(SubsonicRequest r, Guid artistId, string element)
    {
        var own = r.Db.Items.AsNoTracking().Where(i => i.Kind == ItemKind.Album && i.ParentId == artistId)
            .OrderBy(i => i.Year).ThenBy(i => i.SortTitle);
        var albums = await SubsonicMapping.AlbumsAsync(r, own, element);
        if (albums.Count > 0) return albums;
        return await SubsonicMapping.AlbumsAsync(r, r.Db.Items.AsNoTracking()
            .Where(i => i.Kind == ItemKind.Album && r.Db.Items.Any(t => t.ParentId == i.Id && r.Db.TrackArtists.Any(l => l.TrackId == t.Id && l.ArtistId == artistId)))
            .OrderBy(i => i.Year).ThenBy(i => i.SortTitle), element);
    }

    public static async Task<IResult> ArtistAsync(SubsonicRequest r)
    {
        var id = r.RequiredId();
        var artist = (await SubsonicMapping.ArtistsAsync(r, r.Db.Items.AsNoTracking().Where(i => i.Id == id && i.Kind == ItemKind.Artist)))
            .SingleOrDefault() ?? throw new SubsonicException(70, "No such artist.");
        return SubsonicResult.Ok(artist.List("album", await ArtistAlbumsAsync(r, id, "album")));
    }

    public static async Task<IResult> AlbumAsync(SubsonicRequest r)
    {
        var id = r.RequiredId();
        var album = (await SubsonicMapping.AlbumsAsync(r, r.Db.Items.AsNoTracking().Where(i => i.Id == id && i.Kind == ItemKind.Album)))
            .SingleOrDefault() ?? throw new SubsonicException(70, "No such album.");
        return SubsonicResult.Ok(album.List("song", await SubsonicMapping.SongsAsync(r, Endpoints.MusicQueries.AlbumTracks(r.Db, id), "song")));
    }

    public static async Task<IResult> SongAsync(SubsonicRequest r)
    {
        var id = r.RequiredId();
        return SubsonicResult.Ok((await SubsonicMapping.SongsAsync(r, r.Db.Items.AsNoTracking().Where(i => i.Id == id && i.Kind == ItemKind.Track), "song"))
            .SingleOrDefault() ?? throw new SubsonicException(70, "No such song."));
    }

    /// <summary>An artist as a folder of albums, or an album as a folder of songs.</summary>
    public static async Task<IResult> DirectoryAsync(SubsonicRequest r)
    {
        var id = r.RequiredId();
        var item = await r.Db.Items.AsNoTracking().Where(i => i.Id == id).Select(i => new { i.Kind, i.Title, i.ParentId }).FirstOrDefaultAsync(r.Ct);
        var directory = new SubsonicNode("directory").Attr("id", id).Attr("name", item?.Title);
        return item?.Kind switch
        {
            ItemKind.Artist => SubsonicResult.Ok(directory.List("child", await ArtistAlbumsAsync(r, id, "child"))),
            ItemKind.Album => SubsonicResult.Ok(directory.Attr("parent", item.ParentId)
                .List("child", await SubsonicMapping.SongsAsync(r, Endpoints.MusicQueries.AlbumTracks(r.Db, id), "child"))),
            _ => throw new SubsonicException(70, "No such folder."),
        };
    }

    /// <summary>Every genre the songs name, with how many songs and albums have it.</summary>
    public static async Task<IResult> GenresAsync(SubsonicRequest r)
    {
        var tracks = await r.Db.Items.AsNoTracking().Where(i => i.Kind == ItemKind.Track).Select(i => i.Genres).ToListAsync(r.Ct);
        var albums = await r.Db.Items.AsNoTracking().Where(i => i.Kind == ItemKind.Album).Select(i => i.Genres).ToListAsync(r.Ct);
        var counts = new Dictionary<string, (string Name, int Songs, int Albums)>(StringComparer.OrdinalIgnoreCase);
        foreach (var genre in tracks.SelectMany(g => g.Distinct(StringComparer.OrdinalIgnoreCase)))
            counts[genre] = counts.TryGetValue(genre, out var c) ? c with { Songs = c.Songs + 1 } : (genre, 1, 0);
        foreach (var genre in albums.SelectMany(g => g.Distinct(StringComparer.OrdinalIgnoreCase)))
            if (counts.TryGetValue(genre, out var c)) counts[genre] = c with { Albums = c.Albums + 1 };
        return SubsonicResult.Ok(new SubsonicNode("genres").List("genre", counts.Values.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new SubsonicNode("genre").Attr("songCount", g.Songs).Attr("albumCount", g.Albums).Value(g.Name))));
    }

    /// <summary>
    /// The artist's bio (Wikipedia's first paragraph, looked up on a first ask like the artist page does, with the link
    /// its licence asks for) and MusicBrainz id.
    /// </summary>
    public static async Task<IResult> ArtistInfoAsync(SubsonicRequest r, string element)
    {
        var id = r.RequiredId();
        if (!await r.Db.Items.AnyAsync(i => i.Id == id && i.Kind == ItemKind.Artist, r.Ct)) throw new SubsonicException(70, "No such artist.");
        await r.Service<MusicInfoService>().EnsureAsync(id, r.Ct);
        var info = await r.Db.Items.AsNoTracking().Where(i => i.Id == id).Select(i => new { i.Overview, i.InfoUrl, i.MusicBrainzId }).FirstAsync(r.Ct);
        var bio = info.Overview is { } text
            ? info.InfoUrl is { } url ? $"{text} <a target=\"_blank\" href=\"{url}\" rel=\"nofollow\">Read more on Wikipedia</a>" : text
            : null;
        return SubsonicResult.Ok(new SubsonicNode(element).Text("biography", bio).Text("musicBrainzId", info.MusicBrainzId).List("similarArtist", []));
    }

    public static async Task<IResult> AlbumInfoAsync(SubsonicRequest r, string element)
    {
        var id = r.RequiredId();
        var album = await r.Db.Items.AsNoTracking().Where(i => i.Id == id && i.Kind == ItemKind.Album).Select(i => new { i.MusicBrainzId })
            .FirstOrDefaultAsync(r.Ct) ?? throw new SubsonicException(70, "No such album.");
        return SubsonicResult.Ok(new SubsonicNode(element).Text("musicBrainzId", album.MusicBrainzId));
    }
}
