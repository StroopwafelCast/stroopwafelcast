using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Radio.Sdr;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace StroopwafelCast.Tests.Radio;

/// <summary>A scan lists what it found; only the stations an admin picks become the tuner's, and a scan never removes one.</summary>
public sealed class RadioPickTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _dir = Directory.CreateTempSubdirectory("stroopwafelcast-pick-").FullName;
    private readonly Factory _db;
    private readonly RadioInbox _inbox = new();
    private readonly RadioFinds _finds = new(TimeProvider.System);
    private readonly RadioPool _pool;
    private readonly RadioStore _store;
    private readonly RadioTunerSource _tuner = new() { Name = "Stick", DeviceKey = "sim:a", DeviceName = "Made-up stick" };

    public RadioPickTests()
    {
        var paths = new StroopwafelCastPaths(_dir);
        _db = new Factory(new DbContextOptionsBuilder<StroopwafelCastDbContext>().UseSqlite($"Data Source={paths.DatabaseFile}").Options);
        _pool = new RadioPool(new SimulatedRadioBackend(new SimulatedRadioSetup(), NullLoggerFactory.Instance), TimeProvider.System, NullLoggerFactory.Instance);
        _store = new RadioStore(_db, _inbox, _finds, _pool, TimeProvider.System, NullLogger<RadioStore>.Instance);
    }

    private sealed class Factory(DbContextOptions<StroopwafelCastDbContext> options) : IDbContextFactory<StroopwafelCastDbContext>
    {
        public StroopwafelCastDbContext CreateDbContext() => new(options);
    }

    public async ValueTask InitializeAsync()
    {
        await using var db = _db.CreateDbContext();
        await db.Database.MigrateAsync(Ct);
        db.Add(_tuner);
        await db.SaveChangesAsync(Ct);
    }

    public ValueTask DisposeAsync()
    {
        _pool.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
        return ValueTask.CompletedTask;
    }

    private static ScannedEnsemble Ensemble(string channel, double snr, params ScannedDabService[] services) => new(channel, 200_000_000, 0x8001, "Made up", snr, services);
    private static ScannedDabService Dab(int sid, string name, bool noSound = false) => new(sid, name, "News", 64, NoSound: noSound);

    private async Task ScanAsync(RadioScanResult result)
    {
        _finds.Start(_tuner.Id);
        _inbox.Put(_tuner.Id, result);
        await _store.ApplyScanAsync(_tuner.Id, Ct);
    }

    private async Task<List<string>> NamesAsync()
    {
        await using var db = _db.CreateDbContext();
        Assert.Equal(await db.RadioStations.CountAsync(Ct), (await db.RadioTunerSources.SingleAsync(Ct)).StationCount);
        return await db.RadioStations.OrderBy(s => s.Name).Select(s => s.Name).ToListAsync(Ct);
    }

    [Fact]
    public async Task Only_picked_stations_are_added_and_a_rescan_updates_them_alone()
    {
        await ScanAsync(new RadioScanResult([], [Ensemble("6B", 9, Dab(0x4001, "First"), Dab(0x4002, "Second"), Dab(0x4003, "Third"))], false, null));
        Assert.Empty(await NamesAsync());
        Assert.Equal(["First", "Second", "Third"], _finds.Look(_tuner.Id)!.Stations.Select(s => s.Name));

        Assert.True(await _store.AddAsync(_tuner.Id, ["pi:4001", "pi:4003", "pi:9999"], Ct));
        Assert.True(await _store.AddAsync(_tuner.Id, ["pi:4001"], Ct)); // twice: one station
        Assert.Equal(["First", "Third"], await NamesAsync());

        await ScanAsync(new RadioScanResult([], [Ensemble("6C", 5, Dab(0x4001, "First again"), Dab(0x4002, "Second"), Dab(0x4003, "Third"), Dab(0x4004, "Fourth"))], false, null));
        Assert.Equal(["First again", "Third"], await NamesAsync());
        await using var db = _db.CreateDbContext();
        var first = await db.RadioStations.SingleAsync(s => s.Name == "First again", Ct);
        Assert.Contains(await db.RadioReceptions.Where(r => r.StationId == first.Id).ToListAsync(Ct), r => r is { Label: "6C", Quality: ReceptionQuality.Weak });
        var matches = RadioStore.Match(await db.RadioStations.ToListAsync(Ct), _finds.Look(_tuner.Id)!.Stations);
        Assert.Equal([true, false, true, false], matches.Select(m => m is not null));
    }

    [Fact]
    public async Task A_station_the_scan_does_not_hear_stays_and_is_named()
    {
        await ScanAsync(new RadioScanResult([], [Ensemble("6B", 9, Dab(0x4001, "First"), Dab(0x4002, "Second"))], false, null));
        await _store.AddAsync(_tuner.Id, ["pi:4001", "pi:4002"], Ct);

        await ScanAsync(new RadioScanResult([], [Ensemble("6B", 6, Dab(0x4001, "First"))], false, null));

        Assert.Equal(["First", "Second"], await NamesAsync());
        await using var db = _db.CreateDbContext();
        Assert.Equal("Not heard at the last scan: Second.", (await db.RadioTunerSources.SingleAsync(Ct)).LastError);
        Assert.Equal(2, await db.RadioReceptions.CountAsync(Ct));
    }

    [Fact]
    public async Task A_deleted_station_is_gone_with_its_hearts_and_the_next_scan_lists_it_again()
    {
        var scan = new RadioScanResult([], [Ensemble("6B", 9, Dab(0x4001, "First"), Dab(0x4002, "Second"))], false, null);
        await ScanAsync(scan);
        await _store.AddAsync(_tuner.Id, ["pi:4001", "pi:4002"], Ct);
        Guid id;
        await using (var db = _db.CreateDbContext())
        {
            id = (await db.RadioStations.SingleAsync(s => s.Name == "First", Ct)).Id;
            var user = new User { Username = "tester", NormalizedUsername = "TESTER", PasswordHash = "" };
            db.Add(user);
            db.Add(new UserStationFavorite { UserId = user.Id, StationId = id });
            await db.SaveChangesAsync(Ct);
        }

        await _store.DeleteAsync(id, Ct);

        Assert.Equal(["Second"], await NamesAsync());
        await using (var db = _db.CreateDbContext())
        {
            Assert.Empty(await db.UserStationFavorites.ToListAsync(Ct));
            Assert.Single(await db.RadioReceptions.ToListAsync(Ct));
        }
        await ScanAsync(scan);
        Assert.Equal(["Second"], await NamesAsync());
        Assert.Contains(_finds.Look(_tuner.Id)!.Stations, s => s.Name == "First");
    }

    [Fact]
    public async Task The_list_says_how_many_stations_are_too_weak()
    {
        await ScanAsync(new RadioScanResult([], [Ensemble("6B", 9, Dab(0x4001, "First"), Dab(0x4002, "Second", noSound: true)),
            Ensemble("6C", 6, Dab(0x4003, "Third"), Dab(0x4001, "First"))], false, null));

        Assert.Equal(2, _finds.Look(_tuner.Id)!.TooWeak);
        Assert.Equal(["First"], _finds.Look(_tuner.Id)!.Stations.Where(s => s.Plays).Select(s => s.Name));
    }

    [Fact]
    public async Task Nothing_can_be_added_without_a_list()
    {
        Assert.False(await _store.AddAsync(_tuner.Id, ["pi:4001"], Ct));
        await ScanAsync(new RadioScanResult([], [Ensemble("6B", 9, Dab(0x4001, "First"))], false, null));
        _finds.Drop(_tuner.Id);
        _finds.Update(_tuner.Id, new RadioFound([], true, null)); // the scan was still running
        Assert.False(await _store.AddAsync(_tuner.Id, ["pi:4001"], Ct));
        Assert.Empty(await NamesAsync());
    }

    [Fact]
    public void A_station_on_both_bands_is_one_and_only_what_comes_in_well_plays()
    {
        var found = FoundStation.Of(new RadioScanResult(
            [new ScannedFmStation(88_900_000, 0x4001, "FIRST FM", false, 10, 20, true), new ScannedFmStation(101_300_000, null, null, false, null, 12, true),
             new ScannedFmStation(90_100_000, 0x4001, "FIRST FM", false, 10, 25, true)],
            [Ensemble("6B", 4, Dab(0x4001, "First", noSound: true), Dab(0x4002, "Second", noSound: true)), Ensemble("6C", 9, Dab(0x4003, "Third", noSound: true)),
             Ensemble("6D", 9, Dab(0x4003, "Third")), Ensemble("7A", 6, Dab(0x4004, "Fourth"))], false, null));

        Assert.Equal([("pi:4001", "First", "90.1 MHz"), ("pi:4002", "Second", ""), ("pi:4003", "Third", "6D"), ("pi:4004", "Fourth", ""), ("fm:101300000", "FM 101.3", "101.3 MHz")],
            found.Select(s => (s.Key, s.Name, string.Join(' ', s.Receptions.Where(r => r.Plays).Select(r => r.Label)))));
        Assert.Equal(["6B", "90.1 MHz"], found[0].Receptions.Select(r => r.Label));
    }

    [Fact]
    public void A_list_nobody_looks_at_is_forgotten_but_not_while_its_scan_runs()
    {
        var clock = new Clock();
        var finds = new RadioFinds(clock);
        finds.Start(_tuner.Id);
        clock.Now += RadioFinds.KeptFor * 2;
        Assert.NotNull(finds.Look(_tuner.Id, scanning: true));
        clock.Now += RadioFinds.KeptFor / 2;
        Assert.NotNull(finds.Look(_tuner.Id));
        clock.Now += RadioFinds.KeptFor * 2;
        Assert.Null(finds.Look(_tuner.Id));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
