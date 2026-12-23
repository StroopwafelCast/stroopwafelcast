using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Branding;
using StroopwafelCast.Core.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

public static class HealthEndpoints
{
    /// <summary>
    /// The oldest app version this server works with, or null for any: only when keeping old apps working costs too
    /// much (docs/api-conventions.md); an older app asks to be updated.
    /// </summary>
    public const string? MinAppVersion = null;

    /// <summary>
    /// <c>GET /api/health</c>: anonymous, for Docker's healthcheck and the release smoke test (and the version on About),
    /// and how apps tell a StroopwafelCast server and which one (its <see cref="ServerIdentity"/> id; the Xbox app's
    /// address page, docs/discovery.md). 503 when the database can't be opened.
    /// </summary>
    public static void MapHealthEndpoints(this IEndpointRouteBuilder api) =>
        api.MapGet("/health", async Task<Results<Ok<HealthResponse>, ProblemHttpResult>> (
                    StroopwafelCastDbContext db, ServerIdentity identity, BrandingStore branding, HttpContext http, CancellationToken ct) =>
                await db.Database.CanConnectAsync(ct) && await branding.GetAsync(ct) is var looks
                    ? TypedResults.Ok(new HealthResponse("ok", AppVersion.Version,
                        http.User.Identity?.IsAuthenticated == true ? AppVersion.Commit : null, await identity.EnsureAsync(ct),
                        ServerFeatures.All, MinAppVersion, looks.Name, looks.IconVersion))
                    : TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "The database can't be opened."))
            .WithTags("Health").AllowAnonymous();
}

/// <param name="Commit">Only for someone signed in: strangers needn't know exactly which build this is.</param>
/// <param name="Features">What this server can do (<see cref="ServerFeatures"/>): apps show only what's listed.</param>
/// <param name="MinAppVersion">The oldest app version this server works with, or null for any.</param>
/// <param name="Name">The name an administrator gave this server, or null: for the apps' server lists.</param>
/// <param name="Icon">The version of its own icon (<c>/api/branding/icon?v=…</c>), or null for the product's.</param>
public sealed record HealthResponse(string Status, string Version, string? Commit, string Id,
    IReadOnlyList<string> Features, string? MinAppVersion, string? Name, string? Icon);
