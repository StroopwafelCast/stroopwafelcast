using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Music;
using StroopwafelCast.Core.Music.Online;

namespace StroopwafelCast.Api.Endpoints;

/// <param name="Username">The ListenBrainz account; null when there is none.</param>
/// <param name="Connected">False with a username: ListenBrainz no longer accepts the token.</param>
public sealed record ListenBrainzResponse(string? Username, bool Connected);

public sealed record ConnectListenBrainzRequest(string Token);

/// <summary>Account… → ListenBrainz: one's own account there (docs/listenbrainz.md). The token never comes back.</summary>
public static class ListenBrainzEndpoints
{
    private const int MaxTokenLength = 128;

    public static void MapListenBrainzEndpoints(this IEndpointRouteBuilder auth)
    {
        var mine = auth.MapGroup("/me/listenbrainz").RequireAuthorization();
        mine.MapGet("/", GetAsync);
        mine.MapPut("/", ConnectAsync);
        mine.MapDelete("/", DisconnectAsync);
    }

    private static async Task<Results<Ok<ListenBrainzResponse>, UnauthorizedHttpResult>> GetAsync(ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var userId = principal.GetUserId();
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new { u.ListenBrainzName, HasToken = u.ProtectedListenBrainzToken != null }).FirstOrDefaultAsync(ct);
        return user is null ? TypedResults.Unauthorized() : TypedResults.Ok(new ListenBrainzResponse(user.ListenBrainzName, user.HasToken));
    }

    /// <summary>Tries the token before it is kept. Plays that wait for a new token go out; those of another account don't.</summary>
    private static async Task<Results<Ok<ListenBrainzResponse>, ValidationProblem, UnauthorizedHttpResult, ProblemHttpResult>> ConnectAsync(
        ConnectListenBrainzRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, ISecretProtector secrets,
        MusicSettingsStore settings, ListenBrainzService listenBrainz, CancellationToken ct)
    {
        if (!(await settings.GetAsync(ct)).ListenBrainz)
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "ListenBrainz is turned off.");
        var token = request.Token?.Trim() ?? "";
        string? name = null;
        if (token.Length is > 0 and <= MaxTokenLength && token.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
        {
            try
            {
                name = await listenBrainz.AccountOfAsync(token, ct);
            }
            catch (MusicInfoUnavailableException ex)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: ex.Message);
            }
        }
        if (string.IsNullOrEmpty(name))
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["token"] = ["ListenBrainz doesn't know this token."] });

        var userId = principal.GetUserId();
        var user = await db.Users.FindAsync([userId], ct);
        if (user is null) return TypedResults.Unauthorized();
        if (user.ListenBrainzName != name) await db.PendingListens.Where(l => l.UserId == userId).ExecuteDeleteAsync(ct);
        (user.ListenBrainzName, user.ProtectedListenBrainzToken) = (name, secrets.Protect(token));
        await db.SaveChangesAsync(ct);
        listenBrainz.Request();
        return TypedResults.Ok(new ListenBrainzResponse(name, true));
    }

    private static async Task<NoContent> DisconnectAsync(ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var userId = principal.GetUserId();
        await db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(u => u.SetProperty(x => x.ListenBrainzName, (string?)null)
            .SetProperty(x => x.ProtectedListenBrainzToken, (string?)null), ct);
        await db.PendingListens.Where(l => l.UserId == userId).ExecuteDeleteAsync(ct);
        return TypedResults.NoContent();
    }
}
