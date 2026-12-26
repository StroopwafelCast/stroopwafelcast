using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using StroopwafelCast.Api.Auth.Oidc;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.Import.Jellyfin;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.Metadata.Tmdb;
using StroopwafelCast.Core.Music.Online;
using StroopwafelCast.Core.Network;
using StroopwafelCast.Core.Radio.Internet;
using StroopwafelCast.Tests.Support;

namespace StroopwafelCast.Tests.Network;

/// <summary>The app's own HTTP clients, as <c>Program</c> registers them, with real connections to this computer.</summary>
public sealed class EveryClientIsGuardedTests : IAsyncLifetime
{
    private readonly string _data = Directory.CreateTempSubdirectory("stroopwafelcast-guarded-").FullName;
    private readonly TinyServer _device = new();
    private WebApplicationFactory<Program> _app = null!;

    public ValueTask InitializeAsync()
    {
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("StroopwafelCast:DataDir", _data);
            b.UseSetting("StroopwafelCast:Transcoding:DetectAtStartup", "false");
            b.UseSetting("StroopwafelCast:LiveTv:Tuners:Enabled", "false");
            b.UseSetting("StroopwafelCast:Radio:Tuners:Enabled", "false");
            b.ConfigureTestServices(s => s.RemoveAll<IHostedService>());
        });
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _device.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_data, recursive: true);
    }

    [Fact]
    public async Task No_client_goes_home_unless_its_request_may()
    {
        var clients = _app.Services.GetRequiredService<IHttpClientFactory>();
        string[] names =
        [
            TmdbClient.HttpClientName, TmdbClient.ImageHttpClientName, JellyfinClient.HttpClientName, MusicInfoClients.HttpClientName,
            LiveTvHttp.ClientName, LiveTvHttp.StreamClientName, RadioHttp.ClientName, ImageStore.RemoteHttpClientName, OidcClient.HttpClientName,
            "a client added later",
        ];
        foreach (var name in names)
        {
            var url = $"http://127.0.0.1:{_device.Port}/{name.Replace(' ', '-')}";
            var error = await Assert.ThrowsAsync<HttpRequestException>(() => clients.CreateClient(name).GetAsync(url, TestContext.Current.CancellationToken));
            Assert.IsType<HomeNetworkException>(error.InnerException);
        }
        Assert.Empty(_device.Paths);

        using var allowed = await clients.CreateClient(names[0]).SendAsync(
            new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{_device.Port}/chosen").MayGoHome(), TestContext.Current.CancellationToken);
        Assert.Equal(["/chosen"], _device.Paths);
    }
}
