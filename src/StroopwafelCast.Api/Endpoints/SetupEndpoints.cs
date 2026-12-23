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

        // Also what the sign-in page offers this device: whether it's home, whether it may sign in with a code, and
        // whether to offer the phone app for a TV's code.
        group.MapGet("/status", async (StroopwafelCastDbContext db, HttpContext http, HomeNetwork homeNetwork,
            SignInSettingsStore settings, AppTokens appTokens, Auth.Oidc.OidcSettingsStore provider, CancellationToken ct) =>
        {
            var atHome = homeNetwork.IsHome(http);
            var codes = atHome || (http.Request.IsHttps && (await settings.GetAsync(ct)).CodesFromAnywhere);
            return new SetupStatusResponse(await db.Users.AnyAsync(ct), atHome, codes, await appTokens.AnyInUseAsync(ct),
                (await provider.GetAsync(ct))?.Name);
        });

        group.MapPost("/", CreateAdmin).RequireRateLimiting(AuthEndpoints.LoginRateLimitPolicy);
    }

    /// <summary>
    /// Creates the first (admin) user and signs them in. Only allowed while no users exist; away from home only over
    /// HTTPS and with the setup code from the server's log (<see cref="SetupCode"/>, docs/sign-in-security.md).
    /// </summary>
    private static async Task<Results<Ok<MeResponse>, ValidationProblem, ProblemHttpResult>> CreateAdmin(
        SetupRequest request, StroopwafelCastDbContext db, IPasswordHasher<User> hasher, ServerTimeZone timeZone, HttpContext http,
        HomeNetwork homeNetwork, SetupCode setupCode, KnownDevices knownDevices, SignInSettingsStore settings, Devices devices, ILoggerFactory loggers, CancellationToken ct)
    {
        if (!homeNetwork.IsHome(http))
        {
            if (!http.Request.IsHttps)
                return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Away from home, set StroopwafelCast up over HTTPS.");
            if (!setupCode.Matches(request.SetupCode))
            {
                SignInLog.Of(loggers).LogWarning("Setup refused from {Address}: wrong setup code", HomeNetwork.AddressOf(http));
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["setupCode"] = ["That isn't the setup code in the server's log."],
                });
            }
        }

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

            var device = await devices.AddAsync(http, user.Id, SignInMethod.Setup, isNew: false, ct);
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, ClaimsPrincipalExtensions.CreatePrincipal(user, device),
                new AuthenticationProperties { IsPersistent = true });
            knownDevices.Remember(http, user.Id);
            SignInLog.Of(loggers).LogInformation("Set up by {Username} from {Address}", user.Username, HomeNetwork.AddressOf(http));
            return TypedResults.Ok(MeResponse.From(user, await settings.GetAsync(ct)));
        }
        finally
        {
            SetupLock.Release();
        }
    }
}
