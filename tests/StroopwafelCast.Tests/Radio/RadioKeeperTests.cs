using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Radio.Dab;
using StroopwafelCast.Core.Radio.Sdr;
using StroopwafelCast.Tests.Radio.Dab;
using StroopwafelCast.Tests.Support;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Tests.Radio;

/// <summary>A tuner that is always on stays tuned while nobody listens, and never keeps anyone from the stick.</summary>
public sealed class RadioKeeperTests : IAsyncLifetime
{
    private const string Stick = "sim:one";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _dir = Directory.CreateTempSubdirectory("stroopwafelcast-keeper-").FullName;
    private readonly TestClock _clock = new(new DateTime(2030, 1, 1));
    private readonly RadioTunerSource _tuner = new() { Name = "Stick", DeviceKey = Stick, DeviceName = "Made-up stick", AlwaysOn = true };
    private readonly SimulatedRadioBackend _backend;
    private readonly StroopwafelCastPaths _paths;
    private readonly Factory _db;
    private readonly List<RadioPool> _pools = [];
    private RadioPool _pool;
    private RadioLogoCollector _collector = null!;
    private RadioKeeper _keeper = null!;

    private sealed class Factory(DbContextOptions<StroopwafelCastDbContext> options) : IDbContextFactory<StroopwafelCastDbContext>
    {
        public StroopwafelCastDbContext CreateDbContext() => new(options);
    }

    public RadioKeeperTests()
    {
        _backend = new SimulatedRadioBackend(new SimulatedRadioSetup
        {
            Folder = _dir,
            Devices = [new() { Key = Stick, Name = "Made-up stick" }],
            Fm = [new() { FrequencyMhz = 98.2, Pi = "4005", Name = "FIFTH", ToneHz = 800 }],
            Dab =
            [
                new() { Channel = "6B", Label = "One", Snr = 16, Services = [new() { Sid = "4001", Label = "First", ToneHz = 500 }, new() { Sid = "4002", Label = "Second", ToneHz = 600 }] },
                new() { Channel = "6C", Label = "Two", Snr = 18, Services = [new() { Sid = "4003", Label = "Third", ToneHz = 700 }] },
            ],
        }, NullLoggerFactory.Instance);
        _paths = new StroopwafelCastPaths(_dir);
        _db = new Factory(new DbContextOptionsBuilder<StroopwafelCastDbContext>().UseSqlite($"Data Source={_paths.DatabaseFile}").Options);
        _pool = Start();
    }

    /// <summary>The server starts (again): only the database is left of before.</summary>
    private RadioPool Start()
    {
        var loggers = NullLoggerFactory.Instance;
        var queue = new LiveTvQueue(NullLogger<LiveTvQueue>.Instance);
        _pools.Add(_pool = new RadioPool(_backend, _clock, loggers));
        var logos = new RadioLogos(_db, _paths, queue, NullLogger<RadioLogos>.Instance);
        var hub = new RadioHub(_pool, null!, new FfmpegLocator(null), _paths, Options.Create(new StroopwafelCastOptions()), _clock, logos, loggers);
        _collector = new RadioLogoCollector(_db, _pool, hub, logos, _clock, NullLogger<RadioLogoCollector>.Instance);
        _keeper = new RadioKeeper(_db, _pool, _collector, queue, _clock, NullLogger<RadioKeeper>.Instance);
        return _pool;
    }

    public async ValueTask InitializeAsync()
    {
        DabListener.NeedsSound();
        await using var db = _db.CreateDbContext();
        await db.Database.MigrateAsync(Ct);
        db.Add(_tuner);
        foreach (var (sid, channel, snr) in new[] { (0x4001, "6B", 16), (0x4002, "6B", 16), (0x4003, "6C", 18) })
        {
            var station = new RadioStation { RadioTunerSourceId = _tuner.Id, Name = $"Station {sid:X4}", StreamUrl = $"pi:{sid:X4}", ServiceId = sid };
            db.Add(station);
            db.Add(new RadioReception { StationId = station.Id, Band = RadioBand.Dab, FrequencyHz = DabChannels.Frequency(channel), Label = channel, SignalDb = snr });
        }
        await db.SaveChangesAsync(Ct);
    }

    public ValueTask DisposeAsync()
    {
        foreach (var pool in _pools) pool.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
        return ValueTask.CompletedTask;
    }

    private string? State => _pool.Describe(Stick);

    private static RadioStationInfo Third => new(Guid.NewGuid(), "Third", null, null, null, Stick, 0x4003, false,
        [new RadioReceptionInfo(RadioBand.Dab, DabChannels.Frequency("6C"), "6C", 0x8001, ReceptionQuality.Good, 18)]);

    private static RadioStationInfo Fifth => new(Guid.NewGuid(), "Fifth", null, null, null, Stick, 0x4005, false,
        [new RadioReceptionInfo(RadioBand.Fm, 98_200_000, "98.2", null, ReceptionQuality.Good, 40)]);

    /// <summary>Some time goes by, with the server's loops.</summary>
    private async Task PassAsync(TimeSpan time)
    {
        for (var left = time; left > TimeSpan.Zero; left -= TimeSpan.FromSeconds(1))
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            await _keeper.TickAsync(Ct);
            await _pool.SweepAsync();
        }
    }

    private async Task SetAsync(bool alwaysOn)
    {
        await using var db = _db.CreateDbContext();
        await db.RadioTunerSources.ExecuteUpdateAsync(t => t.SetProperty(x => x.AlwaysOn, alwaysOn), Ct);
        _keeper.Changed();
    }

    [Fact]
    public async Task It_waits_on_the_ensemble_with_the_most_stations_until_it_is_switched_off()
    {
        await _keeper.TickAsync(Ct);
        Assert.Equal("DAB+ 6B", State);
        await PassAsync(RadioPool.Linger * 3);
        Assert.Equal("DAB+ 6B", State);

        await SetAsync(false);
        await PassAsync(RadioPool.Linger * 2);
        Assert.Equal("free", State);
    }

    [Fact]
    public async Task A_tuner_that_is_not_always_on_stays_closed()
    {
        await SetAsync(false);
        await PassAsync(TimeSpan.FromSeconds(30));
        Assert.Null(State);
    }

    [Fact]
    public async Task It_stays_where_someone_listened_last_also_after_a_scan_and_a_restart()
    {
        await _keeper.TickAsync(Ct);
        await using (await _pool.OpenAsync(Third, new NowPlaying(), Ct)) // the stick was on 6B, for nobody
        {
            await PassAsync(TimeSpan.FromSeconds(20));
            Assert.Equal("DAB+ 6C", State);
        }
        await PassAsync(RadioPool.Linger * 2);
        Assert.Equal("DAB+ 6C", State);

        await using (await _pool.TakeForScanAsync(Stick, Ct))
        {
            await PassAsync(TimeSpan.FromSeconds(20));
            Assert.Equal("scanning for stations", State);
        }
        await PassAsync(TimeSpan.FromSeconds(1));
        Assert.Equal("DAB+ 6C", State);

        await using (var db = _db.CreateDbContext())
            await db.RadioTunerSources.ExecuteUpdateAsync(t => t.SetProperty(x => x.LastFrequencyHz, _pool.LastTuned(Stick)), Ct);
        _pool.Dispose();
        Start();
        await _keeper.TickAsync(Ct);
        Assert.Equal("DAB+ 6C", State);
    }

    [Fact]
    public async Task It_stays_on_FM_too()
    {
        await using (await _pool.OpenAsync(Fifth, new NowPlaying(), Ct))
        {
        }
        var state = State;
        Assert.StartsWith("FM around", state);
        await PassAsync(RadioPool.Linger * 2);
        Assert.Equal(state, State);
    }

    [Fact]
    public async Task It_comes_back_after_the_stick_was_out()
    {
        await _keeper.TickAsync(Ct);
        _backend.Unplug(Stick);
        await PassAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("free", State);

        _backend.Replug(Stick);
        await PassAsync(RadioKeeper.Retry);
        Assert.Equal("DAB+ 6B", State);
        // And it plays.
        await using var input = await _pool.OpenAsync(Third with { ServiceId = 0x4001, Receptions = [new(RadioBand.Dab, DabChannels.Frequency("6B"), "6B", 0x8001, ReceptionQuality.Good, 16)] },
            new NowPlaying(), Ct);
        Assert.False(input.Ended.IsCancellationRequested);
    }

    [Fact]
    public async Task The_logos_go_first()
    {
        await _collector.CollectAsync(_tuner.Id, Ct);
        await PassAsync(TimeSpan.FromSeconds(5));
        Assert.Null(State);
    }
}
