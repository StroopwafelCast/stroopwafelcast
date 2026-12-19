using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using StroopwafelCast.Core.Configuration;

namespace StroopwafelCast.Core.Playback.Hls;

/// <summary>
/// Converted films as HLS, for players that don't play <see cref="Remuxer"/>'s endless MP4 (the iPhone's AVPlayer). The
/// same streams by the same rules, one per player session: a seek is a new stream. The files are in
/// <c>data/cache/films</c> while a stream lives.
/// </summary>
public sealed class FilmStreams(Remuxer remuxer, StroopwafelCastPaths paths, ILogger<FilmStreams> logger) : IAsyncDisposable
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<string, FilmStream> _streams = new();

    private string Root => Path.Combine(paths.CacheDir, "films");

    /// <summary>Removes what an earlier run left (nothing streams at startup).</summary>
    public void ClearCache() => DeleteFolder(Root);

    /// <summary>Starts a stream (it ends the session's previous one) and waits until a player can start on it.</summary>
    public async Task<FilmStream> StartAsync(RemuxRequest request, Guid userId, string session, string? app, CancellationToken ct)
    {
        await EndAsync(userId, session);
        var process = await remuxer.StartAsync(request, userId, session, app, ct);
        FilmStream stream;
        try
        {
            stream = new FilmStream(process, userId, session, Path.Combine(Root, process.Id), HlsPlaylist.MasterOf(request, process.Transcode), logger);
        }
        catch
        {
            await process.DisposeAsync();
            throw;
        }
        stream.OnRemove = () => _streams.TryRemove(stream.Id, out _);
        _streams[stream.Id] = stream;
        try
        {
            await stream.Ready.WaitAsync(StartTimeout, ct);
            return stream;
        }
        catch (Exception ex)
        {
            await stream.DisposeAsync();
            if (ex is TimeoutException) throw new RemuxException("The stream didn't start in time.");
            throw;
        }
    }

    public FilmStream? Find(Guid userId, string id) =>
        _streams.TryGetValue(id, out var stream) && stream.UserId == userId ? stream : null;

    /// <summary>Ends the session's stream. One whose ffmpeg is done isn't <see cref="Remuxer"/>'s to end any more.</summary>
    private async Task EndAsync(Guid userId, string session)
    {
        foreach (var stream in _streams.Values.Where(s => s.UserId == userId && s.Session == session)) await stream.DisposeAsync();
    }

    internal static void DeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A file still being sent (Windows): the next start clears it.
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var stream in _streams.Values) await stream.DisposeAsync();
    }
}
