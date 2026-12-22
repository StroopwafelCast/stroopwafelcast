using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Tests.Support;

namespace StroopwafelCast.Tests.Subsonic;

/// <summary>Administration → Music over the real API: its settings, who uses music apps, and turning one off.</summary>
public sealed class MusicSettingsTests : IAsyncLifetime
{
    private const string Password = "bakt-graag-wafels";

    private readonly string _data = Path.Combine(Path.GetTempPath(), $"stroopwafelcast-music-{Guid.NewGuid():N}");
    private readonly TestClock _clock = new(DateTime.UtcNow);
    private WebApplicationFactory<Program> _app = null!;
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
            b.UseSetting("StroopwafelCast:MusicInfo:Enabled", "false");
            b.ConfigureTestServices(s =>
            {
                s.RemoveAll<IHostedService>();
                s.RemoveAll<TimeProvider>();
                s.AddSingleton<TimeProvider>(_clock);
                s.AddSingleton<IStartupFilter, AtHome>();
            });
        });
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StroopwafelCastDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();
        foreach (var (name, admin) in new[] { ("beheerder", true), ("bakker", false) })
        {
            var user = new User { Username = name, NormalizedUsername = User.Normalize(name), IsAdmin = admin };
            user.PasswordHash = hasher.HashPassword(user, Password);
            db.Users.Add(user);
        }
        await db.SaveChangesAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_data, recursive: true);
    }

    /// <summary>Administrators sign in from the home network only.</summary>
    private sealed class AtHome : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((http, step) =>
            {
                http.Connection.RemoteIpAddress = IPAddress.Loopback;
                return step(http);
            });
            next(app);
        };
    }

    private async Task<HttpClient> SignInAsync(string name)
    {
        var client = _app.CreateClient();
        client.DefaultRequestHeaders.Add("X-StroopwafelCast-Request", "1");
        (await client.PostAsJsonAsync("/api/auth/login", new { username = name, password = Password }, Ct)).EnsureSuccessStatusCode();
        return client;
    }

    private async Task<string> PingAsync(string name, string password, string app)
    {
        var json = await _app.CreateClient().GetFromJsonAsync<JsonElement>($"/rest/ping?u={name}&p={password}&c={app}&f=json", Ct);
        return json.GetProperty("subsonic-response").GetProperty("status").GetString()!;
    }

    private static async Task<string> NewPasswordAsync(HttpClient client) =>
        (await (await client.PostAsync("/api/auth/me/app-password", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("password").GetString()!;

    private static Task<JsonElement> AppsAsync(HttpClient admin) => admin.GetFromJsonAsync<JsonElement>("/api/admin/music/apps", Ct);

    [Fact]
    public async Task What_is_left_out_stays_as_it_is()
    {
        var admin = await SignInAsync("beheerder");
        var before = await admin.GetFromJsonAsync<JsonElement>("/api/admin/music", Ct);
        Assert.True(before.GetProperty("musicApps").GetBoolean());
        Assert.Equal(2, before.GetProperty("conversionGigabytes").GetInt32());
        await admin.PutAsJsonAsync("/api/admin/music", new { conversionGigabytes = 10 }, Ct);
        await admin.PutAsJsonAsync("/api/admin/music", new { musicApps = false }, Ct);
        var after = await admin.GetFromJsonAsync<JsonElement>("/api/admin/music", Ct);
        Assert.False(after.GetProperty("musicApps").GetBoolean());
        Assert.Equal(10, after.GetProperty("conversionGigabytes").GetInt32());
        Assert.False(after.GetProperty("listenBrainz").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/admin/music", new { conversionGigabytes = 0 }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Less_space_removes_the_songs_played_longest_ago()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_data, "cache", "music")).FullName;
        foreach (var (name, days) in new[] { ("a-1-1.m4a", 2), ("b-1-1.mp3", 1) })
        {
            var path = Path.Combine(dir, name);
            await using (var file = File.Create(path)) file.SetLength(700L * 1024 * 1024); // takes no space: nothing is written
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-days));
        }
        var admin = await SignInAsync("beheerder");
        var saved = await (await admin.PutAsJsonAsync("/api/admin/music", new { conversionGigabytes = 1 }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(700L * 1024 * 1024, saved.GetProperty("conversionBytes").GetInt64());
        Assert.Equal(["b-1-1.mp3"], Directory.GetFiles(dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task An_administrator_sees_who_uses_music_apps_and_turns_one_off()
    {
        var admin = await SignInAsync("beheerder");
        var baker = await SignInAsync("bakker");
        Assert.Equal(0, (await AppsAsync(admin)).GetArrayLength());

        var password = await NewPasswordAsync(baker);
        var unused = Assert.Single((await AppsAsync(admin)).EnumerateArray());
        Assert.Equal("bakker", unused.GetProperty("username").GetString());
        Assert.Equal(JsonValueKind.Null, unused.GetProperty("app").ValueKind);
        Assert.DoesNotContain(password, unused.GetRawText());

        Assert.Equal("ok", await PingAsync("bakker", password, "Wafelspeler"));
        _clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal("ok", await PingAsync("bakker", password, "Stroopradio")); // not written yet, shown all the same
        var used = Assert.Single((await AppsAsync(admin)).EnumerateArray());
        Assert.Equal("Stroopradio", used.GetProperty("app").GetString());
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, used.GetProperty("lastUsedAt").GetDateTime(), TimeSpan.FromSeconds(1));

        var id = used.GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.Forbidden, (await baker.GetAsync("/api/admin/music/apps", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await baker.DeleteAsync($"/api/admin/music/apps/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/admin/music/apps/{id}", Ct)).StatusCode);
        Assert.Equal("failed", await PingAsync("bakker", password, "Stroopradio"));
        Assert.Equal(0, (await AppsAsync(admin)).GetArrayLength());

        await NewPasswordAsync(baker);
        Assert.Equal(JsonValueKind.Null, Assert.Single((await AppsAsync(admin)).EnumerateArray()).GetProperty("app").ValueKind);
    }
}
