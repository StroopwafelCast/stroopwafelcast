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
using SkiaSharp;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Branding;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Tests.Infrastructure;

/// <summary>The server's own name, icon and banner: administrators change them, everyone sees them before signing in.</summary>
public sealed class BrandingTests : IAsyncLifetime
{
    private readonly string _data = Path.Combine(Path.GetTempPath(), $"stroopwafelcast-branding-{Guid.NewGuid():N}");
    private WebApplicationFactory<Program> _app = null!;
    private HttpClient _stranger = null!, _admin = null!, _user = null!;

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
        _stranger = _app.CreateClient();
        _admin = await SignedInAsync("bakker", true);
        _user = await SignedInAsync("gast", false);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_data, recursive: true);
    }

    private async Task<HttpClient> SignedInAsync(string name, bool admin)
    {
        var user = new User { Username = name, NormalizedUsername = User.Normalize(name), IsAdmin = admin };
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StroopwafelCastDbContext>();
            db.Users.Add(user);
            await db.SaveChangesAsync(Ct);
        }
        var client = _app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await _app.Services.GetRequiredService<AppTokens>().IssueAsync(user, "Test", Ct));
        client.DefaultRequestHeaders.Add("X-StroopwafelCast-Request", "1");
        return client;
    }

    private static ByteArrayContent Picture(int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var image = SKImage.FromBitmap(bitmap);
        return new ByteArrayContent(image.Encode(SKEncodedImageFormat.Png, 100).ToArray());
    }

    private Task<JsonElement> HealthAsync() => _stranger.GetFromJsonAsync<JsonElement>("/api/health", Ct);

    private string[] Files() => Directory.Exists(Path.Combine(_data, "images", "branding")) ? Directory.GetFiles(Path.Combine(_data, "images", "branding")) : [];

    [Fact]
    public async Task A_name_shows_to_everyone_and_only_administrators_change_it()
    {
        Assert.Equal(JsonValueKind.Null, (await HealthAsync()).GetProperty("name").ValueKind);
        using (var refused = new HttpRequestMessage(HttpMethod.Put, "/api/branding") { Content = JsonContent.Create(new { name = "Testcast" }) })
        {
            refused.Headers.Add("X-StroopwafelCast-Request", "1");
            Assert.Equal(HttpStatusCode.Unauthorized, (await _stranger.SendAsync(refused, Ct)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await _user.PutAsJsonAsync("/api/branding", new { name = "Testcast" }, Ct)).StatusCode);

        (await _admin.PutAsJsonAsync("/api/branding", new { name = "  Mijn\n Testcast " }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("Mijn Testcast", (await HealthAsync()).GetProperty("name").GetString());
        Assert.Equal("Mijn Testcast", (await _stranger.GetFromJsonAsync<JsonElement>("/api/branding", Ct)).GetProperty("name").GetString());
        Assert.Contains("Mijn Testcast", await _stranger.GetStringAsync("/api/branding/manifest.webmanifest", Ct));

        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PutAsJsonAsync("/api/branding", new { name = new string('x', 41) }, Ct)).StatusCode);
        (await _admin.PutAsJsonAsync("/api/branding", new { name = "" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(JsonValueKind.Null, (await HealthAsync()).GetProperty("name").ValueKind);
    }

    [Fact]
    public async Task An_icon_is_made_square_and_a_new_one_replaces_it()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _stranger.GetAsync("/api/branding/icon", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _user.PutAsync("/api/branding/icon", Picture(10, 10, SKColors.Red), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PutAsync("/api/branding/icon", new ByteArrayContent([1, 2, 3]), Ct)).StatusCode);

        (await _admin.PutAsync("/api/branding/icon", Picture(1200, 600, SKColors.Red), Ct)).EnsureSuccessStatusCode();
        var version = (await HealthAsync()).GetProperty("icon").GetString();
        var response = await _stranger.GetAsync($"/api/branding/icon?v={version}", Ct);
        Assert.Contains("immutable", response.Headers.CacheControl!.ToString());
        using (var icon = SKBitmap.Decode(await response.Content.ReadAsByteArrayAsync(Ct)))
        {
            Assert.Equal((512, 512), (icon.Width, icon.Height));
            Assert.Equal(0, icon.GetPixel(256, 10).Alpha);
            Assert.Equal(SKColors.Red, icon.GetPixel(256, 256));
        }
        Assert.Contains($"icon?v={version}", await _stranger.GetStringAsync("/api/branding/manifest.webmanifest", Ct));

        (await _admin.PutAsync("/api/branding/icon", Picture(64, 64, SKColors.Blue), Ct)).EnsureSuccessStatusCode();
        Assert.NotEqual(version, (await HealthAsync()).GetProperty("icon").GetString());
        Assert.Single(Files());
        (await _admin.DeleteAsync("/api/branding/icon", Ct)).EnsureSuccessStatusCode();
        Assert.Equal(JsonValueKind.Null, (await HealthAsync()).GetProperty("icon").ValueKind);
        Assert.Empty(Files());
    }

    [Fact]
    public async Task A_banner_keeps_its_shape_and_everything_stays_after_a_restart()
    {
        (await _admin.PutAsync("/api/branding/banner", Picture(1600, 200, SKColors.Green), Ct)).EnsureSuccessStatusCode();
        (await _admin.PutAsJsonAsync("/api/branding", new { name = "Testcast" }, Ct)).EnsureSuccessStatusCode();
        using (var banner = SKBitmap.Decode(await _stranger.GetByteArrayAsync("/api/branding/banner", Ct)))
            Assert.Equal((800, 100), (banner.Width, banner.Height));

        await using var again = _app.WithWebHostBuilder(_ => { });
        var kept = await again.Services.GetRequiredService<BrandingStore>().GetAsync(Ct);
        Assert.Equal("Testcast", kept.Name);
        Assert.NotNull(kept.Banner);
        Assert.Null(kept.Icon);
    }
}
