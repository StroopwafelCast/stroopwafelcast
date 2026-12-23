using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Api.Auth.Oidc;
using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Api.Endpoints;

/// <param name="Redirect">The page to open afterwards.</param>
public sealed record ProviderSignInRequest(string? Redirect = null, bool RememberMe = true);

/// <param name="Password">One's own: an open session isn't enough to add a way in.</param>
public sealed record ProviderLinkRequest(string Password, string? Redirect = null);

/// <param name="Url">Where the browser goes now.</param>
public sealed record ProviderSignInResponse(string Url);

/// <param name="Provider">What the provider is called, or null when there is none.</param>
/// <param name="LinkedAs">One's name there; null when the account isn't linked to it.</param>
public sealed record MyProviderResponse(string? Provider, string? LinkedAs, bool HasPassword);

/// <param name="Name">Who the provider signed in and nobody here is linked to, or null.</param>
public sealed record PendingLinkResponse(string? Name);

/// <param name="HasSecret">The secret itself is never given.</param>
public sealed record ProviderSettingsResponse(string Preset, string Name, string Issuer, string ClientId, bool HasSecret);

/// <param name="ClientSecret">Left out keeps it, empty removes it.</param>
public sealed record ProviderSettingsRequest(string Preset, string Name, string Issuer, string ClientId, string? ClientSecret = null);

/// <summary>
/// Signing in through an OpenID Connect provider (docs/sign-in-provider.md). The page asks where to go and goes there;
/// the provider sends the browser to <c>/callback</c>, which signs it in and opens the page asked for, or the sign-in
/// page with <c>?provider=</c> and what went wrong.
/// </summary>
public static class OidcEndpoints
{
    public const string CallbackPath = "/api/auth/provider/callback";
    private const string CookieName = "stroopwafelcast.provider";
    private const string CookiePath = "/api/auth/provider";
    private static readonly TimeSpan AttemptLifetime = TimeSpan.FromMinutes(15);
    // Someone refused as not linked, until they sign in with their password. All of /api/auth: signing in reads it.
    private const string PendingCookieName = "stroopwafelcast.provider-link";
    private const string PendingCookiePath = "/api/auth";
    private static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(10);

    private sealed record Kept(OidcAttempt Attempt, string Redirect, bool RememberMe, Guid? Link);

    public static void MapOidcEndpoints(this IEndpointRouteBuilder auth)
    {
        auth.MapPost("/provider", StartAsync).AllowAnonymous().RequireRateLimiting(AuthEndpoints.LoginRateLimitPolicy);
        auth.MapGet("/provider/callback", CallbackAsync).AllowAnonymous().ExcludeFromDescription();
        auth.MapGet("/provider/pending", async (HttpContext http, OidcSettingsStore store, IDataProtectionProvider protection, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return new PendingLinkResponse(await PendingAsync(http, store, protection, ct) is { } person ? NameOf(person) : null);
        }).AllowAnonymous();
        auth.MapDelete("/provider/pending", (HttpContext http) =>
        {
            ForgetPending(http);
            return TypedResults.NoContent();
        }).AllowAnonymous();
        auth.MapGet("/me/provider", MineAsync).RequireAuthorization();
        auth.MapPost("/me/provider", LinkAsync).RequireAuthorization().RequireRateLimiting(AuthEndpoints.LoginRateLimitPolicy);
        auth.MapDelete("/me/provider", UnlinkAsync).RequireAuthorization();
    }

    public static void MapOidcAdminEndpoints(this IEndpointRouteBuilder admin)
    {
        // The settings are always wrapped: an answer of just null has no type in the web app.
        admin.MapGet("/provider", async (OidcSettingsStore store, CancellationToken ct) => new ProviderSettings(Of(await store.GetAsync(ct))));
        admin.MapPut("/provider", SaveAsync);
        admin.MapDelete("/provider", async (OidcSettingsStore store, CancellationToken ct) =>
        {
            await store.SaveAsync(null, ct);
            return TypedResults.NoContent();
        });
    }

    public sealed record ProviderSettings(ProviderSettingsResponse? Provider);

    private static ProviderSettingsResponse? Of(OidcSettings? s) =>
        s is null ? null : new(s.Preset, s.Name, s.Issuer, s.ClientId, s.ProtectedSecret is not null);

    /// <summary>Saves the provider once it answers: a wrong address shows here and not at the next sign-in.</summary>
    private static async Task<Results<Ok<ProviderSettingsResponse>, ValidationProblem>> SaveAsync(
        ProviderSettingsRequest request, OidcSettingsStore store, OidcClient client, ISecretProtector secrets, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var name = (request.Name ?? "").Trim();
        var issuer = (request.Issuer ?? "").Trim();
        var clientId = (request.ClientId ?? "").Trim();
        if (name.Length is 0 or > 40) errors["name"] = ["1 to 40 characters."];
        if (issuer.Length > 500 || !OidcClient.IsWeb(issuer)) errors["issuer"] = ["An address that starts with https:// or http://."];
        if (clientId.Length is 0 or > 255) errors["clientId"] = ["Enter the client ID."];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);
        try
        {
            issuer = await client.CheckAsync(issuer, ct);
        }
        catch (OidcException ex)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["issuer"] = [ex.Message] });
        }
        var secret = request.ClientSecret is null ? (await store.GetAsync(ct))?.ProtectedSecret
            : request.ClientSecret.Trim() is { Length: > 0 } typed ? secrets.Protect(typed) : null;
        var settings = new OidcSettings(request.Preset ?? "", name, issuer, clientId, secret);
        await store.SaveAsync(settings, ct);
        return TypedResults.Ok(Of(settings)!);
    }

    private static async Task<Results<Ok<ProviderSignInResponse>, ProblemHttpResult>> StartAsync(ProviderSignInRequest request, HttpContext http,
        HomeNetwork homeNetwork, OidcSettingsStore store, OidcClient client, IDataProtectionProvider protection, ILoggerFactory loggers, CancellationToken ct)
    {
        if (!homeNetwork.IsHome(http) && !http.Request.IsHttps)
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: AuthEndpoints.HttpsNeeded);
        return await GoAsync(http, store, client, protection, loggers, LocalPage(request.Redirect), request.RememberMe, null, ct);
    }

    private static async Task<Results<Ok<ProviderSignInResponse>, ValidationProblem, ProblemHttpResult, UnauthorizedHttpResult>> LinkAsync(
        ProviderLinkRequest request, ClaimsPrincipal principal, HttpContext http, StroopwafelCastDbContext db, IPasswordHasher<User> hasher,
        OidcSettingsStore store, OidcClient client, IDataProtectionProvider protection, ILoggerFactory loggers, CancellationToken ct)
    {
        if (await db.Users.FindAsync([principal.GetUserId()], ct) is not { } user) return TypedResults.Unauthorized();
        if (!user.HasPassword || hasher.VerifyHashedPassword(user, user.PasswordHash, request.Password ?? "") == PasswordVerificationResult.Failed)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["password"] = ["That isn't your password."] });
        var answer = await GoAsync(http, store, client, protection, loggers, LocalPage(request.Redirect), false, user.Id, ct);
        return answer.Result is ProblemHttpResult problem ? problem : (Ok<ProviderSignInResponse>)answer.Result;
    }

    private static async Task<Results<Ok<ProviderSignInResponse>, ProblemHttpResult>> GoAsync(HttpContext http, OidcSettingsStore store, OidcClient client,
        IDataProtectionProvider protection, ILoggerFactory loggers, string redirect, bool rememberMe, Guid? link, CancellationToken ct)
    {
        if (await store.GetAsync(ct) is not { } settings)
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "This server has no sign-in provider.");
        try
        {
            var (url, attempt) = await client.StartAsync(settings, $"{http.Request.Scheme}://{http.Request.Host}{CallbackPath}", ct);
            var kept = Protector(protection).Protect(JsonSerializer.Serialize(new Kept(attempt, redirect, rememberMe, link)), AttemptLifetime);
            http.Response.Cookies.Append(CookieName, kept, CookieOptions(http, AttemptLifetime));
            ForgetPending(http);
            return TypedResults.Ok(new ProviderSignInResponse(url));
        }
        catch (OidcException ex)
        {
            SignInLog.Of(loggers).LogWarning("Sign-in through {Provider} doesn't work: {Problem}", settings.Name, ex.Message);
            return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: $"{settings.Name} can't be reached. Try again later.");
        }
    }

    private static async Task<RedirectHttpResult> CallbackAsync(string? code, string? state, string? error, [FromQuery(Name = "error_description")] string? description, string? iss, HttpContext http,
        StroopwafelCastDbContext db, HomeNetwork homeNetwork, OidcSettingsStore store, OidcClient client, SignInSettingsStore signIn,
        IDataProtectionProvider protection, KnownDevices knownDevices, Devices devices, UserSessions sessions, ILoggerFactory loggers, CancellationToken ct)
    {
        var log = SignInLog.Of(loggers);
        var kept = Read(http, protection);
        http.Response.Cookies.Append(CookieName, "", CookieOptions(http, TimeSpan.Zero)); // once
        http.Response.Headers.CacheControl = "no-store";

        if (await store.GetAsync(ct) is not { } settings || kept is null || state != kept.Attempt.State)
            return Back(kept, "expired");
        if (error is not null || string.IsNullOrEmpty(code) || (iss is not null && iss != settings.Issuer))
        {
            log.LogWarning("Sign-in through {Provider} didn't finish: {Problem}", settings.Name, SignInLog.Name(error is null ? "no code" : $"{error} {description}"));
            return Back(kept, error == "access_denied" ? "denied" : "failed");
        }

        OidcPerson person;
        try
        {
            person = await client.FinishAsync(settings, kept.Attempt, code, ct);
        }
        catch (OidcException ex)
        {
            log.LogWarning("Sign-in through {Provider} doesn't work: {Problem}", settings.Name, ex.Message);
            return Back(kept, "failed");
        }

        if (kept.Link is { } link)
        {
            // The one who started linking, still signed in here.
            if (http.User.Identity?.IsAuthenticated != true || http.User.GetUserId() != link || await db.Users.FindAsync([link], ct) is not { } mine)
                return Back(kept, "expired");
            return Back(kept, await LinkPersonAsync(db, mine, person, log, ct) ? "linked" : "taken");
        }

        var atHome = homeNetwork.IsHome(http);
        var address = HomeNetwork.AddressOf(http);
        var user = await FindAsync(db, person, ct);
        if (user is null)
        {
            log.LogWarning("Refused {Person} of {Provider} from {Address} ({Where}): not linked to an account", SignInLog.Name(person.Username ?? person.Subject),
                settings.Name, address, SignInLog.Where(atHome));
            http.Response.Cookies.Append(PendingCookieName, PendingProtector(protection).Protect(JsonSerializer.Serialize(person), PendingLifetime),
                PendingCookieOptions(http, PendingLifetime));
            return Back(kept, "not-linked");
        }
        if (user.IsAdmin && !atHome && !(await signIn.GetAsync(ct)).AdminsFromAnywhere)
        {
            log.LogWarning("Refused administrator {Username} from {Address}: administrators sign in at home only (Administration → Users → Security)", user.Username, address);
            return Back(kept, "at-home");
        }

        user.OidcName = NameOf(person);
        user.LastLoginAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        sessions.Forget(user.Id);
        if (Devices.Of(http.User) is { } before) await devices.EndAsync(http.User.GetUserId(), before, ct);
        var device = await devices.AddAsync(http, user.Id, SignInMethod.Provider, isNew: !knownDevices.Knows(http, user.Id), ct, external: true);
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, ClaimsPrincipalExtensions.CreatePrincipal(user, device),
            new AuthenticationProperties { IsPersistent = kept.RememberMe });
        knownDevices.Remember(http, user.Id);
        log.LogInformation("Signed {Username} in from {Address} ({Where}) through {Provider}", user.Username, address, SignInLog.Where(atHome), settings.Name);
        return TypedResults.Redirect(kept.Redirect);
    }

    /// <summary>
    /// The account linked to this person. The first time, the one with their username, which is linked from then on: only
    /// an account without administrator rights that no one of this provider has, because at some providers people choose
    /// their own username.
    /// </summary>
    private static async Task<User?> FindAsync(StroopwafelCastDbContext db, OidcPerson person, CancellationToken ct)
    {
        if (await db.Users.SingleOrDefaultAsync(u => u.OidcIssuer == person.Issuer && u.OidcSubject == person.Subject, ct) is { } linked) return linked;
        if (person.Username is null) return null;
        var normalized = User.Normalize(person.Username);
        // A link to a provider this server had before doesn't count.
        var user = await db.Users.SingleOrDefaultAsync(u => u.NormalizedUsername == normalized && !u.IsAdmin && (u.OidcIssuer == null || u.OidcIssuer != person.Issuer), ct);
        return user is not null && await StoreLinkAsync(db, user, person, ct) ? user : null;
    }

    /// <summary>
    /// Who the provider just signed in in this browser without an account here. Only a request that asks for it links
    /// them: on a shared computer it can be someone else than the one who types a password.
    /// </summary>
    internal static async Task<OidcPerson?> PendingAsync(HttpContext http, OidcSettingsStore store, IDataProtectionProvider protection, CancellationToken ct)
    {
        if (http.Request.Cookies[PendingCookieName] is not { Length: > 0 } value || await store.GetAsync(ct) is not { } settings) return null;
        try
        {
            var person = JsonSerializer.Deserialize<OidcPerson>(PendingProtector(protection).Unprotect(value));
            return person?.Issuer == settings.Issuer ? person : null;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            return null;
        }
    }

    internal static void ForgetPending(HttpContext http)
    {
        if (http.Request.Cookies.ContainsKey(PendingCookieName))
            http.Response.Cookies.Append(PendingCookieName, "", PendingCookieOptions(http, TimeSpan.Zero));
    }

    /// <summary>False when another account is linked to this person.</summary>
    internal static async Task<bool> LinkPersonAsync(StroopwafelCastDbContext db, User user, OidcPerson person, ILogger log, CancellationToken ct)
    {
        if (!await StoreLinkAsync(db, user, person, ct)) return false;
        log.LogInformation("Linked {Username} to {Person} at the sign-in provider", user.Username, NameOf(person));
        return true;
    }

    /// <summary>False when another account is linked to this person.</summary>
    private static async Task<bool> StoreLinkAsync(StroopwafelCastDbContext db, User user, OidcPerson person, CancellationToken ct)
    {
        if (await db.Users.AnyAsync(u => u.OidcIssuer == person.Issuer && u.OidcSubject == person.Subject && u.Id != user.Id, ct)) return false;
        (user.OidcIssuer, user.OidcSubject, user.OidcName) = (person.Issuer, person.Subject, NameOf(person));
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            return false; // two at once: the unique index decides
        }
    }

    private static string NameOf(OidcPerson person) => SignInLog.Name(person.Username ?? person.Subject);

    private static async Task<Results<Ok<MyProviderResponse>, UnauthorizedHttpResult>> MineAsync(
        ClaimsPrincipal principal, StroopwafelCastDbContext db, OidcSettingsStore store, CancellationToken ct)
    {
        if (await db.Users.FindAsync([principal.GetUserId()], ct) is not { } user) return TypedResults.Unauthorized();
        var settings = await store.GetAsync(ct);
        return TypedResults.Ok(new MyProviderResponse(settings?.Name, settings is not null && user.OidcIssuer == settings.Issuer ? user.OidcName : null, user.HasPassword));
    }

    private static async Task<Results<NoContent, ProblemHttpResult, UnauthorizedHttpResult>> UnlinkAsync(
        ClaimsPrincipal principal, StroopwafelCastDbContext db, ILoggerFactory loggers, CancellationToken ct)
    {
        if (await db.Users.FindAsync([principal.GetUserId()], ct) is not { } user) return TypedResults.Unauthorized();
        if (!user.HasPassword)
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Without a password, this is your only way to sign in.");
        await RemoveLinkAsync(db, user, loggers, ct);
        return TypedResults.NoContent();
    }

    internal static async Task RemoveLinkAsync(StroopwafelCastDbContext db, User user, ILoggerFactory loggers, CancellationToken ct)
    {
        (user.OidcIssuer, user.OidcSubject, user.OidcName) = (null, null, null);
        await db.SaveChangesAsync(ct);
        SignInLog.Of(loggers).LogInformation("Unlinked {Username} from the sign-in provider", user.Username);
    }

    /// <summary>To the page that shows what happened: the one linking started on, or the sign-in page.</summary>
    private static RedirectHttpResult Back(Kept? kept, string result)
    {
        if (kept?.Link is not null) return TypedResults.Redirect(QueryHelpers.AddQueryString(kept.Redirect, "provider", result));
        var login = QueryHelpers.AddQueryString("/login", "provider", result);
        return TypedResults.Redirect(kept is null or { Redirect: "/" } ? login : QueryHelpers.AddQueryString(login, "redirect", kept.Redirect));
    }

    /// <summary>A page of this app, never another site ("//host", "/\host").</summary>
    public static string LocalPage(string? page) =>
        page is { Length: > 0 and <= 2000 } && page[0] == '/' && !(page.Length > 1 && page[1] is '/' or '\\') && !page.Any(char.IsControl)
        && !page.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) ? page : "/";

    private static ITimeLimitedDataProtector Protector(IDataProtectionProvider protection) =>
        protection.CreateProtector("StroopwafelCast.ProviderSignIn.v1").ToTimeLimitedDataProtector();

    private static ITimeLimitedDataProtector PendingProtector(IDataProtectionProvider protection) =>
        protection.CreateProtector("StroopwafelCast.ProviderPendingLink.v1").ToTimeLimitedDataProtector();

    private static CookieOptions PendingCookieOptions(HttpContext http, TimeSpan age) => new()
    {
        HttpOnly = true, SameSite = SameSiteMode.Strict, Secure = http.Request.IsHttps, IsEssential = true, Path = PendingCookiePath, MaxAge = age,
    };

    private static Kept? Read(HttpContext http, IDataProtectionProvider protection)
    {
        if (http.Request.Cookies[CookieName] is not { Length: > 0 } value) return null;
        try
        {
            return JsonSerializer.Deserialize<Kept>(Protector(protection).Unprotect(value));
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            return null;
        }
    }

    // Lax: the provider's redirect back is a navigation from another site.
    private static CookieOptions CookieOptions(HttpContext http, TimeSpan age) => new()
    {
        HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = http.Request.IsHttps, IsEssential = true, Path = CookiePath, MaxAge = age,
    };
}
