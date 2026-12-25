using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.LiveTv.Tuners;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace StroopwafelCast.Tests.LiveTv.Tuners;

/// <summary>A TV scan lists what it found; only the channels an admin picks become the tuner's, and a scan never removes one.</summary>
public sealed class TunerPickTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly HashSet<string> None = [];

    private readonly string _dir = Directory.CreateTempSubdirectory("stroopwafelcast-tuner-pick-").FullName;
    private readonly Factory _db;
    private readonly TunerInbox _inbox = new();
    private readonly LiveTvRefresher _refresher;
    private readonly TunerStore _store;
    private readonly TunerSource _tuner = new() { Name = "Stick", DeviceKey = "sim:a", DeviceName = "Made-up stick" };

    public TunerPickTests()
    {
        var paths = new StroopwafelCastPaths(_dir);
        _db = new Factory(new DbContextOptionsBuilder<StroopwafelCastDbContext>().UseSqlite($"Data Source={paths.DatabaseFile}").Options);
        var images = new ImageStore(_db, paths, null!, null!, TimeProvider.System, NullLogger<ImageStore>.Instance);
        _refresher = new LiveTvRefresher(_db, null!, paths, images, null!, TimeProvider.System, NullLogger<LiveTvRefresher>.Instance);
        _store = new TunerStore(_db, _refresher, _inbox, Options.Create(new StroopwafelCastOptions()), TimeProvider.System, NullLogger<TunerStore>.Instance);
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
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
        return ValueTask.CompletedTask;
    }

    private static ScannedMux Mux(int mhz, int tsid, params (int Sid, string Name, int Lcn)[] services) => new(DeliverySystem.DvbT2, mhz * 1_000_000L, 8_000_000,
        tsid, 9000, "Made up", new SignalReading(-50, null, 25, null), [.. services.Select(s => new ScannedService(s.Sid, s.Name, "Maker", 0x1F, s.Lcn, "hevc"))], 0, 0, 0);

    private static readonly ScannedMux First = Mux(578, 1, (101, "One", 1), (102, "Two", 2));
    private static readonly ScannedMux Second = Mux(626, 2, (201, "Three", 3));

    private async Task ApplyAsync(IReadOnlySet<string> add, bool cancelled, params ScannedMux[] muxes)
    {
        _inbox.PutScan(_tuner.Id, new TunerScanResult(muxes, 28, cancelled), add);
        await _store.ApplyScanAsync(_tuner.Id, Ct);
    }

    private static HashSet<string> Keys(ScannedMux[] muxes, params string[] names) =>
        [.. FoundChannel.Of(muxes).Where(c => names.Contains(c.Service.Name)).Select(c => c.Key)];

    private async Task<(List<string> Channels, List<long> Muxes, TunerSource Source, List<string> Guide)> StateAsync()
    {
        await using var db = _db.CreateDbContext();
        var source = await db.TunerSources.AsNoTracking().SingleAsync(Ct);
        var channels = await db.TvChannels.OrderBy(c => c.SortNumber).Select(c => $"{c.Number} {c.Name}").ToListAsync(Ct);
        Assert.Equal(channels.Count, source.ChannelCount);
        return (channels, await db.TunerMuxes.OrderBy(m => m.FrequencyHz).Select(m => m.FrequencyHz / 1_000_000).ToListAsync(Ct), source,
            await db.EpgChannels.OrderBy(c => c.XmltvId).Select(c => c.XmltvId).ToListAsync(Ct));
    }

    [Fact]
    public async Task Only_picked_channels_are_added_with_their_multiplex_and_a_rescan_updates_them_alone()
    {
        await ApplyAsync(None, false, First, Second);
        var state = await StateAsync();
        Assert.Empty(state.Channels);
        Assert.Empty(state.Muxes);
        Assert.Equal(3, TunerStore.Summary(state.Source.ScanSummaryJson)!.Channels);

        await ApplyAsync(Keys([First, Second], "Two"), false, First, Second);
        await ApplyAsync(Keys([First, Second], "Two"), false, First, Second); // twice: one channel
        state = await StateAsync();
        Assert.Equal(["2 Two"], state.Channels);
        Assert.Equal([578], state.Muxes);
        Assert.Null(state.Source.LastError);

        // The multiplex moved, and the channel has another name.
        await ApplyAsync(None, false, Mux(650, 1, (101, "One", 1), (102, "Two HD", 2)), Second);
        state = await StateAsync();
        Assert.Equal(["2 Two HD"], state.Channels);
        Assert.Equal([650], state.Muxes);
    }

    [Fact]
    public async Task A_channel_the_scan_does_not_find_stays_with_its_multiplex_and_guide_and_is_named()
    {
        await ApplyAsync(None, false, First, Second);
        await ApplyAsync(Keys([First, Second], "One", "Three"), false, First, Second);

        await ApplyAsync(None, false, First);

        var state = await StateAsync();
        Assert.Equal(["1 One", "3 Three"], state.Channels);
        Assert.Equal([578, 626], state.Muxes);
        Assert.Contains("9000.2.201", state.Guide);
        Assert.Equal("Not found at the last scan: Three.", state.Source.LastError);

        await ApplyAsync(None, false);
        state = await StateAsync();
        Assert.Equal(2, state.Channels.Count);
        Assert.Equal(TunerStore.NoChannelsMessage, state.Source.LastError);
    }

    [Fact]
    public async Task A_stopped_scan_changes_no_channel_but_what_it_found_can_be_picked()
    {
        await ApplyAsync(None, false, First, Second);
        await ApplyAsync(Keys([First, Second], "Three"), false, First, Second);
        var renamed = Mux(626, 2, (201, "Three", 30));

        await ApplyAsync(None, true, First, renamed);
        Assert.Equal(["3 Three"], (await StateAsync()).Channels);
        await ApplyAsync(Keys([First], "One"), true, First, renamed);

        var state = await StateAsync();
        Assert.Equal(["1 One", "3 Three"], state.Channels);
        Assert.Equal(TunerStore.StoppedMessage, state.Source.LastError);
        Assert.Equal(["9000.1.101", "9000.1.102", "9000.2.201"], state.Guide);
    }

    [Fact]
    public async Task A_deleted_channel_goes_with_what_was_planned_on_it_and_the_next_scan_lists_it_again()
    {
        await ApplyAsync(None, false, First, Second);
        await ApplyAsync(Keys([First, Second], "One", "Three"), false, First, Second);
        var start = DateTime.UtcNow.AddDays(1);
        await using (var db = _db.CreateDbContext())
        {
            var one = await db.TvChannels.SingleAsync(c => c.Name == "One", Ct);
            var three = await db.TvChannels.SingleAsync(c => c.Name == "Three", Ct);
            one.Hidden = true;
            foreach (var channel in new[] { one, three })
                db.AddRange(new Recording
                    {
                        ChannelId = channel.Id, ChannelName = channel.Name, Title = "Show", TitleKey = "show", Status = RecordingStatus.Scheduled,
                        ProgrammeStartUtc = start, ProgrammeEndUtc = start.AddHours(1),
                    },
                    new RecordingRule { Title = "Show", TitleKey = "show", ChannelId = channel.Id, ChannelName = channel.Name });
            db.Add(new RecordingRule { Title = "Other", TitleKey = "other", ChannelId = one.Id, ChannelName = one.Name, AnyChannel = true });
            await db.SaveChangesAsync(Ct);
        }

        await _refresher.RemapAsync([], Ct);

        Assert.Equal(["3 Three"], (await StateAsync()).Channels);
        await using (var db = _db.CreateDbContext())
        {
            Assert.Equal("Three", (await db.Recordings.SingleAsync(Ct)).ChannelName);
            Assert.Equal(["Other", "Show"], await db.RecordingRules.OrderBy(r => r.Title).Select(r => r.Title).ToListAsync(Ct));
        }
        await ApplyAsync(None, false, First, Second);
        Assert.Equal(["3 Three"], (await StateAsync()).Channels);
        await using (var db = _db.CreateDbContext())
            Assert.Null(TunerStore.Match(await db.TvChannels.ToListAsync(Ct), FoundChannel.Of([First, Second]))[0]);
    }

    [Fact]
    public void A_channels_key_stays_the_same_while_more_multiplexes_come_in()
    {
        // Two regional channels with the same ids: only their frequency tells them apart.
        var north = Mux(610, 7, (740, "North", 23));
        var south = Mux(618, 7, (740, "South", 23));
        var alone = Assert.Single(FoundChannel.Of([north]));
        var both = FoundChannel.Of([north, south]);
        Assert.Equal(["9000.7.740", "9000.7.740@610", "9000.7.740@618"], new[] { alone }.Concat(both).Select(c => c.Identity.TvgId));
        Assert.Equal(alone.Key, both[0].Key);
        Assert.NotEqual(both[0].Key, both[1].Key);
    }
}
