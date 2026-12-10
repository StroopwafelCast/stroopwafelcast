using System.Net;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Import.Jellyfin;
using StroopwafelCast.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace StroopwafelCast.Tests.Import;

public sealed class JellyfinServerTests
{
    [Theory]
    [InlineData("192.168.1.10:8096", "http://192.168.1.10:8096/")]
    [InlineData("http://192.168.1.10:8096/web/#/home", "http://192.168.1.10:8096/")]
    [InlineData("https://media.example.com/jellyfin/web/index.html", "https://media.example.com/jellyfin/")]
    [InlineData("https://media.example.com/jellyfin/", "https://media.example.com/jellyfin/")]
    [InlineData(" http://nas:8096/web ", "http://nas:8096/")]
    [InlineData("http://nas:8096/?x=1", "http://nas:8096/")]
    public void Typed_and_pasted_addresses_become_the_server(string input, string expected) =>
        Assert.Equal(expected, JellyfinClient.ParseServer(input)?.ToString());

    [Theory]
    [InlineData("")]
    [InlineData("ftp://nas")]
    [InlineData("http://")]
    public void Nonsense_is_no_server(string input) => Assert.Null(JellyfinClient.ParseServer(input));

    [Fact]
    public async Task The_device_id_is_made_once_and_sign_ins_end_when_unused()
    {
        var dir = Path.Combine(Path.GetTempPath(), "stroopwafelcast-jellyfin-unit", Guid.NewGuid().ToString("N"));
        try
        {
            var handler = new FakeHttp();
            var signedOut = new List<string>();
            handler.Respond = (request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/System/Info/Public")
                    return Task.FromResult(FakeHttp.Json("""{"ServerName":"Jelly","Version":"10.11.8","ProductName":"Jellyfin Server"}"""));
                if (path == "/Users/AuthenticateByName")
                    return Task.FromResult(FakeHttp.Json("""{"User":{"Id":"u1","Name":"Me","Policy":{"IsAdministrator":true}},"AccessToken":"tok"}"""));
                if (path == "/Sessions/Logout")
                {
                    lock (signedOut) signedOut.Add(request.Headers.GetValues("Authorization").Single());
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
                }
                return Task.FromResult(FakeHttp.Status(HttpStatusCode.NotFound));
            };
            var http = new FakeHttpClientFactory(handler);
            var clock = new Clock();
            await using var signIns = new JellyfinSignIns(http, new StroopwafelCastPaths(dir), clock, NullLogger<JellyfinSignIns>.Instance);
            var device = signIns.DeviceId;
            using (var restarted = new JellyfinSignIns(http, new StroopwafelCastPaths(dir), clock, NullLogger<JellyfinSignIns>.Instance))
                Assert.Equal(device, restarted.DeviceId);

            var admin = Guid.NewGuid();
            var (session, login) = await signIns.StartAsync(admin, "jelly.test:8096", "Me", "pw", CancellationToken.None);
            Assert.Equal(("tok", "Me", true), (login.Token, login.Account.Name, login.Account.IsAdmin));
            Assert.Null(signIns.Login(session, Guid.NewGuid())); // another admin's

            // Used now and then: kept; then half an hour unused: gone, and signed out there.
            clock.Now += TimeSpan.FromMinutes(29);
            Assert.NotNull(signIns.Login(session, admin));
            clock.Now += TimeSpan.FromMinutes(29);
            await signIns.SweepAsync();
            Assert.Equal(1, signIns.Count);
            clock.Now += TimeSpan.FromMinutes(2);
            await signIns.SweepAsync();
            Assert.Equal(0, signIns.Count);
            Assert.EndsWith($"DeviceId=\"{device}\", Version=\"{StroopwafelCast.Core.Import.ImportClient.Version}\", Token=\"tok\"", signedOut.Single());
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
