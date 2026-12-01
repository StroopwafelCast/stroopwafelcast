using System.Net.Sockets;

namespace StroopwafelCast.Core.Radio.Internet;

/// <summary>
/// The HttpClient for internet radio streams: long-lived responses, no overall timeout, redirects followed, and old
/// SHOUTcast servers' <c>ICY 200 OK</c> status line read as HTTP/1.0 (over plain http; SocketsHttpHandler refuses it).
/// </summary>
public static class RadioHttp
{
    public const string ClientName = "radio-stream";

    public static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 5,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectCallback = async (context, ct) =>
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(context.DnsEndPoint, ct);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
            var stream = new NetworkStream(socket, ownsSocket: true);
            return context.InitialRequestMessage.RequestUri?.Scheme == Uri.UriSchemeHttp ? new IcyStatusStream(stream) : stream;
        },
    };
}

/// <summary>Rewrites a response that starts with <c>ICY </c> to start with <c>HTTP/1.0 </c>; everything else passes through.</summary>
public sealed class IcyStatusStream(Stream inner) : Stream
{
    private static readonly byte[] Icy = "ICY "u8.ToArray();
    private static readonly byte[] Http = "HTTP/1.0 "u8.ToArray();
    private byte[]? _pending;
    private int _pendingOffset;
    private bool _checked;

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        if (!_checked)
        {
            _checked = true;
            var head = new byte[Icy.Length];
            var got = 0;
            while (got < head.Length)
            {
                var n = await inner.ReadAsync(head.AsMemory(got), ct);
                if (n == 0) break;
                got += n;
            }
            _pending = got == Icy.Length && head.AsSpan().SequenceEqual(Icy) ? Http : head[..got];
        }
        if (_pending is { } pending && _pendingOffset < pending.Length)
        {
            var n = Math.Min(buffer.Length, pending.Length - _pendingOffset);
            pending.AsSpan(_pendingOffset, n).CopyTo(buffer.Span);
            _pendingOffset += n;
            return n;
        }
        return await inner.ReadAsync(buffer, ct);
    }

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => inner.WriteAsync(buffer, ct);
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => inner.WriteAsync(buffer, offset, count, ct);
    public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
    public override void Flush() => inner.Flush();
    public override bool CanRead => true;
    public override bool CanWrite => inner.CanWrite;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }

    public override ValueTask DisposeAsync() => inner.DisposeAsync();
}

/// <summary>
/// Audio from an Icecast/SHOUTcast stream asked with <c>Icy-MetaData: 1</c>: every <c>icy-metaint</c> bytes a length
/// byte and that many 16-byte blocks of metadata (<c>StreamTitle='Artist - Title';</c>) are cut out.
/// </summary>
public sealed class IcyReader(Stream body, int interval)
{
    private readonly int _interval = interval;
    private int _untilMeta = interval;

    /// <summary>Reads audio bytes; a new title goes to <paramref name="onTitle"/>. Returns 0 at the end of the stream.</summary>
    public async Task<int> ReadAsync(Memory<byte> buffer, Action<string> onTitle, CancellationToken ct)
    {
        if (_interval <= 0) return await body.ReadAsync(buffer, ct);
        while (_untilMeta == 0)
        {
            var length = new byte[1];
            if (await ReadExactlyOrEndAsync(length, ct) == 0) return 0;
            var size = length[0] * 16;
            if (size > 0)
            {
                var meta = new byte[size];
                if (await ReadExactlyOrEndAsync(meta, ct) < size) return 0;
                if (Title(meta) is { } title) onTitle(title);
            }
            _untilMeta = _interval;
        }
        var n = await body.ReadAsync(buffer[..Math.Min(buffer.Length, _untilMeta)], ct);
        _untilMeta -= n;
        return n;
    }

    private async Task<int> ReadExactlyOrEndAsync(byte[] buffer, CancellationToken ct)
    {
        var got = 0;
        while (got < buffer.Length)
        {
            var n = await body.ReadAsync(buffer.AsMemory(got), ct);
            if (n == 0) break;
            got += n;
        }
        return got;
    }

    /// <summary>The StreamTitle of a metadata block (UTF-8, else Latin-1), or null.</summary>
    public static string? Title(ReadOnlySpan<byte> meta)
    {
        var end = meta.IndexOf((byte)0);
        if (end >= 0) meta = meta[..end];
        var text = LiveTv.LiveTvHttp.Decode(meta);
        const string key = "StreamTitle='";
        var start = text.IndexOf(key, StringComparison.Ordinal);
        if (start < 0) return null;
        start += key.Length;
        var stop = text.IndexOf("';", start, StringComparison.Ordinal);
        var title = (stop < 0 ? text[start..] : text[start..stop]).Trim();
        return title.Length == 0 || title == "-" ? null : title;
    }
}
