using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Subsonic;

/// <summary>App passwords: random, easy to type on a phone (lower case and digits without look-alikes, in groups).</summary>
public static class AppPasswords
{
    private const string Alphabet = "abcdefghjkmnpqrstuvwxyz23456789";

    /// <summary>Six groups of four (~119 bits): <c>k7mq-…</c>.</summary>
    public static string New() =>
        string.Join('-', Enumerable.Range(0, 6).Select(_ => string.Concat(Enumerable.Range(0, 4).Select(_ => Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]))));
}

/// <summary>Who a Subsonic request is from, and the stamp of the app password they signed in with (radio links carry it).</summary>
public sealed record SubsonicUser(Guid Id, string Username, bool IsAdmin, string PasswordStamp = "");

/// <summary>
/// Wrong sign-ins per client address: past <see cref="Limit"/> in a minute, further ones fail at once without being
/// checked (guessing stops; the app keeps getting "wrong username or password"). In memory; addresses quiet for a
/// minute are forgotten once more than <see cref="SweepAbove"/> are kept, so many addresses don't make it grow.
/// </summary>
public sealed class SubsonicThrottle(TimeProvider time)
{
    public const int Limit = 10;
    public const int SweepAbove = 1000;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<string, (int Count, DateTime Since)> _failures = new(StringComparer.Ordinal);

    public bool Blocked(string address) =>
        _failures.TryGetValue(address, out var f) && f.Count >= Limit && time.GetUtcNow().UtcDateTime - f.Since < Window;

    public void Fail(string address)
    {
        var now = time.GetUtcNow().UtcDateTime;
        if (_failures.Count > SweepAbove)
            foreach (var entry in _failures)
                if (now - entry.Value.Since >= Window) _failures.TryRemove(entry);
        _failures.AddOrUpdate(address, _ => (1, now), (_, f) => now - f.Since < Window ? (f.Count + 1, f.Since) : (1, now));
    }
}

/// <summary>
/// The Subsonic API's sign-in, on every request: <c>u</c> with <c>p</c> (plain or <c>enc:</c> hex), <c>u</c> with
/// <c>t</c> = md5(password + <c>s</c>), or OpenSubsonic's <c>apiKey</c> alone, all against the person's app password
/// (never the account password, which is only kept hashed).
/// </summary>
public static class SubsonicAuth
{
    /// <param name="Checked">A username and password (or key) were checked and were wrong: a failed sign-in to log.</param>
    public sealed record Failure(int Code, string Message, bool Checked = false);

    public static async Task<(SubsonicUser? User, Failure? Failure)> SignInAsync(SubsonicParams p, string address, StroopwafelCastDbContext db,
        ISecretProtector secrets, SubsonicThrottle throttle, CancellationToken ct)
    {
        var username = p.Get("u");
        var apiKey = p.Get("apiKey");
        if (apiKey is not null && username is not null)
            return (null, new Failure(43, "Use either apiKey or a username, not both."));
        if (apiKey is null && username is null) return (null, new Failure(10, "Required parameter is missing: u"));
        if (throttle.Blocked(address)) return (null, Wrong(apiKey is not null, false));

        if (apiKey is not null)
        {
            var candidates = await db.Users.AsNoTracking().Where(u => u.ProtectedAppPassword != null)
                .Select(u => new { u.Id, u.Username, u.IsAdmin, u.ProtectedAppPassword }).ToListAsync(ct);
            foreach (var c in candidates)
                if (secrets.Unprotect(c.ProtectedAppPassword!) is { } key && Same(key, apiKey))
                    return (new SubsonicUser(c.Id, c.Username, c.IsAdmin, SubsonicRadioLinks.Stamp(key)), null);
            throttle.Fail(address);
            return (null, Wrong(true, true));
        }

        var normalized = User.Normalize(username!);
        var user = await db.Users.AsNoTracking().Where(u => u.NormalizedUsername == normalized)
            .Select(u => new { u.Id, u.Username, u.IsAdmin, u.ProtectedAppPassword }).FirstOrDefaultAsync(ct);
        var password = user?.ProtectedAppPassword is { } stored ? secrets.Unprotect(stored) : null;
        bool ok;
        if (p.Get("t") is { } token)
        {
            if (p.Get("s") is not { } salt) return (null, new Failure(10, "Required parameter is missing: s"));
            ok = password is not null && Same(Md5Hex(password + salt), token.ToLowerInvariant());
        }
        else if (p.Get("p") is { } given)
            ok = password is not null && Same(password, Decode(given));
        else
            return (null, new Failure(10, "Required parameter is missing: p or t"));
        if (ok) return (new SubsonicUser(user!.Id, user.Username, user.IsAdmin, SubsonicRadioLinks.Stamp(password!)), null);
        throttle.Fail(address);
        return (null, Wrong(false, true));
    }

    private static Failure Wrong(bool key, bool @checked) =>
        key ? new Failure(44, "Invalid API key.", @checked) : new Failure(40, "Wrong username or password.", @checked);

    /// <summary>A password as sent: plain, or <c>enc:</c> and its UTF-8 bytes in hex.</summary>
    public static string Decode(string given)
    {
        if (!given.StartsWith("enc:", StringComparison.Ordinal)) return given;
        try
        {
            return Encoding.UTF8.GetString(Convert.FromHexString(given[4..]));
        }
        catch (FormatException)
        {
            return given;
        }
    }

    public static string Md5Hex(string text) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text)));

    private static bool Same(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}
