using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace StroopwafelCast.Api.Auth;

/// <summary>
/// The browsers people have signed in on (docs/sign-in-security.md): a cookie apart from the session, signed and
/// encrypted, with the ids of the last <see cref="MaxUsers"/> people who signed in there. It outlives signing out and
/// grants nothing by itself: it only keeps a device that signed in as someone before out of that account's pause, so
/// strangers guessing a password can't lock its owner out.
/// </summary>
public sealed class KnownDevices(IDataProtectionProvider dataProtection)
{
    public const string CookieName = "stroopwafelcast.device";
    private const int MaxUsers = 10;
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(400);

    private readonly IDataProtector _protector = dataProtection.CreateProtector("StroopwafelCast.KnownDevice.v1");

    public bool Knows(HttpContext http, Guid userId) => Read(http).Contains(userId);

    /// <summary>Marks this browser as one <paramref name="userId"/> signed in on.</summary>
    public void Remember(HttpContext http, Guid userId)
    {
        var users = Read(http).Where(id => id != userId).Prepend(userId).Take(MaxUsers);
        http.Response.Cookies.Append(CookieName, _protector.Protect(string.Join(',', users.Select(id => id.ToString("N")))), new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = http.Request.IsHttps,
            IsEssential = true,
            Path = "/",
            MaxAge = Lifetime,
        });
    }

    private List<Guid> Read(HttpContext http)
    {
        if (http.Request.Cookies[CookieName] is not { Length: > 0 } value) return [];
        try
        {
            return _protector.Unprotect(value).Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(id => Guid.TryParseExact(id, "N", out var guid) ? guid : Guid.Empty)
                .Where(id => id != Guid.Empty).ToList();
        }
        catch (CryptographicException)
        {
            return [];
        }
    }
}
