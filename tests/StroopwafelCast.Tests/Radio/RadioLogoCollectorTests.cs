using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Radio.Dab;
using StroopwafelCast.Core.Radio.Sdr;
using StroopwafelCast.Tests.Radio.Dab;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SkiaSharp;

namespace StroopwafelCast.Tests.Radio;

/// <summary>Stations get their logos after they were added, while the stick isn't needed for something else.</summary>
public sealed class RadioLogoCollectorTests : IAsyncLifetime
{
    private const string Stick = "sim:one";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _dir = Directory.CreateTempSubdirectory("stroopwafelcast-logos-").FullName;
    private readonly RadioTunerSource _tuner = new() { Name = "Stick", DeviceKey = Stick, DeviceName = "Made-up stick" };
    private readonly RadioStation _first, _second, _third;
    private readonly Factory _db;
    private readonly RadioPool _pool;
    private readonly RadioLogos _logos;
    private readonly RadioLogoCollector _collector;

    private sealed class Factory(DbContextOptions<StroopwafelCastDbContext> options) : IDbContextFactory<StroopwafelCastDbContext>
    {
        public StroopwafelCastDbContext CreateDbContext() => new(options);
    }

    public RadioLogoCollectorTests()
    {
        foreach (var (name, color) in new[] { ("red", SKColors.Red), ("blue", SKColors.Blue) })
        {
            using var bitmap = new SKBitmap(32, 32);
            bitmap.Erase(color);
            using var image = SKImage.FromBitmap(bitmap);
            File.WriteAllBytes(Path.Combine(_dir, name + ".png"), image.Encode(SKEncodedImageFormat.Png, 100).ToArray());
        }
        var setup = new SimulatedRadioSetup
        {
            Folder = _dir,
            Devices = [new() { Key = Stick, Name = "Made-up stick" }],
            Dab =
            [
                new() { Channel = "6B", Label = "One", Snr = 16, Services = [new() { Sid = "4001", Label = "First", ToneHz = 500, Slide = "red.png" }, new() { Sid = "4002", Label = "Second", ToneHz = 600 }] },
                new() { Channel = "6C", Label = "Two", Snr = 14, Services = [new() { Sid = "4003", Label = "Third", ToneHz = 700, Slide = "blue.png" }] },
            ],
        };
        var loggers = NullLoggerFactory.Instance;
        var paths = new StroopwafelCastPaths(_dir);
        _db = new Factory(new DbContextOptionsBuilder<StroopwafelCastDbContext>().UseSqlite($"Data Source={paths.DatabaseFile}").Options);
        _pool = new RadioPool(new SimulatedRadioBackend(setup, loggers), TimeProvider.System, loggers);
        _logos = new RadioLogos(_db, paths, new LiveTvQueue(NullLogger<LiveTvQueue>.Instance), NullLogger<RadioLogos>.Instance);
        var hub = new RadioHub(_pool, null!, new FfmpegLocator(null), paths, Options.Create(new StroopwafelCastOptions()), TimeProvider.System, _logos, loggers);
        _collector = new RadioLogoCollector(_db, _pool, hub, _logos, TimeProvider.System, NullLogger<RadioLogoCollector>.Instance);
        RadioStation Station(int sid, string name) => new() { RadioTunerSourceId = _tuner.Id, Name = name, StreamUrl = $"pi:{sid:X4}", ServiceId = sid };
        (_first, _second, _third) = (Station(0x4001, "First"), Station(0x4002, "Second"), Station(0x4003, "Third"));
    }

    public async ValueTask InitializeAsync()
    {
        DabListener.NeedsSound();
        await using var db = _db.CreateDbContext();
        await db.Database.MigrateAsync(Ct);
        db.AddRange(_tuner, _first, _second, _third);
        foreach (var (station, channel, snr) in new[] { (_first, "6B", 16), (_second, "6B", 16), (_third, "6C", 14) })
            db.Add(new RadioReception { StationId = station.Id, Band = RadioBand.Dab, FrequencyHz = DabChannels.Frequency(channel), Label = channel, SignalDb = snr });
        await db.SaveChangesAsync(Ct);
    }

    public ValueTask DisposeAsync()
    {
        _pool.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
        return ValueTask.CompletedTask;
    }

    private async Task<string[]> WithLogoAsync()
    {
        await _logos.ApplyAsync(Ct);
        await using var db = _db.CreateDbContext();
        return [.. await db.RadioStations.Where(s => s.LogoImageId != null).Select(s => s.Name).Order().ToListAsync(Ct)];
    }

    private async Task TickUntilAsync(Func<Task<bool>> done)
    {
        for (var n = 0; n < 150; n++)
        {
            await _collector.TickAsync(Ct);
            if (await done()) return;
            await Task.Delay(200, Ct);
        }
        Assert.Fail("It took too long");
    }

    [Fact]
    public async Task Each_ensemble_gets_its_turn_and_a_station_without_pictures_does_not_hold_it_up()
    {
        RadioLogoCollector.Quiet = TimeSpan.FromSeconds(4);
        await _collector.CollectAsync(_tuner.Id, Ct);
        Assert.True(_collector.IsCollecting(_tuner.Id));
        await TickUntilAsync(() => Task.FromResult(!_collector.IsCollecting(_tuner.Id)));
        Assert.Equal(["First", "Third"], await WithLogoAsync());
    }

    [Fact]
    public async Task It_goes_along_with_a_listener_and_never_keeps_one_waiting()
    {
        await _collector.CollectAsync(_tuner.Id, Ct);
        await _collector.TickAsync(Ct); // 6B, the strongest
        Assert.Equal("DAB+ 6B", _pool.Describe(Stick)?[..7]);

        // Someone wants a station on the other ensemble: at once, and its logo comes in meanwhile.
        var station = new RadioStationInfo(_third.Id, "Third", null, null, null, Stick, 0x4003, false,
            [new RadioReceptionInfo(RadioBand.Dab, DabChannels.Frequency("6C"), "6C", 0x8001, ReceptionQuality.Good, 14)]);
        await using (await _pool.OpenAsync(station, new NowPlaying(), Ct))
        {
            await TickUntilAsync(async () => (await WithLogoAsync()).Length > 0);
            Assert.Equal(["Third"], await WithLogoAsync());
            Assert.Equal("DAB+ 6C", _pool.Describe(Stick)?[..7]);
        }

        // They left: the rest.
        await TickUntilAsync(async () => (await WithLogoAsync()).Length > 1);
        Assert.Equal(["First", "Third"], await WithLogoAsync());
    }

    [Fact]
    public async Task A_scan_goes_first()
    {
        await _collector.CollectAsync(_tuner.Id, Ct);
        await _collector.TickAsync(Ct);
        await using (await _pool.TakeForScanAsync(Stick, Ct))
        {
            await _collector.TickAsync(Ct);
            Assert.True(_collector.IsCollecting(_tuner.Id));
        }
        await TickUntilAsync(async () => (await WithLogoAsync()).Contains("First"));
    }
}
