using System.Security.Claims;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Activity;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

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
        auth.MapPost("/codes/cancel", (SignInCodeCancelRequest request, SignInCodes codes) =>
        {
            codes.Cancel(request.Secret);
            return TypedResults.NoContent();
        }).AllowAnonymous();
        auth.MapGet("/codes", (HttpContext http, SignInCodes codes) => codes.Waiting(ClientNetwork.Of(http.Connection.RemoteIpAddress)))
            .RequireAuthorization();
        auth.MapGet("/codes/{code}", Lookup).RequireAuthorization();
        auth.MapPost("/codes/{code}/approve", Approve).RequireAuthorization();
        auth.MapPost("/codes/{code}/deny", Deny).RequireAuthorization();
    }

    /// <summary>
    /// A new code. Away from home only when Administration → Users → Security allows codes from anywhere, and over HTTPS
    /// (docs/sign-in-security.md): otherwise anyone could fill the waiting codes, or start one to send someone to approve.
    /// </summary>
    private static async Task<Results<Ok<SignInCodeStart>, ProblemHttpResult>> Start(HttpContext http, SignInCodes codes,
        HomeNetwork homeNetwork, SignInSettingsStore settings, CancellationToken ct)
    {
        var atHome = homeNetwork.IsHome(http);
        if (!atHome && !http.Request.IsHttps)
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: AuthEndpoints.HttpsNeeded);
        if (!atHome && !(await settings.GetAsync(ct)).CodesFromAnywhere)
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: AtHomeOnly);
        var started = codes.Start(DeviceName.Of(http.Request.Headers.UserAgent), ClientNetwork.Of(http.Connection.RemoteIpAddress),
            outside: !atHome, address: HomeNetwork.AddressOf(http), kind: DeviceName.KindOf(http.Request.Headers.UserAgent));
        return started is null
            ? TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Too many sign-in codes are waiting. Try again in a few minutes.")
            : TypedResults.Ok(new SignInCodeStart(started.Code, started.Secret, started.ExpiresAt));
    }

    public const string AtHomeOnly = "Signing in with a code only works at home. Use a password.";

    private static async Task<Ok<SignInCodeStatus>> PollAsync(
        SignInCodePollRequest request, SignInCodes codes, StroopwafelCastDbContext db, HttpContext http, KnownDevices knownDevices,
        SignInSettingsStore settings, Devices devices, ILoggerFactory loggers, CancellationToken ct)
    {
        var outcome = codes.Poll(request.Secret, request.Showing);
        if (outcome.State != SignInCodeState.Approved || outcome.UserId is not { } userId)
            return TypedResults.Ok(new SignInCodeStatus(outcome.State, null));

        var user = await db.Users.FindAsync([userId], ct);
        if (user is null) return TypedResults.Ok(new SignInCodeStatus(SignInCodeState.Expired, null));
        user.LastLoginAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        // A device signed in this way is someone's own (a TV): it stays signed in, like "Keep me signed in".
        var external = outcome.ApprovedOn is { } approver && await db.Devices.AnyAsync(d => d.Id == approver && d.External, ct);
        var device = await devices.AddAsync(http, user.Id, SignInMethod.Code, isNew: !knownDevices.Knows(http, user.Id), ct, approvedBy: outcome.ApprovedOn, external: external);
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, ClaimsPrincipalExtensions.CreatePrincipal(user, device),
            new AuthenticationProperties { IsPersistent = true });
        knownDevices.Remember(http, user.Id);
        SignInLog.Of(loggers).LogInformation("Signed {Username} in on {Device} from {Address} with a code", user.Username,
            outcome.Device ?? "a device", HomeNetwork.AddressOf(http));
        return TypedResults.Ok(new SignInCodeStatus(SignInCodeState.Approved, MeResponse.From(user, await settings.GetAsync(ct), external)));
    }

    private static Results<Ok<SignInCodeInfo>, ProblemHttpResult> Lookup(
        string code, ClaimsPrincipal principal, SignInCodes codes, HttpContext http) =>
        Answer(codes.Find(code, principal.GetUserId()), http, found => TypedResults.Ok(found));

    private static Results<NoContent, ProblemHttpResult> Approve(
        string code, ClaimsPrincipal principal, SignInCodes codes, HttpContext http) =>
        Answer(codes.Approve(code, principal.GetUserId(), Devices.Of(principal)), http, _ => TypedResults.NoContent());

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
        return found(new SignInCodeInfo(view.Code, view.Device, view.Kind, view.Address, view.Network,
            view.Network != "unknown" && view.Network == here, view.RequestedAt, view.ExpiresAt));
    }
}

public sealed record SignInCodeStart(string Code, string Secret, DateTime ExpiresAt);

public sealed record SignInCodePollRequest(string? Secret, bool Showing = true);

public sealed record SignInCodeCancelRequest(string? Secret);

public sealed record SignInCodeStatus(SignInCodeState State, MeResponse? Me);

/// <summary>A waiting code as its approver sees it: which device asked, from which address and network, and whether that's theirs.</summary>
public sealed record SignInCodeInfo(string Code, string? Device, DeviceKind Kind, string? Address, string Network, bool SameNetwork, DateTime RequestedAt, DateTime ExpiresAt);
