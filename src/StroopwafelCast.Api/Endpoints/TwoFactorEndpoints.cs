using System.Security.Claims;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

/// <param name="Required">Administration → Users → Security requires it of this person: they can't turn it off.</param>
public sealed record TwoFactorResponse(bool Enabled, bool Required, int RecoveryCodesLeft);

public sealed record TwoFactorPasswordRequest(string Password);

/// <param name="Uri">What the QR code holds.</param>
public sealed record TwoFactorSecretResponse(string Secret, string Uri);

/// <param name="Secret">From <c>POST /api/auth/me/two-factor/secret</c>; nothing is kept until this.</param>
/// <param name="Code">What the authenticator app shows for it.</param>
public sealed record TurnOnTwoFactorRequest(string Password, string Secret, string Code);

/// <param name="Codes">Shown once: the server keeps only their hashes.</param>
public sealed record RecoveryCodesResponse(List<string> Codes);

/// <summary>
/// Everyone's own two-factor authentication (docs/two-factor.md). Each change asks the password again, so an open
/// session isn't enough.
/// </summary>
public static class TwoFactorEndpoints
{
    public static void MapTwoFactorEndpoints(this IEndpointRouteBuilder auth)
    {
        var group = auth.MapGroup("/me/two-factor").RequireAuthorization().WithMetadata(new AllowBeforeTwoFactor());
        group.MapGet("/", GetAsync);
        group.MapPost("/secret", NewSecretAsync).RequireRateLimiting(AuthEndpoints.LoginRateLimitPolicy);
        group.MapPost("/", TurnOnAsync).RequireRateLimiting(AuthEndpoints.LoginRateLimitPolicy);
        group.MapPost("/off", TurnOffAsync).RequireRateLimiting(AuthEndpoints.LoginRateLimitPolicy);
        group.MapPost("/recovery-codes", NewRecoveryCodesAsync).RequireRateLimiting(AuthEndpoints.LoginRateLimitPolicy);
    }

    private static async Task<Results<Ok<TwoFactorResponse>, UnauthorizedHttpResult>> GetAsync(
        ClaimsPrincipal principal, StroopwafelCastDbContext db, SignInSettingsStore settings, CancellationToken ct)
    {
        if (await db.Users.FindAsync([principal.GetUserId()], ct) is not { } user) return TypedResults.Unauthorized();
        return TypedResults.Ok(new TwoFactorResponse(user.HasTwoFactor,
            TwoFactor.MustSetUp(await settings.GetAsync(ct), user.IsAdmin, enabled: false),
            await db.TwoFactorRecoveryCodes.CountAsync(c => c.UserId == user.Id, ct)));
    }

    private static async Task<Results<Ok<TwoFactorSecretResponse>, ValidationProblem, UnauthorizedHttpResult>> NewSecretAsync(
        TwoFactorPasswordRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, IPasswordHasher<User> hasher, CancellationToken ct)
    {
        if (await db.Users.FindAsync([principal.GetUserId()], ct) is not { } user) return TypedResults.Unauthorized();
        if (!Knows(hasher, user, request.Password)) return WrongPassword();
        var secret = Totp.NewSecret();
        return TypedResults.Ok(new TwoFactorSecretResponse(secret, Totp.Uri(secret, user.Username)));
    }

    private static async Task<Results<Ok<RecoveryCodesResponse>, ValidationProblem, UnauthorizedHttpResult>> TurnOnAsync(
        TurnOnTwoFactorRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, IPasswordHasher<User> hasher,
        TwoFactor twoFactor, UserSessions sessions, ILoggerFactory loggers, CancellationToken ct)
    {
        if (await db.Users.FindAsync([principal.GetUserId()], ct) is not { } user) return TypedResults.Unauthorized();
        if (!Knows(hasher, user, request.Password)) return WrongPassword();
        if (!twoFactor.Matches(request.Secret, request.Code)) return Invalid("code", AuthEndpoints.WrongCode);
        var codes = await twoFactor.TurnOnAsync(db, user, request.Secret, ct);
        sessions.Forget(user.Id);
        SignInLog.Of(loggers).LogInformation("Two-factor authentication turned on for {Username}", user.Username);
        return TypedResults.Ok(new RecoveryCodesResponse(codes));
    }

    private static async Task<Results<NoContent, ValidationProblem, ProblemHttpResult, UnauthorizedHttpResult>> TurnOffAsync(
        TwoFactorPasswordRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, IPasswordHasher<User> hasher,
        SignInSettingsStore settings, UserSessions sessions, ILoggerFactory loggers, CancellationToken ct)
    {
        if (await db.Users.FindAsync([principal.GetUserId()], ct) is not { } user) return TypedResults.Unauthorized();
        if (!Knows(hasher, user, request.Password)) return WrongPassword();
        if (TwoFactor.MustSetUp(await settings.GetAsync(ct), user.IsAdmin, enabled: false))
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "This server requires two-factor authentication.");
        await TwoFactor.TurnOffAsync(db, user, ct);
        sessions.Forget(user.Id);
        SignInLog.Of(loggers).LogInformation("Two-factor authentication turned off for {Username}", user.Username);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<RecoveryCodesResponse>, ValidationProblem, ProblemHttpResult, UnauthorizedHttpResult>> NewRecoveryCodesAsync(
        TwoFactorPasswordRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, IPasswordHasher<User> hasher, CancellationToken ct)
    {
        if (await db.Users.FindAsync([principal.GetUserId()], ct) is not { } user) return TypedResults.Unauthorized();
        if (!Knows(hasher, user, request.Password)) return WrongPassword();
        if (!user.HasTwoFactor)
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Two-factor authentication is off.");
        return TypedResults.Ok(new RecoveryCodesResponse(await TwoFactor.NewRecoveryCodesAsync(db, user, ct)));
    }

    private static bool Knows(IPasswordHasher<User> hasher, User user, string? password) =>
        user.HasPassword && hasher.VerifyHashedPassword(user, user.PasswordHash, password ?? "") != PasswordVerificationResult.Failed;

    private static ValidationProblem WrongPassword() => Invalid("password", "That isn't your password.");

    private static ValidationProblem Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
