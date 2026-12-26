using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Playback;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Auth;

/// <summary>
/// Endpoints that take an id straight to a service with a database context of its own (which sees everything) check
/// first that the person has it. Endpoints that query the request's context need none: its query filters do it.
/// </summary>
public static class AccessFilters
{
    /// <summary>The route's media file is of an item this person has; else 404, as for a file that isn't there.</summary>
    public static TBuilder RequireFileAccess<TBuilder>(this TBuilder builder, string parameter = "id") where TBuilder : IEndpointConventionBuilder =>
        builder.RequireSeen(parameter, SeesFileAsync);

    /// <summary>The route's conversion is of a file this person has: its id starts with the file's.</summary>
    public static TBuilder RequireDownloadAccess<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.RequireSeen("download", SeesFileAsync, DownloadConversions.SourceFileOf);

    public static TBuilder RequireItemAccess<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.RequireSeen("id", (db, id, ct) => db.Items.AnyAsync(i => i.Id == id, ct));

    public static TBuilder RequireChannelAccess<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.RequireSeen("id", (db, id, ct) => db.TvChannels.AnyAsync(c => c.Id == id, ct));

    public static TBuilder RequireStationAccess<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.RequireSeen("id", (db, id, ct) => db.RadioStations.AnyAsync(s => s.Id == id, ct));

    private static Task<bool> SeesFileAsync(StroopwafelCastDbContext db, Guid id, CancellationToken ct) =>
        db.MediaFiles.AnyAsync(f => f.Id == id && db.Items.Any(i => i.Id == f.ItemId), ct);

    private static TBuilder RequireSeen<TBuilder>(this TBuilder builder, string parameter,
        Func<StroopwafelCastDbContext, Guid, CancellationToken, Task<bool>> seen, Func<string, Guid?>? parse = null) where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var db = http.RequestServices.GetRequiredService<StroopwafelCastDbContext>();
            // Someone with everything pays nothing for this: these requests come with every part of a stream.
            if (db.Access.IsEverything) return await next(context);
            var value = http.GetRouteValue(parameter)?.ToString() ?? "";
            var id = parse is not null ? parse(value) : Guid.TryParse(value, out var parsed) ? parsed : (Guid?)null;
            return id is { } known && await seen(db, known, http.RequestAborted)
                ? await next(context)
                : TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Not found.");
        });
}
