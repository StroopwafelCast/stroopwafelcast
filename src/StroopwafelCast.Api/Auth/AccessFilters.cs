using StroopwafelCast.Core.Data;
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
        builder.RequireSeen(parameter, (db, id, ct) => db.MediaFiles.AnyAsync(f => f.Id == id && db.Items.Any(i => i.Id == f.ItemId), ct));

    public static TBuilder RequireItemAccess<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.RequireSeen("id", (db, id, ct) => db.Items.AnyAsync(i => i.Id == id, ct));

    public static TBuilder RequireChannelAccess<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.RequireSeen("id", (db, id, ct) => db.TvChannels.AnyAsync(c => c.Id == id, ct));

    public static TBuilder RequireStationAccess<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.RequireSeen("id", (db, id, ct) => db.RadioStations.AnyAsync(s => s.Id == id, ct));

    private static TBuilder RequireSeen<TBuilder>(this TBuilder builder, string parameter,
        Func<StroopwafelCastDbContext, Guid, CancellationToken, Task<bool>> seen) where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var db = http.RequestServices.GetRequiredService<StroopwafelCastDbContext>();
            // Someone with everything pays nothing for this: these requests come with every part of a stream.
            if (db.Access.IsEverything) return await next(context);
            return Guid.TryParse(http.GetRouteValue(parameter)?.ToString(), out var id) && await seen(db, id, http.RequestAborted)
                ? await next(context)
                : TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Not found.");
        });
}
