using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace StroopwafelCast.Api.Auth;

/// <summary>
/// Signs in requests that carry the phone app's token (<c>Authorization: Bearer swc_…</c>, <see cref="AppTokens"/>).
/// The default scheme hands a request here when it has a Bearer header and to the cookie otherwise (Program.cs).
/// </summary>
public sealed class AppTokenHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, AppTokens tokens, Devices devices)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    /// <summary>The Bearer token a request carries, or null.</summary>
    public static string? TokenOf(HttpRequest request)
    {
        var header = request.Headers[HeaderNames.Authorization].ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : null;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (TokenOf(Request) is not { Length: > 0 } token)
            return AuthenticateResult.NoResult();
        var principal = await tokens.AuthenticateAsync(token, Context.RequestAborted);
        if (principal is not null && Devices.Of(principal) is { } device && !await devices.UseAsync(Context, device, principal.GetUserId(), Context.RequestAborted))
        {
            // A token from before devices were kept gets its device now; one that is signed out stays out.
            await devices.AddAsync(Context, principal.GetUserId(), Core.Entities.SignInMethod.Unknown, isNew: false, Context.RequestAborted, device);
            if (!await devices.UseAsync(Context, device, principal.GetUserId(), Context.RequestAborted)) principal = null;
        }
        return principal is null
            ? AuthenticateResult.Fail("The token is unknown, signed out or expired.")
            : AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }
}
