using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Radio.Dab;
using StroopwafelCast.Core.Radio.Sdr;
using StroopwafelCast.Core.Scanning;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using Xunit;

namespace StroopwafelCast.Tests.LiveTv;

/// <summary>What admins change on TV channels and radio stations stays over refreshes and scans.</summary>
public sealed class ChannelEditsTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly string _dir = Directory.CreateTempSubdirectory("stroopwafelcast-edits-").FullName;
    private readonly StroopwafelCastPaths _paths;
    private readonly Factory _db;

    public ChannelEditsTests()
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
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
        return ValueTask.CompletedTask;
    }

    private static byte[] Picture(SKColor color, int width = 40, int height = 20)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var data = SKImage.FromBitmap(bitmap).Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private Artwork Chosen(SKColor color)
    {
        var saved = new ChannelLogos(_paths).Save(Picture(color))!;
        return new Artwork { Kind = ArtKind.Logo, Source = ArtworkSource.Stored, Hash = saved.Hash, RelativePath = saved.RelativePath };
    }

    private async Task<M3uSource> PlaylistAsync(SourcePurpose purpose, string text)
    {
        var file = Path.Combine(_dir, "list.m3u");
        await File.WriteAllTextAsync(file, text, Ct);
        var source = new M3uSource { Name = "Made up", Location = file, Purpose = purpose };
        await using var db = _db.CreateDbContext();
        db.Add(source);
        await db.SaveChangesAsync(Ct);
        return source;
    }

    private async Task RefreshAsync(M3uSource source)
    {
        var images = new ImageStore(_db, _paths, null!, null!, TimeProvider.System, NullLogger<ImageStore>.Instance);
        var refresher = new LiveTvRefresher(_db, null!, _paths, images, null!, TimeProvider.System, NullLogger<LiveTvRefresher>.Instance);
        await refresher.RunAsync(new LiveTvJob(LiveTvJobKind.RefreshPlaylist, source.Id), Ct);
        await using var db = _db.CreateDbContext();
        Assert.Null((await db.M3uSources.SingleAsync(s => s.Id == source.Id, Ct)).LastError);
    }

    private const string Tv = """
        #EXTM3U
        #EXTINF:-1 tvg-logo="http://iptv.test/one.png" group-title="Sports",Made Up One
        http://iptv.test/{0}/1.m3u8
        #EXTINF:-1 tvg-logo="http://iptv.test/two.png" group-title="Sports",Made Up Two
        http://iptv.test/{0}/2.m3u8
        """;

    [Fact]
    public async Task A_channel_keeps_its_edits_and_stays_deleted_when_the_playlist_gives_it_another_link()
    {
        var source = await PlaylistAsync(SourcePurpose.Tv, Tv.Replace("{0}", "a"));
        await RefreshAsync(source);
        Guid one, two;
        await using (var db = _db.CreateDbContext())
        {
            var channel = await db.TvChannels.SingleAsync(c => c.Name == "Made Up One", Ct);
            one = channel.Id;
            (channel.Name, channel.NameLocked, channel.Group, channel.GroupLocked) = ("Mine", true, "Favourites", true);
            var logo = Chosen(SKColors.Red);
            logo.ChannelId = one;
            db.Add(logo);
            (channel.LogoImageId, channel.LogoImageHash) = (logo.Id, logo.Hash);
            var other = await db.TvChannels.SingleAsync(c => c.Name == "Made Up Two", Ct);
            two = other.Id;
            other.Hidden = true;
            await db.SaveChangesAsync(Ct);
        }

        // Every link changes and there is no tvg-id: only the source's own name still says which channel is which.
        await File.WriteAllTextAsync(source.Location, Tv.Replace("{0}", "b").Replace("one.png", "one-new.png"), Ct);
        await RefreshAsync(source);

        await using (var db = _db.CreateDbContext())
        {
            Assert.Equal(2, await db.TvChannels.CountAsync(Ct));
            var channel = await db.TvChannels.SingleAsync(c => c.Id == one, Ct);
            Assert.Equal(("Mine", "Made Up One"), (channel.Name, channel.SourceName));
            Assert.Equal(("Favourites", "Sports"), (channel.Group, channel.SourceGroup));
            Assert.EndsWith("/b/1.m3u8", channel.StreamUrl);
            var rows = await db.Artwork.Where(a => a.ChannelId == one).ToListAsync(Ct);
            var chosen = Assert.Single(rows, ChannelLogos.IsChosen);
            Assert.Equal(chosen.Id, channel.LogoImageId);
            Assert.True(File.Exists(Path.Combine(_paths.ImagesDir, chosen.RelativePath!)));
            Assert.Equal("http://iptv.test/one-new.png", Assert.Single(rows, a => !ChannelLogos.IsChosen(a)).RemoteUrl);
            Assert.True((await db.TvChannels.SingleAsync(c => c.Id == two, Ct)).Hidden);
        }
    }

    [Fact]
    public async Task A_playlist_station_keeps_its_edits_and_stays_deleted()
    {
        var source = await PlaylistAsync(SourcePurpose.Radio, Tv.Replace("{0}", "a"));
        await RefreshAsync(source);
        await using (var db = _db.CreateDbContext())
        {
            var station = await db.RadioStations.SingleAsync(s => s.Name == "Made Up One", Ct);
            (station.Name, station.NameLocked, station.Group, station.GroupLocked, station.Hidden) = ("Mine", true, "Favourites", true, true);
            var logo = Chosen(SKColors.Red);
            logo.RadioStationId = station.Id;
            db.Add(logo);
            (station.LogoImageId, station.LogoImageHash) = (logo.Id, logo.Hash);
            await db.SaveChangesAsync(Ct);
        }

        await File.WriteAllTextAsync(source.Location, Tv.Replace("{0}", "b"), Ct);
        await RefreshAsync(source);

        await using (var db = _db.CreateDbContext())
        {
            Assert.Equal(2, await db.RadioStations.CountAsync(Ct));
            var station = await db.RadioStations.SingleAsync(s => s.Name == "Mine", Ct);
            Assert.True(station.Hidden);
            Assert.Equal(("Made Up One", "Favourites", "Sports"), (station.SourceName, station.Group, station.SourceGroup));
            var rows = await db.Artwork.Where(a => a.RadioStationId == station.Id).ToListAsync(Ct);
            Assert.Equal(2, rows.Count);
            Assert.Equal(Assert.Single(rows, ChannelLogos.IsChosen).Id, station.LogoImageId);
        }
    }

    [Fact]
    public async Task A_scanned_station_keeps_its_edits_and_its_slideshow_logo_waits_behind_the_chosen_one()
    {
        var tuner = new RadioTunerSource { Name = "Stick", DeviceKey = "sim:a", DeviceName = "Made-up stick" };
        await using (var db = _db.CreateDbContext())
        {
            db.Add(tuner);
            await db.SaveChangesAsync(Ct);
        }
        var loggers = NullLoggerFactory.Instance;
        var simulated = new SimulatedRadioBackend(new SimulatedRadioSetup { Devices = [], Fm = [] }, loggers);
        using var pool = new RadioPool(simulated, TimeProvider.System, loggers);
        var inbox = new RadioInbox();
        var finds = new RadioFinds(TimeProvider.System);
        var logos = new RadioLogos(_db, _paths, new LiveTvQueue(NullLogger<LiveTvQueue>.Instance), NullLogger<RadioLogos>.Instance);
        var store = new RadioStore(_db, inbox, finds, logos, pool, TimeProvider.System, NullLogger<RadioStore>.Instance);
        async Task ScanAsync(string name)
        {
            finds.Start(tuner.Id);
            inbox.Put(tuner.Id, new RadioScanResult([new ScannedFmStation(101_300_000, 0x2345, name, false, 10, 30, true)], [], false, null));
            await store.ApplyScanAsync(tuner.Id, Ct);
        }

        await ScanAsync("INVENTED");
        Assert.True(await store.AddAsync(tuner.Id, ["pi:2345"], Ct));
        Guid id, chosen;
        await using (var db = _db.CreateDbContext())
        {
            var station = await db.RadioStations.SingleAsync(Ct);
            id = station.Id;
            (station.Name, station.NameLocked, station.Group, station.GroupLocked) = ("Mine", true, "News", true);
            var logo = Chosen(SKColors.Red);
            logo.RadioStationId = id;
            db.Add(logo);
            chosen = logo.Id;
            (station.LogoImageId, station.LogoImageHash) = (logo.Id, logo.Hash);
            await db.SaveChangesAsync(Ct);
        }

        await ScanAsync("INVENTED 2");
        logos.Saw(id, RadioSlide.Of(Picture(SKColors.Blue), "image/png", DateTime.UtcNow), queue: false);
        await logos.ApplyAsync(Ct);

        await using (var db = _db.CreateDbContext())
        {
            var station = await db.RadioStations.SingleAsync(Ct);
            Assert.Equal(("Mine", "INVENTED 2"), (station.Name, station.SourceName));
            Assert.Equal(("News", "Pop Music"), (station.Group, station.SourceGroup));
            Assert.Equal(chosen, station.LogoImageId);
            var rows = await db.Artwork.Where(a => a.RadioStationId == id).ToListAsync(Ct);
            Assert.StartsWith("radio/", Assert.Single(rows, a => !ChannelLogos.IsChosen(a)).RelativePath);
        }
    }

    [Fact]
    public void An_admins_number_goes_first_and_the_others_count_around_it()
    {
        var source = Guid.NewGuid();
        List<TvChannel> channels = [.. Enumerable.Range(0, 4).Select(i =>
            new TvChannel { M3uSourceId = source, Name = $"Channel {i}", StreamUrl = $"http://iptv.test/{i}", Position = i })];
        channels[3].ChosenNumber = "2";
        channels[0].SourceNumber = null;

        ChannelNumbering.Apply(channels, new Dictionary<Guid, DateTime>(), new Dictionary<Guid, double?>());
        Assert.Equal(["1", "3", "4", "2"], channels.Select(c => c.Number));

        channels[1].SourceNumber = "2"; // the source's claim loses
        channels[3].ChosenNumber = "2";
        ChannelNumbering.Apply(channels, new Dictionary<Guid, DateTime>(), new Dictionary<Guid, double?>());
        Assert.Equal("2", channels[3].Number);
        Assert.Equal(4, channels.Select(c => c.Number).Distinct().Count());
    }

    [Fact]
    public void A_chosen_logo_keeps_its_transparency_and_anything_else_is_refused()
    {
        var logos = new ChannelLogos(_paths);
        Assert.Null(logos.Save("not a picture"u8.ToArray()));
        var saved = logos.Save(Picture(SKColors.Transparent, 1600, 400))!;
        Assert.Equal((800, 200), (saved.Width, saved.Height));
        using var bitmap = SKBitmap.Decode(Path.Combine(_paths.ImagesDir, saved.RelativePath));
        Assert.Equal(0, bitmap.GetPixel(10, 10).Alpha);
    }
}
