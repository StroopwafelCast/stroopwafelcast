using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.LiveTv.Tuners;
using StroopwafelCast.Core.Radio;

namespace StroopwafelCast.Tests.LiveTv;

/// <summary>Deleting through the API: a playlist's channel can come back, a stick's is gone, a tvheadend server's can't be deleted.</summary>
public sealed class DeleteChannelsTests : IAsyncLifetime
{
    private readonly string _data = Path.Combine(Path.GetTempPath(), $"stroopwafelcast-delete-{Guid.NewGuid():N}");
    private readonly TunerSource _tuner = new() { Name = "Stick", DeviceKey = "sim:t", DeviceName = "Made-up stick", ChannelCount = 1 };
    private readonly RadioTunerSource _radio = new() { Name = "Radio stick", DeviceKey = "sim:r", DeviceName = "Made-up stick", StationCount = 1 };
    private WebApplicationFactory<Program> _app = null!;
    private HttpClient _admin = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_data);
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("StroopwafelCast:DataDir", _data);
            b.UseSetting("StroopwafelCast:Transcoding:DetectAtStartup", "false");
            b.UseSetting("StroopwafelCast:LiveTv:Tuners:Enabled", "false");
            b.UseSetting("StroopwafelCast:Radio:Tuners:Enabled", "false");
            b.ConfigureTestServices(s => s.RemoveAll<IHostedService>());
        });
        _admin = _app.CreateClient();
        var user = new User { Username = "bakker", NormalizedUsername = User.Normalize("bakker"), IsAdmin = true };
        var list = new M3uSource { Name = "List", Location = "http://iptv.test/tv.m3u" };
        var server = new M3uSource { Name = "Server", Location = "http://tvh.test", Kind = PlaylistKind.Tvheadend };
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StroopwafelCastDbContext>();
            var stick = new TvChannel { Name = "On the stick", StreamUrl = "dvb:1.1", TunerSourceId = _tuner.Id };
            db.AddRange(user, list, server, _tuner, _radio, stick,
                new TvChannel { Name = "In the list", StreamUrl = "http://iptv.test/1.m3u8", M3uSourceId = list.Id },
                new TvChannel { Name = "On the server", StreamUrl = "tvh:1", M3uSourceId = server.Id },
                new RadioStation { Name = "Station", StreamUrl = "pi:4001", RadioTunerSourceId = _radio.Id },
                new RecordingRule { Title = "Show", TitleKey = "show", ChannelId = stick.Id, ChannelName = stick.Name });
            await db.SaveChangesAsync(Ct);
        }
        _admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await _app.Services.GetRequiredService<AppTokens>().IssueAsync(user, "Test", Ct));
        _admin.DefaultRequestHeaders.Add("X-StroopwafelCast-Request", "1");
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_data, recursive: true);
    }

    private async Task<Dictionary<string, JsonElement>> ListAsync(string url) =>
        (await _admin.GetFromJsonAsync<JsonElement>(url, Ct)).EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!);

    private Task<HttpResponseMessage> DeleteAsync(string kind, JsonElement channel) =>
        _admin.PutAsJsonAsync($"{kind}/{channel.GetProperty("id").GetString()}", new { hidden = true }, Ct);

    [Fact]
    public async Task Each_kind_of_source_deletes_its_own_way()
    {
        const string channelsUrl = "/api/livetv/admin/channels", put = "/api/livetv/channels";
        var channels = await ListAsync(channelsUrl);
        Assert.Equal([("In the list", true, 0), ("On the server", false, 0), ("On the stick", true, 1)],
            channels.Values.Select(c => (c.GetProperty("name").GetString()!, c.GetProperty("canDelete").GetBoolean(), c.GetProperty("planned").GetInt32())).Order());

        Assert.Equal(HttpStatusCode.BadRequest, (await DeleteAsync(put, channels["On the server"])).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync(put, channels["In the list"])).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync(put, channels["On the stick"])).StatusCode);

        // The stick's is gone at once, before the job that removes it, and restoring doesn't bring it back.
        channels = await ListAsync(channelsUrl);
        Assert.Equal([("In the list", true), ("On the server", false)], channels.Values.Select(c => (c.GetProperty("name").GetString()!, c.GetProperty("hidden").GetBoolean())).Order());
        await _app.Services.GetRequiredService<LiveTvRefresher>().RemapAsync([], Ct);
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.PostAsync("/api/livetv/channels/restore", null, Ct)).StatusCode);
        channels = await ListAsync(channelsUrl);
        Assert.Equal(["In the list", "On the server"], channels.Keys.Order());
        Assert.All(channels.Values, c => Assert.False(c.GetProperty("hidden").GetBoolean()));
    }

    [Fact]
    public async Task A_sticks_station_is_deleted_for_good()
    {
        const string url = "/api/radio/admin/stations";
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync("/api/radio/stations", (await ListAsync(url))["Station"])).StatusCode);
        Assert.Empty(await ListAsync(url));
    }

    [Fact]
    public async Task A_scans_list_is_there_until_it_is_closed()
    {
        var tv = $"/api/livetv/tuners/{_tuner.Id}/scan";
        var radio = $"/api/radio/tuners/{_radio.Id}/scan";
        foreach (var url in new[] { tv, radio }) Assert.Equal(HttpStatusCode.NotFound, (await _admin.GetAsync(url, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PostAsJsonAsync(tv + "/add", new { channels = new[] { "dvb:1.2/new" } }, Ct)).StatusCode);

        var mux = new ScannedMux(DeliverySystem.DvbT2, 578_000_000, 8_000_000, 1, 1, null, new SignalReading(-50, null, 25, null),
            [new ScannedService(1, "On the stick", null, 0x1F, 1, "hevc"), new ScannedService(2, "New", null, 0x1F, 2, "hevc")], 1, 0, 0);
        var tuners = _app.Services.GetRequiredService<TunerFinds>();
        tuners.Start(_tuner.Id);
        tuners.Update(_tuner.Id, new TunerFound(new TunerScanResult([mux], 28, false), true, null));
        var stations = _app.Services.GetRequiredService<RadioFinds>();
        stations.Start(_radio.Id);
        stations.Update(_radio.Id, new RadioFound(FoundStation.Of(new RadioScanResult([],
            [new ScannedEnsemble("6B", 183_648_000, 0x8001, "Made up", 9, [new ScannedDabService(0x4001, "Station", null, 64), new ScannedDabService(0x4002, "Silent", null, 64, NoSound: true)]),
             new ScannedEnsemble("6C", 185_360_000, 0x8002, "Made up", 5, [new ScannedDabService(0x4001, "Station", null, 64), new ScannedDabService(0x4003, "Weak", null, 64)])],
            false, null)), true, null));

        var found = await _admin.GetFromJsonAsync<JsonElement>(tv, Ct);
        Assert.Equal([("On the stick", true), ("New", false)],
            found.GetProperty("channels").EnumerateArray().Select(c => (c.GetProperty("name").GetString()!, c.GetProperty("added").GetBoolean())));
        Assert.True(found.GetProperty("complete").GetBoolean());
        found = await _admin.GetFromJsonAsync<JsonElement>(radio, Ct);
        // Without the silent and the weak one, and without the weak channel of the one that also comes in well.
        var station = Assert.Single(found.GetProperty("stations").EnumerateArray());
        Assert.Equal(("Station", true), (station.GetProperty("name").GetString(), station.GetProperty("added").GetBoolean()));
        Assert.Equal("6B", Assert.Single(station.GetProperty("receptions").EnumerateArray()).GetProperty("label").GetString());
        Assert.Equal(JsonValueKind.Null, found.GetProperty("problem").ValueKind);

        stations.Update(_radio.Id, new RadioFound(FoundStation.Of(new RadioScanResult([],
            [new ScannedEnsemble("6C", 185_360_000, 0x8002, "Made up", 5, [new ScannedDabService(0x4003, "Weak", null, 64)])], false, null)), true, null));
        found = await _admin.GetFromJsonAsync<JsonElement>(radio, Ct);
        Assert.Empty(found.GetProperty("stations").EnumerateArray());
        Assert.Equal("Every station is too weak.", found.GetProperty("problem").GetString());

        foreach (var url in new[] { tv, radio })
        {
            Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync(url, Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await _admin.GetAsync(url, Ct)).StatusCode);
        }
    }
}
