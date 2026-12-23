using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.HttpResults;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Branding;
using StroopwafelCast.Core.Images;

namespace StroopwafelCast.Api.Endpoints;

/// <param name="Name">The server's own name, or null for StroopwafelCast.</param>
/// <param name="Icon">The version of its icon (<c>/api/branding/icon?v=…</c>), or null for the product's own.</param>
/// <param name="Banner">The version of its banner (<c>/api/branding/banner?v=…</c>), or null without one.</param>
public sealed record BrandingResponse(string? Name, string? Icon, string? Banner);

public sealed record BrandingRequest(string? Name);

/// <summary>
/// The server's name, icon and banner (docs/branding.md). Everyone may read them, also before signing in: the sign-in
/// page and the apps' server lists show them. Administrators change them.
/// </summary>
public static class BrandingEndpoints
{
    public static void MapBrandingEndpoints(this IEndpointRouteBuilder api)
    {
        var open = api.MapGroup("/branding").WithTags("Branding").AllowAnonymous();
        open.MapGet("", async (BrandingStore store, CancellationToken ct) => Response(await store.GetAsync(ct)));
        open.MapGet("/icon", async Task<Results<SharedFileResult, NotFound>> (string? v, BrandingStore store, HttpContext http, CancellationToken ct) =>
        {
            var branding = await store.GetAsync(ct);
            return Picture(store, branding.Icon, branding.IconVersion, v, http);
        }).ExcludeFromDescription();
        open.MapGet("/banner", async Task<Results<SharedFileResult, NotFound>> (string? v, BrandingStore store, HttpContext http, CancellationToken ct) =>
        {
            var branding = await store.GetAsync(ct);
            return Picture(store, branding.Banner, branding.BannerVersion, v, http);
        }).ExcludeFromDescription();
        // What a browser reads to put the app on a home screen; the page links to it once the server has its own looks.
        open.MapGet("/manifest.webmanifest", async (BrandingStore store, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-cache";
            return TypedResults.Text(Manifest(await store.GetAsync(ct)).ToJsonString(), "application/manifest+json");
        }).ExcludeFromDescription();

        var admin = api.MapGroup("/branding").WithTags("Branding").RequireAuthorization(Policies.Admin);
        admin.MapPut("", async Task<Results<Ok<BrandingResponse>, ValidationProblem>> (BrandingRequest request, BrandingStore store, CancellationToken ct) =>
            BrandingStore.CleanName(request.Name)?.Length > BrandingStore.MaxName
                ? Invalid("name", $"At most {BrandingStore.MaxName} characters.")
                : TypedResults.Ok(Response(await store.SetNameAsync(request.Name, ct))));
        // The picture itself as the body, as for people's pictures.
        admin.MapPut("/icon", (HttpRequest http, BrandingStore store, CancellationToken ct) => SetAsync(http, store, store.SetIconAsync, ct)).ExcludeFromDescription();
        admin.MapPut("/banner", (HttpRequest http, BrandingStore store, CancellationToken ct) => SetAsync(http, store, store.SetBannerAsync, ct)).ExcludeFromDescription();
        admin.MapDelete("/icon", async (BrandingStore store, CancellationToken ct) =>
        {
            await store.SetIconAsync(null, ct);
            return TypedResults.NoContent();
        });
        admin.MapDelete("/banner", async (BrandingStore store, CancellationToken ct) =>
        {
            await store.SetBannerAsync(null, ct);
            return TypedResults.NoContent();
        });
    }

    private static BrandingResponse Response(BrandingSettings b) => new(b.Name, b.IconVersion, b.BannerVersion);

    private static async Task<Results<Ok<BrandingResponse>, ValidationProblem>> SetAsync(
        HttpRequest http, BrandingStore store, Func<byte[]?, CancellationToken, Task<bool>> set, CancellationToken ct)
    {
        if (http.ContentLength > StoredPicture.MaxBytes) return Invalid("image", "At most 20 MB.");
        using var buffer = new MemoryStream();
        await http.Body.CopyToAsync(buffer, ct);
        if (buffer.Length > StoredPicture.MaxBytes) return Invalid("image", "At most 20 MB.");
        return await set(buffer.ToArray(), ct)
            ? TypedResults.Ok(Response(await store.GetAsync(ct)))
            : Invalid("image", "That isn't a picture this server can read.");
    }

    private static Results<SharedFileResult, NotFound> Picture(BrandingStore store, string? file, string? version, string? asked, HttpContext http)
    {
        if (store.PathOf(file) is not { } path) return TypedResults.NotFound();
        http.Response.Headers.CacheControl = asked == version ? "public, max-age=31536000, immutable" : "no-cache";
        return new SharedFileResult(path, "image/png");
    }

    /// <summary>The web app's manifest (web/public/manifest.webmanifest) with the server's own name and icon.</summary>
    internal static JsonObject Manifest(BrandingSettings b)
    {
        var name = b.Name ?? BrandingStore.ProductName;
        static JsonObject Icon(string src, string sizes, string purpose) => new() { ["src"] = src, ["sizes"] = sizes, ["type"] = "image/png", ["purpose"] = purpose };
        JsonArray icons = b.Icon is null
            ? [Icon("/icon-192.png", "192x192", "any"), Icon("/icon-512.png", "512x512", "any"), Icon("/icon-512-maskable.png", "512x512", "maskable")]
            : [Icon($"/api/branding/icon?v={b.IconVersion}", "any", "any")];
        return new JsonObject
        {
            ["id"] = "/", ["name"] = name, ["short_name"] = name, ["start_url"] = "/", ["scope"] = "/", ["display"] = "standalone",
            ["background_color"] = "#0a0a0a", ["theme_color"] = "#0a0a0a", ["icons"] = icons,
        };
    }

    private static ValidationProblem Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
