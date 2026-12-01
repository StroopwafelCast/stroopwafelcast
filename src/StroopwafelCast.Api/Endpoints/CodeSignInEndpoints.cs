using System.Security.Claims;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Activity;
using StroopwafelCast.Core.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.HttpResults;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>
/// Signing in with a code (see <see cref="SignInCodes"/> and docs/sign-in-with-a-code.md): a device asks for a code and
/// polls; someone signed in elsewhere looks the code up (the device and its network) and approves or denies it.
/// </summary>
public static class CodeSignInEndpoints
{
    public const string RateLimitPolicy = "sign-in-codes";

    public static void MapCodeSignInEndpoints(this IEndpointRouteBuilder auth)
    {
        auth.MapPost("/codes", Start).AllowAnonymous().RequireRateLimiting(RateLimitPolicy);
        // The secret is in the body, not the address, so it stays out of request logs.
        auth.MapPost("/codes/poll", PollAsync).AllowAnonymous();
        auth.MapGet("/codes/{code}", Lookup).RequireAuthorization();
        auth.MapPost("/codes/{code}/approve", Approve).RequireAuthorization();
        auth.MapPost("/codes/{code}/deny", Deny).RequireAuthorization();
    }

    private static Results<Ok<SignInCodeStart>, ProblemHttpResult> Start(HttpContext http, SignInCodes codes)
    {
        var started = codes.Start(DeviceName.Of(http.Request.Headers.UserAgent), ClientNetwork.Of(http.Connection.RemoteIpAddress));
        return started is null
            ? TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Too many sign-in codes are waiting. Try again in a few minutes.")
            : TypedResults.Ok(new SignInCodeStart(started.Code, started.Secret, started.ExpiresAt));
    }

    private static async Task<Ok<SignInCodeStatus>> PollAsync(
        SignInCodePollRequest request, SignInCodes codes, StroopwafelCastDbContext db, HttpContext http,
        ILogger<SignInCodes> log, CancellationToken ct)
    {
        var outcome = codes.Poll(request.Secret);
        if (outcome.State != SignInCodeState.Approved || outcome.UserId is not { } userId)
            return TypedResults.Ok(new SignInCodeStatus(outcome.State, null));

        var user = await db.Users.FindAsync([userId], ct);
        if (user is null) return TypedResults.Ok(new SignInCodeStatus(SignInCodeState.Expired, null));
        user.LastLoginAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        // A device signed in this way is someone's own (a TV): it stays signed in, like "Keep me signed in".
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, ClaimsPrincipalExtensions.CreatePrincipal(user),
            new AuthenticationProperties { IsPersistent = true });
        log.LogInformation("Signed {User} in on {Device} with a code", user.Username, outcome.Device ?? "a device");
        return TypedResults.Ok(new SignInCodeStatus(SignInCodeState.Approved, MeResponse.From(user)));
    }

    private static Results<Ok<SignInCodeInfo>, ProblemHttpResult> Lookup(
        string code, ClaimsPrincipal principal, SignInCodes codes, HttpContext http) =>
        Answer(codes.Find(code, principal.GetUserId()), http, found => TypedResults.Ok(found));

    private static Results<NoContent, ProblemHttpResult> Approve(
        string code, ClaimsPrincipal principal, SignInCodes codes, HttpContext http) =>
        Answer(codes.Approve(code, principal.GetUserId()), http, _ => TypedResults.NoContent());

    private static Results<NoContent, ProblemHttpResult> Deny(
        string code, ClaimsPrincipal principal, SignInCodes codes, HttpContext http) =>
        Answer(codes.Deny(code, principal.GetUserId()), http, _ => TypedResults.NoContent());

    private static Results<T, ProblemHttpResult> Answer<T>(
        SignInCodeLookup lookup, HttpContext http, Func<SignInCodeInfo, T> found) where T : IResult
    {
        if (lookup.Throttled)
            return TypedResults.Problem(statusCode: StatusCodes.Status429TooManyRequests,
                title: "Too many wrong codes. Wait a few minutes and try again.");
        if (lookup.Code is not { } view)
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "That code isn't valid or has expired.");
        var here = ClientNetwork.Of(http.Connection.RemoteIpAddress);
        return found(new SignInCodeInfo(view.Code, view.Device, view.Network,
            view.Network != "unknown" && view.Network == here, view.RequestedAt, view.ExpiresAt));
    }
}

public sealed record SignInCodeStart(string Code, string Secret, DateTime ExpiresAt);

public sealed record SignInCodePollRequest(string? Secret);

public sealed record SignInCodeStatus(SignInCodeState State, MeResponse? Me);

/// <summary>A waiting code as its approver sees it: which device asked, from which network, and whether that's theirs.</summary>
public sealed record SignInCodeInfo(string Code, string? Device, string Network, bool SameNetwork, DateTime RequestedAt, DateTime ExpiresAt);
