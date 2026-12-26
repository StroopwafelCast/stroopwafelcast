using System.Diagnostics;
using System.Globalization;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.IO;
using StroopwafelCast.Core.Playback;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>
/// Files for the phone app to download (docs/downloads.md): asked for per file and target, converted on the server
/// (<see cref="DownloadConversions"/>) into a fragmented MP4 the app fetches while it grows, then removed by the app.
/// </summary>
public static class DownloadEndpoints
{
    public static void MapDownloadEndpoints(this IEndpointRouteBuilder api)
    {
        api.MapPost("/files/{id:guid}/downloads", RequestAsync).WithTags("Downloads").RequireAuthorization().RequireFileAccess();
        api.MapPost("/files/versions", VersionsAsync).WithTags("Downloads").RequireAuthorization();
        api.MapPost("/downloads/sizes", SizesAsync).WithTags("Downloads").RequireAuthorization();
        var downloads = api.MapGroup("/downloads/{download}").WithTags("Downloads").RequireAuthorization().RequireDownloadAccess();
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

    /// <summary>How long a read of a growing file waits for ffmpeg to write more before it ends (the app asks again).</summary>
    public static TimeSpan GrowingWait { get; set; } = TimeSpan.FromSeconds(20);

    public const string StateHeader = "X-StroopwafelCast-Download-State";
    public const string AttemptHeader = "X-StroopwafelCast-Download-Attempt";
    public const string LengthHeader = "X-StroopwafelCast-Download-Length";

    /// <summary>
    /// The conversion's bytes from <paramref name="from"/>: to the end when it's ready (with its length in
    /// <see cref="LengthHeader"/>); while it converts, what ffmpeg has written so far and what it writes next, until
    /// nothing new came for <see cref="GrowingWait"/> (or it's done): the app then asks again from where it got to. Every
    /// answer says the state and the attempt (<see cref="DownloadStatus.Attempt"/>): bytes of another attempt don't belong
    /// together. 404: no such conversion (ask for it again); 409: it failed.
    /// </summary>
    private static async Task FileOf(string download, long? from, DownloadConversions downloads, HttpContext http, CancellationToken ct)
    {
        var response = http.Response;
        var offset = from ?? 0;
        if (!DownloadConversions.IsId(download) || offset < 0)
        {
            response.StatusCode = offset < 0 ? StatusCodes.Status400BadRequest : StatusCodes.Status404NotFound;
            return;
        }
        // Nothing to read yet (queued, or ffmpeg starting): wait a while for it, as for new bytes.
        var waited = Stopwatch.StartNew();
        var file = downloads.File(download);
        while (file is { Path: null, Status.State: DownloadState.Queued or DownloadState.Converting } && waited.Elapsed < GrowingWait)
        {
            await Task.Delay(Poll, ct);
            file = downloads.File(download);
        }
        if (file is null)
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        var status = file.Status;
        response.Headers[StateHeader] = status.State.ToString();
        if (status.Attempt is { } attempt) response.Headers[AttemptHeader] = attempt;
        response.Headers.CacheControl = "no-store";
        if (status.State == DownloadState.Failed)
        {
            response.StatusCode = StatusCodes.Status409Conflict;
            response.ContentType = "text/plain; charset=utf-8";
            await response.WriteAsync(status.Message ?? "The conversion failed.", ct);
            return;
        }
        if (file.Path is null)
        {
            response.StatusCode = StatusCodes.Status204NoContent; // still nothing to read: ask again
            return;
        }
        FileStream stream;
        try
        {
            stream = SharedFile.OpenRead(file.Path, async: true);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // Renamed just now (it finished): it's the ready file. Else it was removed.
            if (downloads.File(download) is not { Path: { } path, Status.State: DownloadState.Ready } now || now.Status.Attempt != status.Attempt)
            {
                response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            (status, stream) = (now.Status, SharedFile.OpenRead(path, async: true));
            response.Headers[StateHeader] = status.State.ToString();
        }
        await using (stream)
        {
            var ready = status.State == DownloadState.Ready;
            if (ready)
            {
                if (offset > stream.Length)
                {
                    response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
                    return;
                }
                response.Headers[LengthHeader] = stream.Length.ToString(CultureInfo.InvariantCulture);
                response.ContentLength = stream.Length - offset;
            }
            response.ContentType = "video/mp4";
            stream.Seek(offset, SeekOrigin.Begin);
            // The file ffmpeg writes is the ready one once it's done (renamed): its last bytes come through this stream.
            await GrowingFile.CopyAsync(stream, response.Body, ready ? () => Growth.Finished : () => downloads.Status(download) switch
            {
                { State: DownloadState.Converting } now when now.Attempt == status.Attempt => Growth.Growing,
                { State: DownloadState.Ready } now when now.Attempt == status.Attempt => Growth.Finished,
                _ => Growth.Stopped,
            }, GrowingWait, Poll, ct);
        }
    }

    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// The versions of files (<see cref="FileVersion"/>): the app's downloads compare theirs to see whether the server's
    /// copy changed since. Null for a file that's gone (removed from the library or missing on disk); a file in an
    /// offline folder keeps the version it had.
    /// </summary>
    private static async Task<Results<Ok<List<FileVersionInfo>>, ProblemHttpResult>> VersionsAsync(
        FileVersionsRequest request, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var ids = request.Ids?.Distinct().ToList() ?? [];
        if (ids.Count > 2000) return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "At most 2000 ids.");
        var found = await db.MediaFiles.AsNoTracking().Where(f => ids.Contains(f.Id) && f.MissingSince == null && db.Items.Any(i => i.Id == f.ItemId))
            .Select(f => new { f.Id, f.Size, f.ModifiedAt }).ToListAsync(ct);
        var versions = found.ToDictionary(f => f.Id, f => FileVersion.Of(f.Id, f.Size, f.ModifiedAt));
        return TypedResults.Ok(ids.Select(id => new FileVersionInfo(id, versions.GetValueOrDefault(id))).ToList());
    }

    /// <summary>
    /// How big each item's download would come out (docs/downloads.md, "Sizes"): its file as it is, with the video
    /// copied, and at each Quality size, with the audio tracks the phone can't play (<c>playableAudio</c>: ffprobe codec
    /// names; none given: every track an MP4 holds is copied) converted. An item without a file has no sizes.
    /// </summary>
    private static async Task<Results<Ok<List<ItemDownloadSizes>>, ProblemHttpResult>> SizesAsync(
        DownloadSizesRequest request, StroopwafelCastDbContext db, PlaybackService playback, DownloadSizes sizes, TranscodeHardware hardware, CancellationToken ct)
    {
        var ids = request.ItemIds?.Distinct().ToList() ?? [];
        if (ids.Count > 1000) return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "At most 1000 ids.");
        var seen = (await db.Items.Where(i => ids.Contains(i.Id)).Select(i => i.Id).ToListAsync(ct)).ToHashSet();
        var encoder = (await hardware.GetAsync(ct)).Encoder;
        var converts = DownloadSizes.Converts(request.PlayableAudio);
        var answers = new ItemDownloadSizes[ids.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, ids.Count), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
            async (i, token) =>
            {
                var id = ids[i];
                PlaybackSource source;
                try
                {
                    if (!seen.Contains(id)) throw new PlaybackException(SourceProblem.NotFound, "No such item.");
                    source = await playback.ForItemAsync(id, null, token);
                }
                catch (PlaybackException)
                {
                    answers[i] = new ItemDownloadSizes(id, null, null, null, null, null, []);
                    return;
                }
                if (source.Video is null || source.Duration <= 0)
                {
                    answers[i] = new ItemDownloadSizes(id, source.File.Id, source.File.Size, source.Video?.Width, source.Video?.Height, null, []);
                    return;
                }
                var file = await sizes.InputsAsync(source, token);
                var correction = sizes.Correction(encoder, source.Video.Codec);
                // A disc is always transcoded (its main title): neither the disc image nor a copy of its video is a download.
                // Of a Blu-ray, a copy of its film is.
                var disc = source.Disc is not null;
                answers[i] = new ItemDownloadSizes(id, source.File.Id, source.Piped ? null : source.File.Size, source.Video.Width, source.Video.Height,
                    disc ? null : DownloadSizes.PredictCopy(file, converts),
                    DownloadTarget.Heights.Select(h => new DownloadSize(h, DownloadSizes.Predict(file, h, encoder, converts, correction))).ToList());
            });
        return TypedResults.Ok(answers.ToList());
    }

    /// <summary>The app has the file, or doesn't want it: the conversion stops or the file goes.</summary>
    private static async Task<Results<NoContent, NotFound>> RemoveAsync(string download, DownloadConversions downloads) =>
        DownloadConversions.IsId(download) && await downloads.RemoveAsync(download) ? TypedResults.NoContent() : TypedResults.NotFound();
}

/// <param name="Height">1440, 1080, 720 or 480 to transcode the video to that size; null to copy it.</param>
/// <param name="AacTracks">Audio tracks (stream indexes) the device can't play, converted to AAC.</param>
public sealed record DownloadRequest(int? Height, List<int>? AacTracks);

public sealed record FileVersionsRequest(List<Guid>? Ids);

/// <param name="PlayableAudio">The audio codecs the phone plays (ffprobe names); the others are converted to AAC.</param>
public sealed record DownloadSizesRequest(List<Guid>? ItemIds, List<string>? PlayableAudio);

/// <param name="FileId">The file a download of the item takes; null when it has none.</param>
/// <param name="Original">The file's size, downloaded as it is; null for a disc (only its main title, converted).</param>
/// <param name="Width">The video's stored width (as PlaybackInfo's): the Quality sizes smaller than it are offered.</param>
/// <param name="Copy">Predicted bytes with the video copied (and audio converted where needed); null without video, and for a disc.</param>
/// <param name="Sizes">Predicted bytes at each Quality size (fitted to the source: never larger than it).</param>
public sealed record ItemDownloadSizes(Guid ItemId, Guid? FileId, long? Original, int? Width, int? Height, long? Copy, IReadOnlyList<DownloadSize> Sizes);

/// <param name="Version">Null: the file is gone.</param>
public sealed record FileVersionInfo(Guid Id, string? Version);
