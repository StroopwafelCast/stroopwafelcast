using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Tests.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace StroopwafelCast.Tests.Auth;

/// <summary>
/// Two-factor authentication over the real API: setting it up, signing in with codes, who must have it, and turning it
/// off. Each request comes from an address of its own, so the per-address limit stays out of the way.
/// </summary>
public sealed class TwoFactorTests : IAsyncLifetime
{
    private const string Password = "bakt-graag-wafels";

    private readonly string _data = Path.Combine(Path.GetTempPath(), $"stroopwafelcast-twofactor-{Guid.NewGuid():N}");
    private readonly TestClock _clock = new(DateTime.UtcNow);
    private WebApplicationFactory<Program> _app = null!;
    private Guid _userId;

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
            if (!admin) _userId = user.Id;
        }
        await db.SaveChangesAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_data, recursive: true);
    }

    /// <summary>A new address for each request: at home, or outside (over HTTPS) with the header <c>X-Test-Outside</c>.</summary>
    private sealed class Addresses : IStartupFilter
    {
        private int _next;

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((http, step) =>
            {
                var n = Interlocked.Increment(ref _next);
                var outside = http.Request.Headers.ContainsKey("X-Test-Outside");
                http.Connection.RemoteIpAddress = IPAddress.Parse(outside ? $"203.0.113.{n % 250 + 1}" : $"192.168.7.{n % 250 + 1}");
                if (outside) http.Request.Scheme = "https";
                return step(http);
            });
            next(app);
        };
    }

    private HttpClient Client(bool outside = false)
    {
        var client = _app.CreateClient();
        client.DefaultRequestHeaders.Add("X-StroopwafelCast-Request", "1");
        if (outside) client.DefaultRequestHeaders.Add("X-Test-Outside", "1");
        return client;
    }

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string username, string? code = null, string password = Password) =>
        client.PostAsJsonAsync("/api/auth/login", new { username, password, rememberMe = true, code });

    private async Task<HttpClient> SignedInAsync(string username, string? code = null)
    {
        var client = Client();
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, username, code)).StatusCode);
        return client;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<string?> TypeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("type").GetString();

    private string CodeOf(string secret) => Totp.CodeAt(Totp.Decode(secret)!, Totp.StepAt(_clock.GetUtcNow().UtcDateTime));

    private static string WrongFor(string code) => code == "123456" ? "654321" : "123456";

    private async Task<(string Secret, List<string> Recovery)> TurnOnAsync(HttpClient client)
    {
        var secret = (await JsonAsync(await client.PostAsJsonAsync("/api/auth/me/two-factor/secret", new { password = Password })))
            .GetProperty("secret").GetString()!;
        var on = await client.PostAsJsonAsync("/api/auth/me/two-factor", new { password = Password, secret, code = CodeOf(secret) });
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        return (secret, (await JsonAsync(on)).GetProperty("codes").EnumerateArray().Select(c => c.GetString()!).ToList());
    }

    private static async Task RequireAsync(HttpClient admin, object settings) =>
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/admin/sign-in", settings)).StatusCode);

    [Fact]
    public async Task Setting_up_needs_the_password_and_a_right_code()
    {
        using var client = await SignedInAsync("bakker");
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PostAsJsonAsync("/api/auth/me/two-factor/secret", new { password = "iets-heel-anders" })).StatusCode);
        var secret = Totp.NewSecret();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/auth/me/two-factor",
            new { password = Password, secret, code = WrongFor(CodeOf(secret)) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/auth/me/two-factor",
            new { password = "iets-heel-anders", secret, code = CodeOf(secret) })).StatusCode);
        Assert.False((await client.GetFromJsonAsync<JsonElement>("/api/auth/me/two-factor")).GetProperty("enabled").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(Client(), "bakker")).StatusCode);
    }

    [Fact]
    public async Task Signing_in_needs_a_code_that_works_once()
    {
        using var client = await SignedInAsync("bakker");
        var (secret, _) = await TurnOnAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/libraries")).StatusCode); // this session goes on

        var asked = await LoginAsync(Client(), "bakker");
        Assert.Equal(HttpStatusCode.Unauthorized, asked.StatusCode);
        Assert.False(asked.Headers.Contains("Set-Cookie"));
        Assert.Equal(TwoFactor.CodeProblem, await TypeAsync(asked));
        // A wrong password says nothing about the second step.
        Assert.NotEqual(TwoFactor.CodeProblem, await TypeAsync(await LoginAsync(Client(), "bakker", CodeOf(secret), "iets-heel-anders")));

        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(Client(), "bakker", WrongFor(CodeOf(secret)))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(Client(), "bakker", CodeOf(secret).Insert(3, " "))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(Client(), "bakker", CodeOf(secret))).StatusCode);
        _clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(Client(), "bakker", CodeOf(secret))).StatusCode);
    }

    [Fact]
    public async Task An_older_password_hash_works_and_is_replaced_at_sign_in()
    {
        await SetHashAsync(new PasswordHasher<User>().HashPassword(new User { Username = "", NormalizedUsername = "" }, Password));
        Assert.Equal(100_000, await IterationsAsync());
        using var client = await SignedInAsync("bakker");
        Assert.Equal(PasswordHashing.Iterations, await IterationsAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/libraries")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(Client(), "bakker")).StatusCode);

        async Task SetHashAsync(string hash)
        {
            await using var scope = _app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<StroopwafelCastDbContext>().Users.Where(u => u.Id == _userId)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.PasswordHash, hash));
        }

        // The format of Identity's version 3: a marker, the algorithm, then the iterations.
        async Task<int> IterationsAsync()
        {
            await using var scope = _app.Services.CreateAsyncScope();
            var hash = await scope.ServiceProvider.GetRequiredService<StroopwafelCastDbContext>().Users.Where(u => u.Id == _userId)
                .Select(u => u.PasswordHash).SingleAsync();
            return System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(Convert.FromBase64String(hash).AsSpan(5));
        }
    }

    [Fact]
    public async Task The_phone_app_needs_the_code_too()
    {
        var (secret, _) = await TurnOnAsync(await SignedInAsync("bakker"));
        var asked = await Client().PostAsJsonAsync("/api/auth/token", new { username = "bakker", password = Password });
        Assert.Equal(HttpStatusCode.Unauthorized, asked.StatusCode);
        Assert.Equal(TwoFactor.CodeProblem, await TypeAsync(asked));
        var signedIn = await Client().PostAsJsonAsync("/api/auth/token", new { username = "bakker", password = Password, code = CodeOf(secret) });
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
    }

    [Fact]
    public async Task A_recovery_code_works_once_and_new_ones_replace_the_rest()
    {
        using var client = await SignedInAsync("bakker");
        var (_, recovery) = await TurnOnAsync(client);
        Assert.Equal(TwoFactor.RecoveryCodes, recovery.Distinct().Count());

        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(Client(), "bakker", recovery[0].ToLowerInvariant())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(Client(), "bakker", recovery[0])).StatusCode);
        Assert.Equal(9, (await client.GetFromJsonAsync<JsonElement>("/api/auth/me/two-factor")).GetProperty("recoveryCodesLeft").GetInt32());

        var fresh = await JsonAsync(await client.PostAsJsonAsync("/api/auth/me/two-factor/recovery-codes", new { password = Password }));
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(Client(), "bakker", recovery[1])).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(Client(), "bakker", fresh.GetProperty("codes")[0].GetString())).StatusCode);
    }

    [Fact]
    public async Task Wrong_codes_pause_the_account_also_at_home_and_an_administrator_lifts_it()
    {
        var (secret, recovery) = await TurnOnAsync(await SignedInAsync("bakker"));
        for (var i = 0; i < SignInGuard.FailureLimit; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(Client(), "bakker", WrongFor(CodeOf(secret)))).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginAsync(Client(), "bakker", CodeOf(secret))).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginAsync(Client(), "bakker", recovery[0])).StatusCode);

        using var admin = await SignedInAsync("beheerder");
        var status = await admin.GetFromJsonAsync<JsonElement>("/api/admin/sign-in");
        Assert.Equal("Code", status.GetProperty("failures")[0].GetProperty("via").GetString());
        var key = status.GetProperty("paused")[0].GetProperty("key").GetString();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("/api/admin/sign-in/unpause", new { key })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(Client(), "bakker", CodeOf(secret))).StatusCode);
    }

    [Fact]
    public async Task Nobody_must_have_it_by_default_and_it_can_be_turned_off()
    {
        using var client = await SignedInAsync("bakker");
        Assert.False((await client.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("twoFactorSetup").GetBoolean());
        await TurnOnAsync(client);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PostAsJsonAsync("/api/auth/me/two-factor/off", new { password = "iets-heel-anders" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await client.PostAsJsonAsync("/api/auth/me/two-factor/off", new { password = Password })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(Client(), "bakker")).StatusCode);
        await using var scope = _app.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<StroopwafelCastDbContext>().TwoFactorRecoveryCodes.AnyAsync());
    }

    [Theory]
    [InlineData("Administrators", true, false)]
    [InlineData("Everyone", true, true)]
    public async Task Whoever_must_have_it_sets_it_up_before_anything_else(string required, bool admins, bool users)
    {
        using var admin = await SignedInAsync("beheerder");
        using var user = await SignedInAsync("bakker"); // both sessions are from before the requirement
        await RequireAsync(admin, new { twoFactor = required });

        foreach (var (client, must) in new[] { (admin, admins), (user, users) })
        {
            Assert.Equal(must, (await client.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("twoFactorSetup").GetBoolean());
            var libraries = await client.GetAsync("/api/libraries");
            Assert.Equal(must ? HttpStatusCode.Forbidden : HttpStatusCode.OK, libraries.StatusCode);
            if (!must) continue;
            Assert.Equal(TwoFactor.SetupProblem, await TypeAsync(libraries));
            await TurnOnAsync(client);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/libraries")).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict,
                (await client.PostAsJsonAsync("/api/auth/me/two-factor/off", new { password = Password })).StatusCode);
        }
    }

    [Fact]
    public async Task The_phone_app_gets_no_token_while_it_must_be_set_up()
    {
        using var admin = await SignedInAsync("beheerder");
        await RequireAsync(admin, new { twoFactor = "Everyone" });
        var refused = await Client().PostAsJsonAsync("/api/auth/token", new { username = "bakker", password = Password });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(TwoFactor.SetupProblem, await TypeAsync(refused));
    }

    [Fact]
    public async Task Away_from_home_administrators_can_be_let_in_with_it_only()
    {
        using var admin = await SignedInAsync("beheerder");
        await RequireAsync(admin, new { adminsFromAnywhere = true, adminsNeedTwoFactor = true });
        // Refused exactly as with a wrong password.
        var refused = await LoginAsync(Client(outside: true), "beheerder");
        var wrong = await LoginAsync(Client(outside: true), "beheerder", password: "iets-heel-anders");
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal((await JsonAsync(wrong)).GetProperty("title").GetString(), (await JsonAsync(refused)).GetProperty("title").GetString());

        var (secret, _) = await TurnOnAsync(admin);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(Client(outside: true), "beheerder", CodeOf(secret))).StatusCode);
    }

    [Fact]
    public async Task An_administrator_turns_it_off_for_someone_else_but_not_for_themselves()
    {
        using var user = await SignedInAsync("bakker");
        await TurnOnAsync(user);
        using var admin = await SignedInAsync("beheerder");
        var adminId = (await admin.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Forbidden, (await user.DeleteAsync($"/api/users/{adminId}/two-factor")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.DeleteAsync($"/api/users/{adminId}/two-factor")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/users/{_userId}/two-factor")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(Client(), "bakker")).StatusCode);
    }

    [Fact]
    public async Task The_command_line_turns_it_off_while_the_server_runs()
    {
        await TurnOnAsync(await SignedInAsync("beheerder"));
        var database = Directory.GetFiles(_data, "*.db").Single();
        Assert.Equal(1, await TwoFactor.TurnOffFromCommandLineAsync(database, "niemand"));
        Assert.Equal(0, await TwoFactor.TurnOffFromCommandLineAsync(database, "Beheerder"));
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(Client(), "beheerder")).StatusCode);
    }
}
