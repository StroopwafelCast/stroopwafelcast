using System.Security.Claims;
using StroopwafelCast.Core.Entities;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace StroopwafelCast.Api.Auth;

public static class ClaimsPrincipalExtensions
{
    /// <summary>The <see cref="User.SecurityStamp"/> a cookie was made with (<see cref="UserSessions.ValidateAsync"/>).</summary>
    public const string StampClaim = "stroopwafelcast:stamp";

    public static Guid GetUserId(this ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            ? id
            : throw new InvalidOperationException("Request is not authenticated.");

    public static ClaimsPrincipal CreatePrincipal(User user, Guid device) =>
        CreatePrincipal(user.Id, user.Username, user.IsAdmin, user.SecurityStamp, device);

    /// <param name="device">The <see cref="Device"/> that is signed in.</param>
    /// <param name="scheme">The cookie's, or <see cref="AppTokens.Scheme"/> for the phone app's token.</param>
    public static ClaimsPrincipal CreatePrincipal(Guid id, string username, bool isAdmin, string stamp, Guid device,
        string scheme = CookieAuthenticationDefaults.AuthenticationScheme)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, id.ToString()),
            new(ClaimTypes.Name, username),
            new(StampClaim, stamp),
            new(Devices.Claim, device.ToString()),
        };
        if (isAdmin)
            claims.Add(new Claim(ClaimTypes.Role, Roles.Admin));

        return new ClaimsPrincipal(new ClaimsIdentity(claims, scheme));
    }
}
