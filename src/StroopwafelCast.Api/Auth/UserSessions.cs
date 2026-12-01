using System.Collections.Concurrent;
using System.Security.Claims;
using StroopwafelCast.Api.Legacy;
using StroopwafelCast.Core.Data;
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
    public sealed record Session(string Username, bool IsAdmin, string Stamp);

    private readonly ConcurrentDictionary<Guid, Session?> _cache = new();
    private long _generation;

    public async ValueTask<Session?> GetAsync(Guid userId, CancellationToken ct)
    {
        if (_cache.TryGetValue(userId, out var cached))
            return cached;

        // A change made while this read runs must not be overwritten by what it read.
        var generation = Interlocked.Read(ref _generation);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var session = await db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new Session(u.Username, u.IsAdmin, u.SecurityStamp))
            .SingleOrDefaultAsync(ct);
        if (Interlocked.Read(ref _generation) == generation)
            _cache[userId] = session;
        return session;
    }

    public void Forget(Guid userId)
    {
        Interlocked.Increment(ref _generation);
        _cache.TryRemove(userId, out _);
    }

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

        // A role or name change shows at once; a cookie from before the rename is written again under the new name.
        var legacy = context.Properties.Items.Remove(LegacyAuth.Marker);
        if (legacy || principal.IsInRole(Roles.Admin) != session.IsAdmin || principal.Identity?.Name != session.Username)
        {
            context.ReplacePrincipal(ClaimsPrincipalExtensions.CreatePrincipal(id, session.Username, session.IsAdmin, session.Stamp));
            context.ShouldRenew = true;
        }
    }

    private static async Task RejectAsync(CookieValidatePrincipalContext context)
    {
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }
}
