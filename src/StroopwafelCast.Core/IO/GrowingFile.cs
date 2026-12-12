using System.Diagnostics;

namespace StroopwafelCast.Core.IO;

/// <summary>Whether the writer of a growing file goes on (<see cref="GrowingFile"/>).</summary>
public enum Growth
{
    /// <summary>More may come.</summary>
    Growing,

    /// <summary>The file is complete: what's left is sent, then the copy ends.</summary>
    Finished,

    /// <summary>The writer stopped (failed, removed, another attempt): the copy ends where it is.</summary>
    Stopped,
}

/// <summary>
/// Sends a file while something else still writes it (a download's conversion, docs/downloads.md): what's there, then
/// what comes, until it's complete or nothing new came for a while (the reader asks again from where it got to).
/// </summary>
public static class GrowingFile
{
    /// <summary>
    /// Copies <paramref name="source"/> from its position to <paramref name="output"/>: to its end once
    /// <paramref name="growth"/> says <see cref="Growth.Finished"/>; while it says <see cref="Growth.Growing"/>, waiting
    /// for more (looking every <paramref name="poll"/>) until nothing came for <paramref name="wait"/>. Returns the bytes sent.
    /// </summary>
    public static async Task<long> CopyAsync(Stream source, Stream output, Func<Growth> growth, TimeSpan wait, TimeSpan poll, CancellationToken ct)
    {
        var buffer = new byte[256 * 1024];
        long sent = 0;
        var idle = Stopwatch.StartNew();
        while (true)
        {
            var read = await source.ReadAsync(buffer, ct);
            if (read > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                sent += read;
                idle.Restart();
                continue;
            }
            switch (growth())
            {
                case Growth.Finished:
                    // What the writer wrote last, before it said so.
                    while ((read = await source.ReadAsync(buffer, ct)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), ct);
                        sent += read;
                    }
                    return sent;
                case Growth.Stopped:
                    return sent;
            }
            await output.FlushAsync(ct);
            if (idle.Elapsed >= wait) return sent;
            await Task.Delay(poll, ct);
        }
    }
}
