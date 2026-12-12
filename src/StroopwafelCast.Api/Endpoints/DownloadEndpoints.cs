using StroopwafelCast.Core.IO;
using StroopwafelCast.Core.Playback;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Net.Http.Headers;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>
/// Whole files for the phone app to download (docs/downloads.md): asked for per file and target, converted on the server
/// (<see cref="DownloadConversions"/>), then fetched with range requests and removed by the app.
/// </summary>
public static class DownloadEndpoints
{
    public static void MapDownloadEndpoints(this IEndpointRouteBuilder api)
    {
        api.MapPost("/files/{id:guid}/downloads", RequestAsync).WithTags("Downloads").RequireAuthorization();
        var downloads = api.MapGroup("/downloads/{download}").WithTags("Downloads").RequireAuthorization();
        downloads.MapGet("", Status);
        downloads.MapGet("/file", FileOf).ExcludeFromDescription();
        downloads.MapDelete("", RemoveAsync);
    }

    /// <summary>
    /// The file converted for a download: the video transcoded to fit <c>height</c> (1440, 1080, 720 or 480) or copied
    /// (none), every audio track copied, or converted to AAC when listed in <c>aacTracks</c> (stream indexes) or when an
    /// MP4 can't hold it. Asking again gives the same conversion (ready, under way or queued).
    /// </summary>
    private static async Task<Results<Ok<DownloadStatus>, ProblemHttpResult>> RequestAsync(
        Guid id, DownloadRequest request, PlaybackService playback, DownloadConversions downloads, CancellationToken ct)
    {
        if (request.Height is { } h && !DownloadTarget.Heights.Contains(h))
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "height must be 1440, 1080, 720 or 480, or left out.");
        PlaybackSource source;
        try
        {
            source = await playback.ForFileAsync(id, ct);
        }
        catch (PlaybackException ex)
        {
            return TypedResults.Problem(statusCode: ex.Problem switch
            {
                SourceProblem.Offline => StatusCodes.Status503ServiceUnavailable,
                SourceProblem.Unreadable => StatusCodes.Status422UnprocessableEntity,
                _ => StatusCodes.Status404NotFound,
            }, title: ex.Message);
        }
        try
        {
            return TypedResults.Ok(downloads.Request(source, new DownloadTarget(request.Height, request.AacTracks ?? [])));
        }
        catch (RemuxException ex)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: ex.Message);
        }
    }

    /// <summary>Where a conversion is; 404 when there's none by that id (removed, or lost in a restart: ask again).</summary>
    private static Results<Ok<DownloadStatus>, NotFound> Status(string download, DownloadConversions downloads) =>
        DownloadConversions.IsId(download) && downloads.Status(download) is { } status ? TypedResults.Ok(status) : TypedResults.NotFound();

    /// <summary>
    /// The finished MP4, with range requests and an ETag: Android's DownloadManager carries on after a dropped connection
    /// only with one (its id: a conversion's content never changes).
    /// </summary>
    private static IResult FileOf(string download, DownloadConversions downloads)
    {
        if (!DownloadConversions.IsId(download) || downloads.Status(download) is not { State: DownloadState.Ready }) return TypedResults.NotFound();
        FileStream stream;
        try
        {
            stream = SharedFile.OpenRead(downloads.PathOf(download), async: true);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return TypedResults.NotFound();
        }
        var modified = new DateTimeOffset(File.GetLastWriteTimeUtc(stream.SafeFileHandle));
        return TypedResults.File(stream, "video/mp4", lastModified: modified, entityTag: new EntityTagHeaderValue($"\"{download}\""),
            enableRangeProcessing: true);
    }

    /// <summary>The app has the file, or doesn't want it: the conversion stops or the file goes.</summary>
    private static async Task<Results<NoContent, NotFound>> RemoveAsync(string download, DownloadConversions downloads) =>
        DownloadConversions.IsId(download) && await downloads.RemoveAsync(download) ? TypedResults.NoContent() : TypedResults.NotFound();
}

/// <param name="Height">1440, 1080, 720 or 480 to transcode the video to that size; null to copy it.</param>
/// <param name="AacTracks">Audio tracks (stream indexes) the device can't play, converted to AAC.</param>
public sealed record DownloadRequest(int? Height, List<int>? AacTracks);
