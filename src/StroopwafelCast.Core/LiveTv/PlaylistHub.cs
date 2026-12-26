using StroopwafelCast.Core.Network;
using System.Collections.Concurrent;
using System.Net;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv.Hls;
using StroopwafelCast.Core.LiveTv.Tuners;
using StroopwafelCast.Core.LiveTv.Tvheadend;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Core.LiveTv;

/// <summary>How a playlist channel plays: relayed as it is, or converted from raw MPEG-TS or from HLS browsers can't decode.</summary>
public enum PlaylistPlayMode
{
    Proxy,
    ConvertTs,
    ConvertHls,
}

/// <summary>
/// A playlist channel as <see cref="PlaylistHub"/> needs it. <c>Refused</c>: what to say when the stream refuses the
/// connection (an Xtream account at its connection limit), instead of the bare status. <c>Login</c>: answers the
/// stream's 401 (a tvheadend server's user); <c>SourceKind</c>: a tvheadend stream's refusals are worded by status;
/// <c>AtHome</c>: its playlist is at home, so the stream may be (<see cref="SourceHome"/>).
/// </summary>
public sealed record PlaylistChannel(
    Guid Id, string Name, Guid SourceId, string SourceName, int? MaxStreams, string StreamUrl, string? UserAgent, string? Referrer, PlaylistPlayMode Mode,
    string? Refused = null, HttpLogin? Login = null, PlaylistKind SourceKind = PlaylistKind.M3u, bool AtHome = false);

/// <summary>A converted playlist channel now, for the admin.</summary>
public sealed record PlaylistStreamStatus(Guid ChannelId, string ChannelName, ConversionStatus Status, bool Recording);

/// <summary>Every connection a playlist allows is in use; the message says so.</summary>
public sealed class SourceBusyException(string message) : Exception(message);

/// <summary>The channel's stream couldn't be reached or refused (a 502 for the player, with the reason).</summary>
public sealed class StreamUnreachableException(string message) : Exception(message);

/// <summary>
/// Playlist channels: relayed as they are through <see cref="LiveStreamHub"/>, or converted (raw MPEG-TS, HLS in codecs
/// browsers can't decode) into our own HLS in data/cache/live/{channel} with a 30-minute window, like tuner channels:
/// one conversion per channel, shared by every viewer. A playlist may allow only so many channels at once
/// (<see cref="PlaylistChannel.MaxStreams"/>, a provider's connection limit): a channel already streaming is joined for
/// free; at the limit, streams nobody watches any more give way, else <see cref="SourceBusyException"/>.
/// </summary>
public sealed class PlaylistHub(
    LiveStreamHub hub,
    IHttpClientFactory http,
    FfmpegLocator locator,
    TranscodeHardware hardware,
    TranscodeSlots slots,
    StroopwafelCastPaths paths,
    IOptions<StroopwafelCastOptions> options,
    TimeProvider time,
    ILoggerFactory loggers,
    OutgoingProxy outgoing) : IAsyncDisposable
{
    public static TimeSpan FirstSegmentTimeout { get; set; } = TimeSpan.FromSeconds(20);

    private readonly HlsStreams<PlaylistConversion> _streams = new(Path.Combine(paths.CacheDir, "live"), time, loggers.CreateLogger<PlaylistHub>());
    private readonly ConcurrentDictionary<Guid, bool> _subtitled = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _sourceGates = new();

    private ConversionHost Host { get; } = new(locator, hardware, slots, time, loggers.CreateLogger<PlaylistHub>());
    private ConversionSettings Settings => new(options.Value.LiveTv.PauseMinutes, options.Value.LiveTv.MaxrateKbps, FirstSegmentTimeout);
    private HttpClient Client => http.CreateClient(LiveTvHttp.StreamClientName);
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private OutgoingProxy Outgoing => outgoing;

    public string Root => _streams.Root;

    /// <summary>Removes what an earlier run left (nothing streams at startup).</summary>
    public void ClearCache() => _streams.ClearCache();

    /// <summary>
    /// Gets the channel ready for <paramref name="viewer"/>: a relayed channel's session is opened (it counts against
    /// the playlist's limit from now on), a converted one is started or joined and has its first segment. True when it
    /// plays converted (our playlist), false when relayed. Throws <see cref="SourceBusyException"/>,
    /// <see cref="StreamUnreachableException"/>, <see cref="ChannelUnavailableException"/> and a busy <see cref="RemuxException"/>.
    /// </summary>
    public async Task<bool> PlayAsync(PlaylistChannel channel, string viewer, CancellationToken ct)
    {
        // Being recorded: everyone watches the recording's conversion (one connection, and the rewind window).
        if (_streams.IsHeld(channel.Id))
        {
            var joined = _streams.Join(channel.Id, () => new PlaylistConversion(this, channel), viewer);
            await joined.FirstSegment.WaitAsync(ct);
            return true;
        }
        var converted = channel.Mode != PlaylistPlayMode.Proxy;
        // A channel that plays another way now: the other kind of stream goes.
        if (converted) hub.End(channel.Id, "it plays converted now");
        else if (_streams.Get(channel.Id) is { } running) await running.StopAsync("it plays as it is now");

        PlaylistConversion? stream;
        if (channel.MaxStreams is { } max)
        {
            var gate = _sourceGates.GetOrAdd(channel.SourceId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(ct);
            try
            {
                await MakeRoomAsync(channel, viewer, max);
                stream = Reserve(channel, viewer);
            }
            finally
            {
                gate.Release();
            }
        }
        else stream = Reserve(channel, viewer);
        if (stream is not null) await stream.FirstSegment.WaitAsync(ct);
        return converted;
    }

    /// <summary>
    /// Holds the channel's conversion for a recording (<paramref name="holder"/>) and waits for its first segment. A
    /// recording always converts (copying the picture where browsers play it), so a relayed channel's viewers move to
    /// the conversion: its relay ends, and their players ask for it again. At the playlist's limit, streams nobody
    /// watches give way; with <paramref name="evict"/> (the recording wins), so do streams people watch that no
    /// recording holds. Throws like <see cref="PlayAsync"/>.
    /// </summary>
    public async Task<LiveConversion> RecordAsync(PlaylistChannel channel, string holder, bool evict, CancellationToken ct)
    {
        hub.End(channel.Id, "it's being recorded");
        PlaylistConversion stream;
        if (channel.MaxStreams is { } max)
        {
            var gate = _sourceGates.GetOrAdd(channel.SourceId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(ct);
            try
            {
                await MakeRoomAsync(channel, holder, max, evict);
                stream = _streams.Hold(channel.Id, () => new PlaylistConversion(this, channel), holder);
            }
            finally
            {
                gate.Release();
            }
        }
        else stream = _streams.Hold(channel.Id, () => new PlaylistConversion(this, channel), holder);
        await stream.FirstSegment.WaitAsync(ct);
        return stream;
    }

    /// <summary>The recording is done with the channel: its conversion lingers like one whose viewers left (unless people watch).</summary>
    public void Release(Guid channelId, string holder) => _streams.Release(channelId, holder);

    /// <summary>The channel's running conversion (to follow its playlist), or null.</summary>
    public LiveConversion? Get(Guid channelId) => _streams.Get(channelId);

    /// <summary>A recording holds the channel's conversion: relayed requests for it are refused, so players move to it.</summary>
    public bool IsHeld(Guid channelId) => _streams.IsHeld(channelId);

    /// <summary>
    /// Stops the transcoding stream with the fewest viewers that no recording holds, so a recording gets its
    /// transcode slot (films are never stopped for one). False when there's none.
    /// </summary>
    public async Task<bool> GiveUpTranscodeAsync(string reason)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var victim = _streams.All.Where(s => !s.IsEnded && s.Transcodes && !s.Viewers.IsHeld)
            .OrderBy(s => s.Viewers.Count(now, TimeSpan.FromSeconds(30))).FirstOrDefault();
        if (victim is null) return false;
        await victim.StopAsync(reason);
        return true;
    }

    private PlaylistConversion? Reserve(PlaylistChannel channel, string viewer)
    {
        if (channel.Mode == PlaylistPlayMode.Proxy)
        {
            hub.Open(new LiveUpstream(channel.Id, channel.Name, channel.UserAgent, channel.Referrer, channel.SourceId, channel.AtHome), viewer);
            return null;
        }
        return _streams.Join(channel.Id, () => new PlaylistConversion(this, channel), viewer);
    }

    private sealed record Busy(Guid ChannelId, Func<string, bool> IsAbandoned, bool Held, int Viewers, Func<string, Task> StopAsync);

    /// <summary>The channels of a playlist streaming now, relayed and converted (a held conversion first, so it's the one counted).</summary>
    private List<Busy> BusyStreams(Guid sourceId) =>
        _streams.All.Where(s => !s.IsEnded && s.Channel.SourceId == sourceId)
            .Select(s => new Busy(s.Channel.Id, v => s.Viewers.IsAbandoned(v, Now), s.Viewers.IsHeld, s.Viewers.Count(Now, TimeSpan.FromSeconds(30)),
                reason => s.StopAsync(reason)))
            .Concat(hub.ChannelsOf(sourceId)
                .Select(id => new Busy(id, v => hub.IsAbandoned(id, v), false, 1, reason =>
                {
                    hub.End(id, reason);
                    return Task.CompletedTask;
                })))
            .DistinctBy(b => b.ChannelId)
            .ToList();

    /// <param name="evict">A recording that wins: streams people watch that no recording holds give way too (the least watched first).</param>
    private async Task MakeRoomAsync(PlaylistChannel channel, string viewer, int max, bool evict = false)
    {
        var others = BusyStreams(channel.SourceId).Where(b => b.ChannelId != channel.Id).ToList();
        if (others.Count < max) return;
        var reason = evict ? "a recording needed its connection" : "a viewer needed its connection";
        foreach (var abandoned in others.Where(b => b.IsAbandoned(viewer)).ToList()) await abandoned.StopAsync(reason);
        others = BusyStreams(channel.SourceId).Where(b => b.ChannelId != channel.Id).ToList();
        if (evict)
        {
            foreach (var watched in others.Where(b => !b.Held).OrderBy(b => b.Viewers).Take(others.Count - max + 1).ToList())
                await watched.StopAsync(reason);
            others = BusyStreams(channel.SourceId).Where(b => b.ChannelId != channel.Id).ToList();
        }
        if (others.Count < max) return;
        var recorded = others.All(b => b.Held);
        throw new SourceBusyException(max == 1
            ? $"{channel.SourceName} allows one channel at a time, and it's being {(recorded ? "recorded" : "watched")}."
            : recorded ? $"All {max} connections to {channel.SourceName} are recording." : $"All {max} connections to {channel.SourceName} are in use.");
    }

    public bool IsConverting(Guid channelId) => _streams.IsStreaming(channelId);

    /// <summary>A file of a converted channel (only the playlist and its segments), counting the viewer.</summary>
    public string? FileFor(Guid channelId, string name, string viewer) => _streams.FileFor(channelId, name, viewer);

    /// <summary>Subtitles came by on this channel, now or earlier since the server started (so the player offers them at once).</summary>
    public bool HasSubtitles(Guid channelId)
    {
        if (_streams.Get(channelId) is { HasSubtitles: true }) _subtitled[channelId] = true;
        return _subtitled.ContainsKey(channelId);
    }

    /// <summary>A playlist or WebVTT file of a converted channel's subtitle track, counting the viewer.</summary>
    public Task<string?> TextFor(Guid channelId, string name, string viewer, CancellationToken ct) => _streams.TextFor(channelId, name, viewer, ct);

    /// <summary>The viewer left (changed channel, closed the player): its connection is free at once.</summary>
    public void Leave(Guid channelId, string viewer)
    {
        _streams.Leave(channelId, viewer);
        hub.Leave(channelId, viewer);
    }

    public IReadOnlyList<PlaylistStreamStatus> Streams() =>
        _streams.All.Where(s => !s.IsEnded).Select(s => new PlaylistStreamStatus(s.Channel.Id, s.Channel.Name, s.Status(), s.Viewers.IsHeld))
            .OrderBy(s => s.ChannelName, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Ends conversions nobody watches any more (called every second).</summary>
    public void Sweep() => _streams.Sweep();

    /// <summary>Stops these channels' conversions and sessions (their playlist went, or changed them).</summary>
    public async Task StopAsync(IReadOnlyCollection<Guid> channelIds, string reason)
    {
        foreach (var id in channelIds) hub.End(id, reason);
        await _streams.StopAsync(channelIds, reason);
    }

    public ValueTask DisposeAsync() => _streams.DisposeAsync();

    // ---- One converted channel ----------------------------------------------------------------------------------------

    /// <summary>
    /// A converted playlist channel. Raw MPEG-TS is read here (with the channel's headers, redirects followed) and piped
    /// into ffmpeg; a dropped connection is opened again (1, 2 and 5 s later) and the conversion continues into the same
    /// playlist. HLS is opened by ffmpeg itself: a master's best variant up to 1080p (and its audio rendition when that's
    /// separate), by URL with the channel's headers.
    /// </summary>
    private sealed class PlaylistConversion(PlaylistHub owner, PlaylistChannel channel)
        : LiveConversion(Path.Combine(owner.Root, channel.Id.ToString("N")), channel.Name, owner.Host, owner.Settings, queueItems: 256)
    {
        private const int ChunkBytes = 64 * 1024;
        private static readonly TimeSpan[] ReconnectDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];
        private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan HeadersTimeout = TimeSpan.FromSeconds(15);

        private HttpResponseMessage? _response;
        private Stream? _body;
        private byte[]? _head;
        private volatile string? _ended;

        public PlaylistChannel Channel => channel;

        protected override string Origin => "from " + (Uri.TryCreate(channel.StreamUrl, UriKind.Absolute, out var u) ? u.Host : "its playlist");

        protected override bool IsExpected(Exception ex) => base.IsExpected(ex) || ex is StreamUnreachableException;

        protected override string? EndedReason => _ended;

        protected override async Task<ConversionInput> OpenAsync(CancellationToken ct)
        {
            var url = LiveTvHttp.AsUrl(channel.StreamUrl) ?? throw new ChannelUnavailableException("The channel's stream address isn't a web address.");
            var (response, finalUri) = await ConnectAsync(url, ct);
            var body = await response.Content.ReadAsStreamAsync(ct);
            var head = new byte[MpegTs.SniffBytes];
            var length = 0;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(StallTimeout);
                try
                {
                    while (length < head.Length && await body.ReadAsync(head.AsMemory(length), timeout.Token) is var n and > 0) length += n;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // a slow start: judged on what came
                }
            }
            head = head[..length];
            var type = response.Content.Headers.ContentType?.MediaType;

            if (HlsPlaylist.LooksLikePlaylist(head))
            {
                // HLS: ffmpeg reads it itself (a master's best variant up to 1080p, and its audio rendition if separate).
                var text = await ReadRestAsync(head, body, ct);
                response.Dispose();
                return HlsInput(text, finalUri);
            }
            if (!MpegTs.IsTsType(type) && !MpegTs.LooksLikeTs(head))
            {
                response.Dispose();
                throw new ChannelUnavailableException("This channel's stream isn't HLS or MPEG-TS.");
            }
            // Raw MPEG-TS: read here, piped into ffmpeg.
            _response = response;
            _body = body;
            _head = head;
            _ = Task.Run(PumpAsync);
            return new ConversionInput.Piped(() => new StreamUnreachableException("Nothing arrived from the channel's stream."));
        }

        private async Task<(HttpResponseMessage, Uri)> ConnectAsync(Uri url, CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(HeadersTimeout);
            HttpResponseMessage response;
            Uri finalUri;
            try
            {
                (response, finalUri) = await LiveTvHttp.GetAsync(owner.Client, url, channel.UserAgent, channel.Referrer, timeout.Token, login: channel.Login,
                    atHome: channel.AtHome);
            }
            catch (Exception ex) when (ex is HttpRequestException or LiveTvException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                throw new StreamUnreachableException($"The channel's stream couldn't be reached: {LiveTvHttp.Describe(ex)}");
            }
            if (response.IsSuccessStatusCode) return (response, finalUri);
            var status = (int)response.StatusCode;
            response.Dispose();
            Logger.LogWarning("Live TV: {Channel}: {Host} answered {Status}", channel.Name, url.Host, status);
            if (channel.SourceKind == PlaylistKind.Tvheadend && TvheadendClient.Refusal(status) is { } tvheadend)
                throw new StreamUnreachableException(tvheadend);
            throw new StreamUnreachableException(response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests or (HttpStatusCode)509 or (HttpStatusCode)458
                    when channel.Refused is { } refused => refused,
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => $"The channel's stream refused the connection ({status}).",
                HttpStatusCode.NotFound or HttpStatusCode.Gone => $"The channel's stream isn't there ({status}).",
                _ => $"The channel's stream answered {status}.",
            });
        }

        private static async Task<string> ReadRestAsync(byte[] head, Stream body, CancellationToken ct)
        {
            var buffer = new MemoryStream();
            buffer.Write(head);
            var chunk = new byte[81920];
            int n;
            while ((n = await body.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + n > 4 * 1024 * 1024) throw new ChannelUnavailableException("The channel's playlist is larger than 4 MB.");
                buffer.Write(chunk, 0, n);
            }
            return LiveTvHttp.Decode(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
        }

        /// <summary>
        /// ffmpeg's inputs for an HLS stream, by URL (so the channel's headers go with every request): a master's best
        /// variant up to 1080p, plus its audio rendition as a second input when that's a playlist of its own; a media
        /// playlist as it is. (A pinned master in a file wouldn't do: ffmpeg only takes headers for HTTP inputs.)
        /// </summary>
        private ConversionInput.Opened HlsInput(string text, Uri finalUri)
        {
            // A relayed channel being recorded: the variant viewers play (H.264/AAC first), so the picture is copied.
            var (video, audio) = HlsPlaylist.BestVariantUris(text, finalUri, anyCodec: channel.Mode != PlaylistPlayMode.Proxy) ?? (finalUri, null);
            var probe = Input(video);
            var args = new List<string>(probe);
            if (audio is not null) args.AddRange(Input(audio));
            return new ConversionInput.Opened(args, probe, audio is null ? null : "1:a:0");
        }

        private List<string> Input(Uri url)
        {
            var args = new List<string>
            {
                "-allowed_extensions", "ALL", "-allowed_segment_extensions", "ALL", "-extension_picky", "0",
                "-seg_max_retry", "3", "-m3u8_hold_counters", "15",
                "-user_agent", AppUserAgent.Or(channel.UserAgent),
            };
            if (!string.IsNullOrWhiteSpace(channel.Referrer)) args.AddRange(["-referer", channel.Referrer]);
            args.AddRange(owner.Outgoing.Arguments(url, channel.AtHome));
            args.AddRange(["-i", url.AbsoluteUri]);
            return args;
        }

        /// <summary>Reads the MPEG-TS into the conversion; a dropped or stalled connection is opened again, three tries.</summary>
        private async Task PumpAsync()
        {
            var ct = Stopping;
            var url = LiveTvHttp.AsUrl(channel.StreamUrl)!;
            try
            {
                if (_head is { Length: > 0 } head) await WriteAsync(head, ct);
                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        await ReadAsync(_body!, ct);
                        Logger.LogInformation("Live TV: {Channel}: the stream ended; connecting again", channel.Name);
                    }
                    catch (Exception ex) when (ex is IOException or HttpRequestException or ObjectDisposedException or OperationCanceledException
                                               && !ct.IsCancellationRequested)
                    {
                        Logger.LogInformation("Live TV: {Channel}: the stream dropped ({Reason}); connecting again", channel.Name, LiveTvHttp.Describe(ex));
                    }
                    InputLost();
                    Disconnect();
                    string? last = null;
                    foreach (var delay in ReconnectDelays)
                    {
                        await Task.Delay(delay, ct);
                        try
                        {
                            var (response, _) = await ConnectAsync(url, ct);
                            _response = response;
                            _body = await response.Content.ReadAsStreamAsync(ct);
                            last = null;
                            break;
                        }
                        catch (Exception ex) when (ex is StreamUnreachableException or IOException or HttpRequestException)
                        {
                            last = ex.Message;
                        }
                    }
                    if (last is not null)
                    {
                        _ended = "the stream stopped: " + last;
                        return;
                    }
                    InputBack();
                }
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                // stopping: the connection is closed under the read
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Live TV: reading {Channel} failed", channel.Name);
                _ended = "the stream couldn't be read";
            }
            finally
            {
                if (ct.IsCancellationRequested) Disconnect();
            }
        }

        private async Task ReadAsync(Stream body, CancellationToken ct)
        {
            var buffer = new byte[ChunkBytes];
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
            while (true)
            {
                stall.CancelAfter(StallTimeout);
                int n;
                try
                {
                    n = await body.ReadAsync(buffer, stall.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new IOException("Nothing arrived for 10 s.");
                }
                if (n == 0) return;
                await WriteAsync(buffer[..n], ct);
            }
        }

        private void Disconnect()
        {
            try
            {
                _body?.Dispose();
            }
            catch (Exception)
            {
                // a broken connection may throw on close
            }
            _response?.Dispose();
            _body = null;
            _response = null;
        }

        protected override ValueTask CloseAsync()
        {
            Disconnect();
            return ValueTask.CompletedTask;
        }
    }
}
