using StroopwafelCast.Core.Network;
using System.Net;
using System.Text;
using System.Threading.Channels;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.LiveTv;

namespace StroopwafelCast.Core.Radio.Internet;

/// <summary>
/// An internet radio station. The link is followed to the stream: through <c>.pls</c>/<c>.m3u</c> indirection (at most
/// twice); an HLS stream is opened by ffmpeg itself; anything else (Icecast/SHOUTcast MP3, AAC, Ogg, FLAC) is read here
/// with <c>Icy-MetaData: 1</c>, its titles cut out into <see cref="NowPlaying"/>, the audio piped to ffmpeg.
/// </summary>
public sealed class InternetInput : IRadioInput
{
    private const int MaxHops = 2;
    private const int TextLimit = 64 * 1024;

    private readonly CancellationTokenSource _ended = new();
    private readonly HttpResponseMessage? _response;
    private readonly Channel<byte[]>? _data;

    private InternetInput(IReadOnlyList<string> inputArgs, string summary, HttpResponseMessage? response, Channel<byte[]>? data)
    {
        InputArgs = inputArgs;
        Summary = summary;
        _response = response;
        _data = data;
    }

    public IReadOnlyList<string> InputArgs { get; }
    public ChannelReader<byte[]>? Data => _data?.Reader;
    public string Summary { get; }
    public CancellationToken Ended => _ended.Token;
    public string? EndReason { get; private set; }

    public static async Task<InternetInput> OpenAsync(HttpClient client, string url, string? userAgent, string? referrer, NowPlaying now,
        TimeProvider time, CancellationToken ct, bool atHome = false, OutgoingProxy? proxy = null)
    {
        var current = LiveTvHttp.AsUrl(url) ?? throw new StationUnavailableException("The station's link isn't a web address.");
        for (var hop = 0; ; hop++)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.TryAddWithoutValidation("Icy-MetaData", "1");
            request.Headers.TryAddWithoutValidation("User-Agent", AppUserAgent.Or(userAgent));
            if (referrer is not null) request.Headers.TryAddWithoutValidation("Referer", referrer);
            request.MayGoHome(atHome);
            HttpResponseMessage response;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                try
                {
                    response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
                {
                    throw new StationUnavailableException($"The station can't be reached ({LiveTvHttp.Describe(ex)}).");
                }
            }
            if (!response.IsSuccessStatusCode)
            {
                var code = (int)response.StatusCode;
                response.Dispose();
                throw new StationUnavailableException(code == (int)HttpStatusCode.NotFound
                    ? "The station's stream isn't there any more (404)." : $"The station answered {code}.");
            }
            var final = response.RequestMessage?.RequestUri ?? current;
            var type = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
            var body = await response.Content.ReadAsStreamAsync(ct);
            var head = new byte[4096];
            var got = await ReadAtLeastAsync(body, head, 16, ct);
            head = head[..got];

            if (IsText(type, head))
            {
                var text = Encoding.UTF8.GetString(head) + await ReadTextAsync(body, TextLimit - got, ct);
                response.Dispose();
                if (text.Contains("#EXT-X-", StringComparison.Ordinal))
                    return Hls(final, userAgent, referrer, proxy?.Arguments(final, atHome) ?? []);
                var next = (M3uParser.IsPls(text) ? M3uParser.ParsePls(new StringReader(text)) : M3uParser.Parse(new StringReader(text)))
                    .Entries.Select(e => Resolve(final, e.Url)).FirstOrDefault(u => u is not null);
                if (next is null) throw new StationUnavailableException(text.TrimStart().StartsWith('<')
                    ? "The station's link is a web page, not a stream." : "The station's playlist has no stream in it.");
                if (hop >= MaxHops) throw new StationUnavailableException("The station's links go round in circles.");
                current = next;
                continue;
            }

            var format = Format(type, head);
            var metaInt = int.TryParse(response.Headers.TryGetValues("icy-metaint", out var values) ? values.FirstOrDefault() : null, out var m) ? m : 0;
            var name = response.Headers.TryGetValues("icy-name", out var names) ? names.FirstOrDefault() : null;
            var data = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(256) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
            var args = new List<string> { "-thread_queue_size", "1024" };
            if (format is not null) args.AddRange(["-f", format]);
            args.AddRange(["-i", "pipe:0"]);
            var input = new InternetInput(args, $"{(format ?? "audio").ToUpperInvariant()} · {final.Host}", response, data);
            _ = input.PumpAsync(body, head, metaInt, now, time);
            if (name is { Length: > 0 } && metaInt == 0) now.Add(null, time.GetUtcNow().UtcDateTime);
            return input;
        }
    }

    private static InternetInput Hls(Uri url, string? userAgent, string? referrer, IReadOnlyList<string> proxy)
    {
        var args = new List<string> { "-user_agent", AppUserAgent.Or(userAgent) };
        if (referrer is not null) args.AddRange(["-headers", $"Referer: {referrer}\r\n"]);
        args.AddRange(proxy);
        args.AddRange(["-reconnect", "1", "-reconnect_streamed", "1", "-reconnect_delay_max", "5", "-i", url.AbsoluteUri]);
        return new InternetInput(args, $"HLS · {url.Host}", null, null);
    }

    /// <summary>Copies the (ICY-stripped) audio to ffmpeg's queue until the stream ends or the input is disposed.</summary>
    private async Task PumpAsync(Stream body, byte[] head, int metaInt, NowPlaying now, TimeProvider time)
    {
        var ct = _ended.Token;
        try
        {
            // The first bytes were read to tell what this is; they're audio (and maybe the first metadata) too.
            var source = metaInt > 0 ? new IcyReader(new PrefixedStream(head, body), metaInt) : null;
            if (source is null && head.Length > 0) await _data!.Writer.WriteAsync(head, ct);
            var buffer = new byte[16 * 1024];
            while (true)
            {
                var n = source is not null
                    ? await source.ReadAsync(buffer, title => now.Add(title, time.GetUtcNow().UtcDateTime), ct)
                    : await body.ReadAsync(buffer, ct);
                if (n == 0)
                {
                    EndReason = "the station ended its stream";
                    break;
                }
                await _data!.Writer.WriteAsync(buffer[..n], ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            EndReason ??= "stopped";
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or ObjectDisposedException)
        {
            EndReason = "the connection dropped";
        }
        _data!.Writer.TryComplete();
        await _ended.CancelAsync();
    }

    private static Uri? Resolve(Uri baseUri, string link) =>
        Uri.TryCreate(baseUri, link.Trim(), out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri : null;

    private static bool IsText(string type, ReadOnlySpan<byte> head)
    {
        if (type.StartsWith("audio/", StringComparison.Ordinal) && !type.Contains("mpegurl", StringComparison.Ordinal)
            && !type.Contains("scpls", StringComparison.Ordinal) && !type.Contains("x-pls", StringComparison.Ordinal))
            return false;
        var start = head;
        if (start.StartsWith("﻿"u8)) start = start[3..];
        while (start.Length > 0 && start[0] is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t') start = start[1..];
        return start.StartsWith("#EXTM3U"u8) || start.StartsWith("#EXTINF"u8) || start.StartsWith("[playlist]"u8) || start.StartsWith("[Playlist]"u8)
               || start.StartsWith("http://"u8) || start.StartsWith("https://"u8) || start.StartsWith("<"u8)
               || type.Contains("mpegurl", StringComparison.Ordinal) || type.Contains("pls", StringComparison.Ordinal) || type.StartsWith("text/", StringComparison.Ordinal);
    }

    /// <summary>ffmpeg's demuxer for the stream, from its type, else its first bytes; null lets ffmpeg probe.</summary>
    public static string? Format(string type, ReadOnlySpan<byte> head)
    {
        switch (type)
        {
            case "audio/mpeg" or "audio/mp3" or "audio/mpeg3" or "audio/x-mpeg": return "mp3";
            case "audio/aac" or "audio/aacp" or "audio/x-aac" or "audio/x-aacp": return "aac";
            case "audio/ogg" or "application/ogg" or "audio/opus" or "audio/vorbis": return "ogg";
            case "audio/flac" or "audio/x-flac": return "flac";
        }
        if (head.StartsWith("OggS"u8)) return "ogg";
        if (head.StartsWith("fLaC"u8)) return "flac";
        if (head.StartsWith("ID3"u8)) return "mp3";
        if (head.Length >= 2 && head[0] == 0xFF && (head[1] & 0xF6) == 0xF0) return "aac"; // ADTS sync, layer 0
        if (head.Length >= 2 && head[0] == 0xFF && (head[1] & 0xE0) == 0xE0) return "mp3";
        return null;
    }

    private static async Task<int> ReadAtLeastAsync(Stream body, byte[] buffer, int minimum, CancellationToken ct)
    {
        var got = 0;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            while (got < minimum)
            {
                var n = await body.ReadAsync(buffer.AsMemory(got), timeout.Token);
                if (n == 0) break;
                got += n;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new StationUnavailableException("The station sends nothing.");
        }
        if (got == 0) throw new StationUnavailableException("The station sends nothing.");
        return got;
    }

    private static async Task<string> ReadTextAsync(Stream body, int limit, CancellationToken ct)
    {
        var buffer = new byte[Math.Max(0, limit)];
        var got = 0;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            while (got < buffer.Length)
            {
                var n = await body.ReadAsync(buffer.AsMemory(got), timeout.Token);
                if (n == 0) break;
                got += n;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
        }
        return Encoding.UTF8.GetString(buffer, 0, got);
    }

    public async ValueTask DisposeAsync()
    {
        EndReason ??= "stopped";
        await _ended.CancelAsync();
        _data?.Writer.TryComplete();
        _response?.Dispose();
    }

    /// <summary>The bytes already read, then the rest of the stream.</summary>
    private sealed class PrefixedStream(byte[] prefix, Stream rest) : Stream
    {
        private int _offset;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_offset < prefix.Length)
            {
                var n = Math.Min(buffer.Length, prefix.Length - _offset);
                prefix.AsSpan(_offset, n).CopyTo(buffer.Span);
                _offset += n;
                return n;
            }
            return await rest.ReadAsync(buffer, ct);
        }

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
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
