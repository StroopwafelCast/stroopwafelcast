using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.LiveTv;

/// <summary>A channel as the hub fetches it: the headers its playlist asks for, and its playlist (for connection limits).</summary>
public sealed record LiveUpstream(Guid ChannelId, string ChannelName, string? UserAgent, string? Referrer, Guid? SourceId = null,
    bool AtHome = false);

/// <summary>What the hub has for a URL.</summary>
public abstract record LiveFetch
{
    /// <summary>A playlist (a master pinned to one variant), not yet rewritten: the caller maps its URIs.</summary>
    public sealed record Playlist(string Text, Uri FinalUri) : LiveFetch;

    /// <summary>Anything else (segments, keys, init sections, subtitles), read by every viewer from one download.</summary>
    public sealed record Body(SharedBody Content, int Status, string? ContentType, long? Length, string? ContentRange, string? AcceptRanges) : LiveFetch;

    /// <summary>The upstream failed; <c>Status</c> is what to answer (its 401/403/404/410, else 502).</summary>
    public sealed record Failed(int Status, string Title) : LiveFetch;

    /// <summary>
    /// The channel's own stream can't be relayed as it is: raw MPEG-TS (<paramref name="Ts"/>), or a master with only
    /// variants browsers can't decode (<paramref name="Convert"/>). StroopwafelCast converts it from now on; the player asks again.
    /// </summary>
    public sealed record Retry(bool Ts, bool Convert) : LiveFetch;
}

/// <summary>A channel being streamed right now, for the admin.</summary>
public sealed record LiveStreamStatus(Guid ChannelId, string ChannelName, DateTime StartedAt, int Viewers, long DownloadedBytes, long ServedBytes);

/// <summary>
/// One upstream stream per channel, however many devices watch it. Every proxied request for a channel goes through
/// its session, which fetches each upstream URL once and shares the answer:
/// <list type="bullet">
/// <item>the entry (master) playlist for as long as anyone watches, pinned to one variant, so everyone plays the
/// same rendition and the same upstream session (server-side ads hand out per-session URLs);</item>
/// <item>live media playlists for half a target duration (1–3 s), so reloads from many players are one reload;</item>
/// <item>segments, keys and init sections as one download that every viewer reads while it arrives, kept two minutes
/// (a viewer a little behind still gets them from memory), within 256 MB over all channels.</item>
/// </list>
/// A session ends 45 s after its last request. Downloads belong to the session, not the request, so a viewer leaving
/// mid-segment doesn't cut it off for the others.
/// </summary>
public sealed class LiveStreamHub : IAsyncDisposable
{
    public static readonly TimeSpan IdleAfter = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan BodyKeep = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ViewerWindow = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HeadersTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SweepEvery = TimeSpan.FromSeconds(10);
    private const long MaxCachedBytes = 256L * 1024 * 1024;
    private const long MaxBodyBytes = 100L * 1024 * 1024;
    private const int MaxPlaylistBytes = 4 * 1024 * 1024;

    private readonly IHttpClientFactory _http;
    private readonly TimeProvider _time;
    private readonly ILogger<LiveStreamHub> _logger;
    private readonly ConcurrentDictionary<Guid, Session> _sessions = new();
    private readonly ITimer _sweep;

    /// <summary>A session nobody asked anything of for this long gives its connection to another channel of a limited playlist.</summary>
    private static readonly TimeSpan AbandonedAfter = TimeSpan.FromSeconds(25);

    public LiveStreamHub(IHttpClientFactory http, TimeProvider time, ILogger<LiveStreamHub> logger)
    {
        _http = http;
        _time = time;
        _logger = logger;
        _sweep = time.CreateTimer(_ => Sweep(), null, SweepEvery, SweepEvery);
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    /// <summary>
    /// The answer for an upstream URL of a channel: shared with every other viewer of that channel. <paramref name="entry"/>
    /// is the channel's own stream URL, which must be a playlist (an endless MPEG-TS stream is never downloaded).
    /// <paramref name="viewer"/> tells devices apart for the viewer count.
    /// </summary>
    public async Task<LiveFetch> GetAsync(LiveUpstream upstream, Uri url, string? range, bool entry, string viewer, CancellationToken ct)
    {
        var session = Join(upstream, viewer);
        var key = range is null ? url.AbsoluteUri : url.AbsoluteUri + "\n" + range;
        while (true)
        {
            var item = session.Entries.GetOrAdd(key, _ => new Entry());
            if (item.ExpiredAt(Now))
            {
                session.Entries.TryRemove(new KeyValuePair<string, Entry>(key, item));
                continue;
            }
            item.LastUsed = Now;
            var result = await item.Start(() => FetchAsync(session, item, key, url, range, entry)).WaitAsync(ct);
            if (result is LiveFetch.Playlist playlist) Interlocked.Add(ref session.Served, playlist.Text.Length);
            return result;
        }
    }

    /// <summary>The channels someone watches now (a session nobody asked anything of for 30 s is about to end).</summary>
    public IReadOnlyList<LiveStreamStatus> Streams()
    {
        var now = Now;
        return _sessions.Values.Where(s => !s.Stopped)
            .Select(s => new LiveStreamStatus(s.Upstream.ChannelId, s.Upstream.ChannelName, s.StartedAt, s.ViewersSince(now - ViewerWindow),
                Interlocked.Read(ref s.Downloaded), Interlocked.Read(ref s.Served)))
            .Where(s => s.Viewers > 0)
            .OrderBy(s => s.StartedAt)
            .ToList();
    }

    /// <summary>
    /// The ad breaks the channel's stream had while it was watched (the last hour), in wall-clock time; the player
    /// compares them with the date of what it shows.
    /// </summary>
    public IReadOnlyList<AdBreak> AdBreaks(Guid channelId) =>
        _sessions.TryGetValue(channelId, out var session) && !session.Stopped ? session.Breaks() : [];

    /// <summary>
    /// A player was handed the channel (Play): its session exists from now on (it counts against its playlist's
    /// connection limit before the first request), and the player is known by its own id until it leaves.
    /// </summary>
    public void Open(LiveUpstream upstream, string player) => Join(upstream, null).AddPlayer(player);

    /// <summary>The player left the channel (changed channel, closed the player).</summary>
    public void Leave(Guid channelId, string player)
    {
        if (_sessions.TryGetValue(channelId, out var session)) session.RemovePlayer(player);
    }

    /// <summary>The channels of a playlist being streamed now.</summary>
    public IReadOnlyList<Guid> ChannelsOf(Guid sourceId) =>
        _sessions.Values.Where(s => !s.Stopped && s.Upstream.SourceId == sourceId).Select(s => s.Upstream.ChannelId).ToList();

    /// <summary>
    /// Nobody watches the channel's session any more, as far as <paramref name="player"/> (who wants another channel)
    /// can tell: every player left, nobody asked anything for 25 s, or <paramref name="player"/> was its only player.
    /// </summary>
    public bool IsAbandoned(Guid channelId, string player) =>
        !_sessions.TryGetValue(channelId, out var session) || session.IsAbandoned(Now, player, AbandonedAfter);

    /// <summary>Ends a channel's session now (another channel needs its connection, or it plays converted now).</summary>
    public void End(Guid channelId, string reason)
    {
        if (!_sessions.TryRemove(channelId, out var session)) return;
        session.Stop();
        _logger.LogInformation("Live TV: stopped {Channel} after {Minutes:0.#} min: {Reason}", session.Upstream.ChannelName,
            (Now - session.StartedAt).TotalMinutes, reason);
    }

    /// <summary>The session for a channel, started if there is none (or the last one just ended).</summary>
    private Session Join(LiveUpstream upstream, string? viewer)
    {
        while (true)
        {
            var session = _sessions.GetOrAdd(upstream.ChannelId, _ => new Session(upstream, Now));
            if (!session.Touch(Now, viewer))
            {
                // It ended between the lookup and now: start a new one.
                _sessions.TryRemove(new KeyValuePair<Guid, Session>(upstream.ChannelId, session));
                continue;
            }
            if (session.Announce())
                _logger.LogInformation("Live TV: streaming {Channel}", upstream.ChannelName);
            return session;
        }
    }

    private async Task<LiveFetch> FetchAsync(Session session, Entry item, string key, Uri url, string? range, bool entry)
    {
        var result = await FetchUpstreamAsync(session, item, key, url, range, entry);
        if (result is LiveFetch.Failed or LiveFetch.Retry)
            session.Entries.TryRemove(new KeyValuePair<string, Entry>(key, item)); // the next request tries again
        return result;
    }

    private async Task<LiveFetch> FetchUpstreamAsync(Session session, Entry item, string key, Uri url, string? range, bool entry)
    {
        var upstream = session.Upstream;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(session.Stopping);
        timeout.CancelAfter(HeadersTimeout);
        HttpResponseMessage response;
        Uri finalUri;
        try
        {
            (response, finalUri) = await LiveTvHttp.GetAsync(_http.CreateClient(LiveTvHttp.StreamClientName), url, upstream.UserAgent,
                upstream.Referrer, timeout.Token, request =>
                {
                    if (range is not null) request.Headers.TryAddWithoutValidation("Range", range);
                }, atHome: upstream.AtHome);
        }
        catch (Exception ex) when (ex is HttpRequestException or LiveTvException or OperationCanceledException)
        {
            if (session.Stopping.IsCancellationRequested) return new LiveFetch.Failed(Unavailable, "The stream stopped.");
            _logger.LogWarning("Live stream {Host} failed: {Reason}", url.Host, LiveTvHttp.Describe(ex));
            return new LiveFetch.Failed(BadGateway, LiveTvHttp.Describe(ex));
        }

        var handedOver = false;
        try
        {
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                _logger.LogWarning("Live stream {Host} answered {Status}", url.Host, status);
                // A playlist that stopped working (an expired upstream session): the next viewer resolves the channel anew.
                if (session.Playlists.ContainsKey(url.AbsoluteUri)) session.ForgetMasters();
                return new LiveFetch.Failed(
                    response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Unauthorized
                        ? status : BadGateway,
                    $"The stream answered {status}.");
            }

            var body = await response.Content.ReadAsStreamAsync(timeout.Token);
            var type = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
            // A playlist is told by its first bytes (#EXTM3U), never by its type or name: Pluto sends AES keys as
            // application/vnd.apple.mpegurl, others send playlists as text/plain or octet-stream.
            var head = new byte[16];
            var headLength = 0;
            while (headLength < head.Length && await body.ReadAsync(head.AsMemory(headLength), timeout.Token) is var n and > 0) headLength += n;

            if (HlsPlaylist.LooksLikePlaylist(head.AsSpan(0, headLength)))
            {
                var buffer = new MemoryStream();
                buffer.Write(head, 0, headLength);
                await ReadAllAsync(buffer, body, timeout.Token);
                Interlocked.Add(ref session.Downloaded, buffer.Length);
                var text = LiveTvHttp.Decode(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
                var info = HlsPlaylist.Inspect(text);
                if (!info.IsPlaylist) return new LiveFetch.Failed(BadGateway, "This channel isn't an HLS stream.");
                session.Playlists[url.AbsoluteUri] = true;
                if (info.IsMaster)
                {
                    // Only variants browsers can't decode (HEVC, AC-3): converted from now on.
                    if (entry && HlsPlaylist.NeedsConversion(text)) return new LiveFetch.Retry(Ts: false, Convert: true);
                    text = HlsPlaylist.PinBestVariant(text);
                    item.IsMaster = true; // kept for the session
                }
                else
                {
                    text = HlsPlaylist.WithoutLowLatency(text);
                    session.AddBreaks(HlsPlaylist.AdBreaks(text));
                    if (info.HasEndList)
                    {
                        // A slate until the broadcast starts: the player checks each minute, so the channel is looked
                        // up again (master included) rather than kept for the session.
                        item.Expires = Now + FinishedPlaylistKeep;
                        session.ExpireMasters(item.Expires);
                    }
                    else
                    {
                        var half = (HlsPlaylist.TargetDuration(text) ?? 2) / 2;
                        item.Expires = Now + TimeSpan.FromSeconds(Math.Clamp(half, 1, 3));
                    }
                }
                return new LiveFetch.Playlist(text, finalUri);
            }
            if (entry)
            {
                // Raw MPEG-TS (an endless stream, never relayed): converted from now on.
                var sample = new byte[MpegTs.SniffBytes];
                head.AsSpan(0, headLength).CopyTo(sample);
                var length = headLength;
                while (length < sample.Length && await body.ReadAsync(sample.AsMemory(length), timeout.Token) is var m and > 0) length += m;
                return MpegTs.IsTsType(type) || MpegTs.LooksLikeTs(sample.AsSpan(0, length))
                    ? new LiveFetch.Retry(Ts: true, Convert: false)
                    : new LiveFetch.Failed(BadGateway, "This channel isn't an HLS or MPEG-TS stream.");
            }
            if (response.Content.Headers.ContentLength > MaxBodyBytes) return new LiveFetch.Failed(BadGateway, "A segment of this stream is larger than 100 MB.");

            if (type?.Contains("mpegurl") == true) type = "application/octet-stream"; // a key or segment labelled as a playlist
            var shared = new SharedBody(served => Interlocked.Add(ref session.Served, served));
            shared.Append(head.AsSpan(0, headLength));
            item.Body = shared;
            Interlocked.Add(ref session.Downloaded, headLength);
            // Read before the pump starts: it may finish (and dispose the response) before this method returns.
            var result = new LiveFetch.Body(shared, (int)response.StatusCode, type, response.Content.Headers.ContentLength,
                response.Content.Headers.ContentRange?.ToString(), response.Headers.AcceptRanges.Count > 0 ? response.Headers.AcceptRanges.ToString() : null);
            handedOver = true;
            _ = PumpAsync(session, item, key, response, body, shared);
            return result;
        }
        catch (Exception ex) when (ex is HttpRequestException or LiveTvException or IOException or OperationCanceledException)
        {
            if (session.Stopping.IsCancellationRequested) return new LiveFetch.Failed(Unavailable, "The stream stopped.");
            _logger.LogWarning("Live stream {Host} failed: {Reason}", url.Host, LiveTvHttp.Describe(ex));
            return new LiveFetch.Failed(BadGateway, LiveTvHttp.Describe(ex));
        }
        finally
        {
            if (!handedOver) response.Dispose();
        }
    }

    private const int BadGateway = 502;
    private const int Unavailable = 503;
    /// <summary>A finished playlist (a channel's "nothing on" clip) is looked up again this often, with its master.</summary>
    private static readonly TimeSpan FinishedPlaylistKeep = TimeSpan.FromSeconds(30);

    /// <summary>Downloads the rest of a body into its shared buffer; readers follow along.</summary>
    private async Task PumpAsync(Session session, Entry item, string key, HttpResponseMessage response, Stream body, SharedBody shared)
    {
        try
        {
            var buffer = new byte[81920];
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(session.Stopping);
            while (true)
            {
                stall.CancelAfter(StallTimeout);
                var n = await body.ReadAsync(buffer, stall.Token);
                if (n == 0) break;
                if (shared.Length + n > MaxBodyBytes) throw new LiveTvException("A segment of this stream is larger than 100 MB.");
                shared.Append(buffer.AsSpan(0, n));
                Interlocked.Add(ref session.Downloaded, n);
            }
            item.Expires = Now + BodyKeep; // before readers can see the end
            shared.Complete(null);
            TrimToBudget();
        }
        catch (Exception ex)
        {
            shared.Complete(new IOException("The stream stopped mid-segment.", ex));
            session.Entries.TryRemove(new KeyValuePair<string, Entry>(key, item));
            if (!session.Stopping.IsCancellationRequested)
                _logger.LogDebug("Live stream {Host} stopped mid-segment: {Reason}", response.RequestMessage?.RequestUri?.Host, LiveTvHttp.Describe(ex));
        }
        finally
        {
            await body.DisposeAsync();
            response.Dispose();
        }
    }

    private static async Task ReadAllAsync(MemoryStream buffer, Stream body, CancellationToken ct)
    {
        var chunk = new byte[81920];
        int n;
        while ((n = await body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + n > MaxPlaylistBytes) throw new LiveTvException("The stream's playlist is larger than 4 MB.");
            buffer.Write(chunk, 0, n);
        }
    }

    /// <summary>Ends idle sessions and drops what has expired. Runs every 10 s; public for tests.</summary>
    public void Sweep()
    {
        var now = Now;
        foreach (var session in _sessions.Values)
        {
            if (session.EndIfIdle(now))
            {
                _sessions.TryRemove(new KeyValuePair<Guid, Session>(session.Upstream.ChannelId, session));
                session.Stop();
                _logger.LogInformation("Live TV: stopped {Channel} after {Minutes:0.#} min: {Downloaded:0.#} MB from upstream, {Served:0.#} MB to {Viewers} viewer(s)",
                    session.Upstream.ChannelName, (now - session.StartedAt).TotalMinutes, Interlocked.Read(ref session.Downloaded) / 1048576.0,
                    Interlocked.Read(ref session.Served) / 1048576.0, session.ViewersSince(DateTime.MinValue));
                continue;
            }
            foreach (var (key, item) in session.Entries)
                if (item.ExpiredAt(now)) session.Entries.TryRemove(new KeyValuePair<string, Entry>(key, item));
        }
        TrimToBudget();
    }

    /// <summary>Over budget: drop the finished downloads used longest ago (readers still copying keep theirs).</summary>
    private void TrimToBudget()
    {
        var bodies = _sessions.Values
            .SelectMany(s => s.Entries.Where(e => e.Value.Body is not null).Select(e => (Session: s, e.Key, Item: e.Value)))
            .ToList();
        var total = bodies.Sum(b => b.Item.Body!.Length);
        foreach (var (session, key, item) in bodies.Where(b => b.Item.Body!.IsComplete).OrderBy(b => b.Item.LastUsed))
        {
            if (total <= MaxCachedBytes) break;
            if (session.Entries.TryRemove(new KeyValuePair<string, Entry>(key, item))) total -= item.Body!.Length;
        }
    }

    public ValueTask DisposeAsync()
    {
        _sweep.Dispose();
        foreach (var session in _sessions.Values) session.Stop();
        _sessions.Clear();
        return ValueTask.CompletedTask;
    }

    /// <summary>One URL's answer, fetched once.</summary>
    private sealed class Entry
    {
        private readonly Lock _gate = new();
        private Task<LiveFetch>? _task;

        /// <summary>Until when a finished answer may be handed out; a running fetch never expires.</summary>
        public DateTime Expires = DateTime.MaxValue;
        public DateTime LastUsed;
        public bool IsMaster;
        public SharedBody? Body;

        public Task<LiveFetch> Start(Func<Task<LiveFetch>> fetch)
        {
            lock (_gate) return _task ??= Task.Run(fetch);
        }

        public bool ExpiredAt(DateTime now) => _task is { IsCompleted: true } && Body is not { IsComplete: false } && Expires <= now;
    }

    private sealed class Session(LiveUpstream upstream, DateTime now)
    {
        private readonly Lock _gate = new();
        private readonly CancellationTokenSource _stopping = new();
        private readonly Dictionary<string, DateTime> _viewers = new(StringComparer.Ordinal);
        /// <summary>Players handed the channel (by their own id), until they leave.</summary>
        private readonly HashSet<string> _players = new(StringComparer.Ordinal);
        private bool _allLeft;
        private DateTime _lastAccess = now;
        private bool _announced;

        public LiveUpstream Upstream { get; } = upstream;
        public DateTime StartedAt { get; } = now;
        public ConcurrentDictionary<string, Entry> Entries { get; } = new(StringComparer.Ordinal);
        /// <summary>URLs that answered with a playlist.</summary>
        public ConcurrentDictionary<string, bool> Playlists { get; } = new(StringComparer.Ordinal);
        public CancellationToken Stopping => _stopping.Token;
        public bool Stopped { get; private set; }
        public long Downloaded;
        public long Served;

        /// <summary>A request: false when the session already ended.</summary>
        public bool Touch(DateTime at, string? viewer)
        {
            lock (_gate)
            {
                if (Stopped) return false;
                _lastAccess = at;
                if (viewer is not null && (_viewers.Count < 1000 || _viewers.ContainsKey(viewer))) _viewers[viewer] = at;
                return true;
            }
        }

        public void AddPlayer(string player)
        {
            lock (_gate)
            {
                if (_players.Count < 1000) _players.Add(player);
                _allLeft = false;
            }
        }

        public void RemovePlayer(string player)
        {
            lock (_gate)
            {
                if (_players.Remove(player) && _players.Count == 0) _allLeft = true;
            }
        }

        public bool IsAbandoned(DateTime at, string player, TimeSpan idle)
        {
            lock (_gate)
            {
                if (Stopped || _allLeft || at - _lastAccess > idle) return true;
                return _players.Count > 0 && _players.All(p => p == player);
            }
        }

        private readonly List<AdBreak> _breaks = [];

        /// <summary>Merges breaks seen in a playlist reload (a break grows as its segments arrive); keeps the last hour.</summary>
        public void AddBreaks(List<AdBreak> seen)
        {
            if (seen.Count == 0) return;
            lock (_gate)
            {
                foreach (var b in seen)
                {
                    var i = _breaks.FindIndex(x => x.Start <= b.End.AddSeconds(1) && b.Start <= x.End.AddSeconds(1));
                    if (i < 0) _breaks.Add(b);
                    else _breaks[i] = new AdBreak(b.Start < _breaks[i].Start ? b.Start : _breaks[i].Start, b.End > _breaks[i].End ? b.End : _breaks[i].End);
                }
                var latest = _breaks.Max(x => x.End);
                _breaks.RemoveAll(x => x.End < latest.AddHours(-1));
                if (_breaks.Count > 50) _breaks.RemoveRange(0, _breaks.Count - 50);
            }
        }

        public IReadOnlyList<AdBreak> Breaks()
        {
            lock (_gate) return [.. _breaks.OrderBy(b => b.Start)];
        }

        /// <summary>True the first time: the session's start is logged once.</summary>
        public bool Announce()
        {
            lock (_gate)
            {
                if (_announced) return false;
                _announced = true;
                return true;
            }
        }

        public int ViewersSince(DateTime since)
        {
            lock (_gate) return _viewers.Values.Count(v => v >= since);
        }

        public bool EndIfIdle(DateTime at)
        {
            lock (_gate)
            {
                if (Stopped || at - _lastAccess <= IdleAfter) return false;
                Stopped = true;
                return true;
            }
        }

        public void ExpireMasters(DateTime at)
        {
            foreach (var item in Entries.Values)
                if (item.IsMaster && item.Expires > at) item.Expires = at;
        }

        public void ForgetMasters()
        {
            foreach (var (key, item) in Entries)
                if (item.IsMaster) Entries.TryRemove(new KeyValuePair<string, Entry>(key, item));
        }

        public void Stop()
        {
            lock (_gate) Stopped = true;
            _stopping.Cancel(); // not disposed: running downloads still read its token
        }
    }
}

/// <summary>
/// A download several viewers read at once: chunks are appended as they arrive, and each reader copies what's there,
/// then waits for more until the download completes (or fails, which fails every reader).
/// </summary>
public sealed class SharedBody(Action<long>? onServed = null)
{
    private readonly Lock _gate = new();
    private readonly List<byte[]> _chunks = [];
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _length;
    private bool _done;
    private Exception? _error;

    public long Length
    {
        get
        {
            lock (_gate) return _length;
        }
    }

    public bool IsComplete
    {
        get
        {
            lock (_gate) return _done;
        }
    }

    public void Append(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return;
        var copy = data.ToArray();
        TaskCompletionSource changed;
        lock (_gate)
        {
            _chunks.Add(copy);
            _length += copy.Length;
            changed = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        changed.TrySetResult();
    }

    public void Complete(Exception? error)
    {
        TaskCompletionSource changed;
        lock (_gate)
        {
            if (_done) return;
            _done = true;
            _error = error;
            changed = _changed;
        }
        changed.TrySetResult();
    }

    /// <summary>Copies the whole body to <paramref name="destination"/> as it arrives; throws if the download failed.</summary>
    public async Task CopyToAsync(Stream destination, CancellationToken ct)
    {
        var next = 0;
        while (true)
        {
            byte[][] ready;
            bool done;
            Exception? error;
            Task changed;
            lock (_gate)
            {
                ready = next < _chunks.Count ? _chunks.GetRange(next, _chunks.Count - next).ToArray() : [];
                next += ready.Length;
                done = _done;
                error = _error;
                changed = _changed.Task;
            }
            foreach (var chunk in ready)
            {
                await destination.WriteAsync(chunk, ct);
                onServed?.Invoke(chunk.Length);
            }
            if (ready.Length > 0) continue;
            if (done)
            {
                if (error is not null) throw new IOException(error.Message, error);
                return;
            }
            await changed.WaitAsync(ct);
        }
    }
}
