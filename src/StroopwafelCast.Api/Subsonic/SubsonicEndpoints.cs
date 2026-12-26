using StroopwafelCast.Core.Activity;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Music;
using StroopwafelCast.Core.Scanning;
using Microsoft.EntityFrameworkCore;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Api.Infrastructure;

namespace StroopwafelCast.Api.Subsonic;

/// <summary>A Subsonic error: its code (10 missing parameter, 50 not allowed, 70 not found, 0 anything else) and message.</summary>
public sealed class SubsonicException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>One Subsonic call: its parameters, who it's from, the database, and the request's services.</summary>
public sealed class SubsonicRequest(HttpContext http, SubsonicParams p, SubsonicUser user, StroopwafelCastDbContext db, CancellationToken ct)
{
    public HttpContext Http { get; } = http;
    public SubsonicParams P { get; } = p;
    public SubsonicUser User { get; } = user;
    public Guid UserId => User.Id;
    public StroopwafelCastDbContext Db { get; } = db;
    public CancellationToken Ct { get; } = ct;

    public T Service<T>() where T : notnull => Http.RequestServices.GetRequiredService<T>();

    /// <summary>The app's name (<c>c</c>), as Activity shows it.</summary>
    public string Client => P.Get("c") is { Length: > 0 } c && new string(c.Where(ch => !char.IsControl(ch)).Take(64).ToArray()) is { Length: > 0 } clean
        ? clean
        : "Music app";

    public string Required(string name) => P.Get(name) is { Length: > 0 } value ? value : throw new SubsonicException(10, $"Required parameter is missing: {name}");

    public Guid RequiredId(string name = "id") =>
        Guid.TryParse(Required(name), out var id) ? id : throw new SubsonicException(70, "Not found.");

    /// <summary>A size or count parameter, defaulted and capped.</summary>
    public int Count(string name, int fallback, int max = 500) => Math.Clamp(P.Int(name) ?? fallback, 0, max);

    public int Offset(string name) => Math.Max(0, P.Int(name) ?? 0);

    /// <summary>The music library <c>musicFolderId</c> names (null: all), or 70 for one that isn't.</summary>
    public async Task<Guid?> FolderAsync()
    {
        if (P.Int("musicFolderId") is not { } folder) return null;
        var libraries = await Db.Libraries.AsNoTracking().Where(l => l.Type == LibraryType.Music).Select(l => l.Id).ToListAsync(Ct);
        return libraries.Where(l => SubsonicMapping.FolderId(l) == folder).Select(l => (Guid?)l).FirstOrDefault()
               ?? throw new SubsonicException(70, "No such music folder.");
    }

    public void RequireAdmin()
    {
        if (!User.IsAdmin) throw new SubsonicException(50, "Only an administrator can do that.");
    }
}

/// <summary>
/// The Subsonic API (OpenSubsonic-compatible) at <c>/rest/{method}</c> (with or without <c>.view</c>), for phone
/// music apps (Amperfy, play:Sub, Substreamer, Symfonium): the music library, playlists, favourites, plays and the
/// play queue, streamed or converted to a lower bitrate. Every call signs in itself with the person's app password
/// (<see cref="SubsonicAuth"/>); answers are XML, or JSON with <c>f=json</c>, and errors are a 200 with an error
/// element, as the protocol has it.
/// </summary>
public static class SubsonicEndpoints
{
    private static readonly Dictionary<string, Func<SubsonicRequest, Task<IResult>>> Methods = new(StringComparer.OrdinalIgnoreCase)
    {
        // System
        ["ping"] = _ => Ok(),
        ["getLicense"] = _ => Ok(new SubsonicNode("license").Attr("valid", true)),
        ["getOpenSubsonicExtensions"] = _ => Task.FromResult<IResult>(SubsonicResult.OkList("openSubsonicExtensions",
            new[] { "formPost", "apiKeyAuthentication", "songLyrics" }.Select(e => new SubsonicNode("openSubsonicExtensions").Attr("name", e).Values("versions", [1])))),
        ["getScanStatus"] = ScanStatusAsync,
        ["startScan"] = StartScanAsync,
        // Browsing, lists and search
        ["getMusicFolders"] = SubsonicBrowse.MusicFoldersAsync,
        ["getIndexes"] = SubsonicBrowse.IndexesAsync,
        ["getArtists"] = SubsonicBrowse.ArtistsAsync,
        ["getMusicDirectory"] = SubsonicBrowse.DirectoryAsync,
        ["getArtist"] = SubsonicBrowse.ArtistAsync,
        ["getAlbum"] = SubsonicBrowse.AlbumAsync,
        ["getSong"] = SubsonicBrowse.SongAsync,
        ["getGenres"] = SubsonicBrowse.GenresAsync,
        ["getArtistInfo"] = r => SubsonicBrowse.ArtistInfoAsync(r, "artistInfo"),
        ["getArtistInfo2"] = r => SubsonicBrowse.ArtistInfoAsync(r, "artistInfo2"),
        ["getAlbumInfo"] = r => SubsonicBrowse.AlbumInfoAsync(r, "albumInfo"),
        ["getAlbumInfo2"] = r => SubsonicBrowse.AlbumInfoAsync(r, "albumInfo"),
        ["getAlbumList"] = r => SubsonicLists.AlbumListAsync(r, "albumList"),
        ["getAlbumList2"] = r => SubsonicLists.AlbumListAsync(r, "albumList2"),
        ["getRandomSongs"] = SubsonicLists.RandomSongsAsync,
        ["getSongsByGenre"] = SubsonicLists.SongsByGenreAsync,
        ["getStarred"] = r => SubsonicLists.StarredAsync(r, "starred"),
        ["getStarred2"] = r => SubsonicLists.StarredAsync(r, "starred2"),
        ["getNowPlaying"] = SubsonicLists.NowPlayingAsync,
        ["getTopSongs"] = SubsonicLists.TopSongsAsync,
        ["getSimilarSongs"] = r => SubsonicLists.SimilarSongsAsync(r, "similarSongs"),
        ["getSimilarSongs2"] = r => SubsonicLists.SimilarSongsAsync(r, "similarSongs2"),
        ["search2"] = r => SubsonicLists.SearchAsync(r, "searchResult2"),
        ["search3"] = r => SubsonicLists.SearchAsync(r, "searchResult3"),
        // Playlists
        ["getPlaylists"] = SubsonicPlaylists.ListAsync,
        ["getPlaylist"] = SubsonicPlaylists.GetAsync,
        ["createPlaylist"] = SubsonicPlaylists.CreateAsync,
        ["updatePlaylist"] = SubsonicPlaylists.UpdateAsync,
        ["deletePlaylist"] = SubsonicPlaylists.DeleteAsync,
        // Media
        ["stream"] = SubsonicMedia.StreamAsync,
        ["download"] = SubsonicMedia.DownloadAsync,
        ["getCoverArt"] = SubsonicMedia.CoverArtAsync,
        ["getAvatar"] = SubsonicMedia.AvatarAsync,
        ["getLyrics"] = SubsonicLyrics.ByArtistAndTitleAsync,
        ["getLyricsBySongId"] = SubsonicLyrics.BySongIdAsync,
        // Annotation
        ["star"] = r => SubsonicAnnotation.StarAsync(r, true),
        ["unstar"] = r => SubsonicAnnotation.StarAsync(r, false),
        ["setRating"] = _ => Ok(), // no ratings here: answered so apps don't show an error
        ["scrobble"] = SubsonicAnnotation.ScrobbleAsync,
        // Radio: the stations as they are here (added in StroopwafelCast, from playlists and tuners).
        ["getInternetRadioStations"] = SubsonicRadio.StationsAsync,
        ["createInternetRadioStation"] = NotHere,
        ["updateInternetRadioStation"] = NotHere,
        ["deleteInternetRadioStation"] = NotHere,
        // Users and the play queue
        ["getUser"] = UserAsync,
        ["getUsers"] = UsersAsync,
        ["getPlayQueue"] = PlayQueueAsync,
        ["savePlayQueue"] = SavePlayQueueAsync,
        // Not here (music only): empty, so apps show nothing rather than an error.
        ["getPodcasts"] = _ => Ok(new SubsonicNode("podcasts").List("channel", [])),
        ["getNewestPodcasts"] = _ => Ok(new SubsonicNode("newestPodcasts").List("episode", [])),
        ["getBookmarks"] = _ => Ok(new SubsonicNode("bookmarks").List("bookmark", [])),
        ["getShares"] = _ => Ok(new SubsonicNode("shares").List("share", [])),
        ["getChatMessages"] = _ => Ok(new SubsonicNode("chatMessages").List("chatMessage", [])),
        ["getVideos"] = _ => Ok(new SubsonicNode("videos").List("video", [])),
    };

    public static void MapSubsonicEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapMethods("/rest/{method}", ["GET", "POST", "HEAD"], DispatchAsync).AllowAnonymous().ExcludeFromDescription();
        app.MapSubsonicRadio();
    }

    /// <summary>A music app's wrong password or key: logged like a password sign-in and listed in Administration → Users → Security.</summary>
    private static void LogFailure(HttpContext http, SubsonicParams p, SignInGuard guard, HomeNetwork homeNetwork, ILoggerFactory loggers)
    {
        var name = p.Get("u") is { } username ? SignInLog.Name(username) : "(API key)";
        var address = HomeNetwork.AddressOf(http);
        var atHome = homeNetwork.IsHome(http);
        guard.Fail("", name, address, atHome, SignInVia.MusicApp, counted: false);
        SignInLog.Of(loggers).LogWarning("Music app sign-in failed for {Username} from {Address} ({Where})", name, address, SignInLog.Where(atHome));
    }

    private static Task<IResult> Ok(SubsonicNode? payload = null) => Task.FromResult<IResult>(SubsonicResult.Ok(payload));

    private static Task<IResult> NotHere(SubsonicRequest _) => throw new SubsonicException(50, "Radio stations are added in StroopwafelCast.");

    private static async Task<IResult> DispatchAsync(string method, HttpContext http, StroopwafelCastDbContext db, ISecretProtector secrets,
        SubsonicThrottle throttle, MusicSettingsStore music, SignInGuard guard, HomeNetwork homeNetwork, ILoggerFactory loggers, UserSessions sessions,
        MusicAppUse use, CancellationToken ct)
    {
        IEnumerable<KeyValuePair<string, Microsoft.Extensions.Primitives.StringValues>> values = http.Request.Query;
        if (http.Request.HasFormContentType) values = values.Concat(await http.Request.ReadFormAsync(ct));
        var p = new SubsonicParams(values);
        var name = method.EndsWith(".view", StringComparison.OrdinalIgnoreCase) ? method[..^5] : method;

        IResult result;
        // Turned off (Administration → Music): refused before signing in, so nothing is checked or counted.
        if (!(await music.GetAsync(ct)).MusicApps) result = SubsonicResult.Error(50, MusicSettingsStore.TurnedOff);
        else
        {
            var (user, failure) = await SubsonicAuth.SignInAsync(p, http.Connection.RemoteIpAddress?.ToString() ?? "", db, secrets, throttle, ct);
            if (user is null)
            {
                result = SubsonicResult.Error(failure!.Code, failure.Message);
                if (failure.Checked) LogFailure(http, p, guard, homeNetwork, loggers);
            }
            else if (!Methods.TryGetValue(name, out var handler)) result = SubsonicResult.Error(0, $"Not supported here: {name}");
            else
            {
                db.Access = await sessions.AccessAsync(user.Id, ct); // no cookie here: this is where the person is known
                var request = new SubsonicRequest(http, p, user, db, ct);
                await use.NoteAsync(user.Id, request.Client);
                try
                {
                    result = await handler(request);
                }
                catch (SubsonicException ex)
                {
                    result = SubsonicResult.Error(ex.Code, ex.Message);
                }
            }
        }
        if (result is SubsonicResult s)
        {
            s.Format = p.Get("f");
            s.Callback = p.Get("callback");
        }
        return result;
    }

    // ---- System --------------------------------------------------------------------------------

    private static async Task<SubsonicNode> ScanStatusNodeAsync(SubsonicRequest r)
    {
        var music = await r.Db.Libraries.AsNoTracking().Where(l => l.Type == LibraryType.Music).Select(l => l.Id).ToListAsync(r.Ct);
        var scanning = r.Service<ScanProgress>().Snapshot().Any(s => music.Contains(s.LibraryId));
        var count = await r.Db.Items.CountAsync(i => i.Kind == ItemKind.Track, r.Ct);
        return new SubsonicNode("scanStatus").Attr("scanning", scanning).Attr("count", count);
    }

    private static async Task<IResult> ScanStatusAsync(SubsonicRequest r) => SubsonicResult.Ok(await ScanStatusNodeAsync(r));

    private static async Task<IResult> StartScanAsync(SubsonicRequest r)
    {
        r.RequireAdmin();
        var queue = r.Service<ScanQueue>();
        foreach (var id in await r.Db.Libraries.AsNoTracking().Where(l => l.Type == LibraryType.Music).Select(l => l.Id).ToListAsync(r.Ct))
            queue.Enqueue(id);
        return SubsonicResult.Ok(await ScanStatusNodeAsync(r));
    }

    // ---- Users ---------------------------------------------------------------------------------

    private static SubsonicNode UserNode(User u, IEnumerable<int> folders) =>
        new SubsonicNode("user").Attr("username", u.Username).Attr("email", "").Attr("scrobblingEnabled", true)
            .Attr("adminRole", u.IsAdmin).Attr("settingsRole", false).Attr("downloadRole", true).Attr("uploadRole", false)
            .Attr("playlistRole", true).Attr("coverArtRole", false).Attr("commentRole", false).Attr("podcastRole", false)
            .Attr("streamRole", true).Attr("jukeboxRole", false).Attr("shareRole", false).Attr("videoConversionRole", false)
            .Values("folder", folders.Cast<object>());

    private static async Task<List<int>> FoldersAsync(SubsonicRequest r) =>
        (await r.Db.Libraries.AsNoTracking().Where(l => l.Type == LibraryType.Music).Select(l => l.Id).ToListAsync(r.Ct))
        .Select(SubsonicMapping.FolderId).ToList();

    private static async Task<IResult> UserAsync(SubsonicRequest r)
    {
        var name = User.Normalize(r.P.Get("username") ?? r.User.Username);
        var user = await r.Db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.NormalizedUsername == name, r.Ct)
                   ?? throw new SubsonicException(70, "No such user.");
        if (user.Id != r.UserId) r.RequireAdmin();
        return SubsonicResult.Ok(UserNode(user, await FoldersAsync(r)));
    }

    private static async Task<IResult> UsersAsync(SubsonicRequest r)
    {
        r.RequireAdmin();
        var folders = await FoldersAsync(r);
        var users = await r.Db.Users.AsNoTracking().OrderBy(u => u.Username).ToListAsync(r.Ct);
        return SubsonicResult.Ok(new SubsonicNode("users").List("user", users.Select(u => UserNode(u, folders))));
    }

    // ---- Play queue ----------------------------------------------------------------------------

    private static async Task<IResult> PlayQueueAsync(SubsonicRequest r)
    {
        var queue = await r.Db.PlayQueues.AsNoTracking().FirstOrDefaultAsync(q => q.UserId == r.UserId, r.Ct);
        if (queue is null) return SubsonicResult.Ok();
        var songs = await SubsonicMapping.SongsByIdAsync(r, queue.TrackIds, "entry");
        return SubsonicResult.Ok(new SubsonicNode("playQueue").Attr("current", queue.CurrentId).Attr("position", queue.PositionMs)
            .Attr("username", r.User.Username).Attr("changed", queue.ChangedAt).Attr("changedBy", queue.Client ?? "")
            .List("entry", songs));
    }

    /// <summary>The play queue as an app has it now; none clears it.</summary>
    private static async Task<IResult> SavePlayQueueAsync(SubsonicRequest r)
    {
        var ids = r.P.Ids("id").Take(5000).ToList();
        var queue = await r.Db.PlayQueues.FirstOrDefaultAsync(q => q.UserId == r.UserId, r.Ct);
        if (ids.Count == 0)
        {
            if (queue is not null) r.Db.PlayQueues.Remove(queue);
        }
        else
        {
            if (queue is null) r.Db.PlayQueues.Add(queue = new PlayQueue { UserId = r.UserId });
            queue.TrackIds = ids;
            queue.CurrentId = r.P.Id("current") is { } current && ids.Contains(current) ? current : ids[0];
            queue.PositionMs = Math.Max(0, r.P.Long("position") ?? 0);
            queue.Client = r.P.Get("c") is { } c ? c[..Math.Min(c.Length, 128)] : null;
            queue.ChangedAt = DateTime.UtcNow;
        }
        try
        {
            await r.Db.SaveChangesAsync(r.Ct);
        }
        catch (DbUpdateException)
        {
            throw new SubsonicException(0, "The play queue couldn't be saved.");
        }
        return SubsonicResult.Ok();
    }
}
