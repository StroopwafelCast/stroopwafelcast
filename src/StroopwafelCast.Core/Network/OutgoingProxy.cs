using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Network;

/// <summary>
/// <see cref="OutgoingGuard"/> for ffmpeg, which reads an HLS stream itself: a playlist names segments, keys and other
/// playlists anywhere. ffmpeg sends all of them through this small HTTP proxy, which connects for it, never to the home
/// network. It listens on this computer only and starts with the first stream.
/// </summary>
/// <param name="connect">Connects to a host and port; tests give their own.</param>
public sealed class OutgoingProxy(ILogger<OutgoingProxy> logger, Func<string, int, CancellationToken, Task<Socket>>? connect = null) : IDisposable
{
    private const int MaxHeaderBytes = 64 * 1024;
    private static readonly TimeSpan ConnectLimit = TimeSpan.FromSeconds(15);

    private readonly Func<string, int, CancellationToken, Task<Socket>> _connect = connect ?? ((host, port, ct) => OutgoingGuard.ConnectAsync(host, port, false, ct));
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _lock = new();
    private TcpListener? _listener;

    /// <summary>
    /// ffmpeg's options for an input: through the proxy, or none for a source that may go home, and where the system has
    /// a proxy of its own (ffmpeg uses that one itself).
    /// </summary>
    public IReadOnlyList<string> Arguments(Uri url, bool mayGoHome) =>
        mayGoHome || OutgoingGuard.HasProxy(url) ? [] : ["-http_proxy", Address()];

    private string Address()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_stop.IsCancellationRequested, this);
            if (_listener is null)
            {
                // ffmpeg goes around a proxy for the names in no_proxy, which only means something with a proxy set.
                foreach (var name in new[] { "no_proxy", "NO_PROXY" }) Environment.SetEnvironmentVariable(name, null);
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                _listener = listener;
                _ = Task.Run(() => AcceptAsync(listener));
            }
            return $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture)}";
        }
    }

    private async Task AcceptAsync(TcpListener listener)
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await listener.AcceptSocketAsync(_stop.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException ex)
            {
                logger.LogWarning("The proxy for ffmpeg missed a connection: {Message}", ex.Message);
                await Task.Delay(100);
                continue;
            }
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    /// <summary>One request, then the connection ends (ffmpeg opens another): a connection never serves two hosts.</summary>
    private async Task ServeAsync(Socket socket)
    {
        socket.NoDelay = true;
        await using var client = new NetworkStream(socket, ownsSocket: true);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            limit.CancelAfter(ConnectLimit);
            if (await ReadHeadAsync(client, limit.Token) is not var (head, rest) || Parse(head) is not { } request)
            {
                await AnswerAsync(client, "400 Bad Request");
                return;
            }
            Socket upstream;
            try
            {
                upstream = await _connect(request.Host, request.Port, limit.Token);
            }
            catch (HomeNetworkException)
            {
                logger.LogWarning("A stream led to {Host}, which is on the home network: refused", request.Host);
                await AnswerAsync(client, "403 Forbidden");
                return;
            }
            catch (Exception ex) when (ex is SocketException or ArgumentException || ex is OperationCanceledException && !_stop.IsCancellationRequested)
            {
                await AnswerAsync(client, "502 Bad Gateway");
                return;
            }
            upstream.NoDelay = true;
            await using var server = new NetworkStream(upstream, ownsSocket: true);
            if (request.Head is { } own) await server.WriteAsync(Encoding.Latin1.GetBytes(own), _stop.Token);
            else await client.WriteAsync("HTTP/1.1 200 Connection established\r\n\r\n"u8.ToArray(), _stop.Token);
            if (rest.Length > 0) await server.WriteAsync(rest, _stop.Token);
            await await Task.WhenAny(server.CopyToAsync(client, _stop.Token), client.CopyToAsync(server, _stop.Token));
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // Either side went away: the other one is closed with it.
        }
    }

    private static async Task<(string Head, byte[] Body)?> ReadHeadAsync(Stream client, CancellationToken ct)
    {
        var buffer = new byte[MaxHeaderBytes];
        var length = 0;
        while (length < buffer.Length)
        {
            var n = await client.ReadAsync(buffer.AsMemory(length), ct);
            if (n == 0) return null;
            length += n;
            var end = buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8);
            if (end >= 0) return (Encoding.Latin1.GetString(buffer, 0, end), buffer[(end + 4)..length]);
        }
        return null;
    }

    /// <summary>
    /// Where a request goes, and what is sent there: nothing for <c>CONNECT host:port</c> (https, a tunnel), else the
    /// request with only its path, on a connection for it alone.
    /// </summary>
    public static (string Host, int Port, string? Head)? Parse(string head)
    {
        var lines = head.Split("\r\n");
        if (lines[0].Split(' ') is not [var method, var target, var version]) return null;
        if (method == "CONNECT")
            return Uri.TryCreate("https://" + target, UriKind.Absolute, out var tunnel) && tunnel.PathAndQuery == "/" && tunnel.UserInfo.Length == 0
                ? (tunnel.IdnHost, tunnel.Port, null)
                : null;
        if (method is not ("GET" or "HEAD") || !Uri.TryCreate(target, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttp) return null;
        // The path as it was sent: Uri writes some characters differently.
        var start = target.AsSpan("http://".Length).IndexOfAny('/', '?');
        var path = start < 0 ? "/" : target[("http://".Length + start)..];
        if (path[0] == '?') path = "/" + path;
        var headers = lines.Skip(1).Where(l => !l.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase) && !l.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase));
        return (url.IdnHost, url.Port, string.Join("\r\n", [$"{method} {path} {version}", .. headers, "Connection: close", "", ""]));
    }

    private static Task AnswerAsync(Stream client, string status) =>
        client.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n")).AsTask();

    public void Dispose()
    {
        lock (_lock)
        {
            _stop.Cancel();
            _listener?.Dispose();
        }
    }
}
