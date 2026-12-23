using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Api.Auth.Oidc;
using StroopwafelCast.Api.Endpoints;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Tests.Support;

namespace StroopwafelCast.Tests.Auth;

/// <summary>Signing in through a provider (docs/sign-in-provider.md), against <see cref="FakeProvider"/>.</summary>
public sealed class SignInProviderTests : IAsyncLifetime
{
    private const string Password = "a made-up passphrase";
    private readonly string _data = Path.Combine(Path.GetTempPath(), $"stroopwafelcast-provider-{Guid.NewGuid():N}");
    private readonly FakeProvider _provider = new();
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
                s.AddSingleton<IStartupFilter, Addresses>();
                s.AddHttpClient(OidcClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _provider);
            });
        });
        await AddAsync("bakker", admin: true);
        _admin = Browser();
        (await _admin.PostAsJsonAsync("/api/auth/login", new { username = "bakker", password = Password, rememberMe = true }, Ct)).EnsureSuccessStatusCode();
        (await SaveAsync()).EnsureSuccessStatusCode();
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_data, recursive: true);
    }

    /// <summary>The test server has no addresses: each request comes from home, or from <c>X-Test-Address</c>.</summary>
    private sealed class Addresses : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((http, run) =>
            {
                http.Connection.RemoteIpAddress = IPAddress.Parse(http.Request.Headers["X-Test-Address"].FirstOrDefault() ?? "192.168.7.1");
                return run(http);
            });
            next(app);
        };
    }

    private Task<HttpResponseMessage> SaveAsync(string issuer = "https://id.test/app") => _admin.PutAsJsonAsync("/api/admin/sign-in/provider",
        new { preset = "other", name = "Voordeur", issuer, clientId = FakeProvider.ClientId, clientSecret = FakeProvider.Secret }, Ct);

    /// <summary>A browser: it keeps cookies and doesn't follow redirects.</summary>
    private HttpClient Browser()
    {
        var client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add("X-StroopwafelCast-Request", "1");
        return client;
    }

    private async Task<Guid> AddAsync(string name, bool admin = false, bool password = true)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StroopwafelCastDbContext>();
        var user = new User { Username = name, NormalizedUsername = User.Normalize(name), IsAdmin = admin };
        if (password) user.PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>().HashPassword(user, Password);
        db.Users.Add(user);
        await db.SaveChangesAsync(Ct);
        return user.Id;
    }

    private async Task<User> UserAsync(string name)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<StroopwafelCastDbContext>().Users.AsNoTracking().SingleAsync(u => u.Username == name, Ct);
    }

    private static async Task<string> UrlAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("url").GetString()!;
    }

    /// <summary>Signs in at the provider with this browser: the page it ends on.</summary>
    private async Task<string> SignInAsync(HttpClient browser, string? redirect = null)
    {
        var url = await UrlAsync(await browser.PostAsJsonAsync("/api/auth/provider", new { redirect, rememberMe = true }, Ct));
        return await ReturnAsync(browser, _provider.SignIn(url));
    }

    private static async Task<string> ReturnAsync(HttpClient browser, string back)
    {
        var response = await browser.GetAsync(back, Ct);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.OriginalString;
    }

    private static async Task<string?> WhoAsync(HttpClient browser)
    {
        var response = await browser.GetAsync("/api/auth/me", Ct);
        return response.IsSuccessStatusCode ? (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("username").GetString() : null;
    }

    [Fact]
    public async Task Someone_with_the_same_username_is_matched_once_and_known_by_their_id_after_that()
    {
        await AddAsync("Noor", password: false);
        var browser = Browser();
        Assert.Equal("/libraries?sort=name", await SignInAsync(browser, "/libraries?sort=name"));
        Assert.Equal("Noor", await WhoAsync(browser));
        Assert.Equal((FakeProvider.Issuer, "person-1"), ((await UserAsync("Noor")).OidcIssuer, (await UserAsync("Noor")).OidcSubject));

        // Renamed at the provider: still the same account.
        _provider.Username = "noortje";
        Assert.Equal("/", await SignInAsync(Browser()));
        // Someone else who has that username now gets nothing.
        (_provider.Subject, _provider.Username) = ("person-2", "noor");
        var stranger = Browser();
        Assert.Equal("/login?provider=not-linked", await SignInAsync(stranger));
        Assert.Null(await WhoAsync(stranger));
    }

    [Fact]
    public async Task Unknown_people_and_administrators_are_not_matched()
    {
        Assert.Equal("/login?provider=not-linked", await SignInAsync(Browser()));
        _provider.Username = "bakker";
        Assert.Equal("/login?provider=not-linked&redirect=%2Flink%3Fcode%3DABC", await SignInAsync(Browser(), "/link?code=ABC"));
        _provider.Username = null;
        Assert.Equal("/login?provider=not-linked", await SignInAsync(Browser()));
    }

    [Fact]
    public async Task An_administrator_links_with_their_password()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PostAsJsonAsync("/api/auth/me/provider", new { password = "wrong" }, Ct)).StatusCode);
        var url = await UrlAsync(await _admin.PostAsJsonAsync("/api/auth/me/provider", new { password = Password, redirect = "/libraries" }, Ct));
        Assert.Equal("/libraries?provider=linked", await ReturnAsync(_admin, _provider.SignIn(url)));

        var browser = Browser();
        Assert.Equal("/", await SignInAsync(browser));
        Assert.Equal("bakker", await WhoAsync(browser));

        // The same person at the provider can't be two people here.
        await AddAsync("gast");
        var guest = Browser();
        (await guest.PostAsJsonAsync("/api/auth/login", new { username = "gast", password = Password, rememberMe = true }, Ct)).EnsureSuccessStatusCode();
        url = await UrlAsync(await guest.PostAsJsonAsync("/api/auth/me/provider", new { password = Password }, Ct));
        Assert.Equal("/?provider=taken", await ReturnAsync(guest, _provider.SignIn(url)));

        (await _admin.DeleteAsync("/api/auth/me/provider", Ct)).EnsureSuccessStatusCode();
        Assert.Equal("/login?provider=not-linked", await SignInAsync(Browser()));
    }

    private static async Task<string?> PendingAsync(HttpClient browser) =>
        (await browser.GetFromJsonAsync<JsonElement>("/api/auth/provider/pending", Ct)).GetProperty("name").GetString();

    private static Task<HttpResponseMessage> PasswordAsync(HttpClient browser, string password = Password, bool link = true) =>
        browser.PostAsJsonAsync("/api/auth/login", new { username = "bakker", password, rememberMe = true, linkProvider = link }, Ct);

    [Fact]
    public async Task Someone_refused_links_by_signing_in_with_their_password()
    {
        (_provider.Username, _provider.Subject) = ("voordeurbaas", "p-9");
        var browser = Browser();
        Assert.Null(await PendingAsync(browser));
        Assert.Equal("/login?provider=not-linked", await SignInAsync(browser));
        Assert.Equal("voordeurbaas", await PendingAsync(browser));

        Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordAsync(browser, "not the passphrase")).StatusCode);
        Assert.Null((await UserAsync("bakker")).OidcSubject);
        (await PasswordAsync(browser)).EnsureSuccessStatusCode();
        Assert.Equal("p-9", (await UserAsync("bakker")).OidcSubject);
        Assert.Null(await PendingAsync(browser)); // once

        var next = Browser();
        Assert.Equal("/", await SignInAsync(next));
        Assert.Equal("bakker", await WhoAsync(next));
    }

    [Fact]
    public async Task A_password_alone_links_nobody()
    {
        (_provider.Username, _provider.Subject) = ("voordeurbaas", "p-9");
        var browser = Browser();
        // Without asking for it: signed in, not linked, and forgotten.
        await SignInAsync(browser);
        (await PasswordAsync(browser, link: false)).EnsureSuccessStatusCode();
        Assert.Null((await UserAsync("bakker")).OidcSubject);
        Assert.Null(await PendingAsync(browser));

        // Cancelled: nothing to link, and not signed in either.
        browser = Browser();
        await SignInAsync(browser);
        (await browser.DeleteAsync("/api/auth/provider/pending", Ct)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await PasswordAsync(browser)).StatusCode);
        Assert.Null(await WhoAsync(browser));
        Assert.Null((await UserAsync("bakker")).OidcSubject);
    }

    [Fact]
    public async Task Linking_finishes_only_for_the_one_who_started_it()
    {
        var url = await UrlAsync(await _admin.PostAsJsonAsync("/api/auth/me/provider", new { password = Password }, Ct));
        var back = _provider.SignIn(url);
        Assert.Equal("/login?provider=expired", await ReturnAsync(Browser(), back));
        (await _admin.PostAsync("/api/auth/logout", null, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("/?provider=expired", await ReturnAsync(_admin, back));
        Assert.Null((await UserAsync("bakker")).OidcSubject);
    }

    [Fact]
    public async Task A_callback_works_once_and_only_in_the_browser_that_started()
    {
        await AddAsync("noor");
        var browser = Browser();
        var url = await UrlAsync(await browser.PostAsJsonAsync("/api/auth/provider", new { }, Ct));
        var back = _provider.SignIn(url);
        Assert.Equal("/login?provider=expired", await ReturnAsync(Browser(), back));
        Assert.Equal("/login?provider=expired", await ReturnAsync(browser, back.Replace("state=", "state=x")));
        // The wrong state used the attempt up.
        Assert.Equal("/login?provider=expired", await ReturnAsync(browser, back));
        Assert.Null(await WhoAsync(browser));
    }

    public static TheoryData<string> Forgeries => ["none", "issuer", "audience", "party", "expired", "nonce", "subject", "key"];

    [Theory, MemberData(nameof(Forgeries))]
    public async Task A_token_that_is_not_right_signs_nobody_in(string what)
    {
        await AddAsync("noor");
        if (what == "none") _provider.Algorithm = "none";
        _provider.Claims = c =>
        {
            if (what == "issuer") c["iss"] = "https://other.test/";
            if (what == "audience") c["aud"] = "another-app";
            if (what == "party") (c["aud"], c["azp"]) = (new[] { FakeProvider.ClientId, "another-app" }, "another-app");
            if (what == "expired") c["exp"] = DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds();
            if (what == "nonce") c["nonce"] = "of-another-sign-in";
            if (what == "subject") c["sub"] = "";
        };
        if (what == "key")
        {
            // Signed by a key the provider doesn't publish: the kid is known, the key isn't.
            Assert.Equal("/", await SignInAsync(Browser()));
            var kid = typeof(FakeProvider).GetField("_key", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            _provider.NewKey();
            kid.SetValue(_provider, 1);
        }
        var browser = Browser();
        Assert.Equal("/login?provider=failed", await SignInAsync(browser));
        Assert.Null(await WhoAsync(browser));
    }

    [Fact]
    public async Task Providers_differ_in_signing_and_in_where_the_name_is()
    {
        await AddAsync("noor");
        _provider.NameInUserInfoOnly = true;
        Assert.Equal("/", await SignInAsync(Browser()));
        _provider.Algorithm = "HS256"; // Authentik without a signing key
        Assert.Equal("/", await SignInAsync(Browser()));
        // New keys are read when a token names one that isn't known.
        (_provider.Algorithm, var before) = ("RS256", _provider.KeyRequests);
        _provider.NewKey();
        Assert.Equal("/", await SignInAsync(Browser()));
        Assert.Equal(before + 1, _provider.KeyRequests);
    }

    [Fact]
    public async Task The_settings_are_checked_and_never_give_the_secret()
    {
        var saved = await _admin.GetFromJsonAsync<JsonElement>("/api/admin/sign-in/provider", Ct);
        Assert.Equal(FakeProvider.Issuer, saved.GetProperty("provider").GetProperty("issuer").GetString()); // with its own slash
        Assert.True(saved.GetProperty("provider").GetProperty("hasSecret").GetBoolean());
        Assert.DoesNotContain("made-up secret", saved.ToString());
        Assert.Equal("Voordeur", (await Browser().GetFromJsonAsync<JsonElement>("/api/setup/status", Ct)).GetProperty("provider").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync("https://id.test/wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync("file:///etc/passwd")).StatusCode);
        _provider.Down = true;
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync()).StatusCode);

        // A change without the secret keeps it.
        _provider.Down = false;
        await AddAsync("noor");
        (await _admin.PutAsJsonAsync("/api/admin/sign-in/provider", new { preset = "other", name = "Deur", issuer = FakeProvider.Issuer, clientId = FakeProvider.ClientId }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("/", await SignInAsync(Browser()));

        (await _admin.DeleteAsync("/api/admin/sign-in/provider", Ct)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await Browser().PostAsJsonAsync("/api/auth/provider", new { }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Accounts_without_a_password()
    {
        (await _admin.PostAsJsonAsync("/api/users", new { username = "noor", isAdmin = false }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PostAsJsonAsync("/api/users", new { username = "chef", isAdmin = true }, Ct)).StatusCode);
        foreach (var password in new[] { "", Password })
            Assert.Equal(HttpStatusCode.Unauthorized, (await Browser().PostAsJsonAsync("/api/auth/login", new { username = "noor", password, rememberMe = true }, Ct)).StatusCode);

        // Not an administrator before they are linked: they could never sign in.
        var id = (await UserAsync("noor")).Id;
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PutAsJsonAsync($"/api/users/{id}", new { username = "noor", isAdmin = true }, Ct)).StatusCode);
        var browser = Browser();
        Assert.Equal("/", await SignInAsync(browser));
        Assert.Equal(HttpStatusCode.Conflict, (await browser.DeleteAsync("/api/auth/me/provider", Ct)).StatusCode);

        // An administrator takes the link away: signed out at once.
        (await _admin.DeleteAsync($"/api/users/{id}/provider", Ct)).EnsureSuccessStatusCode();
        Assert.Null(await WhoAsync(browser));
        Assert.Null((await UserAsync("noor")).OidcSubject);

        (await _admin.DeleteAsync("/api/admin/sign-in/provider", Ct)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PostAsJsonAsync("/api/users", new { username = "gast", isAdmin = false }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Our_second_step_is_not_required_of_a_session_the_provider_signed_in()
    {
        await AddAsync("noor");
        await _app.Services.GetRequiredService<SignInSettingsStore>().SaveAsync(new SignInSettings(TwoFactor: TwoFactorRequirement.Everyone), Ct);
        var browser = Browser();
        Assert.Equal("/", await SignInAsync(browser));
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/navigation", Ct)).StatusCode);
        Assert.False((await browser.GetFromJsonAsync<JsonElement>("/api/auth/me", Ct)).GetProperty("twoFactorSetup").GetBoolean());

        // A TV that this session approves goes along; a password sign-in of the same person doesn't.
        var tv = Browser();
        var code = await (await tv.PostAsync("/api/auth/codes", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        (await browser.PostAsync($"/api/auth/codes/{code.GetProperty("code").GetString()}/approve", null, Ct)).EnsureSuccessStatusCode();
        (await tv.PostAsJsonAsync("/api/auth/codes/poll", new { secret = code.GetProperty("secret").GetString() }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await tv.GetAsync("/api/navigation", Ct)).StatusCode);

        var typed = Browser();
        (await typed.PostAsJsonAsync("/api/auth/login", new { username = "noor", password = Password, rememberMe = true }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await typed.GetAsync("/api/navigation", Ct)).StatusCode);
    }

    [Fact]
    public async Task Away_from_home_it_needs_HTTPS_and_the_rule_for_administrators_stays()
    {
        await AddAsync("noor");
        var url = await UrlAsync(await _admin.PostAsJsonAsync("/api/auth/me/provider", new { password = Password }, Ct));
        (_provider.Subject, _provider.Username) = ("person-bakker", "bakker");
        Assert.Equal("/?provider=linked", await ReturnAsync(_admin, _provider.SignIn(url)));

        HttpClient Away(string scheme)
        {
            var browser = Browser();
            browser.BaseAddress = new Uri($"{scheme}://localhost");
            browser.DefaultRequestHeaders.Add("X-Test-Address", "203.0.113.9");
            return browser;
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await Away("http").PostAsJsonAsync("/api/auth/provider", new { }, Ct)).StatusCode);
        var away = Away("https");
        Assert.Equal("/login?provider=at-home", await SignInAsync(away));
        (_provider.Subject, _provider.Username) = ("person-1", "noor");
        Assert.Equal("/", await SignInAsync(away));
        (_provider.Subject, _provider.Username) = ("person-bakker", "bakker");
        await _app.Services.GetRequiredService<SignInSettingsStore>().SaveAsync(new SignInSettings(AdminsFromAnywhere: true), Ct);
        Assert.Equal("/", await SignInAsync(away));
    }

    /// <summary>The phone app starts, and its browser signs in at the provider: what the app is opened with, and its secret.</summary>
    private async Task<(Dictionary<string, string> Back, string Secret)> AppSignInAsync(HttpClient app, HttpClient browser)
    {
        var started = await app.PostAsync("/api/auth/provider/app", null, Ct);
        started.EnsureSuccessStatusCode();
        var answer = await started.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var back = await ReturnAsync(browser, _provider.SignIn(await ReturnAsync(browser, answer.GetProperty("url").GetString()!)));
        return (AppQuery(back), answer.GetProperty("secret").GetString()!);
    }

    private static Dictionary<string, string> AppQuery(string address)
    {
        Assert.StartsWith("stroopwafelcast://sign-in?", address);
        return QueryHelpers.ParseQuery(new Uri(address).Query).ToDictionary(q => q.Key, q => q.Value.ToString());
    }

    private static Task<HttpResponseMessage> ExchangeAsync(HttpClient app, string code, string secret) =>
        app.PostAsJsonAsync("/api/auth/provider/token", new { code, secret, deviceName = "Made-up phone" }, Ct);

    private static async Task<string?> WhoHasAsync(HttpClient app, HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        app.DefaultRequestHeaders.Authorization = new("Bearer", (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("token").GetString());
        return await WhoAsync(app);
    }

    [Fact]
    public async Task The_phone_app_gets_a_token_and_its_browser_stays_signed_out()
    {
        await AddAsync("noor", password: false);
        await _app.Services.GetRequiredService<SignInSettingsStore>().SaveAsync(new SignInSettings(TwoFactor: TwoFactorRequirement.Everyone), Ct);
        var (app, browser) = (Browser(), Browser());
        var (back, secret) = await AppSignInAsync(app, browser);
        Assert.Equal(["code"], back.Keys);
        Assert.Null(await WhoAsync(browser));

        // Another app that catches the address doesn't have the secret, and doesn't use the code up either.
        Assert.Equal(HttpStatusCode.Unauthorized, (await ExchangeAsync(Browser(), back["code"], AppSignIns.NewSecret())).StatusCode);
        Assert.Equal("noor", await WhoHasAsync(app, await ExchangeAsync(app, back["code"], secret)));
        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("/api/navigation", Ct)).StatusCode); // no second step of ours
        var device = Assert.Single((await app.GetFromJsonAsync<JsonElement>("/api/auth/devices", Ct)).EnumerateArray());
        Assert.Equal("Provider", device.GetProperty("method").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await ExchangeAsync(Browser(), back["code"], secret)).StatusCode); // once
    }

    [Fact]
    public async Task The_phone_app_links_with_a_password_when_nobody_is_linked()
    {
        (_provider.Username, _provider.Subject) = ("voordeurbaas", "p-9");
        var app = Browser();
        var (back, secret) = await AppSignInAsync(app, Browser());
        Assert.Equal(("not-linked", "voordeurbaas"), (back["provider"], back["name"]));
        Assert.Equal(HttpStatusCode.Unauthorized, (await ExchangeAsync(app, back["code"], secret)).StatusCode); // nobody yet

        Task<HttpResponseMessage> LinkAsync(string password, string linkSecret) => app.PostAsJsonAsync("/api/auth/token",
            new { username = "bakker", password, linkCode = back["code"], linkSecret }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, (await LinkAsync(Password, AppSignIns.NewSecret())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LinkAsync("not the passphrase", secret)).StatusCode);
        Assert.Null((await UserAsync("bakker")).OidcSubject);
        Assert.Equal("bakker", await WhoHasAsync(app, await LinkAsync(Password, secret)));
        Assert.Equal("p-9", (await UserAsync("bakker")).OidcSubject);
        Assert.Equal(HttpStatusCode.Conflict, (await LinkAsync(Password, secret)).StatusCode); // once

        app = Browser();
        (back, secret) = await AppSignInAsync(app, Browser());
        Assert.Equal("bakker", await WhoHasAsync(app, await ExchangeAsync(app, back["code"], secret)));
    }

    [Fact]
    public async Task The_phone_app_hears_what_went_wrong()
    {
        await AddAsync("noor");
        Assert.Equal("expired", AppQuery(await ReturnAsync(Browser(), "/api/auth/provider/app?ticket=made-up"))["provider"]);

        async Task<string> OpenAsync(HttpClient browser) => await ReturnAsync(browser,
            (await (await Browser().PostAsync("/api/auth/provider/app", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("url").GetString()!);
        var phone = Browser();
        var state = QueryHelpers.ParseQuery(new Uri(await OpenAsync(phone)).Query)["state"];
        Assert.Equal("denied", AppQuery(await ReturnAsync(phone, $"/api/auth/provider/callback?error=access_denied&state={state}"))["provider"]);

        // Away from home: HTTPS, and administrators at home only, also when only the app is away.
        HttpClient Away(string scheme)
        {
            var client = Browser();
            client.BaseAddress = new Uri($"{scheme}://localhost");
            client.DefaultRequestHeaders.Add("X-Test-Address", "203.0.113.9");
            return client;
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await Away("http").PostAsync("/api/auth/provider/app", null, Ct)).StatusCode);
        var (back, secret) = await AppSignInAsync(Browser(), Browser());
        Assert.Equal(HttpStatusCode.Forbidden, (await ExchangeAsync(Away("http"), back["code"], secret)).StatusCode);

        var url = await UrlAsync(await _admin.PostAsJsonAsync("/api/auth/me/provider", new { password = Password }, Ct));
        (_provider.Subject, _provider.Username) = ("person-bakker", "bakker");
        Assert.Equal("/?provider=linked", await ReturnAsync(_admin, _provider.SignIn(url)));
        Assert.Equal("at-home", (await AppSignInAsync(Away("https"), Away("https"))).Back["provider"]);
        (back, secret) = await AppSignInAsync(Browser(), Browser());
        Assert.Equal(HttpStatusCode.Forbidden, (await ExchangeAsync(Away("https"), back["code"], secret)).StatusCode);

        await _admin.DeleteAsync("/api/admin/sign-in/provider", Ct);
        Assert.Equal(HttpStatusCode.NotFound, (await Browser().PostAsync("/api/auth/provider/app", null, Ct)).StatusCode);
    }

    [Theory]
    [InlineData("/movies?x=1", "/movies?x=1")]
    [InlineData("//evil.test", "/")]
    [InlineData("/\\evil.test", "/")]
    [InlineData("https://evil.test", "/")]
    [InlineData("/api/auth/logout", "/")]
    [InlineData("/\t/evil.test", "/")]
    [InlineData(null, "/")]
    public void Only_pages_of_this_app_open_afterwards(string? asked, string opened) => Assert.Equal(opened, OidcEndpoints.LocalPage(asked));
}
