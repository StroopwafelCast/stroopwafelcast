using System.Collections.Concurrent;

namespace StroopwafelCast.Core.Recordings;

/// <summary>
/// The broadcast's bytes on their way into a recording made as broadcast: filled on the input's thread (a tuner's
/// packets, a connection's chunks), which mustn't wait, and emptied by the recording every second. Past
/// <see cref="MaxBytes"/> queued (the disk can't keep up) chunks are dropped and counted.
/// </summary>
public sealed class TapQueue
{
    public const long MaxBytes = 64L * 1024 * 1024;

    private readonly ConcurrentQueue<byte[]> _chunks = new();
    private long _queued, _dropped;

    public long DroppedBytes => Interlocked.Read(ref _dropped);

    public void Push(byte[] chunk)
    {
        if (Interlocked.Read(ref _queued) + chunk.Length > MaxBytes)
        {
            Interlocked.Add(ref _dropped, chunk.Length);
            return;
        }
        Interlocked.Add(ref _queued, chunk.Length);
        _chunks.Enqueue(chunk);
    }

    public bool TryTake(out byte[] chunk)
    {
        if (!_chunks.TryDequeue(out chunk!)) return false;
        Interlocked.Add(ref _queued, -chunk.Length);
        return true;
    }

    /// <summary>Throws away what's queued (the recording isn't writing yet).</summary>
    public void Clear()
    {
        while (TryTake(out _))
        {
        }
    }
}

/// <summary>How far a recording made as broadcast got, by when its bytes arrived: a pause of over 3 s is missing.</summary>
public sealed class TapProgress : IRecordingProgress
{
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(3);

    public DateTime? FirstUtc { get; private set; }
    public DateTime Cursor { get; private set; }
    public TimeSpan Missed { get; private set; }

    /// <summary>Bytes arrived up to <paramref name="now"/>, read every <paramref name="poll"/>.</summary>
    public void Took(DateTime now, TimeSpan poll)
    {
        if (FirstUtc is null) FirstUtc = now;
        else if (now - Cursor > Gap) Missed += now - Cursor - poll;
        Cursor = now;
    }
}
