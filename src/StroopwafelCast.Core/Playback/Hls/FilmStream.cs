using System.Buffers;
using System.Buffers.Binary;
using System.IO.Pipelines;
using Microsoft.Extensions.Logging;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Playback.Hls;

/// <summary>
/// One converted stream as HLS: ffmpeg's fragmented MP4 (<see cref="RemuxProcess"/>) cut into segment files as it comes.
/// It stays at most <see cref="Ahead"/> ahead of the last segment the player asked for: then nothing reads ffmpeg's
/// output and ffmpeg waits. Segments more than <see cref="Behind"/> back are deleted. Without a request for a segment for
/// <see cref="RemuxProcess.IdleTimeout"/> it ends.
/// </summary>
public sealed class FilmStream : IAsyncDisposable
{
    /// <summary>Film ready ahead of the last segment asked for (a fast copy would otherwise fill the disk).</summary>
    public static readonly TimeSpan Ahead = TimeSpan.FromSeconds(60);

    /// <summary>Film kept behind it: the player reads ahead, and can ask again for what it plays now.</summary>
    public static readonly TimeSpan Behind = TimeSpan.FromMinutes(2);

    /// <summary>A segment ends at the first keyframe after this many seconds, or where the next fragment would be too much.</summary>
    private const double ShortestSegment = 3, LongestSegment = HlsPlaylist.TargetDuration + 0.4; // rounds down to the target

    /// <summary>The largest <c>moov</c> or <c>moof</c> read into memory.</summary>
    private const int MaxHeaderBox = 16 << 20;

    private sealed record Segment(double Start, double Duration);

    private readonly RemuxProcess _process;
    private readonly string _folder;
    private readonly string _master;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationTokenSource _idle = new();
    private readonly Lock _lock = new();
    private readonly List<Segment> _segments = [];
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _work;
    private double _askedTo;
    private int _deleted;
    private bool _ended;
    private int _disposed;

    internal FilmStream(RemuxProcess process, Guid userId, string session, string folder, string master, ILogger logger)
    {
        (_process, UserId, Session, _folder, _master, _logger) = (process, userId, session, folder, master, logger);
        Directory.CreateDirectory(folder);
        _idle.Token.Register(() => _ = DisposeAsync().AsTask());
        _idle.CancelAfter(process.IdleTimeout);
        _work = Task.Run(WorkAsync);
    }

    public string Id => _process.Id;
    public Guid UserId { get; }
    public string Session { get; }
    internal Action? OnRemove { get; set; }

    /// <summary>
    /// Done when a player can start: two segments, or the whole of a short stream. With one, the player would run out
    /// before it looks at the playlist again (after its target duration). Fails when ffmpeg made nothing.
    /// </summary>
    public Task Ready => _ready.Task;

    /// <summary>
    /// The text of a playlist, or null when <paramref name="name"/> isn't one. Until the player asks for its first segment
    /// the playlist stays short, so that the player starts at the beginning (<see cref="HlsPlaylist.StartCount"/>).
    /// </summary>
    public string? Playlist(string name)
    {
        if (name == HlsPlaylist.Master) return _master;
        if (name != HlsPlaylist.Media) return null;
        lock (_lock)
        {
            List<double> durations = [.. _segments.Select(s => s.Duration)];
            var count = _askedTo > 0 ? durations.Count : HlsPlaylist.StartCount(durations);
            return HlsPlaylist.MediaOf(durations[..count], _ended && count == durations.Count);
        }
    }

    /// <summary>The path of the header or a segment, or null when there's none by that name (or not any more).</summary>
    public string? FileFor(string name)
    {
        if (name == HlsPlaylist.Init) return Path.Combine(_folder, HlsPlaylist.Init);
        if (!name.EndsWith(".m4s", StringComparison.Ordinal)
            || !int.TryParse(name[..^4], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number))
            return null;
        List<int> old = [];
        TaskCompletionSource? asked = null;
        lock (_lock)
        {
            if (number >= _segments.Count || number < _deleted || name != HlsPlaylist.SegmentName(number)) return null;
            var segment = _segments[number];
            if (segment.Start + segment.Duration > _askedTo)
            {
                _askedTo = segment.Start + segment.Duration;
                (asked, _asked) = (_asked, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
                while (_segments[_deleted].Start + _segments[_deleted].Duration < segment.Start - Behind.TotalSeconds) old.Add(_deleted++);
            }
        }
        asked?.TrySetResult();
        foreach (var n in old) Delete(Path.Combine(_folder, HlsPlaylist.SegmentName(n)));
        try { _idle.CancelAfter(_process.IdleTimeout); } catch (ObjectDisposedException) { } // ending just now
        return Path.Combine(_folder, name);
    }

    private async Task WorkAsync()
    {
        // ffmpeg's output through a small pipe: while the segments wait for the player, so does ffmpeg.
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 1 << 20, resumeWriterThreshold: 1 << 19, useSynchronizationContext: false));
        var copy = CopyAsync(pipe.Writer);
        try
        {
            await SegmentAsync(pipe.Reader, _stop.Token);
            await copy; // an error there ended the pipe early
            // The process is done: its GPU session and its place among the user's streams are free again.
            await _process.DisposeAsync();
            if (_segments.Count == 0) throw new RemuxException(_process.ErrorTail is { Length: > 0 } error ? error : "ffmpeg made an empty stream.");
            lock (_lock) _ended = true;
            _ready.TrySetResult();
        }
        catch (Exception ex)
        {
            await pipe.Reader.CompleteAsync();
            _ready.TrySetException(ex is RemuxException ? ex : new RemuxException($"The stream broke off: {ex.Message}"));
            _ = _ready.Task.Exception; // seen, also when nobody waits any more
            if (Volatile.Read(ref _disposed) == 1) return;
            if (ex is not (OperationCanceledException or ObjectDisposedException)) _logger.LogWarning(ex, "An HLS stream broke off");
            _ = DisposeAsync().AsTask(); // the player gets a 404, and starts a new stream where it was
        }
    }

    private async Task CopyAsync(PipeWriter writer)
    {
        try
        {
            await _process.CopyAsync(writer.AsStream(leaveOpen: true), long.MaxValue, _stop.Token);
            // ffmpeg's output also ends when it's killed: that isn't the end of the film.
            if (_process.Stopped) throw new OperationCanceledException("The stream was stopped.");
            await writer.CompleteAsync();
        }
        catch (Exception ex)
        {
            await writer.CompleteAsync(ex);
            throw;
        }
    }

    /// <summary>Cuts the stream at its boxes: the header, then fragments (<c>moof</c> and <c>mdat</c>) into segments.</summary>
    private async Task SegmentAsync(PipeReader reader, CancellationToken ct)
    {
        FileStream? file = null;
        FragmentTrack? track = null;
        double start = 0, end = 0;
        try
        {
            using var header = new MemoryStream();
            while (await BoxAsync(reader, ct) is { } box)
            {
                switch (box.Type)
                {
                    case "ftyp" or "moov" when track is null:
                        var content = await ContentAsync(reader, box, ct);
                        header.Write(content);
                        if (box.Type != "moov") break;
                        track = FragmentInfo.VideoTrack(content.AsSpan(8)) ?? throw new InvalidDataException("The stream has no video track.");
                        await File.WriteAllBytesAsync(Path.Combine(_folder, HlsPlaylist.Init), header.ToArray(), ct);
                        break;
                    case "moof" when track is not null:
                        var moof = await ContentAsync(reader, box, ct);
                        // Sound alone (after the picture ends) goes with the segment before it.
                        if (FragmentInfo.Read(moof.AsSpan(8), track) is { } fragment)
                        {
                            if (file is not null && (fragment.StartsWithKeyframe && fragment.Start - start >= ShortestSegment
                                || fragment.Start + fragment.Duration - start > LongestSegment))
                            {
                                await file.DisposeAsync();
                                file = null;
                                Add(start, fragment.Start - start);
                                await RoomAsync(fragment.Start, ct);
                            }
                            if (file is null) start = fragment.Start;
                            end = fragment.Start + fragment.Duration;
                        }
                        file ??= Create();
                        await file.WriteAsync(moof, ct);
                        break;
                    case "mdat" when file is not null:
                        await CopyBoxAsync(reader, box, file, ct);
                        break;
                    default: // what ends the file (mfra)
                        await CopyBoxAsync(reader, box, Stream.Null, ct);
                        break;
                }
            }
            if (file is not null)
            {
                await file.DisposeAsync();
                Add(start, end - start);
            }
        }
        finally
        {
            if (file is not null) await file.DisposeAsync();
        }
    }

    private FileStream Create() => new(Path.Combine(_folder, HlsPlaylist.SegmentName(_segments.Count)), new FileStreamOptions
    {
        Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.ReadWrite | FileShare.Delete, Options = FileOptions.Asynchronous,
    });

    private void Add(double start, double duration)
    {
        int count;
        lock (_lock)
        {
            _segments.Add(new Segment(start, duration));
            count = _segments.Count;
        }
        if (count >= 2) _ready.TrySetResult();
    }

    /// <summary>Waits until the player is close enough for a segment that starts at <paramref name="start"/>.</summary>
    private async Task RoomAsync(double start, CancellationToken ct)
    {
        while (true)
        {
            Task asked;
            lock (_lock)
            {
                if (start - _askedTo < Ahead.TotalSeconds) return;
                asked = _asked.Task;
            }
            await asked.WaitAsync(ct);
        }
    }

    // ---- The boxes of the stream -------------------------------------------------------------------

    private readonly record struct Box(string Type, long Size);

    /// <summary>The next box's type and size (its header stays in the reader), or null at the end.</summary>
    private static async Task<Box?> BoxAsync(PipeReader reader, CancellationToken ct)
    {
        var read = await reader.ReadAtLeastAsync(16, ct);
        var buffer = read.Buffer;
        if (buffer.IsEmpty) return null;
        if (buffer.Length < 8) throw new InvalidDataException("The stream ends inside a box.");
        var box = Parse(buffer.Slice(0, Math.Min(16, buffer.Length)).ToArray());
        reader.AdvanceTo(buffer.Start); // nothing taken, and nothing said to be looked at: what's there comes again at once
        return box;

        static Box Parse(ReadOnlySpan<byte> bytes)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(bytes);
            if (size == 1 && bytes.Length == 16) size = BinaryPrimitives.ReadInt64BigEndian(bytes[8..]); // an mdat over 4 GB
            if (size < 8) throw new InvalidDataException("The stream has a broken box.");
            return new Box(System.Text.Encoding.Latin1.GetString(bytes[4..8]), size);
        }
    }

    /// <summary>A whole box in memory, with its header.</summary>
    private static async Task<byte[]> ContentAsync(PipeReader reader, Box box, CancellationToken ct)
    {
        if (box.Size > MaxHeaderBox) throw new InvalidDataException($"The stream has a {box.Type} box of {box.Size} bytes.");
        using var memory = new MemoryStream((int)box.Size);
        await CopyBoxAsync(reader, box, memory, ct);
        return memory.ToArray();
    }

    private static async Task CopyBoxAsync(PipeReader reader, Box box, Stream to, CancellationToken ct)
    {
        for (var left = box.Size; left > 0;)
        {
            var read = await reader.ReadAsync(ct);
            if (read.Buffer.IsEmpty && read.IsCompleted) throw new InvalidDataException("The stream ends inside a box.");
            var take = read.Buffer.Slice(0, Math.Min(left, read.Buffer.Length));
            foreach (var part in take) await to.WriteAsync(part, ct);
            left -= take.Length;
            reader.AdvanceTo(take.End);
        }
    }

    // ---- The end -----------------------------------------------------------------------------------

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        OnRemove?.Invoke();
        await _stop.CancelAsync();
        await _process.DisposeAsync();
        try { await _work.WaitAsync(TimeSpan.FromSeconds(5)); } catch (TimeoutException) { }
        _idle.Dispose();
        FilmStreams.DeleteFolder(_folder);
    }

    private static void Delete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // goes with the folder
    }
}
