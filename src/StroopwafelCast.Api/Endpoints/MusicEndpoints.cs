using System.Security.Claims;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Api.Subsonic;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Music;
using StroopwafelCast.Core.Music.Online;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using StroopwafelCast.Api.Infrastructure;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>
/// A music library's albums, artists and songs (whole lists, filtered and sorted in the browser like the other library
/// pages), an album's and an artist's page.
/// </summary>
public static class MusicEndpoints
{
    private const int PopularCount = 5;

    public static void MapMusicEndpoints(this IEndpointRouteBuilder api)
    {
        var music = api.MapGroup("/music").WithTags("Music").RequireAuthorization();
        music.MapGet("/{libraryId:guid}/albums", AlbumsAsync);
        music.MapGet("/{libraryId:guid}/artists", ArtistsAsync);
        music.MapGet("/{libraryId:guid}/tracks", TracksAsync);
        music.MapGet("/albums/{id:guid}", AlbumAsync);
        music.MapGet("/artists/{id:guid}", ArtistAsync).RequireItemAccess();
        music.MapPost("/tracks/lookup", LookupAsync);
        music.MapGet("/tracks/{id:guid}/lyrics", LyricsAsync).RequireItemAccess();
        music.MapPut("/tracks/{id:guid}/lyrics", ChooseLyricsAsync).RequireAuthorization(Policies.Admin);
        music.MapGet("/lyrics/search", SearchLyricsAsync).RequireAuthorization(Policies.Admin);
        music.MapPost("/plays", PlayedAsync);
        // An <audio> element fetches it (with range requests): not part of the typed client.
        music.MapGet("/tracks/{id:guid}/stream", StreamAsync).ExcludeFromDescription();

        // Administration → Music.
        var admin = api.MapGroup("/admin/music").WithTags("Music").RequireAuthorization(Policies.Admin);
        admin.MapGet("/", async (MusicSettingsStore store, AudioConversions conversions, CancellationToken ct) =>
            await ToDtoAsync(await store.GetAsync(ct), conversions));
        admin.MapPut("/", SaveSettingsAsync);
        admin.MapGet("/apps", MusicAppsAsync);
        admin.MapDelete("/apps/{userId:guid}", async Task<Results<NoContent, NotFound>> (Guid userId, StroopwafelCastDbContext db, MusicAppUse use, CancellationToken ct) =>
            await AuthEndpoints.RemoveAppPasswordOfAsync(userId, db, use, ct) ? TypedResults.NoContent() : TypedResults.NotFound());
    }

    private static async Task<MusicSettingsDto> ToDtoAsync(MusicSettings s, AudioConversions conversions) =>
        new(s.MusicApps, s.ConversionGigabytes, await Task.Run(conversions.Size), s.ListenBrainz);

    /// <summary>What is left out stays as it is. Less space for converted songs is made at once.</summary>
    private static async Task<Results<Ok<MusicSettingsDto>, ValidationProblem>> SaveSettingsAsync(
        SaveMusicSettingsRequest request, MusicSettingsStore store, AudioConversions conversions, ListenBrainzService listenBrainz, CancellationToken ct)
    {
        if (request.ConversionGigabytes is < 1 or > MusicSettings.MaxConversionGigabytes)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["conversionGigabytes"] = [$"Enter 1 to {MusicSettings.MaxConversionGigabytes} GB."],
            });
        var before = await store.GetAsync(ct);
        var settings = new MusicSettings(request.MusicApps ?? before.MusicApps, request.ConversionGigabytes ?? before.ConversionGigabytes,
            request.ListenBrainz ?? before.ListenBrainz);
        await store.SaveAsync(settings, ct);
        if (settings.ListenBrainz && !before.ListenBrainz) listenBrainz.Request(); // what waited while it was off
        if (settings.ConversionBytes < before.ConversionBytes) await Task.Run(() => conversions.Trim(settings.ConversionBytes), CancellationToken.None);
        return TypedResults.Ok(await ToDtoAsync(settings, conversions));
    }

    /// <summary>The people with an app password (never the password), and the app they last used with it.</summary>
    private static async Task<List<MusicAppUser>> MusicAppsAsync(StroopwafelCastDbContext db, MusicAppUse use, CancellationToken ct)
    {
        var users = await db.Users.AsNoTracking().Where(u => u.ProtectedAppPassword != null).OrderBy(u => u.NormalizedUsername)
            .Select(u => new { u.Id, u.Username, u.DisplayName, u.ImageHash, u.MusicApp, u.MusicAppUsedAt }).ToListAsync(ct);
        return users.Select(u =>
        {
            var (app, at) = use.Last(u.Id, u.MusicApp, u.MusicAppUsedAt);
            return new MusicAppUser(u.Id, u.Username, u.DisplayName, u.ImageHash, app, at);
        }).ToList();
    }

    private static Task<bool> IsMusicAsync(StroopwafelCastDbContext db, Guid libraryId, CancellationToken ct) =>
        db.Libraries.AnyAsync(l => l.Id == libraryId && l.Type == LibraryType.Music, ct);

    private static async Task<Results<Ok<List<AlbumSummary>>, NotFound>> AlbumsAsync(Guid libraryId, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        if (!await IsMusicAsync(db, libraryId, ct)) return TypedResults.NotFound();
        var query = db.Items.AsNoTracking().Where(i => i.LibraryId == libraryId && i.Kind == ItemKind.Album).OrderBy(i => i.SortTitle);
        return TypedResults.Ok(await MusicQueries.AlbumsAsync(db, query, principal.GetUserId(), ct));
    }

    private static async Task<Results<Ok<List<ArtistSummary>>, NotFound>> ArtistsAsync(Guid libraryId, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        if (!await IsMusicAsync(db, libraryId, ct)) return TypedResults.NotFound();
        var query = db.Items.AsNoTracking().Where(i => i.LibraryId == libraryId && i.Kind == ItemKind.Artist).OrderBy(i => i.SortTitle);
        return TypedResults.Ok(await MusicQueries.ArtistsAsync(db, query, principal.GetUserId(), ct));
    }

    private static async Task<Results<Ok<List<TrackSummary>>, NotFound>> TracksAsync(Guid libraryId, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        if (!await IsMusicAsync(db, libraryId, ct)) return TypedResults.NotFound();
        var query = db.Items.AsNoTracking().Where(i => i.LibraryId == libraryId && i.Kind == ItemKind.Track).OrderBy(i => i.SortTitle);
        return TypedResults.Ok(await MusicQueries.TracksAsync(db, query, principal.GetUserId(), ct));
    }

    private static async Task<Results<Ok<AlbumDetail>, NotFound>> AlbumAsync(Guid id, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var userId = principal.GetUserId();
        var album = (await MusicQueries.AlbumsAsync(db, db.Items.AsNoTracking().Where(i => i.Id == id && i.Kind == ItemKind.Album), userId, ct)).SingleOrDefault();
        if (album is null) return TypedResults.NotFound();
        var tracks = await MusicQueries.TracksAsync(db, MusicQueries.AlbumTracks(db, id), userId, ct);
        // More by its artist (not by "Various Artists" or "Unknown Artist": those aren't someone).
        var more = album.Artist.Name is MusicNaming.VariousArtists or MusicNaming.UnknownArtist
            ? []
            : await MusicQueries.AlbumsAsync(db, db.Items.AsNoTracking()
                .Where(i => i.Kind == ItemKind.Album && i.ParentId == album.Artist.Id && i.Id != id)
                .OrderByDescending(i => i.Year).ThenBy(i => i.SortTitle), userId, ct);
        return TypedResults.Ok(new AlbumDetail(album, tracks, more));
    }

    private static async Task<Results<Ok<ArtistDetail>, NotFound>> ArtistAsync(Guid id, ClaimsPrincipal principal, StroopwafelCastDbContext db,
        StroopwafelCast.Core.Music.Online.MusicInfoService musicInfo, CancellationToken ct)
    {
        // A first visit looks them up (waiting a few seconds) when their library fetches from the internet.
        await musicInfo.EnsureAsync(id, ct);
        var userId = principal.GetUserId();
        var artist = (await MusicQueries.ArtistsAsync(db, db.Items.AsNoTracking().Where(i => i.Id == id && i.Kind == ItemKind.Artist), userId, ct)).SingleOrDefault();
        if (artist is null) return TypedResults.NotFound();
        var albums = await MusicQueries.AlbumsAsync(db, db.Items.AsNoTracking()
            .Where(i => i.Kind == ItemKind.Album && i.ParentId == id)
            .OrderByDescending(i => i.Year).ThenByDescending(i => i.DateAdded).ThenBy(i => i.SortTitle), userId, ct);
        var appearsOn = await MusicQueries.AlbumsAsync(db, db.Items.AsNoTracking()
            .Where(i => i.Kind == ItemKind.Album && i.ParentId != id
                        && db.Items.Any(t => t.ParentId == i.Id && db.TrackArtists.Any(l => l.TrackId == t.Id && l.ArtistId == id)))
            .OrderByDescending(i => i.Year).ThenBy(i => i.SortTitle), userId, ct);
        var popular = await MusicQueries.TracksAsync(db, db.Items.AsNoTracking()
            .Where(t => t.Kind == ItemKind.Track && db.TrackArtists.Any(l => l.TrackId == t.Id && l.ArtistId == id))
            .Select(t => new { Track = t, User = db.UserItemData.FirstOrDefault(u => u.UserId == userId && u.ItemId == t.Id) })
            .Where(x => x.User != null && x.User.PlayCount > 0)
            .OrderByDescending(x => x.User!.PlayCount).ThenByDescending(x => x.User!.LastPlayedAt)
            .Take(PopularCount)
            .Select(x => x.Track), userId, ct);
        // Every song naming them, album by album (theirs first, as listed above), in track order.
        var named = await MusicQueries.TracksAsync(db, db.Items.AsNoTracking()
            .Where(t => t.Kind == ItemKind.Track && db.TrackArtists.Any(l => l.TrackId == t.Id && l.ArtistId == id)), userId, ct);
        var albumOrder = albums.Concat(appearsOn).Select((a, i) => (a.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var tracks = named.OrderBy(t => albumOrder.GetValueOrDefault(t.AlbumId, int.MaxValue)).ThenBy(t => t.DiscNumber ?? 1)
            .ThenBy(t => t.TrackNumber ?? int.MaxValue).ThenBy(t => t.Title, StringComparer.OrdinalIgnoreCase).ToList();
        var info = await db.Items.AsNoTracking().Where(i => i.Id == id)
            .Select(i => new { i.Overview, i.InfoUrl, i.Country, i.Year, i.EndYear, i.Genres, i.MusicBrainzId }).FirstAsync(ct);
        var known = info.Overview is not null || info.MusicBrainzId is not null;
        return TypedResults.Ok(new ArtistDetail(artist, albums, appearsOn, popular, tracks,
            known ? new ArtistInfo(info.Overview, info.InfoUrl, info.Country, info.Year, info.EndYear, info.Genres, info.MusicBrainzId) : null));
    }

    /// <summary>
    /// A song played (half of it, 4 minutes, or to the end: the player decides): its play count goes up and it's the
    /// latest played. Music has no resume points or played state.
    /// </summary>
    private static async Task<Results<NoContent, NotFound, UnauthorizedHttpResult>> PlayedAsync(
        TrackPlayedRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, ListenBrainzService listenBrainz, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        try
        {
            var rows = await UserDataWrites.CountPlayAsync(db, principal.GetUserId(), request.TrackId, now, now, ct);
            if (rows == 0) return TypedResults.NotFound();
            await listenBrainz.PlayedAsync(principal.GetUserId(), request.TrackId, now, isStart: false, ct);
            return TypedResults.NoContent();
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 19) // the user no longer exists
        {
            return TypedResults.Unauthorized();
        }
    }

    /// <summary>
    /// The song's file with range requests, or (<paramref name="convert"/>) the same song converted to AAC for a browser
    /// that can't play it (converted once and kept; see <see cref="AudioConversions"/>). Opening is bounded: a dead NAS
    /// mount can hang. nosniff: Safari is strict about what it's told it gets.
    /// </summary>
    private static async Task<IResult> StreamAsync(Guid id, bool? convert, HttpContext http, StroopwafelCastDbContext db, AudioConversions conversions, CancellationToken ct)
    {
        if (await TrackFileAsync(db, id, ct) is not { } file) return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "No such song.");
        var path = file.Path;
        http.Response.Headers.XContentTypeOptions = "nosniff";
        if (convert == true)
        {
            if (!conversions.IsAvailable)
                return TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Playing this song here needs ffmpeg on the server.");
            if (!File.Exists(path)) return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "The song's file isn't there.");
            var converted = await conversions.GetAsync(file.Id, file.Size, file.ModifiedAt, path, ct);
            return converted is null
                ? TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "This song can't be converted.")
                : new SharedFileResult(converted, "audio/mp4", enableRangeProcessing: true);
        }

        var (stream, problem) = await OpenAsync(path, ct);
        return stream is null ? TypedResults.Problem(statusCode: problem!.Value.Status, title: problem.Value.Title) : FileResult(stream, file);
    }

    /// <summary>A song's lyrics: waits a few seconds when LRCLIB is asked (then <c>pending</c>: ask again).</summary>
    private static async Task<Results<Ok<SongLyrics>, NotFound>> LyricsAsync(Guid id, LyricsService lyrics, CancellationToken ct) =>
        await lyrics.GetAsync(id, ct) is { } found ? TypedResults.Ok(found) : TypedResults.NotFound();

    /// <summary>An admin's choice of a song's lyrics (kept, and never looked up again), or back to finding them.</summary>
    private static async Task<Results<Ok<SongLyrics>, NotFound, ProblemHttpResult>> ChooseLyricsAsync(
        Guid id, ChooseLyricsRequest request, LyricsService lyrics, StroopwafelCastDbContext db, CancellationToken ct)
    {
        if (!await db.Items.AnyAsync(i => i.Id == id && i.Kind == ItemKind.Track, ct)) return TypedResults.NotFound();
        try
        {
            if (!await lyrics.ChooseAsync(id, request.None ? null : request.LrclibId, request.None, ct)) return TypedResults.NotFound();
        }
        catch (MusicInfoUnavailableException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "LRCLIB isn't answering.");
        }
        return await lyrics.GetAsync(id, ct) is { } found ? TypedResults.Ok(found) : TypedResults.NotFound();
    }

    /// <summary>LRCLIB's search (at most 20), for an admin picking a song's lyrics.</summary>
    private static async Task<Results<Ok<List<LyricsSearchResult>>, ProblemHttpResult>> SearchLyricsAsync(string q, LyricsService lyrics, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(q)) return TypedResults.Ok(new List<LyricsSearchResult>());
        try
        {
            var found = await lyrics.SearchAsync(q.Trim(), ct);
            return TypedResults.Ok(found.Select(r => new LyricsSearchResult(r.Id, r.Title, r.Artist, r.Album, r.DurationSeconds, r.Synced is not null,
                r.Instrumental, Preview(r))).ToList());
        }
        catch (MusicInfoUnavailableException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "LRCLIB isn't answering.");
        }
    }

    private static string? Preview(LrclibRecord r)
    {
        var plain = r.Plain ?? (r.Synced is { } synced ? LrcParser.ToPlain(LrcParser.Parse(synced)) : null);
        return plain is null ? null : string.Join('\n', plain.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(3));
    }

    /// <summary>A song's file: where it is, and what it is.</summary>
    internal sealed record TrackFile(Guid Id, string Path, long Size, DateTime ModifiedAt, long? Bitrate, string? Container, string? Codec);

    internal static async Task<TrackFile?> TrackFileAsync(StroopwafelCastDbContext db, Guid trackId, CancellationToken ct)
    {
        var file = await db.MediaFiles.AsNoTracking().Where(f => f.ItemId == trackId && f.Item.Kind == ItemKind.Track)
            .Select(f => new
            {
                f.Id, f.RelativePath, f.Size, f.ModifiedAt, f.Bitrate, f.Container, f.DefaultAudioCodec,
                Root = db.LibraryFolders.Where(l => l.Id == f.LibraryFolderId).Select(l => l.Path).FirstOrDefault(),
            })
            .FirstOrDefaultAsync(ct);
        return file?.Root is null
            ? null
            : new TrackFile(file.Id, Path.Combine(file.Root, file.RelativePath), file.Size, file.ModifiedAt, file.Bitrate, file.Container, file.DefaultAudioCodec);
    }

    /// <summary>
    /// Opens a song's file to send it, bounded (a dead NAS mount can hang): the stream, or why not (503 for a folder
    /// that doesn't answer, 404 for one that can't be opened).
    /// </summary>
    internal static async Task<(FileStream? Stream, (int Status, string Title)? Problem)> OpenAsync(string path, CancellationToken ct)
    {
        try
        {
            var stream = await Task.Run(() => new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.ReadWrite | FileShare.Delete,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
            }), ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
            return (stream, null);
        }
        catch (TimeoutException)
        {
            return (null, (StatusCodes.Status503ServiceUnavailable, "The music folder isn't responding."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, (StatusCodes.Status404NotFound, $"The song's file can't be opened: {ex.Message}"));
        }
    }

    /// <summary>The opened file with range requests, its time and an ETag of its state.</summary>
    internal static IResult FileResult(FileStream stream, TrackFile file)
    {
        var modified = new DateTimeOffset(file.ModifiedAt, TimeSpan.Zero);
        var etag = new EntityTagHeaderValue($"\"{file.Size:x}-{file.ModifiedAt.Ticks:x}\"");
        return TypedResults.File(stream, TagReader.MimeOf(file.Path), lastModified: modified, entityTag: etag, enableRangeProcessing: true);
    }

    /// <summary>Songs by id, in the order asked, without the ones that are gone (a queue restored after a reload).</summary>
    private static async Task<Ok<List<TrackSummary>>> LookupAsync(TrackLookupRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var ids = (request.Ids ?? []).Distinct().Take(5000).ToList();
        var found = await MusicQueries.TracksAsync(db, db.Items.AsNoTracking().Where(i => i.Kind == ItemKind.Track && ids.Contains(i.Id)), principal.GetUserId(), ct);
        var byId = found.ToDictionary(t => t.Id);
        return TypedResults.Ok(ids.Where(byId.ContainsKey).Select(i => byId[i]).ToList());
    }
}
