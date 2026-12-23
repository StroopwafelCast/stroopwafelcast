using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Api.Auth.Oidc;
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

    // Verified against when the username doesn't exist, so response time doesn't reveal valid usernames
    // (hashed as real passwords are, or it would take another time).
    private static readonly User DummyUser = new() { Username = "-", NormalizedUsername = "-" };
    private static readonly Lazy<string> DummyHash = new(() => PasswordHashing.Create().HashPassword(DummyUser, Guid.NewGuid().ToString()));

    public static void MapAuthEndpoints(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/auth").WithTags("Auth");

        group.MapPost("/login", Login).AllowAnonymous().RequireRateLimiting(LoginRateLimitPolicy);

        // The phone app's sign-in: a token instead of a cookie (docs/phone-app.md).
        group.MapPost("/token", IssueTokenAsync).AllowAnonymous().RequireRateLimiting(LoginRateLimitPolicy);

        // Signs the browser out, and the app when the request carries its token.
        group.MapPost("/logout", async (HttpContext http, AppTokens tokens, Devices devices, CancellationToken ct) =>
        {
            if (Devices.Of(http.User) is { } device)
                await devices.EndAsync(http.User.GetUserId(), device, ct);
            if (AppTokenHandler.TokenOf(http.Request) is { Length: > 0 } token)
                await tokens.RevokeAsync(token, ct);
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return TypedResults.NoContent();
        }).AllowAnonymous();

        group.MapGet("/me", Me).RequireAuthorization().WithMetadata(new AllowBeforeTwoFactor());

        group.MapPost("/password", ChangePasswordAsync).RequireAuthorization().RequireRateLimiting(LoginRateLimitPolicy);

        // Everyone's own display name and picture (the top bar's Account); admins change anyone's in Users.
        group.MapPut("/me", UpdateProfileAsync).RequireAuthorization();
        // The picture itself as the body, as for an admin's PUT /api/users/{id}/image.
        group.MapPut("/me/image", SetOwnImageAsync).RequireAuthorization().ExcludeFromDescription();
        group.MapDelete("/me/image", RemoveOwnImageAsync).RequireAuthorization();

        // The password music apps sign in with (the Subsonic API): one's own only, shown to them alone.
        group.MapGet("/me/app-password", GetAppPasswordAsync).RequireAuthorization();
        group.MapPost("/me/app-password", NewAppPasswordAsync).RequireAuthorization();
        group.MapDelete("/me/app-password", RemoveAppPasswordAsync).RequireAuthorization();

        group.MapTwoFactorEndpoints();
        group.MapOidcEndpoints();
        group.MapDeviceEndpoints();
        group.MapListenBrainzEndpoints();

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
        ClaimsPrincipal principal, StroopwafelCastDbContext db, ISecretProtector secrets, Core.Music.MusicSettingsStore music,
        Subsonic.MusicAppUse use, CancellationToken ct)
    {
        if (!(await music.GetAsync(ct)).MusicApps)
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Music apps are turned off.");
        var user = await db.Users.FindAsync([principal.GetUserId()], ct);
        if (user is null) return TypedResults.Unauthorized();
        var password = Subsonic.AppPasswords.New();
        user.ProtectedAppPassword = secrets.Protect(password);
        (user.MusicApp, user.MusicAppUsedAt) = (null, null);
        await db.SaveChangesAsync(ct);
        use.Forget(user.Id);
        return TypedResults.Ok(new AppPasswordResponse(password));
    }

    /// <summary>No app password: music apps can't sign in as this person.</summary>
    private static async Task<Results<NoContent, UnauthorizedHttpResult>> RemoveAppPasswordAsync(
        ClaimsPrincipal principal, StroopwafelCastDbContext db, Subsonic.MusicAppUse use, CancellationToken ct) =>
        await RemoveAppPasswordOfAsync(principal.GetUserId(), db, use, ct) ? TypedResults.NoContent() : TypedResults.Unauthorized();

    /// <summary>Removes a person's app password and its last use. False when there is no such person.</summary>
    internal static async Task<bool> RemoveAppPasswordOfAsync(Guid userId, StroopwafelCastDbContext db, Subsonic.MusicAppUse use, CancellationToken ct)
    {
        var rows = await db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(u => u.SetProperty(x => x.ProtectedAppPassword, (string?)null)
            .SetProperty(x => x.MusicApp, (string?)null).SetProperty(x => x.MusicAppUsedAt, (DateTime?)null), ct);
        use.Forget(userId);
        return rows > 0;
    }

    private static async Task<Results<Ok<MeResponse>, ValidationProblem, UnauthorizedHttpResult>> UpdateProfileAsync(
        UpdateProfileRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, SignInSettingsStore settings, Devices devices, CancellationToken ct)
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
        return TypedResults.Ok(MeResponse.From(user, await settings.GetAsync(ct), devices.IsExternal(principal)));
    }

    private static async Task<Results<Ok<MeResponse>, ValidationProblem, UnauthorizedHttpResult>> SetOwnImageAsync(
        ClaimsPrincipal principal, HttpRequest http, StroopwafelCastDbContext db, UserImages images, SignInSettingsStore settings, Devices devices, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([principal.GetUserId()], ct);
        if (user is null)
            return TypedResults.Unauthorized();
        var (hash, problem) = await UserEndpoints.ReadPictureAsync(http, images, ct);
        if (problem is not null) return problem;
        await UserEndpoints.SetPictureAsync(db, images, user, hash, ct);
        return TypedResults.Ok(MeResponse.From(user, await settings.GetAsync(ct), devices.IsExternal(principal)));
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
        UserSessions sessions, Devices devices, HttpContext http, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([principal.GetUserId()], ct);
        if (user is null)
            return TypedResults.Unauthorized();

        var errors = new Dictionary<string, string[]>();
        if (!user.HasPassword || hasher.VerifyHashedPassword(user, user.PasswordHash, request.CurrentPassword ?? "") == PasswordVerificationResult.Failed)
            errors["currentPassword"] = ["That isn't your current password."];
        UserRules.ValidatePassword(errors, request.NewPassword, "newPassword", user.Username);
        if (errors.Count > 0)
            return TypedResults.ValidationProblem(errors);

        await UserEndpoints.StorePasswordAsync(user, request.NewPassword, db, hasher, sessions, devices, Devices.Of(principal), ct);
        await UserEndpoints.SignInAgainAsync(http, user);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Password sign-in (docs/sign-in-security.md) for the web app: a cookie. The checks are <see cref="CheckPasswordAsync"/>'s.
    /// </summary>
    private static async Task<Results<Ok<MeResponse>, ProblemHttpResult>> Login(
        LoginRequest request, StroopwafelCastDbContext db, IPasswordHasher<User> hasher, HttpContext http, HomeNetwork homeNetwork,
        SignInGuard guard, KnownDevices knownDevices, SignInSettingsStore settingsStore, TwoFactor twoFactor, UserSessions sessions,
        Devices devices, OidcSettingsStore provider, IDataProtectionProvider protection, ILoggerFactory loggers, CancellationToken ct)
    {
        var log = SignInLog.Of(loggers);
        var link = request.LinkProvider ? await OidcEndpoints.PendingAsync(http, provider, protection, ct) : null;
        if (request.LinkProvider && link is null)
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: LinkExpired);
        var check = await CheckPasswordAsync(request.Username, request.Password, request.Code, db, hasher, http, homeNetwork, guard,
            knownDevices, settingsStore, twoFactor, sessions, log, ct);
        if (check.User is not { } user) return check.Problem!;
        if (link is not null && !await OidcEndpoints.LinkPersonAsync(db, user, link, log, ct))
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: LinkTaken);
        OidcEndpoints.ForgetPending(http);

        // Signing in again on a device that is signed in: the old session ends with its cookie.
        if (Devices.Of(http.User) is { } before) await devices.EndAsync(http.User.GetUserId(), before, ct);
        var device = await devices.AddAsync(http, user.Id, SignInMethod.Password, isNew: !knownDevices.Knows(http, user.Id), ct);
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, ClaimsPrincipalExtensions.CreatePrincipal(user, device),
            new AuthenticationProperties { IsPersistent = request.RememberMe });
        log.LogInformation("Signed {Username} in from {Address} ({Where})", user.Username, check.Address, SignInLog.Where(check.AtHome));
        return TypedResults.Ok(MeResponse.From(user, await settingsStore.GetAsync(ct)));
    }

    /// <summary>
    /// Password sign-in for the phone app (docs/phone-app.md): a token it sends as <c>Authorization: Bearer</c>, under
    /// the same rules and answers as <see cref="Login"/>.
    /// </summary>
    private static async Task<Results<Ok<TokenResponse>, ProblemHttpResult>> IssueTokenAsync(
        TokenRequest request, StroopwafelCastDbContext db, IPasswordHasher<User> hasher, HttpContext http, HomeNetwork homeNetwork,
        SignInGuard guard, KnownDevices knownDevices, SignInSettingsStore settingsStore, TwoFactor twoFactor, UserSessions sessions,
        AppTokens tokens, Devices devices, OidcSettingsStore provider, AppSignIns appSignIns, ILoggerFactory loggers, CancellationToken ct)
    {
        var log = SignInLog.Of(loggers);
        var link = request.LinkCode is null ? null : await OidcEndpoints.PendingAsync(request, provider, appSignIns, ct);
        if (request.LinkCode is not null && link is null)
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: LinkExpired);
        var check = await CheckPasswordAsync(request.Username, request.Password, request.Code, db, hasher, http, homeNetwork, guard,
            knownDevices, settingsStore, twoFactor, sessions, log, ct);
        if (check.User is not { } user) return check.Problem!;
        // The app can't set it up: a token would only get 403s.
        var settings = await settingsStore.GetAsync(ct);
        if (TwoFactor.MustSetUp(settings, user.IsAdmin, user.HasTwoFactor)) return TwoFactorSetupMiddleware.Problem();
        if (link is not null && (!appSignIns.Use(request.LinkCode!) || !await OidcEndpoints.LinkPersonAsync(db, user, link, log, ct)))
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: LinkTaken);

        var id = await devices.AddAsync(http, user.Id, SignInMethod.Password, isNew: !knownDevices.Knows(http, user.Id), ct,
            name: AppTokens.CleanDeviceName(request.DeviceName));
        var token = await tokens.IssueAsync(user, request.DeviceName, ct, id);
        log.LogInformation("Signed {Username} in on {Device} from {Address} ({Where}) in the app", user.Username,
            AppTokens.CleanDeviceName(request.DeviceName) is { Length: > 0 } device ? device : "a phone", check.Address,
            SignInLog.Where(check.AtHome));
        return TypedResults.Ok(new TokenResponse(token, MeResponse.From(user, settings)));
    }

    private sealed record PasswordCheck(User? User, ProblemHttpResult? Problem, bool AtHome, string Address);

    /// <summary>
    /// A password sign-in's checks, the web's and the app's alike. Away from home: only over HTTPS, not while the account
    /// is paused (<see cref="SignInGuard"/>, unless this device signed in as it before), and administrators only when
    /// Administration → Users → Security allows it from anywhere. A refused administrator hears exactly what a wrong password
    /// hears, so a right guess isn't given away; the log says why. On success the user's sign-in is recorded and the
    /// device remembered (<see cref="KnownDevices"/>); the caller signs them in.
    /// </summary>
    private static async Task<PasswordCheck> CheckPasswordAsync(string? username, string? password, string? code, StroopwafelCastDbContext db,
        IPasswordHasher<User> hasher, HttpContext http, HomeNetwork homeNetwork, SignInGuard guard, KnownDevices knownDevices,
        SignInSettingsStore settingsStore, TwoFactor twoFactor, UserSessions sessions, ILogger log, CancellationToken ct)
    {
        var atHome = homeNetwork.IsHome(http);
        var address = HomeNetwork.AddressOf(http);
        if (!atHome && !http.Request.IsHttps)
            return new(null, TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: HttpsNeeded), atHome, address);

        var name = SignInLog.Name(username);
        var normalized = User.Normalize(username ?? "");
        var user = await db.Users.SingleOrDefaultAsync(u => u.NormalizedUsername == normalized, ct);
        var exempt = atHome || (user is not null && knownDevices.Knows(http, user.Id));

        if (!exempt && guard.PausedUntil(normalized) is not null)
        {
            guard.Fail(normalized, name, address, atHome, SignInVia.Password, counted: false, paused: true);
            log.LogWarning("Sign-in failed for {Username} from {Address} ({Where})", name, address, SignInLog.Where(atHome, paused: true));
            return new(null, TypedResults.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: Paused), atHome, address);
        }

        PasswordVerificationResult result;
        if (user is not { HasPassword: true })
        {
            hasher.VerifyHashedPassword(DummyUser, DummyHash.Value, password ?? "");
            result = PasswordVerificationResult.Failed;
        }
        else
        {
            result = hasher.VerifyHashedPassword(user, user.PasswordHash, password ?? "");
        }

        var settings = await settingsStore.GetAsync(ct);
        var adminsAtHomeOnly = !atHome && !settings.AdminsFromAnywhere;
        var adminsNeedTwoFactor = !atHome && settings.AdminsFromAnywhere && settings.AdminsNeedTwoFactor;
        if (user is null || result == PasswordVerificationResult.Failed || (user.IsAdmin && (adminsAtHomeOnly || (adminsNeedTwoFactor && !user.HasTwoFactor))))
        {
            if (user is not null && result != PasswordVerificationResult.Failed)
                log.LogWarning(adminsAtHomeOnly
                    ? "Refused administrator {Username} from {Address}: administrators sign in at home only (Administration → Users → Security)"
                    : "Refused administrator {Username} from {Address}: away from home, administrators need two-factor authentication (Administration → Users → Security)",
                    user.Username, address);
            var pausedUntil = guard.Fail(normalized, name, address, atHome, SignInVia.Password, counted: !exempt);
            log.LogWarning("Sign-in failed for {Username} from {Address} ({Where})", name, address, SignInLog.Where(atHome));
            if (pausedUntil is { } until)
                log.LogWarning("Paused password sign-in for {Username} from outside until {Until:u}: too many wrong passwords", name, until);
            return new(null, TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized,
                title: adminsAtHomeOnly ? "Invalid username or password. Administrators can only sign in at home."
                    : adminsNeedTwoFactor ? "Invalid username or password. Away from home, administrators need two-factor authentication."
                    : "Invalid username or password."),
                atHome, address);
        }

        if (user.HasTwoFactor && await CheckCodeAsync(user, code, db, guard, twoFactor, name, address, atHome, log, ct) is { } problem)
            return new(null, problem, atHome, address);

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
            user.PasswordHash = hasher.HashPassword(user, password!);
        user.LastLoginAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        sessions.Forget(user.Id); // turn-off-two-factor on the command line changes the database behind the cache
        knownDevices.Remember(http, user.Id);
        return new(user, null, atHome, address);
    }

    /// <summary>
    /// The second step, after the right password: null when the code is right (and used up). Wrong codes pause the
    /// account's codes, for every device: six digits are soon guessed, and whoever is here has the password.
    /// </summary>
    private static async Task<ProblemHttpResult?> CheckCodeAsync(User user, string? code, StroopwafelCastDbContext db, SignInGuard guard,
        TwoFactor twoFactor, string name, string address, bool atHome, ILogger log, CancellationToken ct)
    {
        var key = SignInGuard.CodesOf(user.NormalizedUsername);
        if (guard.PausedUntil(key) is not null)
            return TypedResults.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: CodesPaused, type: TwoFactor.CodeProblem);
        if (string.IsNullOrWhiteSpace(code))
            return TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized, title: CodeNeeded, type: TwoFactor.CodeProblem);
        if (await twoFactor.UseAsync(db, user, code, ct)) return null;

        var pausedUntil = guard.Fail(key, name, address, atHome, SignInVia.Code, counted: true);
        log.LogWarning("Sign-in failed for {Username} from {Address} ({Where}, wrong code)", name, address, SignInLog.Where(atHome));
        if (pausedUntil is { } until)
            log.LogWarning("Paused two-factor codes for {Username} until {Until:u}: too many wrong codes", name, until);
        return TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized, title: WrongCode, type: TwoFactor.CodeProblem);
    }

    public const string WrongCode = "That code isn't right.";
    private const string CodeNeeded = "Enter the code from your authenticator app.";
    private const string CodesPaused = "Too many wrong codes for this account. Try again later.";

    private const string LinkExpired = "That took too long. Sign in with the provider again.";
    private const string LinkTaken = "That account is linked to someone else here.";
    public const string HttpsNeeded = "Away from home, sign in over HTTPS.";
    private const string Paused = "Too many wrong passwords for this account. Try again later.";

    private static async Task<Results<Ok<MeResponse>, UnauthorizedHttpResult>> Me(
        ClaimsPrincipal principal, StroopwafelCastDbContext db, HttpContext http, SignInSettingsStore settings, Devices devices, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([principal.GetUserId()], ct);
        if (user is null)
        {
            // Cookie for a user that no longer exists.
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return TypedResults.Unauthorized();
        }
        return TypedResults.Ok(MeResponse.From(user, await settings.GetAsync(ct), devices.IsExternal(principal)));
    }
}
