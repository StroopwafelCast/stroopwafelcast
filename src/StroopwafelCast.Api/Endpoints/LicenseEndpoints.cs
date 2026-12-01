using StroopwafelCast.Api.Infrastructure;

namespace StroopwafelCast.Api.Endpoints;

public static class LicenseEndpoints
{
    /// <summary>
    /// <c>GET /api/licenses</c>: the open-source licenses of the server's packages and of the programs next to it, for
    /// About → Open-source licenses (the web app's own come from the build: <c>/third-party/web.json</c>).
    /// docs/third-party-licenses.md.
    /// </summary>
    public static void MapLicenseEndpoints(this IEndpointRouteBuilder api) =>
        api.MapGet("/licenses", (ThirdPartyNotices notices) => TypedResults.Ok(notices.Get()))
            .WithTags("About").RequireAuthorization();
}
