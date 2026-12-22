using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Music;
using StroopwafelCast.Core.Music.Online;
using StroopwafelCast.Tests.Support;

namespace StroopwafelCast.Tests.Subsonic;

/// <summary>Plays sent to a person's ListenBrainz account, over the real API with a fake ListenBrainz.</summary>
public sealed class ListenBrainzTests : IAsyncLifetime
{
    private const string Password = "bakt-graag-wafels";
    private const string Token = "11111111-2222-3333-4444-555555555555";

    private readonly string _data = Path.Combine(Path.GetTempPath(), $"stroopwafelcast-listens-{Guid.NewGuid():N}");
    private readonly FakeHttp _http = new();
    private readonly ConcurrentQueue<JsonElement> _sent = new();
    private WebApplicationFactory<Program> _app = null!;
    private Guid _song;
    private HttpClient _client = null!;

    /// <summary>What the fake answers to plays: 200 unless a test says otherwise.</summary>
    private Func<JsonElement, HttpStatusCode> _answer = _ => HttpStatusCode.OK;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private ListenBrainzService Service => _app.Services.GetRequiredService<ListenBrainzService>();

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_data);
        _http.Respond = async (request, ct) =>
        {
            Assert.Equal("listens.test", request.RequestUri!.Host);
            var token = request.Headers.GetValues("Authorization").Single();
            if (request.RequestUri.AbsolutePath == "/1/validate-token")
                return FakeHttp.Json(token == $"Token {Token}" ? """{"code":200,"valid":true,"user_name":"wafelfan"}""" : """{"code":200,"valid":false}""");
            Assert.Equal("/1/submit-listens", request.RequestUri.AbsolutePath);
            var body = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
            var status = _answer(body);
            if (status == HttpStatusCode.OK) _sent.Enqueue(body);
            return FakeHttp.Status(status);
        };
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("StroopwafelCast:DataDir", _data);
            b.UseSetting("StroopwafelCast:Transcoding:DetectAtStartup", "false");
            b.UseSetting("StroopwafelCast:LiveTv:Tuners:Enabled", "false");
            b.UseSetting("StroopwafelCast:Radio:Tuners:Enabled", "false");
            b.UseSetting("StroopwafelCast:MusicInfo:Enabled", "false");
            b.UseSetting("StroopwafelCast:MusicInfo:ListenBrainzUrl", "https://listens.test/");
            b.ConfigureTestServices(s =>
            {
                s.RemoveAll<IHostedService>(); // each test sends by hand
                s.RemoveAll<IHttpClientFactory>();
                s.AddSingleton<IHttpClientFactory>(new FakeHttpClientFactory(_http));
                s.AddSingleton<IStartupFilter, AtHome>();
            });
        });
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StroopwafelCastDbContext>();
            var user = new User { Username = "bakker", NormalizedUsername = User.Normalize("bakker"), IsAdmin = true };
            user.PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>().HashPassword(user, Password);
            var library = new Library { Name = "Muziek", Type = LibraryType.Music };
            var artist = new MediaItem { LibraryId = library.Id, Kind = ItemKind.Artist, Title = "De Wafelbakkers", SortTitle = "wafelbakkers", SearchTitle = "wafelbakkers" };
            var album = new MediaItem { LibraryId = library.Id, Kind = ItemKind.Album, Title = "Stroop", SortTitle = "stroop", SearchTitle = "stroop", ParentId = artist.Id, AlbumType = AlbumType.Album };
            var song = new MediaItem
            {
                LibraryId = library.Id, Kind = ItemKind.Track, Title = "Warm uit het ijzer", SortTitle = "warm", SearchTitle = "warm", ParentId = album.Id, TrackNumber = 3,
                RuntimeTicks = TimeSpan.FromMinutes(3).Ticks,
            };
            db.AddRange(user, library, artist, album, song, new TrackArtist { TrackId = song.Id, ArtistId = artist.Id });
            await db.SaveChangesAsync();
            _song = song.Id;
        }
        _client = _app.CreateClient();
        _client.DefaultRequestHeaders.Add("X-StroopwafelCast-Request", "1");
        (await _client.PostAsJsonAsync("/api/auth/login", new { username = "bakker", password = Password })).EnsureSuccessStatusCode();
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_data, recursive: true);
    }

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

    private async Task AllowAsync(bool on = true) => (await _client.PutAsJsonAsync("/api/admin/music", new { listenBrainz = on }, Ct)).EnsureSuccessStatusCode();

    private Task<HttpResponseMessage> ConnectAsync(string token = Token) => _client.PutAsJsonAsync("/api/auth/me/listenbrainz", new { token }, Ct);

    private async Task PlayAsync() => (await _client.PostAsJsonAsync("/api/music/plays", new { trackId = _song }, Ct)).EnsureSuccessStatusCode();

    private Task<JsonElement> AccountAsync() => _client.GetFromJsonAsync<JsonElement>("/api/auth/me/listenbrainz", Ct);

    private async Task<int> WaitingAsync()
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<StroopwafelCastDbContext>().PendingListens.CountAsync(Ct);
    }

    [Fact]
    public async Task A_play_is_sent_with_the_time_the_song_started()
    {
        await AllowAsync();
        (await ConnectAsync()).EnsureSuccessStatusCode();
        await PlayAsync();
        Assert.True(await Service.SendPendingAsync(Ct));

        var body = Assert.Single(_sent);
        Assert.Equal("single", body.GetProperty("listen_type").GetString());
        var listen = Assert.Single(body.GetProperty("payload").EnumerateArray());
        var started = DateTimeOffset.FromUnixTimeSeconds(listen.GetProperty("listened_at").GetInt64());
        Assert.Equal(DateTimeOffset.UtcNow.AddSeconds(-90), started, TimeSpan.FromSeconds(20)); // half of three minutes
        var track = listen.GetProperty("track_metadata");
        Assert.Equal("De Wafelbakkers", track.GetProperty("artist_name").GetString());
        Assert.Equal("Warm uit het ijzer", track.GetProperty("track_name").GetString());
        Assert.Equal("Stroop", track.GetProperty("release_name").GetString());
        Assert.Equal(180_000, track.GetProperty("additional_info").GetProperty("duration_ms").GetInt64());
        Assert.Equal(0, await WaitingAsync());
    }

    [Fact]
    public async Task A_music_app_says_itself_when_the_song_started()
    {
        await AllowAsync();
        (await ConnectAsync()).EnsureSuccessStatusCode();
        var password = (await (await _client.PostAsync("/api/auth/me/app-password", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("password").GetString();
        var at = DateTimeOffset.UtcNow.AddHours(-5).ToUnixTimeSeconds();
        var app = $"u=bakker&p={password}&c=Wafelspeler&f=json&id={_song}";
        (await _client.GetAsync($"/rest/scrobble?{app}&submission=false", Ct)).EnsureSuccessStatusCode(); // only started
        Assert.Equal(0, await WaitingAsync());
        (await _client.GetAsync($"/rest/scrobble?{app}&time={at}000", Ct)).EnsureSuccessStatusCode();
        await Service.SendPendingAsync(Ct);
        Assert.Equal(at, Assert.Single(_sent).GetProperty("payload")[0].GetProperty("listened_at").GetInt64());
    }

    [Fact]
    public async Task Nothing_is_kept_or_sent_unless_an_administrator_allows_it_and_the_person_connects()
    {
        Assert.Equal(HttpStatusCode.Conflict, (await ConnectAsync()).StatusCode);
        await AllowAsync();
        await PlayAsync();
        Assert.Equal(0, await WaitingAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await ConnectAsync("66666666-2222-3333-4444-555555555555")).StatusCode);

        var connected = await ConnectAsync();
        Assert.DoesNotContain(Token, await connected.Content.ReadAsStringAsync(Ct));
        await AllowAsync(false);
        await PlayAsync();
        Assert.Equal(0, await WaitingAsync());

        await AllowAsync();
        await PlayAsync();
        Assert.Equal(1, await WaitingAsync());
        (await _client.DeleteAsync("/api/auth/me/listenbrainz", Ct)).EnsureSuccessStatusCode();
        Assert.Equal(0, await WaitingAsync());
        Assert.Equal(JsonValueKind.Null, (await AccountAsync()).GetProperty("username").ValueKind);
        await Service.SendPendingAsync(Ct);
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task Plays_wait_while_ListenBrainz_is_away_and_when_it_refuses_the_token()
    {
        await AllowAsync();
        (await ConnectAsync()).EnsureSuccessStatusCode();
        await PlayAsync();
        await PlayAsync();
        _answer = _ => HttpStatusCode.ServiceUnavailable;
        Assert.False(await Service.SendPendingAsync(Ct));
        Assert.Equal(2, await WaitingAsync());
        Assert.True((await AccountAsync()).GetProperty("connected").GetBoolean());

        _answer = _ => HttpStatusCode.Unauthorized;
        Assert.True(await Service.SendPendingAsync(Ct));
        var refused = await AccountAsync();
        Assert.False(refused.GetProperty("connected").GetBoolean());
        Assert.Equal("wafelfan", refused.GetProperty("username").GetString());
        Assert.Equal(2, await WaitingAsync());

        _answer = _ => HttpStatusCode.OK;
        (await ConnectAsync()).EnsureSuccessStatusCode();
        Assert.True(await Service.SendPendingAsync(Ct));
        Assert.Equal(2, Assert.Single(_sent).GetProperty("payload").GetArrayLength());
        Assert.Equal(0, await WaitingAsync());
    }

    [Fact]
    public async Task One_play_that_is_refused_does_not_hold_up_the_others()
    {
        await AllowAsync();
        (await ConnectAsync()).EnsureSuccessStatusCode();
        await PlayAsync();
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StroopwafelCastDbContext>();
            db.PendingListens.Add(new PendingListen { UserId = (await db.Users.SingleAsync(Ct)).Id, PlayedAt = DateTime.UtcNow.AddDays(-1), Artist = "Fout", Title = "Fout" });
            await db.SaveChangesAsync(Ct);
        }
        _answer = body => body.GetRawText().Contains("Fout", StringComparison.Ordinal) ? HttpStatusCode.BadRequest : HttpStatusCode.OK;
        Assert.True(await Service.SendPendingAsync(Ct));
        Assert.Equal("Warm uit het ijzer", Assert.Single(_sent).GetProperty("payload")[0].GetProperty("track_metadata").GetProperty("track_name").GetString());
        Assert.Equal(0, await WaitingAsync());
    }

    [Theory]
    [InlineData(180, 90)]
    [InlineData(1200, 240)]
    [InlineData(null, 0)]
    public void A_play_counts_after_half_the_song_or_four_minutes(int? length, int counted) =>
        Assert.Equal(TimeSpan.FromSeconds(counted), ListenBrainzService.Counted(length is { } s ? TimeSpan.FromSeconds(s) : null));
}
