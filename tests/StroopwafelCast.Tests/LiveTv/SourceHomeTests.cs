using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.LiveTv.Tvheadend;
using StroopwafelCast.Core.Network;
using StroopwafelCast.Tests.Support;

namespace StroopwafelCast.Tests.LiveTv;

/// <summary>
/// A playlist or guide at home may lead to other addresses at home, one on the internet may not. This computer
/// (127.0.0.1) stands in for home, with real connections; 198.51.100.7 is an address nobody has.
/// </summary>
public sealed class SourceHomeTests : IAsyncLifetime
{
    private const string Provider = "http://198.51.100.7/tv.m3u";

    private readonly string _dir = Directory.CreateTempSubdirectory("stroopwafelcast-home-").FullName;
    private readonly TinyServer _home = new();
    private readonly StroopwafelCastPaths _paths;
    private readonly Factory _db;
    private readonly FakeHttpClientFactory _http = new(new OutgoingGuard(Options.Create(new StroopwafelCastOptions())).Handler());

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public SourceHomeTests()
    {
        _paths = new StroopwafelCastPaths(_dir);
        _db = new Factory(new DbContextOptionsBuilder<StroopwafelCastDbContext>().UseSqlite($"Data Source={_paths.DatabaseFile}").Options);
    }

    private sealed class Factory(DbContextOptions<StroopwafelCastDbContext> options) : IDbContextFactory<StroopwafelCastDbContext>
    {
        public StroopwafelCastDbContext CreateDbContext() => new(options);
    }

    public async ValueTask InitializeAsync()
    {
        await using var db = _db.CreateDbContext();
        await db.Database.MigrateAsync(Ct);
    }

    public ValueTask DisposeAsync()
    {
        _home.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
        return ValueTask.CompletedTask;
    }

    private string Home(string path) => $"http://127.0.0.1:{_home.Port}/{path}";

    private ImageStore Images() => new(_db, _paths, null!, _http, TimeProvider.System, NullLogger<ImageStore>.Instance,
        new TvheadendImageLogins(_db, null!, TimeProvider.System));

    private LiveTvRefresher Refresher() => new(_db, _http, _paths, Images(), null!, TimeProvider.System, NullLogger<LiveTvRefresher>.Instance);

    private async Task AddAsync(params object[] rows)
    {
        await using var db = _db.CreateDbContext();
        db.AddRange(rows);
        await db.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task Sources_from_before_are_looked_at_once()
    {
        var file = new M3uSource { Name = "File", Location = Path.Combine(_dir, "tv.m3u") };
        var home = new M3uSource { Name = "Home", Location = Home("tv.m3u") };
        var provider = new M3uSource { Name = "Provider", Location = Provider };
        var guide = new EpgSource { Name = "Guide", Location = Home("guide.xml") };
        var owned = new EpgSource { Name = "Its own", Location = "xtream:1", M3uSourceId = provider.Id };
        // Known already: a provider that points its name at our network later stays on the internet.
        var moved = new M3uSource { Name = "Moved", Location = Home("moved.m3u"), AtHome = false };
        await AddAsync(file, home, provider, guide, owned, moved);

        Assert.True(await Refresher().LearnHomeAsync(Ct));

        await using var db = _db.CreateDbContext();
        Assert.Equal([("File", true), ("Home", true), ("Moved", false), ("Provider", false)],
            (await db.M3uSources.OrderBy(s => s.Name).ToListAsync(Ct)).Select(s => (s.Name, s.AtHome)));
        Assert.Equal([("Guide", true), ("Its own", null)], (await db.EpgSources.OrderBy(s => s.Name).ToListAsync(Ct)).Select(s => (s.Name, s.AtHome)));
    }

    [Fact]
    public async Task A_playlist_at_home_is_read_and_one_whose_name_moved_there_is_not()
    {
        var playlist = "#EXTM3U url-tvg=\"http://192.168.4.5/guide.xml,https://guide.test/guide.xml\"\n#EXTINF:-1,Wafel TV\nhttp://192.168.4.5/1.m3u8\n"u8.ToArray();
        _home.Respond = (_, stream) => stream.AnswerAsync(playlist);
        var home = new M3uSource { Name = "Home", Location = Home("tv.m3u") };
        var moved = new M3uSource { Name = "Moved", Location = Home("moved.m3u"), AtHome = false };
        await AddAsync(home, moved);

        await Refresher().RefreshPlaylistAsync(home.Id, Ct);
        await Refresher().RefreshPlaylistAsync(moved.Id, Ct);

        await using var db = _db.CreateDbContext();
        var sources = await db.M3uSources.OrderBy(s => s.Name).ToListAsync(Ct);
        Assert.Equal((true, null, 1), (sources[0].AtHome, sources[0].LastError, sources[0].ChannelCount));
        Assert.Contains("192.168.4.5", sources[0].GuideUrlsJson);
        Assert.Equal(0, sources[1].ChannelCount);
        Assert.Contains("127.0.0.1 leads to the home network", sources[1].LastError);
        Assert.Equal(["/tv.m3u"], _home.Paths);

        var channel = await db.TvChannels.SingleAsync(Ct);
        var resolved = Assert.IsType<ResolvedChannel.Playlist>(await ChannelResolver.ResolveAsync(db, null!, channel.Id, false, false, Ct));
        Assert.True(resolved.Channel.AtHome);
    }

    [Fact]
    public async Task A_provider_does_not_suggest_a_guide_at_home()
    {
        // The playlist's file is the provider's here: only the row says so.
        var file = Path.Combine(_dir, "tv.m3u");
        await File.WriteAllTextAsync(file, "#EXTM3U url-tvg=\"http://192.168.4.5/guide.xml,https://guide.test/guide.xml\"\n#EXTINF:-1,Wafel TV\nhttp://iptv.test/1.m3u8\n", Ct);
        var provider = new M3uSource { Name = "Provider", Location = file, AtHome = false };
        await AddAsync(provider);

        await Refresher().RefreshPlaylistAsync(provider.Id, Ct);

        await using var db = _db.CreateDbContext();
        Assert.Equal("[\"https://guide.test/guide.xml\"]", (await db.M3uSources.SingleAsync(Ct)).GuideUrlsJson);
    }

    [Fact]
    public async Task A_logo_or_picture_at_home_is_only_fetched_for_a_source_at_home()
    {
        var picture = await FakeHttp.Jpeg().Content.ReadAsByteArrayAsync(Ct);
        _home.Respond = (_, stream) => stream.AnswerAsync(picture);
        var home = new M3uSource { Name = "Home", Location = Home("tv.m3u"), AtHome = true };
        var provider = new M3uSource { Name = "Provider", Location = Provider, AtHome = false };
        var (homeGuide, guide) = (new EpgSource { Name = "Home", Location = Home("g.xml"), AtHome = true }, new EpgSource { Name = "Guide", Location = Provider, AtHome = false });
        TvChannel Channel(M3uSource source, string logo) =>
            new() { M3uSourceId = source.Id, Name = logo, SourceName = logo, StreamUrl = "http://iptv.test/" + logo, LogoUrl = Home(logo) };
        Programme Show(EpgSource source, string icon) =>
            new() { EpgSourceId = source.Id, XmltvId = "wafel.test", Title = "Wafels", StartUtc = DateTime.UtcNow, EndUtc = DateTime.UtcNow.AddHours(1), IconUrl = Home(icon) };
        await AddAsync(home, provider, homeGuide, guide, Channel(home, "ours.jpg"), Channel(provider, "theirs.jpg"), Show(homeGuide, "our-show.jpg"), Show(guide, "their-show.jpg"));
        var images = Images();

        Assert.IsType<ImageLookup.Found>(await images.GetProgrammeImageAsync(Home("ours.jpg"), 160, Ct));
        Assert.IsType<ImageLookup.Found>(await images.GetProgrammeImageAsync(Home("our-show.jpg"), 160, Ct));
        Assert.IsType<ImageLookup.Missing>(await images.GetProgrammeImageAsync(Home("theirs.jpg"), 160, Ct));
        Assert.IsType<ImageLookup.Missing>(await images.GetProgrammeImageAsync(Home("their-show.jpg"), 160, Ct));

        Assert.Equal(["/ours.jpg", "/our-show.jpg"], _home.Paths);
    }
}
