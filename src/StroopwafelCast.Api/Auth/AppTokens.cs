using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Auth;

/// <summary>
/// The phone app's sign-ins (docs/phone-app.md): a password sign-in gives the app a token it sends as
/// <c>Authorization: Bearer</c>. Only the token's SHA-256 is stored (<see cref="AppSession"/>). A token follows the
/// database like a cookie: through <see cref="UserSessions"/>, a removed user or a new stamp (a new password) ends it,
/// a role or name change shows at once. It also ends after <see cref="Lifetime"/> unused. Sessions are cached, since
/// the app sends the token with every image and stream request; last use is written at most once an hour.
/// </summary>
public sealed class AppTokens(IDbContextFactory<StroopwafelCastDbContext> dbFactory, UserSessions sessions, TimeProvider clock)
{
    public const string Scheme = "AppToken";
    public const string Prefix = "swc_";
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);
    private static readonly TimeSpan WriteLastUseEvery = TimeSpan.FromHours(1);

    private sealed class Entry(Guid id, Guid userId, string stamp, DateTime lastUsedAt)
    {
        public Guid Id { get; } = id;
        public Guid UserId { get; } = userId;
        public string Stamp { get; set; } = stamp;
        public DateTime LastUsedAt { get; set; } = lastUsedAt;
    }

    private readonly ConcurrentDictionary<string, Entry> _cache = new();

    /// <summary>A new token for <paramref name="user"/>, as the app gets it (stored only as its hash).</summary>
    public async Task<string> IssueAsync(User user, string? deviceName, CancellationToken ct, Guid? id = null)
    {
        var token = Prefix + WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var now = Now;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        db.AppSessions.Add(new AppSession
        {
            Id = id ?? Guid.CreateVersion7(),
            UserId = user.Id,
            TokenHash = Hash(token),
            DeviceName = CleanDeviceName(deviceName),
            Stamp = user.SecurityStamp,
            CreatedAt = now,
            LastUsedAt = now,
        });
        await db.SaveChangesAsync(ct);
        return token;
    }

    /// <summary>Who <paramref name="token"/> signs in, or null when it's unknown, ended or expired.</summary>
    public async Task<ClaimsPrincipal?> AuthenticateAsync(string token, CancellationToken ct)
    {
        if (!token.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var hash = Hash(token);
        var key = Convert.ToHexString(hash);
        if (!_cache.TryGetValue(key, out var entry))
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var row = await db.AppSessions.AsNoTracking().SingleOrDefaultAsync(s => s.TokenHash == hash, ct);
            if (row is null) return null;
            entry = _cache.GetOrAdd(key, new Entry(row.Id, row.UserId, row.Stamp, row.LastUsedAt));
        }

        var now = Now;
        var session = await sessions.GetAsync(entry.UserId, ct);
        if (now - entry.LastUsedAt >= Lifetime || session is null || session.Stamp != entry.Stamp)
        {
            await EndAsync(key, entry.Id, ct);
            return null;
        }

        if (now - entry.LastUsedAt >= WriteLastUseEvery)
        {
            entry.LastUsedAt = now;
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            await db.AppSessions.Where(s => s.Id == entry.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastUsedAt, now), ct);
        }

        return ClaimsPrincipalExtensions.CreatePrincipal(entry.UserId, session.Username, session.IsAdmin, session.Stamp, entry.Id, Scheme);
    }

    /// <summary>Signs the app out: the token stops working at once.</summary>
    public async Task RevokeAsync(string token, CancellationToken ct)
    {
        var hash = Hash(token);
        var key = Convert.ToHexString(hash);
        _cache.TryRemove(key, out _);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.AppSessions.Where(s => s.TokenHash == hash).ExecuteDeleteAsync(ct);
    }

    /// <summary>After a password change made in the app: this token takes the new stamp and stays; the others end.</summary>
    public async Task RestampAsync(string token, string stamp, CancellationToken ct)
    {
        var hash = Hash(token);
        if (_cache.TryGetValue(Convert.ToHexString(hash), out var entry))
            entry.Stamp = stamp;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.AppSessions.Where(s => s.TokenHash == hash).ExecuteUpdateAsync(s => s.SetProperty(x => x.Stamp, stamp), ct);
    }

    /// <summary>
    /// Whether anyone uses the app with this server: a token used within <see cref="Lifetime"/>. Only then does the web
    /// offer "Open in the app" on Android (docs/phone-app.md), since the app isn't for everyone yet.
    /// </summary>
    public async Task<bool> AnyInUseAsync(CancellationToken ct)
    {
        var since = Now - Lifetime;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.AppSessions.AnyAsync(s => s.LastUsedAt > since, ct);
    }

    /// <summary>The device name as stored and logged: no control characters, at most 64.</summary>
    public static string CleanDeviceName(string? name)
    {
        var clean = string.Concat((name ?? "").Trim().Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        return clean.Length > 64 ? clean[..64] : clean;
    }

    private async Task EndAsync(string key, Guid id, CancellationToken ct)
    {
        _cache.TryRemove(key, out _);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.AppSessions.Where(s => s.Id == id).ExecuteDeleteAsync(ct);
    }

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
