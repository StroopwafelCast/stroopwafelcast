using StroopwafelCast.Core.Configuration;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// Requires a custom header on state-changing API requests. Browsers can't add custom headers to
/// cross-site requests without a CORS preflight (which we never allow), so this blocks CSRF from other
/// sites, including other apps on the same host, which SameSite=Lax cookies alone don't cover.
/// </summary>
public sealed class CsrfHeaderMiddleware(RequestDelegate next)
{
    public const string HeaderName = "X-StroopwafelCast-Request";

    public Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        if (request.Path.StartsWithSegments("/api") && !IsSafe(request.Method) && !request.Headers.ContainsKey(HeaderName)
            && !request.Headers.ContainsKey(LegacyNames.CsrfHeader)) // tabs open across the upgrade; gone in 1.0
        {
            return Results.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "Missing request header",
                detail: $"State-changing requests must include the {HeaderName} header.").ExecuteAsync(context);
        }

        return next(context);
    }

    private static bool IsSafe(string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method);
}
