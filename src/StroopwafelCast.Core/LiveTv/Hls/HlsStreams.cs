using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.LiveTv.Hls;

/// <summary>A live HLS stream we make (a TV tuner channel, a radio station), as <see cref="HlsStreams{T}"/> needs it.</summary>
public interface IHlsStream
{
    string Folder { get; }
    bool IsEnded { get; }
    Task FirstSegment { get; }
    HlsViewers Viewers { get; }
    void Start();
    void Served(long bytes);

    /// <summary>A text file made on request (a subtitle track's playlists and WebVTT files), or null when the stream has no such file.</summary>
    Task<string?> TextAsync(string name, CancellationToken ct) => Task.FromResult<string?>(null);

    Task StopAsync(string reason);
}

/// <summary>
/// The live HLS streams of one kind, by id: start or join (one at a time), the files players may fetch (the playlist
/// and <c>{8 hex}-{n}.ts</c> segments, nothing else), leaving, and ending streams nobody fetches any more.
/// </summary>
public sealed partial class HlsStreams<T>(string root, TimeProvider time, ILogger logger) : IAsyncDisposable where T : class, IHlsStream
{
    private readonly ConcurrentDictionary<Guid, T> _streams = new();
    private readonly Lock _starting = new();

    public string Root => root;
    public DateTime Now => time.GetUtcNow().UtcDateTime;
    public ICollection<T> All => _streams.Values;

    [GeneratedRegex(@"^[0-9a-f]{8}-\d{1,9}\.ts$")]
    private static partial Regex SegmentName();

    public static string NewPrefix() => Guid.NewGuid().ToString("N")[..8];

    /// <summary>Removes what an earlier run left (nothing streams at startup).</summary>
    public void ClearCache()
    {
        try
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not clear {Folder}: {Message}", root, ex.Message);
        }
    }

    /// <summary>The running stream, or a new one from <paramref name="create"/>, touched by the viewer; then waits for its first segment.</summary>
    public async Task<T> StartOrJoinAsync(Guid id, Func<T> create, string viewer, CancellationToken ct)
    {
        var stream = Join(id, create, viewer);
        await stream.FirstSegment.WaitAsync(ct);
        return stream;
    }

    /// <summary>The running stream, or a new one from <paramref name="create"/> (started), touched by the viewer; doesn't wait.</summary>
    public T Join(Guid id, Func<T> create, string viewer)
    {
        lock (_starting)
        {
            if (!_streams.TryGetValue(id, out var stream) || stream.IsEnded)
            {
                stream = create();
                _streams[id] = stream;
                stream.Viewers.Started(Now);
                stream.Start();
            }
            stream.Viewers.Touch(viewer, segment: false, Now);
            return stream;
        }
    }

    /// <summary>The running stream, or a new one (started), held by a recording (<see cref="HlsViewers.Hold"/>); doesn't wait.</summary>
    public T Hold(Guid id, Func<T> create, string holder)
    {
        lock (_starting)
        {
            // A stream whose start failed is on its way out (it stops just after saying so): a new one.
            if (!_streams.TryGetValue(id, out var stream) || stream.IsEnded || stream.FirstSegment.IsFaulted)
            {
                stream = create();
                _streams[id] = stream;
                stream.Viewers.Started(Now);
                stream.Viewers.Hold(holder);
                stream.Start();
            }
            else stream.Viewers.Hold(holder);
            return stream;
        }
    }

    /// <summary>The recording let go of the stream.</summary>
    public void Release(Guid id, string holder)
    {
        if (_streams.TryGetValue(id, out var stream)) stream.Viewers.Release(holder, Now);
    }

    public bool IsHeld(Guid id) => Get(id) is { Viewers.IsHeld: true };

    public T? Get(Guid id) => _streams.TryGetValue(id, out var s) && !s.IsEnded ? s : null;

    public bool IsStreaming(Guid id) => Get(id) is not null;

    /// <summary>A file of the stream (only the playlist and its segments), counting the viewer.</summary>
    public string? FileFor(Guid id, string name, string viewer)
    {
        if (Get(id) is not { } stream) return null;
        var segment = SegmentName().IsMatch(name);
        if (!segment && name != HlsFfmpeg.PlaylistName) return null;
        var path = Path.Combine(stream.Folder, name);
        if (!File.Exists(path)) return null;
        stream.Viewers.Touch(viewer, segment, Now);
        if (segment) stream.Served(new FileInfo(path).Length);
        return path;
    }

    /// <summary>A text file the stream makes on request (<see cref="IHlsStream.TextAsync"/>), counting the viewer.</summary>
    public async Task<string?> TextFor(Guid id, string name, string viewer, CancellationToken ct)
    {
        if (Get(id) is not { } stream || await stream.TextAsync(name, ct) is not { } text) return null;
        stream.Viewers.Touch(viewer, segment: false, Now);
        return text;
    }

    /// <summary>The viewer left (changed channel or station, closed the player).</summary>
    public void Leave(Guid id, string viewer)
    {
        if (_streams.TryGetValue(id, out var stream)) stream.Viewers.Leave(viewer, Now);
    }

    /// <summary>Ends streams nobody fetches any more (called every second), and forgets ended ones.</summary>
    public void Sweep(Func<T, string?>? extra = null)
    {
        var now = Now;
        foreach (var (id, stream) in _streams)
        {
            if (stream.IsEnded)
            {
                _streams.TryRemove(new KeyValuePair<Guid, T>(id, stream));
                continue;
            }
            var reason = stream.Viewers.ShouldStop(now, stream.FirstSegment.IsCompletedSuccessfully) ?? extra?.Invoke(stream);
            if (reason is not null) _ = stream.StopAsync(reason);
        }
    }

    public async Task StopAsync(IEnumerable<Guid> ids, string reason)
    {
        foreach (var id in ids)
            if (_streams.TryGetValue(id, out var stream))
                await stream.StopAsync(reason);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var stream in _streams.Values) await stream.StopAsync("shutting down");
    }
}
