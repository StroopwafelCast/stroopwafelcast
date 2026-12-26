using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using StroopwafelCast.Api.Auth.Oidc;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.Import;
using StroopwafelCast.Core.Import.Jellyfin;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.Metadata.Tmdb;
using StroopwafelCast.Core.Music.Online;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Radio.Internet;
using StroopwafelCast.Tests.Support;

namespace StroopwafelCast.Tests.Infrastructure;

/// <summary>What the app's own HTTP clients say they are, with the clients as <c>Program</c> registers them.</summary>
public sealed class AppUserAgentTests : IAsyncLifetime
{
    private const string Own = "Wafelspeler/2.0";

    private readonly string _data = Path.Combine(Path.GetTempPath(), $"stroopwafelcast-agent-{Guid.NewGuid():N}");
    private readonly FakeHttp _http = new();
    private readonly ConcurrentQueue<string> _agents = new();
    private WebApplicationFactory<Program> _app = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Client(string name) => _app.Services.GetRequiredService<IHttpClientFactory>().CreateClient(name);

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_data);
        Answer("{}");
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("StroopwafelCast:DataDir", _data);
            b.UseSetting("StroopwafelCast:Transcoding:DetectAtStartup", "false");
            b.UseSetting("StroopwafelCast:LiveTv:Tuners:Enabled", "false");
            b.UseSetting("StroopwafelCast:Radio:Tuners:Enabled", "false");
            b.UseSetting("StroopwafelCast:MusicInfo:Enabled", "false");
            b.ConfigureTestServices(s =>
            {
                s.RemoveAll<IHostedService>();
                // The app's clients, with the fake in place of the network.
                s.PostConfigureAll<HttpClientFactoryOptions>(o => o.HttpMessageHandlerBuilderActions.Add(h => h.PrimaryHandler = _http));
            });
        });
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_data, recursive: true);
    }

    private void Answer(string body) => _http.Respond = (request, _) =>
    {
        _agents.Enqueue(request.Headers.TryGetValues("User-Agent", out var values) ? string.Join(" ", values) : "");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent(body) });
    };

    [Fact]
    public void It_names_the_app_its_version_and_its_site() =>
        Assert.Equal($"StroopwafelCast/{ImportClient.Version} ( https://stroopwafelcast.org )", AppUserAgent.Value);

    [Theory]
    [InlineData(TmdbClient.HttpClientName)]
    [InlineData(TmdbClient.ImageHttpClientName)]
    [InlineData(JellyfinClient.HttpClientName)]
    [InlineData(MusicInfoClients.HttpClientName)]
    [InlineData(LiveTvHttp.ClientName)]
    [InlineData(LiveTvHttp.StreamClientName)]
    [InlineData(RadioHttp.ClientName)]
    [InlineData(ImageStore.RemoteHttpClientName)]
    [InlineData(OidcClient.HttpClientName)]
    [InlineData("a client added later")]
    public async Task Every_client_sends_it(string name)
    {
        using var response = await Client(name).GetAsync("https://wafels.test/", Ct);

        Assert.Equal(AppUserAgent.Value, Assert.Single(_agents));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(" ", false)]
    [InlineData(Own, true)]
    public async Task A_playlists_own_replaces_it(string? own, bool replaced)
    {
        var (response, _) = await LiveTvHttp.GetAsync(Client(LiveTvHttp.ClientName), new Uri("https://wafels.test/tv.m3u"), own, null, Ct);
        response.Dispose();

        Assert.Equal(replaced ? Own : AppUserAgent.Value, Assert.Single(_agents));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(Own, true)]
    public async Task A_stations_own_replaces_it_also_in_ffmpeg(string? own, bool replaced)
    {
        Answer("#EXTM3U\n#EXT-X-TARGETDURATION:6\n");

        await using var input = await InternetInput.OpenAsync(Client(RadioHttp.ClientName), "https://wafels.test/radio.m3u8", own, null,
            new NowPlaying(), TimeProvider.System, Ct);

        var expected = replaced ? Own : AppUserAgent.Value;
        Assert.Equal(expected, Assert.Single(_agents));
        Assert.Equal(["-user_agent", expected], input.InputArgs.Take(2));
    }
}
