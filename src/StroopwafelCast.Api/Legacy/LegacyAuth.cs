using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Configuration;

namespace StroopwafelCast.Api.Legacy;

/// <summary>
/// Keeps people signed in across the rename: the old cookie is accepted once and replaced with the new one. Whether it is
/// still valid (its security stamp) is checked by <see cref="UserSessions.ValidateAsync"/> like any other.
/// </summary>
public static class LegacyAuth
{
    /// <summary>Marks a ticket read from an old cookie, so it is written again as a new one.</summary>
    public const string Marker = ".legacy";

    public static IServiceCollection AddLegacyAuthCookie(this IServiceCollection services)
    {
        services.AddOptions<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme)
            .PostConfigure<LegacyDataProtection>((o, legacy) =>
            {
                // The purposes the cookie handler itself uses.
                var protector = legacy.Protector("Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationMiddleware",
                    CookieAuthenticationDefaults.AuthenticationScheme, "v2");
                o.TicketDataFormat = new TicketFormat(o.TicketDataFormat, new TicketDataFormat(protector));
                o.CookieManager = new CookieManager(o.CookieManager);
            });
        return services;
    }

    private sealed class TicketFormat(ISecureDataFormat<AuthenticationTicket> current, ISecureDataFormat<AuthenticationTicket> old)
        : ISecureDataFormat<AuthenticationTicket>
    {
        public string Protect(AuthenticationTicket data) => current.Protect(data);
        public string Protect(AuthenticationTicket data, string? purpose) => current.Protect(data, purpose);
        public AuthenticationTicket? Unprotect(string? protectedText) => Unprotect(protectedText, null);

        public AuthenticationTicket? Unprotect(string? protectedText, string? purpose)
        {
            if (current.Unprotect(protectedText, purpose) is { } ticket) return ticket;
            if (old.Unprotect(protectedText, purpose) is not { } legacy) return null;
            foreach (var identity in legacy.Principal.Identities)
                foreach (var claim in identity.FindAll(LegacyNames.StampClaim).ToList())
                {
                    identity.RemoveClaim(claim);
                    identity.AddClaim(new Claim(ClaimsPrincipalExtensions.StampClaim, claim.Value));
                }
            legacy.Properties.Items[Marker] = "1";
            return legacy;
        }
    }

    private sealed class CookieManager(ICookieManager inner) : ICookieManager
    {
        // Only when there is no new cookie at all: a rejected new one must not fall back to an old one.
        public string? GetRequestCookie(HttpContext context, string key) =>
            inner.GetRequestCookie(context, context.Request.Cookies.ContainsKey(key) ? key : LegacyNames.AuthCookie);

        public void AppendResponseCookie(HttpContext context, string key, string? value, CookieOptions options)
        {
            inner.AppendResponseCookie(context, key, value, options);
            DeleteOld(context, options);
        }

        public void DeleteCookie(HttpContext context, string key, CookieOptions options)
        {
            inner.DeleteCookie(context, key, options);
            DeleteOld(context, options);
        }

        private void DeleteOld(HttpContext context, CookieOptions options)
        {
            if (context.Request.Cookies.ContainsKey(LegacyNames.AuthCookie))
                inner.DeleteCookie(context, LegacyNames.AuthCookie, options);
        }
    }
}
