using System.Security.Claims;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.Metadata;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StroopwafelCast.Api.Infrastructure;

namespace StroopwafelCast.Api.Endpoints;

/// <param name="ImageHash">Their picture's version (<c>/api/users/{id}/image?v=…</c>), or null without one.</param>
/// <param name="TwoFactor">They have two-factor authentication.</param>
/// <param name="HasPassword">Without one they sign in through the sign-in provider only.</param>
/// <param name="LinkedAs">Their name at the sign-in provider, or null when they aren't linked to one.</param>
public sealed record UserResponse(Guid Id, string Username, string DisplayName, bool IsAdmin, DateTime CreatedAt, DateTime? LastLoginAt,
    string? ImageHash, UserAccess Access, bool TwoFactor, bool HasPassword, string? LinkedAs)
{
    public static UserResponse From(User user, IEnumerable<Guid> libraries) =>
        new(user.Id, user.Username, user.DisplayName, user.IsAdmin, user.CreatedAt, user.LastLoginAt, user.ImageHash,
            new UserAccess(user.AllLibraries, user.AllLibraries ? [] : libraries.ToList(), user.LiveTv, user.Radio,
                user.MaxAge, user.ShowUnrated), user.HasTwoFactor, user.HasPassword, user.OidcName);
}

/// <summary>What a person sees and plays. Administrators have everything, whatever this says.</summary>
/// <param name="AllLibraries">Every library, also ones added later; <c>LibraryIds</c> is empty then.</param>
/// <param name="LiveTv">Channels, the guide and recordings.</param>
/// <param name="MaxAge">Films and shows for older people than this are hidden (0 to 17); null for no limit.</param>
/// <param name="ShowUnrated">With a <c>MaxAge</c>: films and shows without a rating are shown.</param>
public sealed record UserAccess(bool AllLibraries, List<Guid> LibraryIds, bool LiveTv, bool Radio, int? MaxAge = null, bool ShowUnrated = false);

/// <param name="DisplayName">The name people see; empty or left out gives the username.</param>
/// <param name="Password">Left out: they sign in through the sign-in provider only, with this username.</param>
/// <param name="Access">Left out: everything.</param>
public sealed record CreateUserRequest(string Username, string? Password, bool IsAdmin, string? DisplayName = null, UserAccess? Access = null);

/// <param name="DisplayName">The name people see; empty gives the username, left out keeps it.</param>
/// <param name="Access">Left out keeps it.</param>
public sealed record UpdateUserRequest(string Username, bool IsAdmin, string? DisplayName = null, UserAccess? Access = null);

public sealed record SetPasswordRequest(string Password);

/// <summary>
/// Administration → Users: admins add people, rename them (username and display name), give them a picture, make them
/// admin, reset their password and remove them. Everyone changes their own display name and picture (<c>AuthEndpoints</c>).
/// There's always an admin: nobody can remove themselves or change their own admin rights (only admins get here).
/// </summary>
public static class UserEndpoints
{
    public static void MapUserEndpoints(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/users").WithTags("Users").RequireAuthorization(Policies.Admin);
        group.MapGet("/", async (StroopwafelCastDbContext db, CancellationToken ct) =>
        {
            var users = await db.Users.AsNoTracking().OrderBy(u => u.CreatedAt).ToListAsync(ct);
            var libraries = (await db.UserLibraries.AsNoTracking().ToListAsync(ct)).ToLookup(l => l.UserId, l => l.LibraryId);
            return users.Select(u => UserResponse.From(u, libraries[u.Id])).ToList();
        });
        group.MapPost("/", CreateAsync);
        group.MapPut("/{id:guid}", UpdateAsync);
        group.MapPut("/{id:guid}/password", SetPasswordAsync);
        group.MapDelete("/{id:guid}/devices", SignOutDevicesAsync);
        // For someone without their phone and recovery codes; one's own goes through /api/auth/me/two-factor.
        group.MapDelete("/{id:guid}/two-factor", TurnOffTwoFactorAsync);
        group.MapDelete("/{id:guid}/provider", UnlinkAsync);
        group.MapDelete("/{id:guid}", DeleteAsync);
        // The picture itself as the body (any picture Skia reads); the client sends the file as is.
        group.MapPut("/{id:guid}/image", SetImageAsync).ExcludeFromDescription();
        group.MapDelete("/{id:guid}/image", RemoveImageAsync);
        // Everyone signed in sees people's pictures (the top bar, and later wherever people show).
        api.MapGet("/users/{id:guid}/image", ImageAsync).WithTags("Users").RequireAuthorization().ExcludeFromDescription();
    }

    private static async Task<Results<Ok<UserResponse>, ValidationProblem>> CreateAsync(
        CreateUserRequest request, StroopwafelCastDbContext db, IPasswordHasher<User> hasher,
        Auth.Oidc.OidcSettingsStore provider, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        UserRules.ValidateUsername(errors, request.Username);
        // An administrator is never matched by username, so without a password they could never sign in.
        var passwordless = string.IsNullOrEmpty(request.Password) && !request.IsAdmin && await provider.GetAsync(ct) is not null;
        if (!passwordless) UserRules.ValidatePassword(errors, request.Password, "password", request.Username);
        UserRules.ValidateDisplayName(errors, request.DisplayName);
        ValidateAccess(errors, request.Access);
        if (errors.Count > 0)
            return TypedResults.ValidationProblem(errors);

        var username = request.Username.Trim();
        var user = new User
        {
            Username = username, NormalizedUsername = User.Normalize(username), DisplayName = request.DisplayName?.Trim() ?? "",
            IsAdmin = request.IsAdmin,
        };
        if (!passwordless) user.PasswordHash = hasher.HashPassword(user, request.Password!);
        db.Users.Add(user);
        if (request.Access is { } access) await SetAccessAsync(db, user, access, ct);
        if (!await SaveUniqueAsync(db, user, ct))
            return NameTaken();
        return TypedResults.Ok(await ResponseAsync(db, user, ct));
    }

    private static async Task<Results<Ok<UserResponse>, ValidationProblem, NotFound>> UpdateAsync(
        Guid id, UpdateUserRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, UserSessions sessions, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([id], ct);
        if (user is null)
            return TypedResults.NotFound();

        var errors = new Dictionary<string, string[]>();
        UserRules.ValidateUsername(errors, request.Username);
        UserRules.ValidateDisplayName(errors, request.DisplayName);
        ValidateAccess(errors, request.Access);
        if (id == principal.GetUserId() && request.IsAdmin != user.IsAdmin)
            errors["isAdmin"] = ["You can't change your own administrator rights."];
        else if (request.IsAdmin && !user.IsAdmin && user is { HasPassword: false, OidcSubject: null })
            errors["isAdmin"] = ["Set a password first, or let them sign in once."];
        if (errors.Count > 0)
            return TypedResults.ValidationProblem(errors);

        user.Username = request.Username.Trim();
        user.NormalizedUsername = User.Normalize(user.Username);
        if (request.DisplayName is not null) user.DisplayName = request.DisplayName.Trim(); // blank: the (new) username
        user.IsAdmin = request.IsAdmin;
        if (request.Access is { } access) await SetAccessAsync(db, user, access, ct);
        if (!await SaveUniqueAsync(db, user, ct))
            return NameTaken();
        sessions.Forget(id);
        return TypedResults.Ok(await ResponseAsync(db, user, ct));
    }

    private static void ValidateAccess(Dictionary<string, string[]> errors, UserAccess? access)
    {
        if (access?.MaxAge is < 0 or >= AgeRatings.Highest) errors["maxAge"] = ["Between 0 and 17."];
    }

    /// <summary>What they see and play from now on (saved with the user); libraries that are gone meanwhile are left out.</summary>
    private static async Task SetAccessAsync(StroopwafelCastDbContext db, User user, UserAccess access, CancellationToken ct)
    {
        user.AllLibraries = access.AllLibraries;
        user.LiveTv = access.LiveTv;
        user.Radio = access.Radio;
        user.MaxAge = access.MaxAge;
        user.ShowUnrated = access.ShowUnrated;
        var wanted = access.AllLibraries ? [] : access.LibraryIds ?? [];
        var libraries = await db.Libraries.Where(l => l.Type != LibraryType.Recordings && wanted.Contains(l.Id)).Select(l => l.Id).ToListAsync(ct);
        var have = await db.UserLibraries.Where(l => l.UserId == user.Id).ToListAsync(ct);
        db.UserLibraries.RemoveRange(have.Where(l => !libraries.Contains(l.LibraryId)));
        db.UserLibraries.AddRange(libraries.Except(have.Select(l => l.LibraryId)).Select(l => new UserLibrary { UserId = user.Id, LibraryId = l }));
    }

    private static async Task<UserResponse> ResponseAsync(StroopwafelCastDbContext db, User user, CancellationToken ct) =>
        UserResponse.From(user, await db.UserLibraries.Where(l => l.UserId == user.Id).Select(l => l.LibraryId).ToListAsync(ct));

    private static async Task<Results<NoContent, ValidationProblem, NotFound>> SetPasswordAsync(
        Guid id, SetPasswordRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, IPasswordHasher<User> hasher,
        UserSessions sessions, Devices devices, HttpContext http, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([id], ct);
        if (user is null)
            return TypedResults.NotFound();

        var errors = new Dictionary<string, string[]>();
        UserRules.ValidatePassword(errors, request.Password, "password", user.Username);
        if (errors.Count > 0)
            return TypedResults.ValidationProblem(errors);

        var self = id == principal.GetUserId();
        await StorePasswordAsync(user, request.Password, db, hasher, sessions, devices, self ? Devices.Of(principal) : null, ct);
        if (self)
            await SignInAgainAsync(http, user);
        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, ValidationProblem, NotFound>> TurnOffTwoFactorAsync(
        Guid id, ClaimsPrincipal principal, StroopwafelCastDbContext db, UserSessions sessions, ILoggerFactory loggers, CancellationToken ct)
    {
        if (id == principal.GetUserId())
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["id"] = ["Turn off your own in the menu under your name."] });
        var user = await db.Users.FindAsync([id], ct);
        if (user is null)
            return TypedResults.NotFound();
        await TwoFactor.TurnOffAsync(db, user, ct);
        sessions.Forget(id);
        SignInLog.Of(loggers).LogInformation("Two-factor authentication turned off for {Username} by an administrator", user.Username);
        return TypedResults.NoContent();
    }

    /// <summary>Takes someone's link to the sign-in provider away and signs them out: the wrong person may have it.</summary>
    private static async Task<Results<NoContent, NotFound>> UnlinkAsync(Guid id, ClaimsPrincipal principal, StroopwafelCastDbContext db,
        UserSessions sessions, Devices devices, HttpContext http, ILoggerFactory loggers, CancellationToken ct)
    {
        if (await db.Users.FindAsync([id], ct) is not { } user) return TypedResults.NotFound();
        await OidcEndpoints.RemoveLinkAsync(db, user, loggers, ct);
        var self = id == principal.GetUserId();
        await SignOutEverywhereAsync(user, db, sessions, devices, self ? Devices.Of(principal) : null, ct);
        if (self) await SignInAgainAsync(http, user);
        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, ValidationProblem, NotFound>> DeleteAsync(
        Guid id, ClaimsPrincipal principal, StroopwafelCastDbContext db, UserSessions sessions, UserImages images, CancellationToken ct)
    {
        if (id == principal.GetUserId())
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["id"] = ["You can't remove yourself."] });

        // Their watch history and favourites go with them (database cascades), and their picture.
        var picture = await db.Users.Where(u => u.Id == id).Select(u => u.ImageHash).FirstOrDefaultAsync(ct);
        var removed = await db.Users.Where(u => u.Id == id).ExecuteDeleteAsync(ct);
        sessions.Forget(id);
        if (removed > 0)
            images.Forget(picture, picture is not null && await db.Users.AnyAsync(u => u.ImageHash == picture, ct));
        return removed == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
    }

    /// <summary>A picture an admin chose for someone (the request body, up to 20 MB): cropped square and kept small.</summary>
    private static async Task<Results<Ok<UserResponse>, NotFound, ValidationProblem>> SetImageAsync(
        Guid id, HttpRequest http, StroopwafelCastDbContext db, UserImages images, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([id], ct);
        if (user is null) return TypedResults.NotFound();
        var (hash, problem) = await ReadPictureAsync(http, images, ct);
        if (problem is not null) return problem;
        await SetPictureAsync(db, images, user, hash, ct);
        return TypedResults.Ok(await ResponseAsync(db, user, ct));
    }

    private static readonly SemaphoreSlim PictureSlots = new(2);

    /// <summary>The picture in the request body (up to 20 MB), kept cropped and small: its hash, or why it can't be.</summary>
    internal static async Task<(string? Hash, ValidationProblem? Problem)> ReadPictureAsync(
        HttpRequest http, UserImages images, CancellationToken ct)
    {
        if (http.ContentLength > UserImages.MaxBytes) return (null, InvalidImage("At most 20 MB."));
        using var buffer = new MemoryStream();
        await http.Body.CopyToAsync(buffer, ct);
        if (buffer.Length > UserImages.MaxBytes) return (null, InvalidImage("At most 20 MB."));
        // Anyone signed in can send these: a few at a time, however many come in.
        await PictureSlots.WaitAsync(ct);
        try
        {
            return images.Save(buffer.ToArray()) is { } hash
                ? (hash, null)
                : (null, InvalidImage("That isn't a picture this server can read."));
        }
        finally
        {
            PictureSlots.Release();
        }
    }

    private static async Task<Results<NoContent, NotFound>> RemoveImageAsync(Guid id, StroopwafelCastDbContext db, UserImages images, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([id], ct);
        if (user is null) return TypedResults.NotFound();
        await SetPictureAsync(db, images, user, null, ct);
        return TypedResults.NoContent();
    }

    /// <summary>Gives someone another picture (or none) and lets go of the old one when nobody else has it.</summary>
    internal static async Task SetPictureAsync(StroopwafelCastDbContext db, UserImages images, User user, string? hash, CancellationToken ct)
    {
        var old = user.ImageHash;
        if (old == hash) return;
        user.ImageHash = hash;
        await db.SaveChangesAsync(ct);
        images.Forget(old, old is not null && await db.Users.AnyAsync(u => u.ImageHash == old, ct));
    }

    /// <summary>The picture, cached for good when asked for by its version (<c>?v=</c> the hash).</summary>
    private static async Task<Results<SharedFileResult, NotFound>> ImageAsync(
        Guid id, string? v, StroopwafelCastDbContext db, UserImages images, HttpContext http, CancellationToken ct)
    {
        var hash = await db.Users.Where(u => u.Id == id).Select(u => u.ImageHash).FirstOrDefaultAsync(ct);
        if (images.PathOf(hash) is not { } path || !File.Exists(path)) return TypedResults.NotFound();
        http.Response.Headers.CacheControl = v == hash ? "private, max-age=31536000, immutable" : "private, no-cache";
        return new SharedFileResult(path, "image/jpeg");
    }

    private static ValidationProblem InvalidImage(string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["image"] = [message] });

    /// <summary>A new password and a new stamp: every session of this user but <paramref name="keep"/>'s is signed out.</summary>
    internal static async Task StorePasswordAsync(User user, string password, StroopwafelCastDbContext db, IPasswordHasher<User> hasher,
        UserSessions sessions, Devices devices, Guid? keep, CancellationToken ct)
    {
        user.PasswordHash = hasher.HashPassword(user, password);
        await SignOutEverywhereAsync(user, db, sessions, devices, keep, ct);
    }

    /// <summary>
    /// Ends all sessions but <paramref name="keep"/>'s, which needs <see cref="SignInAgainAsync"/> after this. The new
    /// stamp also ends cookies that no device is kept for yet.
    /// </summary>
    private static async Task SignOutEverywhereAsync(
        User user, StroopwafelCastDbContext db, UserSessions sessions, Devices devices, Guid? keep, CancellationToken ct)
    {
        user.SecurityStamp = User.NewStamp();
        await db.SaveChangesAsync(ct);
        sessions.Forget(user.Id);
        await devices.EndAllAsync(user.Id, keep, ct);
    }

    /// <summary>An administrator signs someone out on all their devices; for themselves, on all but this one.</summary>
    private static async Task<Results<NoContent, NotFound>> SignOutDevicesAsync(Guid id, ClaimsPrincipal principal, StroopwafelCastDbContext db,
        UserSessions sessions, Devices devices, HttpContext http, ILoggerFactory loggers, CancellationToken ct)
    {
        if (await db.Users.FindAsync([id], ct) is not { } user) return TypedResults.NotFound();
        var self = id == principal.GetUserId();
        await SignOutEverywhereAsync(user, db, sessions, devices, self ? Devices.Of(principal) : null, ct);
        if (self) await SignInAgainAsync(http, user);
        SignInLog.Of(loggers).LogInformation("Signed {Username} out on all devices, by an administrator", user.Username);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// The current cookie, or the phone app's token, gets the new stamp, so changing your own password keeps you signed
    /// in here.
    /// </summary>
    internal static async Task SignInAgainAsync(HttpContext http, User user)
    {
        if (AppTokenHandler.TokenOf(http.Request) is { Length: > 0 } token)
        {
            await http.RequestServices.GetRequiredService<AppTokens>().RestampAsync(token, user.SecurityStamp, http.RequestAborted);
            return;
        }
        var result = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, ClaimsPrincipalExtensions.CreatePrincipal(user, Devices.Of(http.User)!.Value),
            new AuthenticationProperties { IsPersistent = result.Properties?.IsPersistent ?? false });
    }

    /// <summary>Saves a new or renamed user, or false when the name is taken (ignoring case).</summary>
    private static async Task<bool> SaveUniqueAsync(StroopwafelCastDbContext db, User user, CancellationToken ct)
    {
        if (await db.Users.AnyAsync(u => u.NormalizedUsername == user.NormalizedUsername && u.Id != user.Id, ct))
            return false;
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            return false; // two admins adding the same name at once: the unique index decides
        }
    }

    private static ValidationProblem NameTaken() =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["username"] = ["That username is already taken."] });
}
