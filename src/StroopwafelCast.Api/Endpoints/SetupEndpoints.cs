using StroopwafelCast.Api.Auth;
using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

public static class SetupEndpoints
{
    private static readonly SemaphoreSlim SetupLock = new(1, 1);

    public static void MapSetupEndpoints(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/setup").WithTags("Setup").AllowAnonymous();

        group.MapGet("/status", async (StroopwafelCastDbContext db, CancellationToken ct) =>
            new SetupStatusResponse(await db.Users.AnyAsync(ct)));

        group.MapPost("/", CreateAdmin);
    }

    /// <summary>Creates the first (admin) user and signs them in. Only allowed while no users exist.</summary>
    private static async Task<Results<Ok<MeResponse>, ValidationProblem, ProblemHttpResult>> CreateAdmin(
        SetupRequest request, StroopwafelCastDbContext db, IPasswordHasher<User> hasher, ServerTimeZone timeZone, HttpContext http,
        CancellationToken ct)
    {
        var errors = UserRules.Validate(request.Username, request.Password);
        if (errors.Count > 0)
            return TypedResults.ValidationProblem(errors);

        await SetupLock.WaitAsync(ct);
        try
        {
            if (await db.Users.AnyAsync(ct))
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Setup has already been completed.");

            var username = request.Username.Trim();
            var user = new User
            {
                Username = username, NormalizedUsername = User.Normalize(username), DisplayName = username, IsAdmin = true,
                LastLoginAt = DateTime.UtcNow,
            };
            user.PasswordHash = hasher.HashPassword(user, request.Password);
            db.Users.Add(user);
            await db.SaveChangesAsync(ct);
            await timeZone.SaveAsync(request.TimeZone, ct);

            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, ClaimsPrincipalExtensions.CreatePrincipal(user),
                new AuthenticationProperties { IsPersistent = true });
            return TypedResults.Ok(MeResponse.From(user));
        }
        finally
        {
            SetupLock.Release();
        }
    }
}
