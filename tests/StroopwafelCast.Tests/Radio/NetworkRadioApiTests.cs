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
using Microsoft.Extensions.Logging.Abstractions;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Radio.Sdr;

namespace StroopwafelCast.Tests.Radio;

/// <summary>Adding a radio that a program on another device shares, through the API, with made-up servers.</summary>
public sealed class NetworkRadioApiTests : IAsyncLifetime
{
    private readonly string _data = Path.Combine(Path.GetTempPath(), $"stroopwafelcast-network-radio-{Guid.NewGuid():N}");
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
            b.ConfigureTestServices(s =>
            {
                s.RemoveAll<IHostedService>();
                s.RemoveAll<IRadioBackend>();
                s.AddSingleton<IRadioBackend>(new NetworkRadioBackend(new NoRadioBackend(), NullLoggerFactory.Instance));
            });
        });
        _admin = _app.CreateClient();
        var user = new User { Username = "bakker", NormalizedUsername = User.Normalize("bakker"), IsAdmin = true };
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StroopwafelCastDbContext>();
            db.Add(user);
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

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpMethod method, string path, object body)
    {
        using var answer = await _admin.SendAsync(new HttpRequestMessage(method, "/api/radio/tuners" + path) { Content = JsonContent.Create(body) }, Ct);
        return (answer.StatusCode, await answer.Content.ReadFromJsonAsync<JsonElement>(Ct));
    }

    private Task<(HttpStatusCode Status, JsonElement Body)> CheckAsync(string address, string? program) =>
        SendAsync(HttpMethod.Post, "/network", program is null ? new { address } : new { address, program });

    private static string? AddressProblem(JsonElement body) => body.GetProperty("errors").GetProperty("address")[0].GetString();

    [Fact]
    public async Task Says_what_a_shared_radio_can_receive()
    {
        await using var wide = new SpyServer(SpyDevice.RtlSdr);
        await using var narrow = new SpyServer(SpyDevice.AirspyHf);
        await using var soapy = new SoapyServer(SoapyDevice.HackRf);
        foreach (var (address, program, prefix, dab) in new[]
                 {
                     (wide.Address, "SpyServer", "spyserver", true), (narrow.Address, "SpyServer", "spyserver", false), (soapy.Address, "SoapySdr", "soapysdr", true),
                 })
        {
            var (status, body) = await CheckAsync(address, program);
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Equal(($"{prefix}:{address}", dab), (body.GetProperty("key").GetString(), body.GetProperty("dab").GetBoolean()));
        }
    }

    [Fact]
    public async Task Without_a_program_it_is_an_RTL_TCP_server()
    {
        await using var server = new SpyServer(SpyDevice.RtlSdr);
        var (status, body) = await CheckAsync(server.Address, null); // as an older app asks
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.DoesNotContain("SpyServer", AddressProblem(body));
    }

    [Theory]
    [InlineData(null, "1234")]
    [InlineData("SpyServer", "5555")]
    [InlineData("SoapySdr", "55132")]
    public async Task A_wrong_address_names_the_port_of_its_program(string? program, string port)
    {
        var (status, body) = await CheckAsync("two words", program);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.EndsWith($":{port}.", AddressProblem(body));
    }

    [Fact]
    public async Task A_tuner_moves_to_another_address_of_the_same_program()
    {
        var (status, tuner) = await SendAsync(HttpMethod.Post, "", new { name = "Attic", deviceKey = "spyserver:attic.test:5555", fm = true, dab = false });
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal(("SpyServer", "attic.test:5555"), (tuner.GetProperty("program").GetString(), tuner.GetProperty("address").GetString()));
        var path = "/" + tuner.GetProperty("id").GetString();

        (_, tuner) = await SendAsync(HttpMethod.Put, path, new { deviceKey = "spyserver:cellar.test:5555" });
        Assert.Equal("cellar.test:5555", tuner.GetProperty("address").GetString());
        (_, tuner) = await SendAsync(HttpMethod.Put, path, new { deviceKey = "soapysdr:cellar.test:55132" });
        Assert.Equal(("SpyServer", "cellar.test:5555"), (tuner.GetProperty("program").GetString(), tuner.GetProperty("address").GetString()));
    }
}
