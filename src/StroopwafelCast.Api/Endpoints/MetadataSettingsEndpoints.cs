using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Metadata;
using StroopwafelCast.Core.Metadata.Tmdb;
using StroopwafelCast.Core.Music.Online;
using StroopwafelCast.Core.Scanning;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>
/// Administration → Metadata fetching: the default language for new libraries, TMDB (on or off, the built-in key or
/// one's own) and lyrics (on or off, lrclib.net or a self-hosted LRCLIB). A new key or address is tried before it's saved.
/// </summary>
public static class MetadataSettingsEndpoints
{
    private const int MaxKeyLength = 256;

    public static void MapMetadataSettingsEndpoints(this IEndpointRouteBuilder api)
    {
        var admin = api.MapGroup("/admin/metadata").WithTags("Metadata").RequireAuthorization(Policies.Admin);
        admin.MapGet("/", (MetadataSettingsStore store) => ToDto(store.Current));
        admin.MapPut("/", SaveAsync);
    }

    private static MetadataSettingsDto ToDto(MetadataSettings s) => new(s.DefaultLanguage, s.Tmdb, s.TmdbApiKey, s.Lyrics, s.LrclibUrl);

    private static async Task<Results<Ok<MetadataSettingsDto>, ValidationProblem>> SaveAsync(
        MetadataSettingsDto request, MetadataSettingsStore store, TmdbClient tmdb, TmdbStatus tmdbStatus, MusicInfoClients music,
        StroopwafelCastDbContext db, ScanQueue queue, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var before = store.Current;

        var key = string.IsNullOrWhiteSpace(request.TmdbApiKey) ? null : request.TmdbApiKey.Trim();
        if (key is { Length: > MaxKeyLength } || key?.Any(char.IsWhiteSpace) == true)
            errors["tmdbApiKey"] = ["That isn't a TMDB API key."];
        else if (request.Tmdb && key is not null && key != before.TmdbApiKey && await tmdb.CheckKeyAsync(key, ct) is { } keyProblem)
            errors["tmdbApiKey"] = [keyProblem];

        string? lrclib = null;
        if (!string.IsNullOrWhiteSpace(request.LrclibUrl))
        {
            if (!Uri.TryCreate(request.LrclibUrl.Trim(), UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
                errors["lrclibUrl"] = ["Enter an address starting with http:// or https://."];
            else
            {
                lrclib = url.ToString().TrimEnd('/') + "/";
                if (lrclib == MetadataSettings.DefaultLrclibUrl) lrclib = null;
                else if (request.Lyrics && lrclib != before.Lrclib && await music.CheckLrclibAsync(lrclib, ct) is { } lrclibProblem)
                    errors["lrclibUrl"] = [lrclibProblem];
            }
        }
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        var settings = new MetadataSettings(
            LibraryEndpoints.Language(request.DefaultLanguage, before.DefaultLanguage), request.Tmdb, key, request.Lyrics, lrclib);
        await store.SaveAsync(settings, ct);

        if (settings.TmdbKey != before.TmdbKey)
        {
            tmdbStatus.Succeeded(); // the last failure was another key's (or TMDB off)
            // A working key now: the films and shows TMDB couldn't fill in are fetched by a scan, as when a library's
            // fetching is switched on.
            if (settings.TmdbKey is not null)
                foreach (var id in await db.Libraries.Where(l => l.FetchFromInternet && (l.Type == LibraryType.Movies || l.Type == LibraryType.Shows))
                             .Select(l => l.Id).ToListAsync(ct))
                    queue.Enqueue(id);
        }
        return TypedResults.Ok(ToDto(settings));
    }
}
