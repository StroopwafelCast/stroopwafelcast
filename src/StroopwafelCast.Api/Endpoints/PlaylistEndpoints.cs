using System.Security.Claims;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>
/// Playlists: each person's own (only they see and edit them, unless they share them: then everyone plays them), and
/// the music folder's .m3u files (everyone's, read-only; made by the scan).
/// </summary>
public static class PlaylistEndpoints
{
    private const int MaxTracks = 10_000;

    public static void MapPlaylistEndpoints(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/playlists").WithTags("Playlists").RequireAuthorization();
        group.MapGet("/", ListAsync);
        group.MapPost("/", CreateAsync);
        group.MapGet("/{id:guid}", GetAsync);
        group.MapPut("/{id:guid}", UpdateAsync);
        group.MapDelete("/{id:guid}", DeleteAsync);
        group.MapPost("/{id:guid}/tracks", AddAsync);
        group.MapPut("/{id:guid}/entries", OrderAsync);
    }

    internal static IQueryable<Playlist> Visible(StroopwafelCastDbContext db, Guid userId) =>
        db.Playlists.AsNoTracking().Where(p => p.OwnerId == userId
            // Someone else's with only songs this person doesn't have (entries are filtered): not shown.
            || ((p.Shared || p.OwnerId == null) && (db.Access.IsEverything || db.PlaylistEntries.Any(e => e.PlaylistId == p.Id))));

    /// <summary>Mine (latest changed first), then others' shared ones, then the music folder's (A–Z).</summary>
    private static async Task<Ok<List<PlaylistSummary>>> ListAsync(ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var userId = principal.GetUserId();
        var playlists = await Visible(db, userId).ToListAsync(ct);
        var ordered = playlists
            .OrderBy(p => p.OwnerId == userId ? 0 : p.OwnerId != null ? 1 : 2)
            .ThenBy(p => p.OwnerId == userId ? -p.UpdatedAt.Ticks : 0)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return TypedResults.Ok(await SummariesAsync(db, ordered, userId, ct));
    }

    private static async Task<List<PlaylistSummary>> SummariesAsync(StroopwafelCastDbContext db, List<Playlist> playlists, Guid userId, CancellationToken ct)
    {
        var ids = playlists.Select(p => p.Id).ToList();
        var owners = playlists.Where(p => p.OwnerId != null).Select(p => p.OwnerId!.Value).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => owners.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        var entries = await db.PlaylistEntries.AsNoTracking().Where(e => ids.Contains(e.PlaylistId))
            .Join(db.Items, e => e.TrackId, t => t.Id, (e, t) => new { e.PlaylistId, e.Position, t.RuntimeTicks, AlbumId = t.ParentId })
            .ToListAsync(ct);
        var albumIds = entries.Select(e => e.AlbumId).OfType<Guid>().Distinct().ToList();
        var covers = await db.Items.AsNoTracking().Where(a => albumIds.Contains(a.Id) && a.PrimaryImageId != null)
            .Select(a => new { a.Id, a.PrimaryImageId, a.PrimaryImageHash }).ToDictionaryAsync(a => a.Id, ct);
        var byPlaylist = entries.GroupBy(e => e.PlaylistId).ToDictionary(g => g.Key, g => g.OrderBy(e => e.Position).ToList());
        return playlists.Select(p =>
        {
            var list = byPlaylist.GetValueOrDefault(p.Id) ?? [];
            var pictures = list.Select(e => e.AlbumId).OfType<Guid>().Distinct().Where(covers.ContainsKey).Take(4)
                .Select(a => new ImageRef(covers[a].PrimaryImageId!.Value, covers[a].PrimaryImageHash!)).ToList();
            var kind = p.OwnerId == userId ? PlaylistOwnership.Own : p.OwnerId is null ? PlaylistOwnership.Folder : PlaylistOwnership.Shared;
            return new PlaylistSummary(p.Id, p.Name, kind, p.OwnerId is { } o ? names.GetValueOrDefault(o) : null, p.Shared, kind == PlaylistOwnership.Own,
                list.Count, list.Sum(e => e.RuntimeTicks ?? 0), pictures, p.UpdatedAt);
        }).ToList();
    }

    private static async Task<Results<Ok<PlaylistDetail>, NotFound>> GetAsync(Guid id, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var userId = principal.GetUserId();
        var playlist = await Visible(db, userId).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (playlist is null) return TypedResults.NotFound();
        return TypedResults.Ok(await DetailAsync(db, playlist, userId, ct));
    }

    private static async Task<PlaylistDetail> DetailAsync(StroopwafelCastDbContext db, Playlist playlist, Guid userId, CancellationToken ct)
    {
        var entries = await db.PlaylistEntries.AsNoTracking().Where(e => e.PlaylistId == playlist.Id).OrderBy(e => e.Position)
            .Select(e => new { e.Id, e.TrackId }).ToListAsync(ct);
        var trackIds = entries.Select(e => e.TrackId).Distinct().ToList();
        var tracks = (await MusicQueries.TracksAsync(db, db.Items.AsNoTracking().Where(i => trackIds.Contains(i.Id)), userId, ct)).ToDictionary(t => t.Id);
        var summary = (await SummariesAsync(db, [playlist], userId, ct))[0];
        return new PlaylistDetail(summary, entries.Where(e => tracks.ContainsKey(e.TrackId)).Select(e => new PlaylistEntryResponse(e.Id, tracks[e.TrackId])).ToList());
    }

    private static async Task<Results<Created<PlaylistSummary>, ValidationProblem, UnauthorizedHttpResult>> CreateAsync(
        CreatePlaylistRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > 256) return Invalid("name", name.Length == 0 ? "Give it a name." : "At most 256 characters.");
        var userId = principal.GetUserId();
        if (!await db.Users.AnyAsync(u => u.Id == userId, ct)) return TypedResults.Unauthorized();
        var playlist = new Playlist { Name = name, OwnerId = userId };
        db.Playlists.Add(playlist);
        var ids = await ExistingTracksAsync(db, request.TrackIds ?? [], ct);
        db.PlaylistEntries.AddRange(ids.Distinct().Select((t, i) => new PlaylistEntry { PlaylistId = playlist.Id, TrackId = t, Position = i }));
        await db.SaveChangesAsync(ct);
        var summary = (await SummariesAsync(db, [playlist], userId, ct))[0];
        return TypedResults.Created($"/api/playlists/{playlist.Id}", summary);
    }

    /// <summary>Renames it and shares it or not: its owner only.</summary>
    private static async Task<Results<Ok<PlaylistSummary>, NotFound, ProblemHttpResult, ValidationProblem>> UpdateAsync(
        Guid id, UpdatePlaylistRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var userId = principal.GetUserId();
        var own = await OwnAsync(db, id, userId, ct);
        if (own.Forbidden is { } forbidden) return forbidden;
        if (own.Playlist is not { } playlist) return TypedResults.NotFound();
        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > 256) return Invalid("name", name.Length == 0 ? "Give it a name." : "At most 256 characters.");
        playlist.Name = name;
        playlist.Shared = request.Shared;
        playlist.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok((await SummariesAsync(db, [playlist], userId, ct))[0]);
    }

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> DeleteAsync(Guid id, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var own = await OwnAsync(db, id, principal.GetUserId(), ct);
        if (own.Forbidden is { } forbidden) return forbidden;
        if (own.Playlist is not { } playlist) return TypedResults.NotFound();
        db.Playlists.Remove(playlist);
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>Puts songs at the end, leaving out the ones in it already.</summary>
    private static async Task<Results<Ok<PlaylistAddResponse>, NotFound, ProblemHttpResult>> AddAsync(
        Guid id, PlaylistTracksRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var own = await OwnAsync(db, id, principal.GetUserId(), ct);
        if (own.Forbidden is { } forbidden) return forbidden;
        if (own.Playlist is not { } playlist) return TypedResults.NotFound();
        var wanted = (await ExistingTracksAsync(db, request.TrackIds ?? [], ct)).Distinct().ToList();
        var have = (await db.PlaylistEntries.Where(e => e.PlaylistId == id).Select(e => new { e.TrackId, e.Position }).ToListAsync(ct));
        var inIt = have.Select(e => e.TrackId).ToHashSet();
        var next = have.Count == 0 ? 0 : have.Max(e => e.Position) + 1;
        var added = wanted.Where(t => !inIt.Contains(t)).Take(Math.Max(0, MaxTracks - have.Count)).ToList();
        db.PlaylistEntries.AddRange(added.Select((t, i) => new PlaylistEntry { PlaylistId = id, TrackId = t, Position = next + i }));
        playlist.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(new PlaylistAddResponse(added.Count, wanted.Count - added.Count));
    }

    /// <summary>The new order: its entries in the order given; the ones left out are removed (unknown ids are ignored).</summary>
    private static async Task<Results<Ok<PlaylistDetail>, NotFound, ProblemHttpResult>> OrderAsync(
        Guid id, PlaylistOrderRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var userId = principal.GetUserId();
        var own = await OwnAsync(db, id, userId, ct);
        if (own.Forbidden is { } forbidden) return forbidden;
        if (own.Playlist is not { } playlist) return TypedResults.NotFound();
        var entries = await db.PlaylistEntries.Where(e => e.PlaylistId == id).ToDictionaryAsync(e => e.Id, ct);
        var order = (request.EntryIds ?? []).Distinct().Where(entries.ContainsKey).ToList();
        db.PlaylistEntries.RemoveRange(entries.Values.Where(e => !order.Contains(e.Id)));
        for (var i = 0; i < order.Count; i++) entries[order[i]].Position = i;
        playlist.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await DetailAsync(db, playlist, userId, ct));
    }

    /// <summary>The playlist when this user may change it; else why not (Forbidden: they see it but it isn't theirs; neither: 404).</summary>
    private readonly record struct Own(Playlist? Playlist, ProblemHttpResult? Forbidden);

    private static async Task<Own> OwnAsync(StroopwafelCastDbContext db, Guid id, Guid userId, CancellationToken ct)
    {
        var playlist = await db.Playlists.FirstOrDefaultAsync(p => p.Id == id && (p.OwnerId == userId || p.Shared || p.OwnerId == null), ct);
        if (playlist is null) return new Own(null, null);
        if (playlist.OwnerId != userId)
            return new Own(null, TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden,
                title: playlist.OwnerId is null ? "A playlist in the music folder can't be changed here." : "Only the person who made this playlist changes it."));
        return new Own(playlist, null);
    }

    /// <summary>The ids that are songs, in the order given (others dropped).</summary>
    private static async Task<List<Guid>> ExistingTracksAsync(StroopwafelCastDbContext db, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var wanted = ids.Take(MaxTracks).ToList();
        var distinct = wanted.Distinct().ToList();
        var found = (await db.Items.Where(i => distinct.Contains(i.Id) && i.Kind == ItemKind.Track).Select(i => i.Id).ToListAsync(ct)).ToHashSet();
        return wanted.Where(found.Contains).ToList();
    }

    private static ValidationProblem Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
