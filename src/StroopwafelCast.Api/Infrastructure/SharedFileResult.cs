using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// A file we made (an image, a trickplay sheet, a live segment, a converted song), sent like
/// <c>TypedResults.PhysicalFile</c> but opened through <see cref="SharedFile"/>, so whatever makes it can replace or
/// delete it while it's being sent (Windows otherwise refuses; docs/windows.md). Gone by then: 404.
/// </summary>
public sealed class SharedFileResult(string path, string contentType, bool enableRangeProcessing = false) : IResult
{
    public async Task ExecuteAsync(HttpContext http)
    {
        FileStream stream;
        try
        {
            stream = SharedFile.OpenRead(path, async: true);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            await TypedResults.NotFound().ExecuteAsync(http);
            return;
        }
        var lastModified = new DateTimeOffset(File.GetLastWriteTimeUtc(stream.SafeFileHandle));
        // Disposes the stream when it's sent.
        await TypedResults.File(stream, contentType, lastModified: lastModified, enableRangeProcessing: enableRangeProcessing).ExecuteAsync(http);
    }
}
