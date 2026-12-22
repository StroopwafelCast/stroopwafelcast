using System.Collections.Concurrent;
using System.Security.Claims;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Libraries;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Auth;

/// <summary>
/// Checks every signed-in request against the user as the database has them now, so an admin's changes apply at once:
/// a removed user or a reset password (a new <see cref="Core.Entities.User.SecurityStamp"/>) signs the cookie out, a
/// role or name change is written into it. Users are cached (every image and stream request carries the cookie);
/// the user endpoints call <see cref="Forget"/> after each change.
/// </summary>
public sealed class UserSessions(IDbContextFactory<StroopwafelCastDbContext> dbFactory)
{
    /// <param name="Access">What they see and play; everything for administrators.</param>
    /// <param name="TwoFactor">They have two-factor authentication.</param>
    public sealed record Session(string Username, bool IsAdmin, string Stamp, LibraryAccess Access, bool TwoFactor);

    private readonly ConcurrentDictionary<Guid, Session?> _cache = new();
    private long _generation;

    public async ValueTask<Session?> GetAsync(Guid userId, CancellationToken ct)
    {
        if (_cache.TryGetValue(userId, out var cached))
            return cached;

        // A change made while this read runs must not be overwritten by what it read.
        var generation = Interlocked.Read(ref _generation);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, ct);
        var libraries = user is { IsAdmin: false, AllLibraries: false }
            ? await db.UserLibraries.Where(l => l.UserId == userId).Select(l => l.LibraryId).ToListAsync(ct)
            : null;
        var session = user is null ? null : new Session(user.Username, user.IsAdmin, user.SecurityStamp,
            user.IsAdmin ? LibraryAccess.Everything : new LibraryAccess(libraries, user.LiveTv, user.Radio, user.MaxAge, user.ShowUnrated), user.HasTwoFactor);
        if (Interlocked.Read(ref _generation) == generation)
            _cache[userId] = session;
        return session;
    }

    /// <summary>What a user sees and plays; nothing for one that's gone.</summary>
    public async ValueTask<LibraryAccess> AccessAsync(Guid userId, CancellationToken ct) =>
        (await GetAsync(userId, ct))?.Access ?? LibraryAccess.Nothing;

    /// <summary>
    /// What a request's database context sees. Nobody signed in: nothing (the Subsonic API signs in later and sets it
    /// itself). Signing in just read the user, so this comes from the cache but for a change at that very moment.
    /// </summary>
    public LibraryAccess AccessOf(ClaimsPrincipal principal)
    {
        if (principal.Identity?.IsAuthenticated != true || !Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
            return LibraryAccess.Nothing;
        return AccessAsync(id, CancellationToken.None).AsTask().GetAwaiter().GetResult();
    }

    public void Forget(Guid userId)
    {
        Interlocked.Increment(ref _generation);
        _cache.TryRemove(userId, out _);
    }

    public const string CookieName = "stroopwafelcast.auth";

    /// <summary>The cookie handler's <c>OnValidatePrincipal</c>.</summary>
    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        if (principal is null || !Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
        {
            await RejectAsync(context);
            return;
        }

        var sessions = context.HttpContext.RequestServices.GetRequiredService<UserSessions>();
        var session = await sessions.GetAsync(id, context.HttpContext.RequestAborted);
        var stamp = principal.FindFirstValue(ClaimsPrincipalExtensions.StampClaim);
        if (session is null || stamp != session.Stamp)
        {
            await RejectAsync(context);
            return;
        }

        // The device must still be signed in. A cookie from before devices were kept gets one now (docs/devices.md).
        var devices = context.HttpContext.RequestServices.GetRequiredService<Devices>();
        var ct = context.HttpContext.RequestAborted;
        var known = Devices.Of(principal);
        var device = known ?? Devices.IdOfOldCookie(context.HttpContext.Request.Cookies[CookieName] ?? "");
        if (known is null)
            await devices.AddAsync(context.HttpContext, id, Core.Entities.SignInMethod.Unknown, isNew: false, ct, device);
        if (!await devices.UseAsync(context.HttpContext, device, id, ct))
        {
            await RejectAsync(context);
            return;
        }

        // A role or name change shows at once.
        if (known is null || principal.IsInRole(Roles.Admin) != session.IsAdmin || principal.Identity?.Name != session.Username)
        {
            context.ReplacePrincipal(ClaimsPrincipalExtensions.CreatePrincipal(id, session.Username, session.IsAdmin, session.Stamp, device));
            context.ShouldRenew = true;
        }
    }

    private static async Task RejectAsync(CookieValidatePrincipalContext context)
    {
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }
}
