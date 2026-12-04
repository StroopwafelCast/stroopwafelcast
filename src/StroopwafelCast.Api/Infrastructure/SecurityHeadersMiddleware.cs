namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// Headers on every response (docs/sign-in-security.md): no MIME sniffing, no framing by other sites (a framed
/// approve-this-code page could be clicked through), no addresses (which may carry tokens) sent to other sites, and
/// not indexed by search engines (with <c>robots.txt</c>). A header a response already set (the live proxy's own CSP)
/// is kept.
/// </summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    private static readonly (string Name, string Value)[] Headers =
    [
        ("X-Content-Type-Options", "nosniff"),
        ("X-Frame-Options", "SAMEORIGIN"),
        ("Content-Security-Policy", "frame-ancestors 'self'"),
        ("Referrer-Policy", "same-origin"),
        ("X-Robots-Tag", "noindex, nofollow"),
    ];

    public Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(static state =>
        {
            var headers = ((HttpResponse)state).Headers;
            foreach (var (name, value) in Headers)
                headers.TryAdd(name, value);
            return Task.CompletedTask;
        }, context.Response);
        return next(context);
    }
}
