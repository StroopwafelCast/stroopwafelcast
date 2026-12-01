using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

public static class HealthEndpoints
{
    /// <summary>
    /// <c>GET /api/health</c>: anonymous, for Docker's healthcheck and the release smoke test (and the version on About),
    /// and how apps tell a StroopwafelCast server and which one (its <see cref="ServerIdentity"/> id; the Xbox app's
    /// address page, docs/discovery.md). 503 when the database can't be opened.
    /// </summary>
    public static void MapHealthEndpoints(this IEndpointRouteBuilder api) =>
        api.MapGet("/health", async Task<Results<Ok<HealthResponse>, ProblemHttpResult>> (
                    StroopwafelCastDbContext db, ServerIdentity identity, CancellationToken ct) =>
                await db.Database.CanConnectAsync(ct)
                    ? TypedResults.Ok(new HealthResponse("ok", AppVersion.Version, AppVersion.Commit, await identity.EnsureAsync(ct)))
                    : TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "The database can't be opened."))
            .WithTags("Health").AllowAnonymous();
}

public sealed record HealthResponse(string Status, string Version, string? Commit, string Id);
