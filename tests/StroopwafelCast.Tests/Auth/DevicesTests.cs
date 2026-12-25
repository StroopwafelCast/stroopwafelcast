using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Tests.Support;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Tests.Auth;

/// <summary>The devices people are signed in on, signing one out, and the notices of new sign-ins, over the real API.</summary>
public sealed class DevicesTests : IAsyncLifetime
{
    private const string Password = "bakt-graag-wafels";
    private const string Firefox = "Mozilla/5.0 (X11; Linux x86_64; rv:140.0) Gecko/20100101 Firefox/140.0";

    private readonly string _data = Path.Combine(Path.GetTempPath(), $"stroopwafelcast-devices-{Guid.NewGuid():N}");
    private readonly TestClock _clock = new(DateTime.UtcNow);
    private readonly Errors _errors = new();
    private WebApplicationFactory<Program> _app = null!;
    private User _user = null!;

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
                s.RemoveAll<TimeProvider>();
                s.AddSingleton<TimeProvider>(_clock);
                s.AddSingleton<IStartupFilter, Addresses>();
                // Serilog's factory passes nothing on to other providers.
                s.RemoveAll<ILoggerFactory>();
                s.AddSingleton<ILoggerFactory>(_ => LoggerFactory.Create(l => l.AddProvider(_errors)));
            });
        });
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StroopwafelCastDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();
        foreach (var (name, admin) in new[] { ("beheerder", true), ("bakker", false) })
        {
            var user = new User { Username = name, NormalizedUsername = User.Normalize(name), IsAdmin = admin, CreatedAt = DateTime.UtcNow.AddDays(-90) };
            user.PasswordHash = hasher.HashPassword(user, Password);
            db.Users.Add(user);
            if (!admin) _user = user;
        }
        await db.SaveChangesAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_data, recursive: true);
    }

    /// <summary>The address a test client says it has.</summary>
    private sealed class Addresses : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((http, step) =>
            {
                http.Connection.RemoteIpAddress = IPAddress.Parse(http.Request.Headers["X-Test-Address"].FirstOrDefault() ?? "192.168.7.1");
                return step(http);
            });
            next(app);
        };
    }

    /// <summary>Keeps the errors that are logged.</summary>
    private sealed class Errors : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel)) Messages.Enqueue(formatter(state, exception));
        }
        public void Dispose() { }
    }

    private int _clients;

    private HttpClient Client(string agent = Firefox, string? address = null)
    {
        var client = _app.CreateClient();
        if (address is not null) client.BaseAddress = new Uri("https://localhost"); // from outside, signing in needs it
        client.DefaultRequestHeaders.Add("X-StroopwafelCast-Request", "1");
        client.DefaultRequestHeaders.Add("X-Test-Address", address ?? $"192.168.7.{++_clients + 10}");
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", agent);
        return client;
    }

    private static async Task LoginAsync(HttpClient client, string username, string password = Password) => Assert.Equal(HttpStatusCode.OK,
        (await client.PostAsJsonAsync("/api/auth/login", new { username, password, rememberMe = true })).StatusCode);

    private Task NoticesAsync(NewSignInNotices notices) =>
        _app.Services.GetRequiredService<SignInSettingsStore>().SaveAsync(new SignInSettings(Notices: notices), default);

    private async Task<HttpClient> SignedInAsync(string username, string agent = Firefox, string? address = null)
    {
        var client = Client(agent, address);
        await LoginAsync(client, username);
        return client;
    }

    private static async Task<List<JsonElement>> ListAsync(HttpClient client, string url = "/api/auth/devices") =>
        (await client.GetFromJsonAsync<JsonElement>(url)).EnumerateArray().ToList();

    private static async Task<HttpStatusCode> MeAsync(HttpClient client) => (await client.GetAsync("/api/auth/me")).StatusCode;

    private static JsonElement Current(List<JsonElement> devices) => devices.Single(d => d.GetProperty("current").GetBoolean());

    [Fact]
    public async Task Everyone_sees_their_own_devices_only()
    {
        using var laptop = await SignedInAsync("bakker");
        using var other = await SignedInAsync("beheerder");
        var token = (await (await Client("StroopwafelCastApp/1.0 (Android 16; Testphone)").PostAsJsonAsync("/api/auth/token",
            new { username = "bakker", password = Password, deviceName = "Testphone 3" })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        using var phone = Client("StroopwafelCastApp/1.0 (Android 16; Testphone)");
        phone.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var devices = await ListAsync(laptop);
        Assert.Equal(2, devices.Count);
        var here = devices[0];
        Assert.True(here.GetProperty("current").GetBoolean());
        Assert.Equal("Firefox on Linux", here.GetProperty("name").GetString());
        Assert.Equal(Firefox, here.GetProperty("userAgent").GetString());
        Assert.Equal("192.168.7.11", here.GetProperty("address").GetString());
        Assert.Equal("Testphone 3", devices[1].GetProperty("name").GetString());
        Assert.Equal("Testphone 3", Current(await ListAsync(phone)).GetProperty("name").GetString());
    }

    [Fact]
    public async Task A_device_that_is_signed_out_stops_at_once_and_stays_in_the_list()
    {
        using var laptop = await SignedInAsync("bakker");
        using var tablet = await SignedInAsync("bakker");
        using var admin = await SignedInAsync("beheerder");
        var id = Current(await ListAsync(tablet)).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/auth/devices/{id}")).StatusCode); // not theirs
        Assert.Equal(HttpStatusCode.OK, await MeAsync(tablet));
        Assert.Equal(HttpStatusCode.NoContent, (await laptop.DeleteAsync($"/api/auth/devices/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(tablet));
        Assert.Equal(HttpStatusCode.OK, await MeAsync(laptop));

        var ended = (await ListAsync(laptop)).Single(d => d.GetProperty("id").GetGuid() == id);
        Assert.False(ended.GetProperty("signedIn").GetBoolean());
        Assert.NotNull(ended.GetProperty("endedAt").GetString());
    }

    [Fact]
    public async Task A_copied_cookie_stops_when_its_device_signs_out()
    {
        using var laptop = _app.CreateDefaultClient();
        laptop.DefaultRequestHeaders.Add("X-StroopwafelCast-Request", "1");
        var signedIn = await laptop.PostAsJsonAsync("/api/auth/login", new { username = "bakker", password = Password, rememberMe = true });
        laptop.DefaultRequestHeaders.Add("Cookie", CookieOf(signedIn));
        Assert.Equal(HttpStatusCode.OK, await MeAsync(laptop));
        await laptop.PostAsync("/api/auth/logout", null);
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(laptop));
    }

    [Fact]
    public async Task A_cookie_from_before_keeps_its_session_as_one_device_and_can_be_signed_out()
    {
        // As the server made them: without the device.
        var options = _app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new(ClaimTypes.NameIdentifier, _user.Id.ToString()), new(ClaimTypes.Name, "bakker"), new(ClaimsPrincipalExtensions.StampClaim, _user.SecurityStamp)],
            CookieAuthenticationDefaults.AuthenticationScheme));
        var now = _clock.GetUtcNow();
        var cookie = options.TicketDataFormat.Protect(new AuthenticationTicket(principal,
            new AuthenticationProperties { IssuedUtc = now, ExpiresUtc = now.AddDays(30) }, CookieAuthenticationDefaults.AuthenticationScheme));
        using var old = _app.CreateDefaultClient();
        old.DefaultRequestHeaders.Add("X-StroopwafelCast-Request", "1");
        old.DefaultRequestHeaders.Add("Cookie", $"{UserSessions.CookieName}={cookie}");

        // A page asks for many things at once.
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => old.GetAsync("/api/auth/me")));
        Assert.All(answers, a => Assert.Equal(HttpStatusCode.OK, a.StatusCode));
        Assert.Contains(answers, a => a.Headers.Contains("Set-Cookie"));
        var device = Assert.Single(await ListAsync(old));
        Assert.Equal("Unknown", device.GetProperty("method").GetString());
        Assert.Empty(_errors.Messages);

        await old.DeleteAsync($"/api/auth/devices/{device.GetProperty("id").GetGuid()}");
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(old)); // the same old cookie again
    }

    [Fact]
    public async Task Adding_the_same_device_again_changes_nothing_and_logs_no_error()
    {
        var devices = _app.Services.GetRequiredService<Devices>();
        var id = Guid.NewGuid();
        var http = new DefaultHttpContext();
        http.Request.Headers.UserAgent = Firefox;
        http.Connection.RemoteIpAddress = IPAddress.Parse("192.168.7.9");
        Task<Guid> Add(SignInMethod method) => devices.AddAsync(http, _user.Id, method, isNew: false, TestContext.Current.CancellationToken, id);

        Assert.Equal(id, await Add(SignInMethod.Unknown));
        Assert.Equal(id, await Add(SignInMethod.Password));
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Add(SignInMethod.Password)));

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StroopwafelCastDbContext>();
        var device = Assert.Single(await db.Devices.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken));
        Assert.Equal((id, _user.Id, SignInMethod.Unknown, Firefox, "192.168.7.9"), (device.Id, device.UserId, device.Method, device.UserAgent, device.Address));
        Assert.Equal((_clock.GetUtcNow().UtcDateTime, DateTimeKind.Utc), (device.CreatedAt, device.CreatedAt.Kind));
        Assert.Empty(_errors.Messages);
    }

    [Fact]
    public async Task A_new_password_ends_the_other_devices_and_keeps_this_one()
    {
        using var laptop = await SignedInAsync("bakker");
        using var tablet = await SignedInAsync("bakker");
        Assert.Equal(HttpStatusCode.NoContent, (await laptop.PostAsJsonAsync("/api/auth/password",
            new { currentPassword = Password, newPassword = "bakt-nog-meer-wafels" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(tablet));
        var devices = await ListAsync(laptop);
        Assert.True(Current(devices).GetProperty("signedIn").GetBoolean());
        Assert.False(devices[1].GetProperty("signedIn").GetBoolean());
    }

    [Fact]
    public async Task An_administrator_signs_someone_out_everywhere()
    {
        using var user = await SignedInAsync("bakker");
        using var admin = await SignedInAsync("beheerder");
        using var adminsPhone = await SignedInAsync("beheerder");
        Assert.Equal(HttpStatusCode.Forbidden, (await user.DeleteAsync($"/api/users/{_user.Id}/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/users/{_user.Id}/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(user));
        Assert.Equal(HttpStatusCode.OK, await MeAsync(admin));

        // For themselves: this device stays.
        var me = (await admin.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/users/{me}/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await MeAsync(admin));
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(adminsPhone));
    }

    [Fact]
    public async Task Thirty_days_unused_is_signed_out()
    {
        using var laptop = await SignedInAsync("bakker");
        _clock.Advance(TimeSpan.FromDays(31));
        using var tablet = await SignedInAsync("bakker");
        var devices = await ListAsync(tablet);
        Assert.False(devices[1].GetProperty("signedIn").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(laptop));
    }

    [Fact]
    public async Task A_device_is_removed_a_year_after_its_last_use()
    {
        var devices = _app.Services.GetRequiredService<Devices>();
        using var laptop = await SignedInAsync("bakker");
        await laptop.PostAsync("/api/auth/logout", null);
        _clock.Advance(TimeSpan.FromDays(364));
        using var tablet = await SignedInAsync("bakker");
        Assert.Equal(0, await devices.RemoveOldAsync(default));
        _clock.Advance(TimeSpan.FromDays(2));
        Assert.Equal(1, await devices.RemoveOldAsync(default));
        Assert.True(Assert.Single(await ListAsync(tablet)).GetProperty("current").GetBoolean());
    }

    [Fact]
    public async Task Administrators_hear_of_a_sign_in_on_a_new_device_until_they_close_it()
    {
        await NoticesAsync(NewSignInNotices.Always);
        using var admin = await SignedInAsync("beheerder");
        using var adminsPhone = await SignedInAsync("beheerder");
        using var user = await SignedInAsync("bakker");
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/api/auth/sign-ins")).StatusCode);

        // Each of the administrator's devices hears of the other, never of itself, and both hear of the user's.
        var here = Current(await ListAsync(admin)).GetProperty("id").GetGuid();
        var phone = Current(await ListAsync(adminsPhone)).GetProperty("id").GetGuid();
        var notices = await ListAsync(admin, "/api/auth/sign-ins");
        Assert.Equal(2, notices.Count);
        Assert.DoesNotContain(notices, n => n.GetProperty("id").GetGuid() == here);
        Assert.DoesNotContain(await ListAsync(adminsPhone, "/api/auth/sign-ins"), n => n.GetProperty("id").GetGuid() == phone);
        Assert.Equal("bakker", notices[0].GetProperty("person").GetString());
        Assert.Equal("Firefox on Linux", notices[0].GetProperty("device").GetString());

        // Closed on one device: gone on both, also when closed twice.
        foreach (var client in new[] { admin, adminsPhone })
            Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/auth/sign-ins/{notices[0].GetProperty("id").GetGuid()}/seen", null)).StatusCode);
        Assert.DoesNotContain("bakker", (await adminsPhone.GetStringAsync("/api/auth/sign-ins")));

        // The same browser again: no news.
        await user.PostAsync("/api/auth/logout", null);
        await LoginAsync(user, "bakker");
        Assert.DoesNotContain("bakker", (await admin.GetStringAsync("/api/auth/sign-ins")));
    }

    [Fact]
    public async Task Only_new_devices_from_outside_give_a_notice_unless_the_settings_say_otherwise()
    {
        using var admin = await SignedInAsync("beheerder");
        async Task<List<string?>> Addresses() => [.. (await ListAsync(admin, "/api/auth/sign-ins")).Select(n => n.GetProperty("address").GetString())];

        using var atHome = await SignedInAsync("bakker");
        Assert.Empty(await Addresses());
        using var away = await SignedInAsync("bakker", address: "203.0.113.5");
        Assert.Equal(["203.0.113.5"], await Addresses());

        await NoticesAsync(NewSignInNotices.Never);
        using var quiet = await SignedInAsync("bakker", address: "203.0.113.6");
        Assert.Empty(await Addresses());

        await NoticesAsync(NewSignInNotices.Always);
        using var alsoAtHome = await SignedInAsync("bakker", address: "192.168.7.200");
        Assert.Equal(["192.168.7.200", "203.0.113.5"], await Addresses());
    }

    [Fact]
    public async Task Several_notices_are_closed_at_once()
    {
        using var admin = await SignedInAsync("beheerder");
        for (var i = 1; i <= 5; i++) (await SignedInAsync("bakker", address: $"203.0.113.{i}")).Dispose();
        var ids = (await ListAsync(admin, "/api/auth/sign-ins")).Select(n => n.GetProperty("id").GetGuid()).ToList();
        Assert.Equal(5, ids.Count);

        // Also one that is not there, and twice.
        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("/api/auth/sign-ins/seen", new { ids = ids.Take(4).Append(Guid.NewGuid()) })).StatusCode);
        Assert.Equal(ids[4], Assert.Single(await ListAsync(admin, "/api/auth/sign-ins")).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task The_device_that_approved_a_code_gets_no_notice_of_it()
    {
        await NoticesAsync(NewSignInNotices.Always);
        using var admin = await SignedInAsync("beheerder");
        using var otherAdminDevice = await SignedInAsync("beheerder");
        using var tv = Client();
        var code = await (await tv.PostAsync("/api/auth/codes", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/auth/codes/{code.GetProperty("code").GetString()}/approve", null)).StatusCode);
        await tv.PostAsJsonAsync("/api/auth/codes/poll", new { secret = code.GetProperty("secret").GetString() });
        var device = Current(await ListAsync(tv));
        Assert.Equal("Code", device.GetProperty("method").GetString());

        var id = device.GetProperty("id").GetGuid();
        Assert.DoesNotContain(await ListAsync(admin, "/api/auth/sign-ins"), n => n.GetProperty("id").GetGuid() == id);
        Assert.DoesNotContain(await ListAsync(tv, "/api/auth/sign-ins"), n => n.GetProperty("id").GetGuid() == id);
        Assert.Contains(await ListAsync(otherAdminDevice, "/api/auth/sign-ins"), n => n.GetProperty("id").GetGuid() == id);
    }

    private static string CookieOf(HttpResponseMessage response) =>
        response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(UserSessions.CookieName, StringComparison.Ordinal)).Split(';')[0];
}
