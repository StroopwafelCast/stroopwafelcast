using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Discs;
using StroopwafelCast.Core.Trickplay;
using Microsoft.AspNetCore.Http.HttpResults;
using StroopwafelCast.Api.Infrastructure;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>Seek previews (trickplay): what's made of a video's thumbnails, and their sheets.</summary>
public static class TrickplayEndpoints
{
    public static void MapTrickplayEndpoints(this IEndpointRouteBuilder api)
    {
        var files = api.MapGroup("/files/{id:guid}/trickplay").WithTags("Playback").RequireAuthorization().RequireFileAccess();
        files.MapGet("", InfoAsync);
        files.MapGet("/{sheet:int}.webp", SheetAsync).ExcludeFromDescription();
    }

    /// <summary>
    /// A video's seek previews so far; 204 when it gets none (a song, a disc's title that isn't its main title or an
    /// extra, its library's switch off: nothing wrong, so no 404 in the browser's console). Asking about one that isn't
    /// done moves it to the front of the background pass; the player asks again until it's complete. A disc's
    /// <paramref name="title"/> ("1:2"; its main title when left out).
    /// </summary>
    private static async Task<Results<Ok<TrickplayInfo>, NoContent>> InfoAsync(Guid id, string? title, TrickplayService trickplay, CancellationToken ct)
    {
        if (!TitleOf(title, out var disc) || await trickplay.StateAsync(id, ct, disc) is not { } state) return TypedResults.NoContent();
        var m = state.Manifest;
        return TypedResults.Ok(new TrickplayInfo(m.Interval, m.Width, m.Height, m.Columns, m.Rows, m.Count, m.Total, state.Version,
            m.Picture == PictureArea.Whole ? null : m.Picture, state.Finer));
    }

    /// <summary>A sheet of 10 × 10 thumbnails; cached for good, since the version (the file's stamp) is in the URL.</summary>
    private static async Task<Results<SharedFileResult, NotFound>> SheetAsync(
        Guid id, int sheet, string? v, string? title, TrickplayService trickplay, HttpContext http, CancellationToken ct)
    {
        if (sheet < 0 || !TitleOf(title, out var disc) || await trickplay.SheetAsync(id, sheet, v, ct, disc) is not { } path)
            return TypedResults.NotFound();
        http.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
        return new SharedFileResult(path, "image/webp");
    }

    private static bool TitleOf(string? text, out DvdTitleRef? title)
    {
        title = null;
        if (string.IsNullOrEmpty(text)) return true;
        if (!DvdTitleRef.TryParse(text, out var parsed)) return false;
        title = parsed;
        return true;
    }
}
