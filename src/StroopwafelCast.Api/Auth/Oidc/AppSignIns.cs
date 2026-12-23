using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace StroopwafelCast.Api.Auth.Oidc;

/// <summary>What the provider's sign-in gave the phone app: an account, or someone no account here is linked to.</summary>
public sealed record AppSignIn(Guid? UserId, OidcPerson? Unlinked);

/// <summary>
/// The codes that take a provider's sign-in from the phone's browser to the app (docs/sign-in-provider.md, "The phone
/// app"). A code goes through a <c>stroopwafelcast://</c> address, which another app on the phone can catch, so it only
/// works with the secret of the app that started. In memory only: a restart means signing in again.
/// </summary>
public sealed class AppSignIns(TimeProvider clock)
{
    /// <summary>The app exchanges it at once.</summary>
    public static readonly TimeSpan SignedInLifetime = TimeSpan.FromMinutes(2);
    /// <summary>Someone types their password first.</summary>
    public static readonly TimeSpan UnlinkedLifetime = TimeSpan.FromMinutes(10);

    private sealed record Entry(AppSignIn SignIn, string SecretHash, DateTimeOffset ExpiresAt);

    private readonly ConcurrentDictionary<string, Entry> _codes = new(StringComparer.Ordinal);

    public static string NewSecret() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string secret) => Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    public string Add(AppSignIn signIn, string secretHash)
    {
        var now = clock.GetUtcNow();
        foreach (var (old, entry) in _codes)
            if (entry.ExpiresAt <= now) _codes.TryRemove(old, out _);
        var code = NewSecret();
        _codes[code] = new Entry(signIn, secretHash, now + (signIn.UserId is null ? UnlinkedLifetime : SignedInLifetime));
        return code;
    }

    /// <summary>What the code stands for, or null when it is unknown, used, too old or another app's. It stays usable.</summary>
    public AppSignIn? Find(string? code, string? secret) =>
        code is not null && secret is not null && _codes.TryGetValue(code, out var entry) && entry.ExpiresAt > clock.GetUtcNow()
        && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(entry.SecretHash), Encoding.ASCII.GetBytes(Hash(secret)))
            ? entry.SignIn : null;

    /// <summary>Uses the code up. False when another request did so first.</summary>
    public bool Use(string code) => _codes.TryRemove(code, out _);
}
