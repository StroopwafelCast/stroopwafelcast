using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace StroopwafelCast.Tests.LiveTv;

public sealed class LiveStreamHubTests : IAsyncDisposable
{
    private static readonly LiveUpstream Channel = new(Guid.NewGuid(), "Test", null, null);
    private static readonly Uri Master = new("https://cdn.test/live/master.m3u8");
    private static readonly Uri Media = new("https://cdn.test/live/1080p.m3u8");
    private static readonly Uri Segment = new("https://cdn.test/live/seg1.ts");

    private readonly ManualClock _clock = new();
    private readonly FakeHttp _upstream = new();
    private readonly ConcurrentDictionary<string, Func<HttpResponseMessage>> _routes = new();
    private readonly LiveStreamHub _hub;

    public LiveStreamHubTests()
    {
        _upstream.Respond = (request, _) => Task.FromResult(_routes.TryGetValue(request.RequestUri!.AbsoluteUri, out var route)
            ? route()
            : FakeHttp.Status(HttpStatusCode.NotFound));
        _routes[Master.AbsoluteUri] = () => Text("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=900\n720p.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=5000\n1080p.m3u8\n");
        _routes[Media.AbsoluteUri] = () => Text("#EXTM3U\n#EXT-X-TARGETDURATION:6\n#EXTINF:6,\nseg1.ts\n");
        _routes[Segment.AbsoluteUri] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[300_000]) };
        _hub = new LiveStreamHub(new FakeHttpClientFactory(_upstream), _clock, NullLogger<LiveStreamHub>.Instance);
    }

    public ValueTask DisposeAsync() => _hub.DisposeAsync();

    private static HttpResponseMessage Text(string text) =>
        new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/vnd.apple.mpegurl") };

    private int Fetches(Uri url) => _upstream.Requests.Count(r => r == url);

    private Task<LiveFetch> GetAsync(Uri url, string viewer = "a", bool entry = false) =>
        _hub.GetAsync(Channel, url, null, entry, viewer, CancellationToken.None);

    private static async Task<byte[]> ReadAsync(LiveFetch fetch)
    {
        var body = Assert.IsType<LiveFetch.Body>(fetch);
        using var copy = new MemoryStream();
        await body.Content.CopyToAsync(copy, CancellationToken.None);
        return copy.ToArray();
    }

    [Fact]
    public async Task Viewers_share_the_master_its_one_variant_the_playlist_reloads_and_each_segment()
    {
        var first = Assert.IsType<LiveFetch.Playlist>(await GetAsync(Master, "phone", entry: true));
        var second = Assert.IsType<LiveFetch.Playlist>(await GetAsync(Master, "tv", entry: true));
        Assert.Equal(first.Text, second.Text);
        Assert.DoesNotContain("720p", first.Text); // pinned to the best variant
        Assert.Equal(1, Fetches(Master));

        await GetAsync(Media, "phone");
        await GetAsync(Media, "tv");
        Assert.Equal(1, Fetches(Media));
        _clock.Advance(TimeSpan.FromSeconds(3.1)); // half the target duration: the next reload goes upstream
        await GetAsync(Media, "phone");
        Assert.Equal(2, Fetches(Media));

        var reads = await Task.WhenAll(Enumerable.Range(0, 5).Select(i => GetAsync(Segment, $"viewer{i}").ContinueWith(t => ReadAsync(t.Result)).Unwrap()));
        Assert.All(reads, r => Assert.Equal(300_000, r.Length));
        Assert.Equal(1, Fetches(Segment));

        var stream = Assert.Single(_hub.Streams());
        Assert.Equal(7, stream.Viewers);
        Assert.Equal(Channel.ChannelId, stream.ChannelId);
        Assert.True(stream.ServedBytes >= 5 * 300_000);
        Assert.True(stream.DownloadedBytes is >= 300_000 and < 2 * 300_000);
    }

    [Fact]
    public async Task A_session_ends_when_nobody_asks_and_the_next_viewer_starts_a_new_one()
    {
        await GetAsync(Master, entry: true);
        _clock.Advance(LiveStreamHub.IdleAfter - TimeSpan.FromSeconds(1));
        _hub.Sweep();
        Assert.Empty(_hub.Streams()); // nobody asked for 30 s: not listed, though the session lives on
        await GetAsync(Master, entry: true);
        Assert.Equal(1, Fetches(Master));
        Assert.Single(_hub.Streams());

        _clock.Advance(LiveStreamHub.IdleAfter + TimeSpan.FromSeconds(1));
        _hub.Sweep();
        Assert.Empty(_hub.Streams());
        await GetAsync(Master, entry: true);
        Assert.Equal(2, Fetches(Master));
    }

    [Fact]
    public async Task Segments_are_kept_two_minutes_and_failures_not_at_all()
    {
        await ReadAsync(await GetAsync(Segment));
        _clock.Advance(TimeSpan.FromSeconds(100));
        await ReadAsync(await GetAsync(Segment));
        Assert.Equal(1, Fetches(Segment));
        _clock.Advance(TimeSpan.FromSeconds(30));
        await ReadAsync(await GetAsync(Segment));
        Assert.Equal(2, Fetches(Segment));

        var missing = new Uri("https://cdn.test/live/seg2.ts");
        Assert.Equal(404, Assert.IsType<LiveFetch.Failed>(await GetAsync(missing)).Status);
        _routes[missing.AbsoluteUri] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
        Assert.Equal([1, 2, 3], await ReadAsync(await GetAsync(missing)));
    }

    [Fact]
    public async Task A_slate_is_looked_up_again_with_its_master_after_30_seconds()
    {
        _routes[Media.AbsoluteUri] = () => Text("#EXTM3U\n#EXT-X-TARGETDURATION:2\n#EXTINF:2,\nslate.ts\n#EXT-X-ENDLIST\n");
        await GetAsync(Master, entry: true);
        await GetAsync(Media);
        _clock.Advance(TimeSpan.FromSeconds(20));
        await GetAsync(Master, entry: true);
        await GetAsync(Media);
        Assert.Equal((1, 1), (Fetches(Master), Fetches(Media)));

        _clock.Advance(TimeSpan.FromSeconds(11));
        await GetAsync(Master, entry: true);
        await GetAsync(Media);
        Assert.Equal((2, 2), (Fetches(Master), Fetches(Media)));
    }

    [Theory]
    [InlineData("video/mp2t", false)] // told by its type
    [InlineData("application/octet-stream", true)] // told by its sync bytes
    public async Task An_entry_that_is_raw_mpeg_ts_asks_to_be_converted_without_downloading_it(string type, bool packets)
    {
        _routes[Master.AbsoluteUri] = () =>
        {
            var bytes = new byte[packets ? 188 * 3 : 16];
            for (var i = 0; i < bytes.Length; i += 188) bytes[i] = 0x47;
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue(type);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        };
        Assert.Equal(new LiveFetch.Retry(Ts: true, Convert: false), await GetAsync(Master, entry: true));
    }

    [Fact]
    public async Task An_entry_that_isnt_a_stream_is_refused()
    {
        _routes[Master.AbsoluteUri] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>Not here</html>") };
        var refused = Assert.IsType<LiveFetch.Failed>(await GetAsync(Master, entry: true));
        Assert.Contains("isn't an HLS or MPEG-TS stream", refused.Title);
    }

    [Fact]
    public async Task A_master_with_only_hevc_or_ac3_variants_asks_to_be_converted()
    {
        _routes[Master.AbsoluteUri] = () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                #EXTM3U
                #EXT-X-STREAM-INF:BANDWIDTH=6000000,RESOLUTION=1920x1080,CODECS="hvc1.2.4.L123.B0,mp4a.40.2"
                hevc.m3u8
                #EXT-X-STREAM-INF:BANDWIDTH=3000000,RESOLUTION=1280x720,CODECS="avc1.64001f,ac-3"
                ac3.m3u8
                """),
        };
        Assert.Equal(new LiveFetch.Retry(Ts: false, Convert: true), await GetAsync(Master, entry: true));
    }

    [Fact]
    public async Task A_shared_body_reaches_readers_that_join_early_late_and_after_it_ends_and_fails_them_all_on_error()
    {
        var body = new SharedBody();
        var early = new MemoryStream();
        var earlyRead = body.CopyToAsync(early, CancellationToken.None);
        body.Append([1, 2]);
        var late = new MemoryStream();
        var lateRead = body.CopyToAsync(late, CancellationToken.None);
        body.Append([3]);
        body.Complete(null);
        await Task.WhenAll(earlyRead, lateRead);
        var after = new MemoryStream();
        await body.CopyToAsync(after, CancellationToken.None);
        Assert.All(new[] { early, late, after }, s => Assert.Equal([1, 2, 3], s.ToArray()));

        var broken = new SharedBody();
        broken.Append([1]);
        var reading = broken.CopyToAsync(new MemoryStream(), CancellationToken.None);
        broken.Complete(new HttpRequestException("reset"));
        await Assert.ThrowsAsync<IOException>(() => reading);
        await Assert.ThrowsAsync<IOException>(() => broken.CopyToAsync(new MemoryStream(), CancellationToken.None));
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 8, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
