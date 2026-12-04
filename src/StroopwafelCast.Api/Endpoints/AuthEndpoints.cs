using System.Security.Claims;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

public static class AuthEndpoints
{
    public const string LoginRateLimitPolicy = "login";

    // Verified against when the username doesn't exist, so response time doesn't reveal valid usernames.
    private static readonly User DummyUser = new() { Username = "-", NormalizedUsername = "-" };
    private static readonly Lazy<string> DummyHash = new(() => new PasswordHasher<User>().HashPassword(DummyUser, Guid.NewGuid().ToString()));

    public static void MapAuthEndpoints(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/auth").WithTags("Auth");

        group.MapPost("/login", Login).AllowAnonymous().RequireRateLimiting(LoginRateLimitPolicy);

        group.MapPost("/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return TypedResults.NoContent();
        }).AllowAnonymous();

        group.MapGet("/me", Me).RequireAuthorization();

        group.MapPost("/password", ChangePasswordAsync).RequireAuthorization().RequireRateLimiting(LoginRateLimitPolicy);

        // Everyone's own display name and picture (the top bar's Profile…); admins change anyone's in Users.
        group.MapPut("/me", UpdateProfileAsync).RequireAuthorization();
        // The picture itself as the body, as for an admin's PUT /api/users/{id}/image.
        group.MapPut("/me/image", SetOwnImageAsync).RequireAuthorization().ExcludeFromDescription();
        group.MapDelete("/me/image", RemoveOwnImageAsync).RequireAuthorization();

        // The password music apps sign in with (the Subsonic API): one's own only, shown to them alone.
        group.MapGet("/me/app-password", GetAppPasswordAsync).RequireAuthorization();
        group.MapPost("/me/app-password", NewAppPasswordAsync).RequireAuthorization();
        group.MapDelete("/me/app-password", RemoveAppPasswordAsync).RequireAuthorization();

        // Signing a TV in with a code a signed-in phone approves (CodeSignInEndpoints).
        group.MapCodeSignInEndpoints();
    }

    /// <summary>This person's app password, or null when they have none.</summary>
    private static async Task<Results<Ok<AppPasswordResponse>, UnauthorizedHttpResult>> GetAppPasswordAsync(
        ClaimsPrincipal principal, StroopwafelCastDbContext db, ISecretProtector secrets, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([principal.GetUserId()], ct);
        if (user is null) return TypedResults.Unauthorized();
        return TypedResults.Ok(new AppPasswordResponse(user.ProtectedAppPassword is { } stored ? secrets.Unprotect(stored) : null));
    }

    /// <summary>A new app password: the old one stops working at once. None while music apps are turned off.</summary>
    private static async Task<Results<Ok<AppPasswordResponse>, UnauthorizedHttpResult, ProblemHttpResult>> NewAppPasswordAsync(
        ClaimsPrincipal principal, StroopwafelCastDbContext db, ISecretProtector secrets, Subsonic.MusicSettingsStore music, CancellationToken ct)
    {
        if (!(await music.GetAsync(ct)).MusicApps)
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Music apps are turned off.");
        var user = await db.Users.FindAsync([principal.GetUserId()], ct);
        if (user is null) return TypedResults.Unauthorized();
        var password = Subsonic.AppPasswords.New();
        user.ProtectedAppPassword = secrets.Protect(password);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(new AppPasswordResponse(password));
    }

    /// <summary>No app password: music apps can't sign in as this person.</summary>
    private static async Task<Results<NoContent, UnauthorizedHttpResult>> RemoveAppPasswordAsync(
        ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([principal.GetUserId()], ct);
        if (user is null) return TypedResults.Unauthorized();
        user.ProtectedAppPassword = null;
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<MeResponse>, ValidationProblem, UnauthorizedHttpResult>> UpdateProfileAsync(
        UpdateProfileRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([principal.GetUserId()], ct);
        if (user is null)
            return TypedResults.Unauthorized();

        var errors = new Dictionary<string, string[]>();
        UserRules.ValidateDisplayName(errors, request.DisplayName);
        if (errors.Count > 0)
            return TypedResults.ValidationProblem(errors);

        user.DisplayName = request.DisplayName?.Trim() ?? ""; // blank: the username
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(MeResponse.From(user));
    }

    private static async Task<Results<Ok<MeResponse>, ValidationProblem, UnauthorizedHttpResult>> SetOwnImageAsync(
        ClaimsPrincipal principal, HttpRequest http, StroopwafelCastDbContext db, UserImages images, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([principal.GetUserId()], ct);
        if (user is null)
            return TypedResults.Unauthorized();
        var (hash, problem) = await UserEndpoints.ReadPictureAsync(http, images, ct);
        if (problem is not null) return problem;
        await UserEndpoints.SetPictureAsync(db, images, user, hash, ct);
        return TypedResults.Ok(MeResponse.From(user));
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult>> RemoveOwnImageAsync(
        ClaimsPrincipal principal, StroopwafelCastDbContext db, UserImages images, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([principal.GetUserId()], ct);
        if (user is null)
            return TypedResults.Unauthorized();
        await UserEndpoints.SetPictureAsync(db, images, user, null, ct);
        return TypedResults.NoContent();
    }

    /// <summary>Anyone signed in changes their own password; their other sessions are signed out, this one stays.</summary>
    private static async Task<Results<NoContent, ValidationProblem, UnauthorizedHttpResult>> ChangePasswordAsync(
        ChangePasswordRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, IPasswordHasher<User> hasher,
        UserSessions sessions, HttpContext http, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([principal.GetUserId()], ct);
        if (user is null)
            return TypedResults.Unauthorized();

        var errors = new Dictionary<string, string[]>();
        if (hasher.VerifyHashedPassword(user, user.PasswordHash, request.CurrentPassword ?? "") == PasswordVerificationResult.Failed)
            errors["currentPassword"] = ["That isn't your current password."];
        UserRules.ValidatePassword(errors, request.NewPassword, "newPassword", user.Username);
        if (errors.Count > 0)
            return TypedResults.ValidationProblem(errors);

        await UserEndpoints.StorePasswordAsync(user, request.NewPassword, db, hasher, sessions, ct);
        await UserEndpoints.SignInAgainAsync(http, user);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Password sign-in (docs/sign-in-security.md). Away from home: only over HTTPS, not while the account is paused
    /// (<see cref="SignInGuard"/>, unless this device signed in as it before), and administrators only when
    /// Administration → Sign-in allows it from anywhere. A refused administrator hears exactly what a wrong password
    /// hears, so a right guess isn't given away; the log says why.
    /// </summary>
    private static async Task<Results<Ok<MeResponse>, ProblemHttpResult>> Login(
        LoginRequest request, StroopwafelCastDbContext db, IPasswordHasher<User> hasher, HttpContext http, HomeNetwork homeNetwork,
        SignInGuard guard, KnownDevices knownDevices, SignInSettingsStore settingsStore, ILoggerFactory loggers, CancellationToken ct)
    {
        var atHome = homeNetwork.IsHome(http);
        if (!atHome && !http.Request.IsHttps)
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: HttpsNeeded);

        var log = SignInLog.Of(loggers);
        var address = HomeNetwork.AddressOf(http);
        var name = SignInLog.Name(request.Username);
        var normalized = User.Normalize(request.Username ?? "");
        var user = await db.Users.SingleOrDefaultAsync(u => u.NormalizedUsername == normalized, ct);
        var exempt = atHome || (user is not null && knownDevices.Knows(http, user.Id));

        if (!exempt && guard.PausedUntil(normalized) is not null)
        {
            guard.Fail(normalized, name, address, atHome, SignInVia.Password, counted: false, paused: true);
            log.LogWarning("Sign-in failed for {Username} from {Address} ({Where})", name, address, SignInLog.Where(atHome, paused: true));
            return TypedResults.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: Paused);
        }

        PasswordVerificationResult result;
        if (user is null)
        {
            hasher.VerifyHashedPassword(DummyUser, DummyHash.Value, request.Password ?? "");
            result = PasswordVerificationResult.Failed;
        }
        else
        {
            result = hasher.VerifyHashedPassword(user, user.PasswordHash, request.Password ?? "");
        }

        var settings = await settingsStore.GetAsync(ct);
        var adminsAtHomeOnly = !atHome && !settings.AdminsFromAnywhere;
        if (user is null || result == PasswordVerificationResult.Failed || (user.IsAdmin && adminsAtHomeOnly))
        {
            if (user is not null && result != PasswordVerificationResult.Failed)
                log.LogWarning("Refused administrator {Username} from {Address}: administrators sign in at home only (Administration → Sign-in)",
                    user.Username, address);
            var pausedUntil = guard.Fail(normalized, name, address, atHome, SignInVia.Password, counted: !exempt);
            log.LogWarning("Sign-in failed for {Username} from {Address} ({Where})", name, address, SignInLog.Where(atHome));
            if (pausedUntil is { } until)
                log.LogWarning("Paused password sign-in for {Username} from outside until {Until:u}: too many wrong passwords", name, until);
            return TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized,
                title: adminsAtHomeOnly ? "Invalid username or password. Administrators can only sign in at home." : "Invalid username or password.");
        }

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
            user.PasswordHash = hasher.HashPassword(user, request.Password!);
        user.LastLoginAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, ClaimsPrincipalExtensions.CreatePrincipal(user),
            new AuthenticationProperties { IsPersistent = request.RememberMe });
        knownDevices.Remember(http, user.Id);
        log.LogInformation("Signed {Username} in from {Address} ({Where})", user.Username, address, SignInLog.Where(atHome));
        return TypedResults.Ok(MeResponse.From(user));
    }

    public const string HttpsNeeded = "Away from home, sign in over HTTPS.";
    private const string Paused = "Too many wrong passwords for this account. Try again later.";

    private static async Task<Results<Ok<MeResponse>, UnauthorizedHttpResult>> Me(
        ClaimsPrincipal principal, StroopwafelCastDbContext db, HttpContext http, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([principal.GetUserId()], ct);
        if (user is null)
        {
            // Cookie for a user that no longer exists.
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return TypedResults.Unauthorized();
        }
        return TypedResults.Ok(MeResponse.From(user));
    }
}
