using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.Network;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Core.Radio.Internet;
using StroopwafelCast.Tests.Support;

namespace StroopwafelCast.Tests.Network;

/// <summary>
/// What a server on the internet can't have us do, with real connections. This computer stands in for a device at home:
/// 127.0.0.1 is one of the addresses that are out of bounds.
/// </summary>
public sealed class OutgoingGuardTests : IAsyncLifetime
{
    private readonly TinyServer _device = new();
    private readonly StroopwafelCastOptions _options = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync()
    {
        _device.Dispose();
        return ValueTask.CompletedTask;
    }

    private HttpClient Client(bool unlimited = false) => new(new OutgoingGuard(Options.Create(_options)).Handler(unlimited: unlimited));

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("10.1.2.3")]
    [InlineData("100.100.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("172.31.0.9")]
    [InlineData("192.168.4.5")]
    [InlineData("239.255.255.250")]
    [InlineData("255.255.255.255")]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("fd00::5")]
    [InlineData("fe80::1")]
    [InlineData("ff02::1")]
    [InlineData("::ffff:192.168.4.5")]
    [InlineData("64:ff9b::192.168.4.5")]
    [InlineData("2002:c0a8:0405::1")]
    public void An_address_at_home(string address) => Assert.True(HomeAddresses.Contains(IPAddress.Parse(address)));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("100.63.255.255")]
    [InlineData("100.128.0.0")]
    [InlineData("198.51.100.7")]
    [InlineData("2001:db8::5")]
    [InlineData("64:ff9b::8.8.8.8")]
    [InlineData("::ffff:8.8.8.8")]
    public void An_address_on_the_internet(string address) => Assert.False(HomeAddresses.Contains(IPAddress.Parse(address)));

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    [InlineData("[::ffff:127.0.0.1]")]
    [InlineData("2130706433")]
    public async Task A_request_never_goes_home_by_itself(string host)
    {
        using var client = Client();

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync($"http://{host}:{_device.Port}/", Ct));

        Assert.IsType<HomeNetworkException>(error.InnerException);
        Assert.Contains("leads to the home network", LiveTvHttp.Describe(error));
        Assert.Empty(_device.Paths);
    }

    [Fact]
    public async Task One_an_administrator_chose_may_and_leaves_no_way_in_for_another()
    {
        using var client = Client();
        var url = $"http://127.0.0.1:{_device.Port}/";

        using (var allowed = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, url + "a").MayGoHome(), Ct)) // its connection stays open
            Assert.Equal("wafels", await allowed.Content.ReadAsStringAsync(Ct));

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(url + "b", Ct));
        Assert.Equal(["/a"], _device.Paths);
    }

    [Fact]
    public async Task A_service_pointed_elsewhere_in_the_settings_may_be_at_home()
    {
        _options.MusicInfo.WikipediaUrl = $"http://127.0.0.1:{_device.Port}/{{0}}/";
        using var client = Client();

        Assert.Equal("wafels", await client.GetStringAsync($"http://127.0.0.1:{_device.Port}/nl/", Ct));
        using var other = new TinyServer();
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync($"http://127.0.0.1:{other.Port}/", Ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_answer_without_end_is_cut_off(bool saysItsLength)
    {
        _device.Respond = (_, stream) => stream.Endless(saysItsLength ? OutgoingGuard.MaxAnswerBytes + 1 : null);
        using var client = Client();
        var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{_device.Port}/").MayGoHome();

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(request, Ct));

        Assert.Contains("larger than 64 MB", error.ToString());
    }

    [Fact]
    public async Task An_old_radio_servers_answer_is_still_read()
    {
        _device.Respond = (_, stream) => stream.WriteAsync("ICY 200 OK\r\nicy-name: Radio Wafel\r\n\r\nwafels"u8.ToArray()).AsTask();
        using var client = new HttpClient(new OutgoingGuard(Options.Create(_options)).Handler(RadioHttp.CreateHandler, true, RadioHttp.Wrap));

        using var answer = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{_device.Port}/").MayGoHome(), Ct);

        Assert.Equal("wafels", await answer.Content.ReadAsStringAsync(Ct));
    }

    // ---- ffmpeg --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("GET http://wafels.test/a%2Fb?c=/d HTTP/1.1\r\nHost: wafels.test\r\nConnection: keep-alive\r\nProxy-Connection: x", "wafels.test", 80,
        "GET /a%2Fb?c=/d HTTP/1.1\r\nHost: wafels.test\r\nConnection: close\r\n\r\n")]
    [InlineData("GET http://wafels.test:8080?x=/y HTTP/1.1", "wafels.test", 8080, "GET /?x=/y HTTP/1.1\r\nConnection: close\r\n\r\n")]
    [InlineData("CONNECT wafels.test:443 HTTP/1.1", "wafels.test", 443, null)]
    [InlineData("CONNECT [2001:db8::5]:8443 HTTP/1.1", "2001:db8::5", 8443, null)]
    public void What_ffmpeg_asks_the_proxy(string head, string host, int port, string? sent) =>
        Assert.Equal((host, port, sent), OutgoingProxy.Parse(head));

    [Theory]
    [InlineData("GET /local HTTP/1.1")]
    [InlineData("GET file:///etc/hostname HTTP/1.1")]
    [InlineData("POST http://wafels.test/ HTTP/1.1")]
    [InlineData("CONNECT wafels.test/x HTTP/1.1")]
    [InlineData("nonsense")]
    public void What_the_proxy_refuses(string head) => Assert.Null(OutgoingProxy.Parse(head));

    [Fact]
    [Trait("Category", "Media")]
    public async Task Ffmpeg_reads_a_stream_but_not_what_its_playlist_names_at_home()
    {
        var ffmpeg = Ffmpeg();
        var folder = Directory.CreateTempSubdirectory("stroopwafelcast-guard-").FullName;
        try
        {
            await RunAsync(ffmpeg, "-f", "lavfi", "-i", "sine=duration=4", "-c:a", "aac", "-f", "hls", "-hls_time", "2", "-hls_list_size", "0", Path.Combine(folder, "a.m3u8"));
            // The provider's playlist: its own parts, then one on a device at home.
            var playlist = (await File.ReadAllTextAsync(Path.Combine(folder, "a.m3u8"), Ct))
                .Replace("#EXT-X-ENDLIST", $"#EXTINF:2,\nhttp://127.0.0.1:{_device.Port}/turn-off-the-lights\n#EXT-X-ENDLIST");
            using var provider = new TinyServer
            {
                Respond = (path, stream) => stream.AnswerAsync(path == "/a.m3u8" ? Encoding.UTF8.GetBytes(playlist) : File.ReadAllBytes(Path.Combine(folder, path[1..]))),
            };
            // "provider.test" is the provider's server; every other address goes the way it does in the app.
            using var proxy = new OutgoingProxy(NullLogger<OutgoingProxy>.Instance, async (host, port, ct) =>
                host == "provider.test" ? await OutgoingGuard.ConnectAsync("127.0.0.1", provider.Port, true, ct) : await OutgoingGuard.ConnectAsync(host, port, false, ct));

            var url = new Uri("http://provider.test/a.m3u8");
            var (_, errors) = await RunAsync(ffmpeg, ["-allowed_extensions", "ALL", "-allowed_segment_extensions", "ALL", "-extension_picky", "0",
                .. proxy.Arguments(url, mayGoHome: false), "-i", url.AbsoluteUri, "-f", "null", "-"]);

            Assert.True(provider.Paths.Count >= 3, string.Join(' ', provider.Paths) + errors); // the playlist and its own parts
            Assert.Contains("403", errors);
            Assert.Empty(_device.Paths);
            Assert.Empty(proxy.Arguments(url, mayGoHome: true));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static string Ffmpeg()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var tools = Path.Combine(dir.FullName, ".tools", "ffmpeg");
            if (Directory.Exists(tools) && new FfmpegLocator(tools).FfmpegPath is { } own) return own;
        }
        if (new FfmpegLocator(null).FfmpegPath is { } path) return path;
        if (TestEnvironment.ToolsRequired) Assert.Fail("ffmpeg is missing (.tools/ffmpeg).");
        Assert.Skip("ffmpeg is missing.");
        return "";
    }

    private static async Task<(int Code, string Errors)> RunAsync(string program, params string[] args)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var arg in (string[])["-hide_banner", "-nostdin", "-y", .. args]) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var errors = process.StandardError.ReadToEndAsync(Ct);
        await process.StandardOutput.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        return (process.ExitCode, await errors);
    }
}
