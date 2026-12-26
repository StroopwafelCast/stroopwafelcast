using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Libraries;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace StroopwafelCast.Tests.Auth;

/// <summary>
/// What a person doesn't have isn't there for them, over the real API: a child with one library, no Live TV and no
/// Radio next to an administrator, each signed in with an app token.
/// </summary>
public sealed class LibraryAccessTests : IAsyncLifetime
{
    private readonly string _data = Path.Combine(Path.GetTempPath(), $"stroopwafelcast-access-{Guid.NewGuid():N}");
    private WebApplicationFactory<Program> _app = null!;
    private HttpClient _admin = null!;
    private HttpClient _child = null!;
    private Guid _childId, _kids, _grownUps, _allowed, _hidden, _hiddenFile, _hiddenPerson, _collection, _playlist, _channel, _station, _hiddenEntry;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_data);
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("StroopwafelCast:DataDir", _data);
            // None of the server's own work: no scans, sticks, discovery or downloads.
            b.ConfigureTestServices(s => s.RemoveAll<IHostedService>());
            b.UseSetting("StroopwafelCast:Transcoding:DetectAtStartup", "false");
            b.UseSetting("StroopwafelCast:LiveTv:Tuners:Enabled", "false");
            b.UseSetting("StroopwafelCast:Radio:Tuners:Enabled", "false");
        });
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StroopwafelCastDbContext>();

        static User Person(string name, bool admin) => new() { Username = name, NormalizedUsername = User.Normalize(name), IsAdmin = admin };
        var (admin, child) = (Person("beheerder", true), Person("kindje", false));
        child.AllLibraries = child.LiveTv = child.Radio = false;
        var kids = new Library { Name = "Kinderfilms" };
        var grownUps = new Library { Name = "Grotemensenfilms" };
        var folder = new LibraryFolder { LibraryId = grownUps.Id, Path = Path.Combine(_data, "media") };
        db.AddRange(admin, child, kids, grownUps, folder, new UserLibrary { UserId = child.Id, LibraryId = kids.Id });

        static MediaItem Item(Library library, string title, ItemKind kind = ItemKind.Movie) =>
            new() { Kind = kind, LibraryId = library.Id, Title = title, SortTitle = title, SearchTitle = title };
        var allowed = Item(kids, "Wafeltje Zingt");
        var hidden = Item(grownUps, "Wafeltje Gromt");
        var song = Item(kids, "Stroopliedje", ItemKind.Track);
        var hiddenSong = Item(grownUps, "Bitter Liedje", ItemKind.Track);
        var file = new MediaFile { ItemId = hidden.Id, LibraryFolderId = folder.Id, RelativePath = "gromt.mkv", Size = 1000 };
        var person = new Person { TmdbId = 910001, Name = "Wafeltje Verzinsel", SearchName = "wafeltje verzinsel" };
        var collection = new Collection { TmdbId = 910002, Name = "Wafeltje Verzameling", SearchName = "wafeltje verzameling" };
        var playlist = new Playlist { Name = "Gemengd", OwnerId = child.Id };
        var hiddenEntry = new PlaylistEntry { PlaylistId = playlist.Id, TrackId = hiddenSong.Id, Position = 0 };
        var source = new M3uSource { Name = "Testbron", Location = "http://bron.test/lijst.m3u" };
        var channel = new TvChannel { M3uSourceId = source.Id, Name = "Kanaal Nep", SourceName = "Kanaal Nep", StreamUrl = "http://bron.test/1" };
        var station = new RadioStation { M3uSourceId = source.Id, Name = "Radio Nep", SourceName = "Radio Nep", StreamUrl = "http://bron.test/2" };
        db.AddRange(allowed, hidden, song, hiddenSong, file, person, collection, playlist, source, channel, station, hiddenEntry,
            new PlaylistEntry { PlaylistId = playlist.Id, TrackId = song.Id, Position = 1 },
            new Credit { ItemId = hidden.Id, PersonId = person.Id, Kind = CreditKind.Actor },
            new CollectionItem { CollectionId = collection.Id, ItemId = allowed.Id },
            new CollectionItem { CollectionId = collection.Id, ItemId = hidden.Id });
        await db.SaveChangesAsync();

        (_childId, _kids, _grownUps, _allowed, _hidden, _hiddenFile) = (child.Id, kids.Id, grownUps.Id, allowed.Id, hidden.Id, file.Id);
        (_hiddenPerson, _collection, _playlist, _channel, _station, _hiddenEntry) = (person.Id, collection.Id, playlist.Id, channel.Id, station.Id, hiddenEntry.Id);
        var tokens = _app.Services.GetRequiredService<AppTokens>();
        _admin = await ClientAsync(admin);
        _child = await ClientAsync(child);

        async Task<HttpClient> ClientAsync(User user)
        {
            var client = _app.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await tokens.IssueAsync(user, "Test", default));
            client.DefaultRequestHeaders.Add("X-StroopwafelCast-Request", "1");
            return client;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_data, recursive: true);
    }

    private static async Task<JsonElement> JsonAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.True(response.IsSuccessStatusCode, $"{url}: {(int)response.StatusCode}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Theory]
    [InlineData("/api/libraries")]
    [InlineData("/api/home")]
    [InlineData("/api/search?q=wafeltje")]
    public async Task Lists_leave_out_a_library_they_do_not_have(string url)
    {
        var everything = (await JsonAsync(_admin, url)).ToString();
        var childs = (await JsonAsync(_child, url)).ToString();
        Assert.Contains(_grownUps.ToString(), (await JsonAsync(_admin, "/api/libraries")).ToString());
        Assert.True(everything.Contains("Gromt") || everything.Contains("Grotemensenfilms"));
        Assert.DoesNotContain("Gromt", childs);
        Assert.DoesNotContain("Grotemensenfilms", childs);
        Assert.DoesNotContain("Verzinsel", childs);
        Assert.True(childs.Contains("Zingt") || childs.Contains("Kinderfilms"));
    }

    [Fact]
    public async Task A_direct_link_to_what_they_do_not_have_finds_nothing()
    {
        string[] urls =
        [
            $"/api/libraries/{_grownUps}", $"/api/items/{_hidden}", $"/api/items/{_hidden}/playback", $"/api/files/{_hiddenFile}/stream",
            $"/api/files/{_hiddenFile}/remux", $"/api/files/{_hiddenFile}/keyframe?t=1", $"/api/files/{_hiddenFile}/trickplay",
            $"/api/files/{_hiddenFile}/segments", $"/api/discs/{_hiddenFile}", $"/api/people/{_hiddenPerson}", $"/api/livetv/channels/{_channel}/play",
            $"/api/livetv/channels/{_channel}/signal", $"/api/radio/stations/{_station}/play", $"/api/radio/stations/{_station}/now",
        ];
        foreach (var url in urls)
            Assert.True((await _child.GetAsync(url)).StatusCode == HttpStatusCode.NotFound, url);
        Assert.Equal(HttpStatusCode.NotFound, (await _child.PostAsJsonAsync($"/api/files/{_hiddenFile}/downloads", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _child.GetAsync($"/api/items/{_allowed}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _admin.GetAsync($"/api/items/{_hidden}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _admin.GetAsync($"/api/people/{_hiddenPerson}")).StatusCode);
    }

    [Fact]
    public async Task A_converted_download_is_only_for_who_has_the_film()
    {
        // The administrator's conversion, ready in the cache. The child kept its id from when it still had the library.
        var id = $"{_hiddenFile:N}-3e8-8dd0000000000-copy";
        var folder = Path.Combine(_data, "cache", "downloads");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, $"{id}.0123456789ab.mp4"), new byte[64]);
        var url = $"/api/downloads/{id}";

        Assert.Equal(HttpStatusCode.NotFound, (await _child.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _child.GetAsync($"{url}/file")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _child.DeleteAsync(url)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await _admin.GetAsync(url)).StatusCode);
        Assert.Equal(64, (await _admin.GetByteArrayAsync($"{url}/file")).Length);
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Without_live_tv_and_radio_there_are_no_channels_and_stations()
    {
        var childs = await JsonAsync(_child, "/api/navigation");
        Assert.False(childs.GetProperty("liveTv").GetBoolean());
        Assert.False(childs.GetProperty("radio").GetBoolean());
        Assert.Equal(0, (await JsonAsync(_child, "/api/livetv/channels")).GetArrayLength());
        Assert.Equal(0, (await JsonAsync(_child, "/api/radio/stations")).GetArrayLength());
        var admins = await JsonAsync(_admin, "/api/navigation");
        Assert.True(admins.GetProperty("liveTv").GetBoolean());
        Assert.True(admins.GetProperty("radio").GetBoolean());
    }

    [Fact]
    public async Task A_collection_counts_only_the_films_they_have()
    {
        Assert.Equal(HttpStatusCode.OK, (await _admin.GetAsync($"/api/collections/{_collection}")).StatusCode);
        // One film is left of the two: a TMDB collection of one doesn't show.
        Assert.Equal(HttpStatusCode.NotFound, (await _child.GetAsync($"/api/collections/{_collection}")).StatusCode);
    }

    [Fact]
    public async Task Reordering_a_playlist_keeps_the_songs_they_do_not_see()
    {
        var detail = await JsonAsync(_child, $"/api/playlists/{_playlist}");
        Assert.DoesNotContain("Bitter", detail.ToString());
        Assert.Contains("Stroopliedje", detail.ToString());

        var response = await _child.PutAsJsonAsync($"/api/playlists/{_playlist}/entries", new { entryIds = Array.Empty<Guid>() });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var scope = _app.Services.CreateAsyncScope();
        var left = await scope.ServiceProvider.GetRequiredService<StroopwafelCastDbContext>().PlaylistEntries.Select(e => e.Id).ToListAsync();
        Assert.Equal([_hiddenEntry], left);
    }

    [Fact]
    public async Task A_change_applies_at_the_next_request()
    {
        var url = $"/api/items/{_hidden}";
        Assert.Equal(HttpStatusCode.NotFound, (await _child.GetAsync(url)).StatusCode);

        async Task SaveAsync(object? access)
        {
            var response = await _admin.PutAsJsonAsync($"/api/users/{_childId}", new { username = "kindje", isAdmin = false, access });
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        }

        await SaveAsync(new { allLibraries = false, libraryIds = new[] { _kids, _grownUps, Guid.NewGuid() }, liveTv = true, radio = false });
        Assert.Equal(HttpStatusCode.OK, (await _child.GetAsync(url)).StatusCode);
        Assert.Equal(1, (await JsonAsync(_child, "/api/livetv/channels")).GetArrayLength());

        await SaveAsync(null); // an older client that doesn't know about access keeps it
        Assert.Equal(HttpStatusCode.OK, (await _child.GetAsync(url)).StatusCode);

        await SaveAsync(new { allLibraries = false, libraryIds = Array.Empty<Guid>(), liveTv = false, radio = false });
        Assert.Equal(HttpStatusCode.NotFound, (await _child.GetAsync(url)).StatusCode);
        Assert.Equal(0, (await JsonAsync(_child, "/api/libraries")).GetArrayLength());
    }

    [Fact]
    public void Nobody_signed_in_sees_nothing()
    {
        var sessions = _app.Services.GetRequiredService<UserSessions>();
        Assert.Equal(LibraryAccess.Nothing, sessions.AccessOf(new ClaimsPrincipal(new ClaimsIdentity())));
    }
}
