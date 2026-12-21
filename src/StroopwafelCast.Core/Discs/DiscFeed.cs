using System.Diagnostics;

namespace StroopwafelCast.Core.Discs;

/// <summary>Feeds one picture's worth of a disc to an ffmpeg that takes a frame from its stdin.</summary>
public static class DiscFeed
{
    /// <summary>How much of a disc is fed for one picture before it counts as giving none.</summary>
    private const int Max = 8 * 1024 * 1024;

    /// <summary>
    /// Copies the stream <paramref name="open"/> gives to <paramref name="process"/> until it has its picture (it exits), the
    /// stream ends or <see cref="Max"/> went in; the disc reader's error when the disc couldn't be read.
    /// </summary>
    public static string? Run(Process process, Func<Stream> open, CancellationToken ct)
    {
        var input = process.StandardInput.BaseStream;
        try
        {
            using var stream = open();
            var buffer = new byte[64 * 1024];
            for (var fed = 0; fed < Max && !ct.IsCancellationRequested;)
            {
                var n = stream.Read(buffer);
                if (n == 0) break;
                try
                {
                    input.Write(buffer, 0, n);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                {
                    return null; // ffmpeg has its picture and went
                }
                fed += n;
            }
            return null;
        }
        catch (Exception ex) when (ex is DvdException or IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
        finally
        {
            try { input.Close(); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        }
    }
}
