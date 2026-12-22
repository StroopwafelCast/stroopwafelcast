using System.Security.Claims;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.Metadata;
using StroopwafelCast.Core.Metadata.Tmdb;
using StroopwafelCast.Core.Scanning;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StroopwafelCast.Api.Infrastructure;

namespace StroopwafelCast.Api.Endpoints;

public static class ItemEndpoints
{
    public static void MapItemEndpoints(this IEndpointRouteBuilder api)
    {
        var items = api.MapGroup("/items").WithTags("Items").RequireAuthorization();

        // The whole slim list in one go: a library holds a few hundred top-level items at most.
        items.MapGet("/", async Task<Results<Ok<List<ItemSummary>>, ValidationProblem>> (
            Guid? libraryId, Guid? parentId, ItemKind? kind, string? sort, string? order, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct) =>
        {
            if (libraryId is null && parentId is null)
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["libraryId"] = ["Pass a libraryId or a parentId."] });

            var query = db.Items.AsNoTracking();
            if (parentId is { } parent) query = query.Where(i => i.ParentId == parent);
            if (libraryId is { } library) query = query.Where(i => i.LibraryId == library);
            if (kind is { } k) query = query.Where(i => i.Kind == k);
            else if (parentId is null) query = query.Where(i => i.ParentId == null && (i.Kind == ItemKind.Movie || i.Kind == ItemKind.Series));

            var desc = string.Equals(order, "desc", StringComparison.OrdinalIgnoreCase);
            query = (sort?.ToLowerInvariant()) switch
            {
                "year" => desc ? query.OrderByDescending(i => i.Year).ThenBy(i => i.SortTitle) : query.OrderBy(i => i.Year).ThenBy(i => i.SortTitle),
                "dateadded" => query.OrderByDateAdded(db, desc).ThenBy(i => i.SortTitle),
                "runtime" => desc ? query.OrderByDescending(i => i.RuntimeTicks) : query.OrderBy(i => i.RuntimeTicks),
                // Unrated last either way.
                "rating" => desc
                    ? query.OrderBy(i => i.CommunityRating == null).ThenByDescending(i => i.CommunityRating).ThenBy(i => i.SortTitle)
                    : query.OrderBy(i => i.CommunityRating == null).ThenBy(i => i.CommunityRating).ThenBy(i => i.SortTitle),
                _ when parentId is not null => query.OrderBy(i => i.SeasonNumber).ThenBy(i => i.EpisodeNumber == null).ThenBy(i => i.EpisodeNumber).ThenBy(i => i.SortTitle),
                _ => desc ? query.OrderByDescending(i => i.SortTitle) : query.OrderBy(i => i.SortTitle),
            };
            return TypedResults.Ok(await ItemQueries.SummariesAsync(db, query, principal.GetUserId(), ct));
        });

        items.MapGet("/{id:guid}", async Task<Results<Ok<ItemDetail>, NotFound>> (Guid id, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct) =>
            await ItemQueries.DetailAsync(db, id, principal.GetUserId(), ct) is { } detail ? TypedResults.Ok(detail) : TypedResults.NotFound());

        items.MapPut("/{id:guid}/user-data", SetUserDataAsync);

        // ---- Identify and refresh (admins) ----

        items.MapGet("/{id:guid}/identify", async Task<Results<Ok<List<IdentifyCandidateResponse>>, NotFound, ProblemHttpResult>> (
            Guid id, string? name, int? year, string? imdbId, int? tmdbId, MetadataService metadata, IOptions<StroopwafelCastOptions> options, StroopwafelCastDbContext db,
            CancellationToken ct) =>
        {
            if (await RefusedAsync(metadata, db, id, ct) is { } refused) return refused;
            try
            {
                var candidates = await metadata.SearchCandidatesAsync(id, name, year, imdbId, tmdbId, ct);
                var images = options.Value.Tmdb.ImageBaseUrl.TrimEnd('/');
                return TypedResults.Ok(candidates.Select(c => new IdentifyCandidateResponse(c.TmdbId, c.Title, c.OriginalTitle, c.Year,
                    c.Overview, c.PosterPath is { Length: > 0 } p ? $"{images}/w154{p}" : null, c.IsCurrent)).ToList());
            }
            catch (KeyNotFoundException)
            {
                return TypedResults.NotFound();
            }
            catch (IdentifyException ex)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: ex.Message);
            }
            catch (TmdbUnavailableException ex)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: ex.Message);
            }
        }).RequireAuthorization(Policies.Admin);

        items.MapPost("/{id:guid}/identify", async Task<Results<Ok<ItemDetail>, NotFound, ProblemHttpResult>> (
            Guid id, IdentifyRequest request, MetadataService metadata, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct) =>
        {
            if (await RefusedAsync(metadata, db, id, ct) is { } refused) return refused;
            return await RunAsync(() => metadata.IdentifyAsync(id, request.TmdbId, ct), db, id, principal.GetUserId(), ct);
        }).RequireAuthorization(Policies.Admin);

        items.MapGet("/{id:guid}/episode-orders", async Task<Results<Ok<EpisodeOrdersResponse>, NotFound, ProblemHttpResult>> (
            Guid id, MetadataService metadata, StroopwafelCastDbContext db, CancellationToken ct) =>
        {
            if (await RefusedAsync(metadata, db, id, ct) is { } refused) return refused;
            try
            {
                var (current, orders) = await metadata.GetEpisodeOrdersAsync(id, ct);
                return TypedResults.Ok(new EpisodeOrdersResponse(current,
                    orders.Select(o => new EpisodeOrderOption(o.Id, o.Name, OrderKind(o.Type), o.Seasons, o.Episodes)).ToList()));
            }
            catch (KeyNotFoundException)
            {
                return TypedResults.NotFound();
            }
            catch (IdentifyException ex)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: ex.Message);
            }
            catch (TmdbUnavailableException ex)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: ex.Message);
            }
        }).RequireAuthorization(Policies.Admin);

        items.MapPut("/{id:guid}/episode-order", async Task<Results<Ok<ItemDetail>, NotFound, ProblemHttpResult>> (
            Guid id, EpisodeOrderRequest request, MetadataService metadata, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct) =>
        {
            if (await RefusedAsync(metadata, db, id, ct) is { } refused) return refused;
            try
            {
                return await RunAsync(() => metadata.SetEpisodeOrderAsync(id, request.GroupId, ct), db, id, principal.GetUserId(), ct);
            }
            catch (KeyNotFoundException)
            {
                return TypedResults.NotFound();
            }
        }).RequireAuthorization(Policies.Admin);

        items.MapPost("/{id:guid}/refresh", async Task<Results<Ok<ItemDetail>, NotFound, ProblemHttpResult>> (
            Guid id, MetadataService metadata, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct) =>
        {
            if (await RefusedAsync(metadata, db, id, ct) is { } refused) return refused;
            return await RunAsync(() => metadata.RefreshAsync(id, ct), db, id, principal.GetUserId(), ct);
        }).RequireAuthorization(Policies.Admin);

        // The minimum age of a film or show, for people with an age limit (docs/users.md).
        items.MapPut("/{id:guid}/age-rating", async Task<Results<NoContent, NotFound, ValidationProblem>> (
            Guid id, AgeRatingRequest request, StroopwafelCastDbContext db, CancellationToken ct) =>
        {
            if (request.Age is < 0 or > AgeRatings.Highest) return Invalid("age", "Between 0 and 18.");
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var changed = await db.Items.Where(i => i.Id == id && (i.Kind == ItemKind.Movie || i.Kind == ItemKind.Series))
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.ChosenAge, request.Age), ct);
            if (changed == 0) return TypedResults.NotFound();
            await AgeRatings.SyncAsync(db, id, ct);
            await tx.CommitAsync(ct);
            return TypedResults.NoContent();
        }).RequireAuthorization(Policies.Admin);

        // f: "png" or "jpg" instead of WebP (the lock screen's artwork: GNOME's media notification can't read WebP).
        api.MapGet("/images/{id:guid}/{hash}", async Task<Results<SharedFileResult, RedirectHttpResult, NotFound>> (
            Guid id, string hash, int? w, string? f, ImageStore store, HttpContext http, CancellationToken ct) =>
        {
            var format = f is "png" or "jpg" ? f : null;
            switch (format is null ? await store.GetAsync(id, hash, w, ct) : await store.GetAsAsync(id, hash, w, format, ct))
            {
                case ImageLookup.Found found:
                    http.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
                    return new SharedFileResult(found.Path, format switch { "png" => "image/png", "jpg" => "image/jpeg", _ => "image/webp" });
                case ImageLookup.Moved moved:
                    http.Response.Headers.CacheControl = "no-cache";
                    var query = string.Join("&", new[] { w is null ? null : $"w={w}", format is null ? null : $"f={format}" }.Where(q => q is not null));
                    return TypedResults.Redirect($"/api/images/{id}/{moved.CurrentHash}{(query.Length > 0 ? "?" + query : "")}");
                default:
                    return TypedResults.NotFound();
            }
        }).WithTags("Images").RequireAuthorization();
    }

    private static string OrderKind(int type) => type switch
    {
        1 => "Original air date",
        2 => "Absolute",
        3 => "DVD",
        4 => "Digital",
        5 => "Story arc",
        6 => "Production",
        7 => "TV",
        _ => "Other",
    };

    /// <summary>Why TMDB can't be asked about this item: no key (503), or its library doesn't fetch from the internet (409).</summary>
    private static async Task<ProblemHttpResult?> RefusedAsync(MetadataService metadata, StroopwafelCastDbContext db, Guid id, CancellationToken ct)
    {
        if (!metadata.IsConfigured)
            return TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "TMDB is turned off (Administration → Metadata fetching).");
        var fetches = await db.Items.Where(i => i.Id == id).Join(db.Libraries, i => i.LibraryId, l => l.Id, (i, l) => (bool?)l.FetchFromInternet)
            .FirstOrDefaultAsync(ct);
        return fetches == false
            ? TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "This library doesn't fetch info from the internet.")
            : null;
    }

    /// <summary>Runs an Identify/Refresh and answers with the updated item, or the reason it couldn't.</summary>
    private static async Task<Results<Ok<ItemDetail>, NotFound, ProblemHttpResult>> RunAsync(
        Func<Task<RefreshOutcome>> action, StroopwafelCastDbContext db, Guid id, Guid userId, CancellationToken ct)
    {
        try
        {
            switch (await action())
            {
                case RefreshOutcome.NotFound:
                    return TypedResults.NotFound();
                case RefreshOutcome.NoMatch:
                    return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "TMDB has no match for this item. Use Identify to pick one.");
            }
        }
        catch (IdentifyException ex)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: ex.Message);
        }
        catch (TmdbUnavailableException ex)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: ex.Message);
        }
        return await ItemQueries.DetailAsync(db, id, userId, ct) is { } detail ? TypedResults.Ok(detail) : TypedResults.NotFound();
    }

    /// <summary>
    /// Played and favourite for the signed-in user. Each is one INSERT … ON CONFLICT statement over the item (or a
    /// series'/season's episodes), so double clicks and a scan removing the item meanwhile can't collide on the key.
    /// </summary>
    private static async Task<Results<Ok<UserDataResponse>, NotFound, ValidationProblem, UnauthorizedHttpResult>> SetUserDataAsync(
        Guid id, UserDataRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        if (request.Played is null && request.IsFavorite is null)
            return Invalid("played", "Set played, isFavorite or both.");
        var kind = await db.Items.Where(i => i.Id == id).Select(i => (ItemKind?)i.Kind).FirstOrDefaultAsync(ct);
        if (kind is null) return TypedResults.NotFound();
        if (request.Played is not null && kind == ItemKind.Extra)
            return Invalid("played", "Extras can't be marked played.");
        if (request.Played is not null && kind is ItemKind.Artist or ItemKind.Album or ItemKind.Track)
            return Invalid("played", "Music isn't marked played: songs count their plays.");
        if (request.IsFavorite is not null && kind is ItemKind.Season or ItemKind.Extra or ItemKind.Recording)
            return Invalid("isFavorite", "Only movies, shows, episodes and music can be favourites.");

        var userId = principal.GetUserId();
        var now = DateTime.UtcNow;
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (request.Played is { } played)
            {
                // An app's late mark (made offline) is dated to when it was made, and leaves each film or episode
                // whose watch state changed since.
                var at = UserDataWrites.HappenedAt(now, request.SecondsAgo);
                await UserDataWrites.SetPlayedAsync(db, userId, id, played, at, now, ct);
            }
            if (request.IsFavorite is { } favorite)
                await UserDataWrites.SetFavoriteAsync(db, userId, id, favorite, now, ct);
            await tx.CommitAsync(ct);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19) // SQLITE_CONSTRAINT: the user no longer exists
        {
            return TypedResults.Unauthorized();
        }

        var summary = (await ItemQueries.SummariesAsync(db, db.Items.AsNoTracking().Where(i => i.Id == id), userId, ct)).SingleOrDefault();
        return summary is null
            ? TypedResults.NotFound() // removed by a scan meanwhile
            : TypedResults.Ok(new UserDataResponse(summary.Played, summary.IsFavorite, summary.UnplayedCount, summary.PlayedCount));
    }

    private static ValidationProblem Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
