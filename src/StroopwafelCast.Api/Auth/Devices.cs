using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Api.Auth;

/// <summary>
/// The devices people are signed in on (docs/devices.md): each sign-in adds a <see cref="Device"/>, every request checks
/// that its device is still signed in, and signing one out ends its cookie or token at once. Cached, since every image
/// and stream request asks; last use is written at most once an hour, and a new address at most once a minute.
/// </summary>
public sealed class Devices(IDbContextFactory<StroopwafelCastDbContext> dbFactory, HomeNetwork homeNetwork, SignInSettingsStore settings, TimeProvider time)
{
    /// <summary>The device a cookie or token belongs to.</summary>
    public const string Claim = "stroopwafelcast:device";
    /// <summary>A session ends after this long unused (the cookie's and the token's lifetime).</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);
    /// <summary>A device stays in the list for this long after its last use, signed out or not.</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromDays(365);
    private static readonly TimeSpan WriteUseEvery = TimeSpan.FromHours(1);
    private static readonly TimeSpan WriteAddressEvery = TimeSpan.FromMinutes(1);

    private sealed class Entry(Device device)
    {
        public Guid UserId { get; } = device.UserId;
        public bool External { get; } = device.External;
        public string Address = device.Address;
        public string UserAgent = device.UserAgent;
        public DateTime LastUsedAt = device.LastUsedAt;
        public DateTime WrittenAt = device.LastUsedAt;
        public volatile bool Ended = device.EndedAt is not null;
    }

    private readonly ConcurrentDictionary<Guid, Entry> _cache = new();

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>The device of this request, or null when nobody is signed in.</summary>
    public static Guid? Of(ClaimsPrincipal principal) => Guid.TryParse(principal.FindFirstValue(Claim), out var id) ? id : null;

    /// <summary>The id for a cookie from before devices were kept: always the same one, so a copy of it ends with it.</summary>
    public static Guid IdOfOldCookie(string cookie) => new(SHA256.HashData(Encoding.UTF8.GetBytes(cookie)).AsSpan(0, 16));

    /// <summary>
    /// Adds the device a request signs in on. Nothing changes when it is there already. <paramref name="isNew"/>: this person
    /// had not signed in on it before, so administrators get a notice, if the settings ask for one.
    /// </summary>
    public async Task<Guid> AddAsync(HttpContext http, Guid userId, SignInMethod method, bool isNew, CancellationToken ct,
        Guid? id = null, string name = "", Guid? approvedBy = null, bool external = false)
    {
        var now = Now;
        // Decided now: its address changes later, when it is used somewhere else.
        var notice = isNew && (await settings.GetAsync(ct)).Notices switch
        {
            NewSignInNotices.Always => true,
            NewSignInNotices.Never => false,
            _ => !homeNetwork.IsHome(http),
        };
        var device = new Device
        {
            Id = id ?? Guid.CreateVersion7(), UserId = userId, Name = name, UserAgent = UserAgentOf(http), Address = HomeNetwork.AddressOf(http),
            Method = method, ApprovedBy = approvedBy, External = external, IsNew = notice, CreatedAt = now, LastUsedAt = now,
        };
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // Several requests at once with the same old cookie each add its device. SQLite skips the ones after the first:
        // EF Core would log an error for each before it could be caught.
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO Devices (Id, UserId, Name, UserAgent, Address, Method, ApprovedBy, External, IsNew, CreatedAt, LastUsedAt)
            VALUES ({device.Id}, {device.UserId}, {device.Name}, {device.UserAgent}, {device.Address}, {device.Method.ToString()},
                    {device.ApprovedBy}, {device.External}, {device.IsNew}, {device.CreatedAt}, {device.LastUsedAt})
            ON CONFLICT (Id) DO NOTHING
            """, ct);
        return device.Id;
    }

    /// <summary>Whether the device is signed in as this person. Notes that it is used now.</summary>
    public async ValueTask<bool> UseAsync(HttpContext http, Guid id, Guid userId, CancellationToken ct)
    {
        if (!_cache.TryGetValue(id, out var entry))
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            if (await db.Devices.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, ct) is not { } device) return false;
            entry = _cache.GetOrAdd(id, new Entry(device));
            // Signed out while it was read.
            if (!entry.Ended && await db.Devices.AnyAsync(d => d.Id == id && d.EndedAt != null, ct)) entry.Ended = true;
        }
        if (entry.Ended || entry.UserId != userId) return false;

        var (now, address, agent) = (Now, HomeNetwork.AddressOf(http), UserAgentOf(http));
        bool write;
        lock (entry)
        {
            var since = now - entry.WrittenAt;
            write = since >= WriteUseEvery || (since >= WriteAddressEvery && (entry.Address != address || entry.UserAgent != agent));
            entry.LastUsedAt = now;
            if (write) (entry.WrittenAt, entry.Address, entry.UserAgent) = (now, address, agent);
        }
        if (write)
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            await db.Devices.Where(d => d.Id == id).ExecuteUpdateAsync(d => d.SetProperty(x => x.LastUsedAt, now)
                .SetProperty(x => x.Address, address).SetProperty(x => x.UserAgent, agent), ct);
        }
        return true;
    }

    /// <summary>
    /// Whether the sign-in provider answers for this session (<see cref="Device.External"/>). In the cache: the request's
    /// own check (<see cref="UseAsync"/>) put it there.
    /// </summary>
    public bool IsExternal(ClaimsPrincipal principal) => Of(principal) is { } id && IsExternal(id);
    public bool IsExternal(Guid id) => _cache.TryGetValue(id, out var entry) && entry.External;

    /// <summary>When it was last used, to the minute for a device in use now.</summary>
    public DateTime LastUse(Device device) =>
        _cache.TryGetValue(device.Id, out var entry) && entry.LastUsedAt > device.LastUsedAt ? entry.LastUsedAt : device.LastUsedAt;

    public bool IsSignedIn(Device device) => device.EndedAt is null && Now - LastUse(device) < Lifetime;

    /// <summary>Signs one device of this person out. False when it is not theirs, or was signed out before.</summary>
    public async Task<bool> EndAsync(Guid userId, Guid id, CancellationToken ct) => await EndAsync(d => d.UserId == userId && d.Id == id, ct) > 0;

    /// <summary>Signs this person out everywhere, but for the device <paramref name="keep"/>.</summary>
    public Task<int> EndAllAsync(Guid userId, Guid? keep, CancellationToken ct) => EndAsync(d => d.UserId == userId && d.Id != keep, ct);

    private async Task<int> EndAsync(System.Linq.Expressions.Expression<Func<Device, bool>> which, CancellationToken ct)
    {
        var now = Now;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var ids = await db.Devices.Where(which).Where(d => d.EndedAt == null).Select(d => d.Id).ToListAsync(ct);
        await db.Devices.Where(d => ids.Contains(d.Id)).ExecuteUpdateAsync(d => d.SetProperty(x => x.EndedAt, now), ct);
        foreach (var id in ids)
            if (_cache.TryGetValue(id, out var entry)) entry.Ended = true;
        await db.AppSessions.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync(ct);
        return ids.Count;
    }

    /// <summary>Removes the devices last used more than <see cref="KeptFor"/> ago: their sessions expired long before.</summary>
    public async Task<int> RemoveOldAsync(CancellationToken ct)
    {
        var before = Now - KeptFor;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Devices.Where(d => d.LastUsedAt < before).ExecuteDeleteAsync(ct);
    }

    private static string UserAgentOf(HttpContext http)
    {
        var agent = string.Concat(http.Request.Headers.UserAgent.ToString().Select(c => char.IsControl(c) ? ' ' : c));
        return agent.Length > 512 ? agent[..512] : agent;
    }
}
