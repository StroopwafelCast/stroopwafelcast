using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Api.Auth;

/// <summary>Who must have two-factor authentication (Administration → Users → Security).</summary>
public enum TwoFactorRequirement
{
    NotRequired,
    Administrators,
    Everyone,
}

/// <summary>
/// Two-factor authentication (docs/two-factor.md): a password sign-in also needs the code of an authenticator app
/// (<see cref="Totp"/>) or a recovery code. A code works once.
/// </summary>
public sealed class TwoFactor(ISecretProtector secrets, TimeProvider time)
{
    public const int RecoveryCodes = 10;
    private const int RecoveryLength = 12;

    /// <summary>The problem type of a sign-in with the right password that needs a code (or a right one).</summary>
    public const string CodeProblem = "urn:stroopwafelcast:two-factor-code";
    /// <summary>The problem type of a request by someone who must set two-factor authentication up first.</summary>
    public const string SetupProblem = "urn:stroopwafelcast:two-factor-setup";

    /// <summary>Whether someone must set it up before they go on.</summary>
    public static bool MustSetUp(SignInSettings settings, bool isAdmin, bool enabled) => !enabled && settings.TwoFactor switch
    {
        TwoFactorRequirement.Everyone => true,
        TwoFactorRequirement.Administrators => isAdmin,
        _ => false,
    };

    /// <summary>Whether <paramref name="typed"/> is a code of this secret now (setting up).</summary>
    public bool Matches(string? secret, string? typed) =>
        Totp.Decode(secret ?? "") is { Length: Totp.SecretBytes } && Totp.Match(secret!, Clean(typed), Now) is not null;

    /// <summary>
    /// Checks a code at sign-in and uses it up: a code of the app counts only when it is newer than the last one used,
    /// a recovery code is removed. Both in one statement, so two sign-ins at once can't share a code.
    /// </summary>
    public async Task<bool> UseAsync(StroopwafelCastDbContext db, User user, string? typed, CancellationToken ct)
    {
        var code = Clean(typed);
        if (code.Length == Totp.Digits)
        {
            if (user.ProtectedTwoFactorSecret is not { } stored || secrets.Unprotect(stored) is not { } secret
                || Totp.Match(secret, code, Now) is not { } step)
                return false;
            return await db.Users.Where(u => u.Id == user.Id && u.TwoFactorStep < step)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.TwoFactorStep, step), ct) == 1;
        }
        if (code.Length != RecoveryLength) return false;
        var hash = Hash(code);
        return await db.TwoFactorRecoveryCodes.Where(c => c.UserId == user.Id && c.Hash == hash).ExecuteDeleteAsync(ct) == 1;
    }

    /// <summary>Turns it on with this secret, or replaces it (another phone). Returns the new recovery codes.</summary>
    public async Task<List<string>> TurnOnAsync(StroopwafelCastDbContext db, User user, string secret, CancellationToken ct)
    {
        user.ProtectedTwoFactorSecret = secrets.Protect(secret);
        user.TwoFactorStep = 0;
        return await NewRecoveryCodesAsync(db, user, ct);
    }

    /// <summary>New recovery codes, shown once (only their hashes are kept). The old ones stop working.</summary>
    public static async Task<List<string>> NewRecoveryCodesAsync(StroopwafelCastDbContext db, User user, CancellationToken ct)
    {
        var codes = Enumerable.Range(0, RecoveryCodes).Select(_ => RandomNumberGenerator.GetString(SignInCodes.Alphabet, RecoveryLength)).ToList();
        db.TwoFactorRecoveryCodes.RemoveRange(await db.TwoFactorRecoveryCodes.Where(c => c.UserId == user.Id).ToListAsync(ct));
        db.TwoFactorRecoveryCodes.AddRange(codes.Select(c => new TwoFactorRecoveryCode { UserId = user.Id, Hash = Hash(c) }));
        await db.SaveChangesAsync(ct);
        return codes.Select(c => $"{c[..4]}-{c[4..8]}-{c[8..]}").ToList();
    }

    public static async Task TurnOffAsync(StroopwafelCastDbContext db, User user, CancellationToken ct)
    {
        user.ProtectedTwoFactorSecret = null;
        user.TwoFactorStep = 0;
        db.TwoFactorRecoveryCodes.RemoveRange(await db.TwoFactorRecoveryCodes.Where(c => c.UserId == user.Id).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// <c>turn-off-two-factor NAME</c> on the command line: the way back in for an administrator without their phone and
    /// recovery codes. It needs access to the server itself. It works while the server runs.
    /// </summary>
    public static async Task<int> TurnOffFromCommandLineAsync(string databaseFile, string username)
    {
        if (!File.Exists(databaseFile))
        {
            Console.Error.WriteLine($"There is no database at {databaseFile}.");
            return 1;
        }
        await using var db = new StroopwafelCastDbContext(
            new DbContextOptionsBuilder<StroopwafelCastDbContext>().UseSqlite($"Data Source={databaseFile}").Options);
        var normalized = User.Normalize(username);
        if (await db.Users.SingleOrDefaultAsync(u => u.NormalizedUsername == normalized) is not { } user)
        {
            Console.Error.WriteLine($"There is no user {username}.");
            return 1;
        }
        await TurnOffAsync(db, user, default);
        Console.WriteLine($"Two-factor authentication is off for {user.Username}.");
        return 0;
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>A code typed any way: with spaces, dashes or in lower case.</summary>
    private static string Clean(string? typed) => string.Concat((typed ?? "").Where(char.IsLetterOrDigit)).ToUpperInvariant();

    private static byte[] Hash(string code) => SHA256.HashData(Encoding.UTF8.GetBytes(code));
}

/// <summary>On an endpoint that someone who must still set two-factor authentication up may use.</summary>
public sealed class AllowBeforeTwoFactor;

/// <summary>
/// Someone who must have two-factor authentication and doesn't yet gets nothing but the endpoints that set it up
/// (<see cref="AllowBeforeTwoFactor"/>), also in a session from before the requirement.
/// </summary>
public sealed class TwoFactorSetupMiddleware(RequestDelegate next, UserSessions sessions, SignInSettingsStore settings, Devices devices)
{
    public const string Title = "Set up two-factor authentication in the web app first.";

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated == true && context.GetEndpoint() is { } endpoint
            && endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>() is not null
            && endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is null
            && endpoint.Metadata.GetMetadata<AllowBeforeTwoFactor>() is null
            && await settings.GetAsync(context.RequestAborted) is { TwoFactor: not TwoFactorRequirement.NotRequired } required
            && await sessions.GetAsync(context.User.GetUserId(), context.RequestAborted) is { } session
            && TwoFactor.MustSetUp(required, session.IsAdmin, session.TwoFactor) && !devices.IsExternal(context.User))
        {
            await Problem().ExecuteAsync(context);
            return;
        }
        await next(context);
    }

    public static ProblemHttpResult Problem() =>
        TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: Title, type: TwoFactor.SetupProblem);
}
