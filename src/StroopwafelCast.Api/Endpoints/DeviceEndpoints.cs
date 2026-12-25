using System.Security.Claims;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Activity;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

/// <param name="Name">"Firefox on Windows", or what a phone app calls it; null when unknown.</param>
/// <param name="Current">The device that asks.</param>
/// <param name="EndedAt">When it was signed out; null for one that is signed in, or that went 30 days unused.</param>
public sealed record DeviceResponse(Guid Id, string? Name, DeviceKind Kind, string UserAgent, string Address, SignInMethod Method,
    bool Current, bool SignedIn, DateTime CreatedAt, DateTime LastUsedAt, DateTime? EndedAt);

/// <summary>A sign-in on a device new to that person, for a notice to administrators.</summary>
/// <param name="Mine">The administrator's own account.</param>
public sealed record NewSignIn(Guid Id, string Person, bool Mine, string? Device, string Address, DateTime At);

/// <summary>The new sign-ins whose notice an administrator closed, by their <c>Id</c>.</summary>
public sealed record SeenSignInsRequest(IReadOnlyList<Guid>? Ids);

/// <summary>Everyone's own devices, and the notices of new sign-ins for administrators (docs/devices.md).</summary>
public static class DeviceEndpoints
{
    /// <summary>The most new sign-ins at once. The web app shows them as one notice.</summary>
    private const int MaxNotices = 100;
    private static readonly TimeSpan NoticeFor = TimeSpan.FromDays(7);

    public static void MapDeviceEndpoints(this IEndpointRouteBuilder auth)
    {
        auth.MapGet("/devices", ListAsync).RequireAuthorization();
        auth.MapDelete("/devices/{id:guid}", EndAsync).RequireAuthorization();
        auth.MapGet("/sign-ins", NewSignInsAsync).RequireAuthorization(Policies.Admin);
        auth.MapPost("/sign-ins/seen", AllSeenAsync).RequireAuthorization(Policies.Admin);
        auth.MapPost("/sign-ins/{id:guid}/seen", SeenAsync).RequireAuthorization(Policies.Admin);
    }

    /// <summary>The caller's devices: signed in first, each part by last use.</summary>
    private static async Task<List<DeviceResponse>> ListAsync(ClaimsPrincipal principal, StroopwafelCastDbContext db, Devices devices, CancellationToken ct)
    {
        var (userId, current) = (principal.GetUserId(), Devices.Of(principal));
        var all = await db.Devices.AsNoTracking().Where(d => d.UserId == userId).ToListAsync(ct);
        return all.Select(d => new DeviceResponse(d.Id, NameOf(d), DeviceName.KindOf(d.UserAgent), d.UserAgent, d.Address, d.Method,
                d.Id == current, devices.IsSignedIn(d), d.CreatedAt, devices.LastUse(d), d.EndedAt))
            .OrderByDescending(d => d.Current).ThenByDescending(d => d.SignedIn).ThenByDescending(d => d.LastUsedAt).ToList();
    }

    private static async Task<Results<NoContent, NotFound>> EndAsync(Guid id, ClaimsPrincipal principal, Devices devices, CancellationToken ct) =>
        await devices.EndAsync(principal.GetUserId(), id, ct) ? TypedResults.NoContent() : TypedResults.NotFound();

    /// <summary>
    /// New sign-ins of the last days that this administrator has not closed. Not those this very device made: it signed
    /// in itself, or approved the code.
    /// </summary>
    private static async Task<List<NewSignIn>> NewSignInsAsync(
        ClaimsPrincipal principal, StroopwafelCastDbContext db, SignInSettingsStore settings, TimeProvider time, CancellationToken ct)
    {
        if ((await settings.GetAsync(ct)).Notices == NewSignInNotices.Never) return [];
        var (me, here) = (principal.GetUserId(), Devices.Of(principal));
        var since = time.GetUtcNow().UtcDateTime - NoticeFor;
        var found = await db.Devices.AsNoTracking()
            .Where(d => d.IsNew && d.CreatedAt > since && d.Id != here && (d.ApprovedBy == null || d.ApprovedBy != here)
                && db.Users.Any(u => u.Id == me && u.CreatedAt < d.CreatedAt)
                && !db.SeenSignIns.Any(s => s.UserId == me && s.DeviceId == d.Id))
            .OrderByDescending(d => d.CreatedAt).Take(MaxNotices)
            .Join(db.Users, d => d.UserId, u => u.Id, (d, u) => new { Device = d, u.DisplayName })
            .ToListAsync(ct);
        return found.OrderByDescending(f => f.Device.CreatedAt)
            .Select(f => new NewSignIn(f.Device.Id, f.DisplayName, f.Device.UserId == me, NameOf(f.Device), f.Device.Address, f.Device.CreatedAt)).ToList();
    }

    /// <summary>The administrator closed the notice: it is gone on all their devices.</summary>
    private static async Task<Results<NoContent, NotFound>> SeenAsync(Guid id, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var me = principal.GetUserId();
        if (!await db.Devices.AnyAsync(d => d.Id == id, ct)) return TypedResults.NotFound();
        await db.Database.ExecuteSqlAsync($"INSERT OR IGNORE INTO SeenSignIns (UserId, DeviceId) VALUES ({me}, {id})", ct);
        return TypedResults.NoContent();
    }

    /// <summary>The same for several at once: the web app shows them as one notice.</summary>
    private static async Task<NoContent> AllSeenAsync(SeenSignInsRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var (me, ids) = (principal.GetUserId(), request.Ids ?? []);
        foreach (var id in await db.Devices.Where(d => ids.Contains(d.Id)).Select(d => d.Id).ToListAsync(ct))
            await db.Database.ExecuteSqlAsync($"INSERT OR IGNORE INTO SeenSignIns (UserId, DeviceId) VALUES ({me}, {id})", ct);
        return TypedResults.NoContent();
    }

    private static string? NameOf(Device d) => d.Name.Length > 0 ? d.Name : DeviceName.Of(d.UserAgent);
}
