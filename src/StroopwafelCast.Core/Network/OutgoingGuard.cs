using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;
using StroopwafelCast.Core.Configuration;

namespace StroopwafelCast.Core.Network;

/// <summary>A request that may only go to the internet was led to the home network.</summary>
public sealed class HomeNetworkException(string host) : IOException($"{host} leads to the home network");

/// <summary>
/// Every request the server sends goes through this (docs/outside-data.md): a server on the internet, or whoever hacked
/// it, can't lead us to a device at home through a redirect, a link or a name that resolves there. What counts is the
/// address that is connected to, so a name that changes after a check doesn't help. Requests may go home when their
/// address was chosen by an administrator (<see cref="OutgoingRequests.MayGoHome"/>, or a setting). Answers are cut off
/// at a size too.
/// </summary>
public sealed class OutgoingGuard(IOptions<StroopwafelCastOptions> options)
{
    /// <summary>More than any answer we ask for that isn't a stream or a guide (an Xtream account's channels: tens of MB).</summary>
    public const long MaxAnswerBytes = 64 * 1024 * 1024;

    /// <summary>The services someone points elsewhere in the settings: a mirror at home, a test's fake.</summary>
    private readonly HashSet<string> _configured = Addresses(options.Value).Except(Addresses(new StroopwafelCastOptions()))
        .Select(a => Uri.TryCreate(a.Replace("{0}", "en"), UriKind.Absolute, out var uri) ? uri.Authority : null).OfType<string>()
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> Addresses(StroopwafelCastOptions o) =>
    [
        o.Tmdb.BaseUrl, o.Tmdb.ImageBaseUrl, o.Import.PlexTvUrl,
        o.MusicInfo.MusicBrainzUrl, o.MusicInfo.WikidataUrl, o.MusicInfo.WikipediaUrl, o.MusicInfo.CommonsUrl, o.MusicInfo.DeezerUrl,
        o.MusicInfo.CoverArtUrl, o.MusicInfo.ListenBrainzUrl,
    ];

    /// <summary>The handler for a client. <paramref name="create"/>: its settings; <paramref name="wrap"/>: around the connection.</summary>
    /// <param name="unlimited">Answers of any size: streams, and what its caller limits itself.</param>
    public HttpMessageHandler Handler(Func<SocketsHttpHandler>? create = null, bool unlimited = false, Func<HttpRequestMessage, Stream, Stream>? wrap = null) =>
        new GuardedHandler(_configured, create ?? (() => new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15) }), unlimited ? null : MaxAnswerBytes, wrap);

    /// <summary>Connects to a name or address: with <paramref name="mayGoHome"/> anywhere, else never to the home network.</summary>
    public static async Task<Socket> ConnectAsync(string host, int port, bool mayGoHome, CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync(host, ct);
        if (addresses.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
        if (!mayGoHome)
        {
            addresses = addresses.Where(a => !HomeAddresses.Contains(a)).ToArray();
            if (addresses.Length == 0) throw new HomeNetworkException(host);
        }
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, port, ct);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Whether requests to this address go through a proxy the system is set to: then that decides where they go.</summary>
    public static bool HasProxy(Uri? url) => ProxyFor(url) is not null;

    private static Uri? ProxyFor(Uri? url)
    {
        var proxy = url is null ? null : HttpClient.DefaultProxy.GetProxy(url);
        return proxy == url ? null : proxy; // a bypassed address comes back as it is
    }

    /// <summary>
    /// Two sets of connections: one that may go home and one that may not, so a request that may not never gets a
    /// connection another one left open.
    /// </summary>
    private sealed class GuardedHandler(HashSet<string> configured, Func<SocketsHttpHandler> create, long? maxBytes, Func<HttpRequestMessage, Stream, Stream>? wrap)
        : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _outside = Invoker(create(), false, wrap);
        private readonly HttpMessageInvoker _anywhere = Invoker(create(), true, wrap);

        private static HttpMessageInvoker Invoker(SocketsHttpHandler handler, bool mayGoHome, Func<HttpRequestMessage, Stream, Stream>? wrap)
        {
            handler.ConnectCallback = async (context, ct) =>
            {
                var request = context.InitialRequestMessage;
                var target = context.DnsEndPoint;
                var toProxy = ProxyFor(request.RequestUri) is { } proxy && proxy.IdnHost == target.Host && proxy.Port == target.Port;
                var stream = new NetworkStream(await ConnectAsync(target.Host, target.Port, mayGoHome || toProxy, ct), ownsSocket: true);
                return wrap?.Invoke(request, stream) ?? stream;
            };
            return new HttpMessageInvoker(handler, disposeHandler: true);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var mayGoHome = OutgoingRequests.IsAllowedHome(request) || configured.Contains(request.RequestUri!.Authority);
            var response = await (mayGoHome ? _anywhere : _outside).SendAsync(request, ct);
            if (maxBytes is not { } max) return response;
            if (response.Content.Headers.ContentLength > max)
            {
                response.Dispose();
                throw TooLarge(max);
            }
            response.Content = new LimitedContent(response.Content, max);
            return response;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _outside.Dispose();
                _anywhere.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private static HttpRequestException TooLarge(long max) =>
        new(HttpRequestError.ConfigurationLimitExceeded, $"The answer is larger than {max / (1024 * 1024)} MB");

    private sealed class LimitedContent : HttpContent
    {
        private readonly HttpContent _inner;
        private readonly long _max;

        public LimitedContent(HttpContent inner, long max)
        {
            (_inner, _max) = (inner, max);
            foreach (var header in inner.Headers.NonValidated) Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        protected override async Task<Stream> CreateContentReadStreamAsync() => new LimitedStream(await _inner.ReadAsStreamAsync(), _max);

        protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken ct) => new LimitedStream(await _inner.ReadAsStreamAsync(ct), _max);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, default);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            await using var body = await CreateContentReadStreamAsync(ct);
            await body.CopyToAsync(stream, ct);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class LimitedStream(Stream inner, long max) : Stream
    {
        private long _read;

        // An IOException, like any answer that breaks off halfway.
        private int Count(int n) => (_read += n) > max ? throw new IOException(TooLarge(max).Message) : n;

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));
        public override int Read(Span<byte> buffer) => Count(inner.Read(buffer));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => Count(await inner.ReadAsync(buffer, ct));
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => Count(await inner.ReadAsync(buffer.AsMemory(offset, count), ct));

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync() => inner.DisposeAsync();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

public static class OutgoingRequests
{
    private static readonly HttpRequestOptionsKey<bool> Home = new("StroopwafelCast.MayGoHome");

    /// <summary>
    /// This request, and where it's sent on to, may go to the home network: only for an address an administrator chose,
    /// never for one another server gave.
    /// </summary>
    public static HttpRequestMessage MayGoHome(this HttpRequestMessage request, bool may = true)
    {
        request.Options.Set(Home, may);
        return request;
    }

    internal static bool IsAllowedHome(HttpRequestMessage request) => request.Options.TryGetValue(Home, out var may) && may;
}
