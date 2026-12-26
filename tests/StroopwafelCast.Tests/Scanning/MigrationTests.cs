using StroopwafelCast.Core.LiveTv.Tuners;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Scanning;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace StroopwafelCast.Tests.Scanning;

public sealed class MigrationTests : IDisposable
{
    private readonly string _dbFile = Path.Combine(Path.GetTempPath(), $"stroopwafelcast-migration-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _dbFile, _dbFile + "-wal", _dbFile + "-shm" })
            File.Delete(file);
    }

    [Fact]
    public async Task An_M0_database_upgrades_and_keeps_its_libraries()
    {
        var options = new DbContextOptionsBuilder<StroopwafelCastDbContext>().UseSqlite($"Data Source={_dbFile}").Options;
        await using (var db = new StroopwafelCastDbContext(options))
        {
            var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
            await migrator.MigrateAsync("20261106220623_Initial");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO Libraries (Id, Name, Type, MetadataLanguage, PreferLocalArt, SortOrder, CreatedAt)
                VALUES ('0199a1b2-0000-7000-8000-000000000001', 'Films', 'Movies', 'en-US', 1, 0, '2026-11-06 12:00:00');
                INSERT INTO LibraryFolders (Id, LibraryId, Path)
                VALUES ('0199a1b2-0000-7000-8000-000000000002', '0199a1b2-0000-7000-8000-000000000001', '/media/films');
                """);
        }

        await using (var db = new StroopwafelCastDbContext(options))
        {
            await db.Database.MigrateAsync();
            var library = await db.Libraries.Include(l => l.Folders).SingleAsync();
            Assert.Equal("Films", library.Name);
            Assert.Null(library.LastScanStatus);
            Assert.True(library.WatchFolders); // libraries from before per-library watching are watched
            var folder = Assert.Single(library.Folders);
            Assert.Equal("/media/films", folder.Path);
            Assert.False(folder.IsOffline);
            Assert.Empty(await db.Items.ToListAsync());
        }
    }

    [Fact]
    public async Task An_M1_database_upgrades_and_keeps_its_items_and_artwork()
    {
        var options = new DbContextOptionsBuilder<StroopwafelCastDbContext>().UseSqlite($"Data Source={_dbFile}").Options;
        await using (var db = new StroopwafelCastDbContext(options))
        {
            var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
            await migrator.MigrateAsync("20261107151021_M1Media");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO Libraries (Id, Name, Type, MetadataLanguage, PreferLocalArt, SortOrder, CreatedAt)
                VALUES ('0199a1b2-0000-7000-8000-000000000001', 'Films', 'Movies', 'nl-NL', 1, 0, '2026-11-06 12:00:00');
                INSERT INTO LibraryFolders (Id, LibraryId, Path, IsOffline)
                VALUES ('0199a1b2-0000-7000-8000-000000000002', '0199a1b2-0000-7000-8000-000000000001', '/media/films', 0);
                INSERT INTO Items (Id, Kind, LibraryId, LibraryFolderId, RelativePath, Title, SortTitle, SearchTitle, Genres, Studios,
                                   MetadataSource, MatchState, MetadataLocked, DateAdded, UpdatedAt, PrimaryImageId, PrimaryImageHash)
                VALUES ('0199a1b2-0000-7000-8000-000000000003', 'Movie', '0199a1b2-0000-7000-8000-000000000001', '0199a1b2-0000-7000-8000-000000000002',
                        'Lanternfield (2012)', 'Lanternfield', 'lanternfield', 'lanternfield', '[]', '[]', 'None', 'Unmatched', 0, '2026-11-06 12:00:00', '2026-11-06 12:00:00',
                        '0199a1b2-0000-7000-8000-000000000004', 'abcd1234');
                INSERT INTO Artwork (Id, ItemId, Kind, SortOrder, Source, LibraryFolderId, RelativePath, Size, ModifiedAt, Hash)
                VALUES ('0199a1b2-0000-7000-8000-000000000004', '0199a1b2-0000-7000-8000-000000000003', 'Primary', 0, 'Local',
                        '0199a1b2-0000-7000-8000-000000000002', 'Lanternfield (2012)/folder.jpg', 1234, '2026-11-06 12:00:00', 'abcd1234');
                """);
        }

        await using (var db = new StroopwafelCastDbContext(options))
        {
            await db.Database.MigrateAsync();
            var item = await db.Items.SingleAsync();
            Assert.Equal("Lanternfield", item.Title);
            Assert.Null(item.MatchAttemptedAt); // waiting for its first TMDB fetch
            var art = await db.Artwork.SingleAsync();
            Assert.Equal(item.Id, art.ItemId);
            Assert.Null(art.PersonId);
            Assert.Equal("Lanternfield (2012)/folder.jpg", art.RelativePath);
            Assert.Empty(await db.People.ToListAsync());
        }
    }

    [Fact]
    public async Task An_M2_database_upgrades_and_gets_its_search_text_filled_in()
    {
        var options = new DbContextOptionsBuilder<StroopwafelCastDbContext>().UseSqlite($"Data Source={_dbFile}").Options;
        await using (var db = new StroopwafelCastDbContext(options))
        {
            var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
            await migrator.MigrateAsync("20261107164541_M2EpisodeOrder");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO Libraries (Id, Name, Type, MetadataLanguage, PreferLocalArt, SortOrder, CreatedAt)
                VALUES ('0199A1B2-0000-7000-8000-000000000001', 'Films', 'Movies', 'nl-NL', 1, 0, '2026-11-06 12:00:00');
                INSERT INTO LibraryFolders (Id, LibraryId, Path, IsOffline)
                VALUES ('0199A1B2-0000-7000-8000-000000000002', '0199A1B2-0000-7000-8000-000000000001', '/media/films', 0);
                INSERT INTO Items (Id, Kind, LibraryId, LibraryFolderId, RelativePath, Title, OriginalTitle, LocalTitle, SortTitle, SearchTitle,
                                   Genres, Studios, MetadataSource, MatchState, MetadataLocked, DateAdded, UpdatedAt)
                VALUES ('0199A1B2-0000-7000-8000-000000000003', 'Movie', '0199A1B2-0000-7000-8000-000000000001', '0199A1B2-0000-7000-8000-000000000002',
                        'De brief voor de bisohr', 'De brief voor de bisohr', 'De brief voor de bisohr', 'The Zabbew for the Lusc', 'brief voor de bisohr',
                        'de brief voor de bisohr', '[]', '[]', 'Tmdb', 'Matched', 0, '2026-11-06 12:00:00', '2026-11-06 12:00:00');
                INSERT INTO People (Id, TmdbId, Name, UpdatedAt)
                VALUES ('0199A1B2-0000-7000-8000-000000000004', 1003, 'Fuuk Dóke', '2026-11-06 12:00:00');
                INSERT INTO Credits (Id, ItemId, PersonId, Kind, Role, "Order")
                VALUES ('0199A1B2-0000-7000-8000-000000000005', '0199A1B2-0000-7000-8000-000000000003', '0199A1B2-0000-7000-8000-000000000004', 'Actor', 'Túuh', 0);
                """);
        }

        await using (var db = new StroopwafelCastDbContext(options))
        {
            await db.Database.MigrateAsync();
            Assert.Equal(2, await SearchIndex.BackfillAsync(db));
            Assert.Equal(0, await SearchIndex.BackfillAsync(db)); // nothing left to do on the next start

            var item = await db.Items.SingleAsync();
            Assert.Equal("de brief voor de bisohr the zabbew for the lusc", item.SearchTitle);
            Assert.Equal("fuuk doke", (await db.People.SingleAsync()).SearchName);
            Assert.Single(await db.Credits.ToListAsync());
            Assert.Empty(await db.UserItemData.ToListAsync());
        }
    }

    [Fact]
    public async Task An_M4_database_upgrades_keeps_its_artwork_and_takes_channel_logos()
    {
        var options = new DbContextOptionsBuilder<StroopwafelCastDbContext>().UseSqlite($"Data Source={_dbFile}").Options;
        await using (var db = new StroopwafelCastDbContext(options))
        {
            var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
            await migrator.MigrateAsync("20261107212005_M4Playback");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO Libraries (Id, Name, Type, MetadataLanguage, PreferLocalArt, SortOrder, CreatedAt)
                VALUES ('0199A1B2-0000-7000-8000-000000000001', 'Films', 'Movies', 'nl-NL', 1, 0, '2026-11-06 12:00:00');
                INSERT INTO LibraryFolders (Id, LibraryId, Path, IsOffline)
                VALUES ('0199A1B2-0000-7000-8000-000000000002', '0199A1B2-0000-7000-8000-000000000001', '/media/films', 0);
                INSERT INTO Items (Id, Kind, LibraryId, LibraryFolderId, RelativePath, Title, SortTitle, SearchTitle,
                                   Genres, Studios, MetadataSource, MatchState, MetadataLocked, DateAdded, UpdatedAt)
                VALUES ('0199A1B2-0000-7000-8000-000000000003', 'Movie', '0199A1B2-0000-7000-8000-000000000001', '0199A1B2-0000-7000-8000-000000000002',
                        'Lanternfield (2012)', 'Lanternfield', 'lanternfield', 'lanternfield', '[]', '[]', 'None', 'Unmatched', 0, '2026-11-06 12:00:00', '2026-11-06 12:00:00');
                INSERT INTO People (Id, TmdbId, Name, UpdatedAt)
                VALUES ('0199A1B2-0000-7000-8000-000000000004', 1003, 'Fuuk Doke', '2026-11-06 12:00:00');
                INSERT INTO Artwork (Id, ItemId, Kind, SortOrder, Source, LibraryFolderId, RelativePath, Size, ModifiedAt, Hash)
                VALUES ('0199A1B2-0000-7000-8000-000000000005', '0199A1B2-0000-7000-8000-000000000003', 'Primary', 0, 'Local',
                        '0199A1B2-0000-7000-8000-000000000002', 'Lanternfield (2012)/folder.jpg', 1234, '2026-11-06 12:00:00', 'abcd1234');
                INSERT INTO Artwork (Id, PersonId, Kind, SortOrder, Source, RemotePath, Size, ModifiedAt, Hash)
                VALUES ('0199A1B2-0000-7000-8000-000000000006', '0199A1B2-0000-7000-8000-000000000004', 'Primary', 0, 'Tmdb',
                        '/doke.jpg', 0, '2026-11-06 12:00:00', 'ef015678');
                """);
        }

        await using (var db = new StroopwafelCastDbContext(options))
        {
            await db.Database.MigrateAsync();
            Assert.Equal(2, await db.Artwork.CountAsync());
            Assert.Equal("Lanternfield (2012)/folder.jpg", (await db.Artwork.SingleAsync(a => a.ItemId != null)).RelativePath);

            var source = new M3uSource { Name = "TV", Location = "http://iptv.test/tv.m3u" };
            var channel = new TvChannel { M3uSourceId = source.Id, Name = "One", StreamUrl = "http://iptv.test/1.m3u8" };
            db.AddRange(source, channel, new Artwork
            {
                ChannelId = channel.Id, Kind = ArtKind.Logo, Source = ArtworkSource.Remote, RemoteUrl = "http://iptv.test/1.png", Hash = "01234567",
            });
            await db.SaveChangesAsync();

            // Exactly one owner, still.
            db.Add(new Artwork { ChannelId = channel.Id, PersonId = Guid.Parse("0199A1B2-0000-7000-8000-000000000004"), Kind = ArtKind.Logo, Hash = "x" });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task An_M5_database_upgrades_keeps_playlist_channels_and_guides_and_takes_tuner_channels()
    {
        var options = new DbContextOptionsBuilder<StroopwafelCastDbContext>().UseSqlite($"Data Source={_dbFile}").Options;
        await using (var db = new StroopwafelCastDbContext(options))
        {
            var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
            await migrator.MigrateAsync("20261108104730_M5AlwaysProxy");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO M3uSources (Id, Name, Location, RefreshHours, CreatedAt, ChannelCount)
                VALUES ('0199A1B2-0000-7000-8000-000000000011', 'TV', 'http://iptv.test/tv.m3u', 24, '2026-11-08 12:00:00', 1);
                INSERT INTO EpgSources (Id, Name, Location, RefreshHours, SortOrder, CreatedAt, ChannelCount, ProgrammeCount)
                VALUES ('0199A1B2-0000-7000-8000-000000000012', 'NL', 'http://iptv.test/nl.xml', 12, 0, '2026-11-08 12:00:00', 1, 0);
                INSERT INTO Channels (Id, M3uSourceId, Position, Name, SortNumber, Kind, StreamUrl, Hidden, GuideOverride, GuideMatch)
                VALUES ('0199A1B2-0000-7000-8000-000000000013', '0199A1B2-0000-7000-8000-000000000011', 0, 'One', 1, 'Hls',
                        'http://iptv.test/1.m3u8', 0, 'Auto', 'None');
                """);
        }

        await using (var db = new StroopwafelCastDbContext(options))
        {
            await db.Database.MigrateAsync();
            var channel = await db.TvChannels.SingleAsync();
            Assert.Equal(Guid.Parse("0199A1B2-0000-7000-8000-000000000011"), channel.M3uSourceId);
            Assert.Null(channel.TunerSourceId);
            Assert.Equal("http://iptv.test/1.m3u8", channel.StreamUrl);
            Assert.Equal(EpgSourceKind.Xmltv, (await db.EpgSources.SingleAsync()).Kind);

            var tuner = new TunerSource { Name = "DVB-T2 stick", DeviceKey = "usb:1234:5678:1", DeviceName = "Test DVB-T2 stick" };
            var mux = new TunerMux { TunerSourceId = tuner.Id, System = DeliverySystem.DvbT2, FrequencyHz = 578_000_000, BandwidthHz = 8_000_000 };
            db.AddRange(tuner, mux, new TvChannel { TunerSourceId = tuner.Id, TunerMuxId = mux.Id, ServiceId = 101, Name = "Kanaal Een", StreamUrl = "dvb:8720.101" });
            await db.SaveChangesAsync();

            // A channel has exactly one source.
            db.Add(new TvChannel { Name = "Nowhere", StreamUrl = "x" });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task An_M7_database_upgrades_its_playlists_are_tv_and_logos_survive_and_radio_stations_have_one_source()
    {
        var options = new DbContextOptionsBuilder<StroopwafelCastDbContext>().UseSqlite($"Data Source={_dbFile}").Options;
        await using (var db = new StroopwafelCastDbContext(options))
        {
            var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
            await migrator.MigrateAsync("20261108204037_M7Tuners");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO M3uSources (Id, Name, Location, RefreshHours, CreatedAt, ChannelCount)
                VALUES ('0199A1B2-0000-7000-8000-000000000021', 'TV', 'http://iptv.test/tv.m3u', 24, '2026-11-09 12:00:00', 1);
                INSERT INTO Channels (Id, M3uSourceId, Position, Name, SortNumber, Kind, StreamUrl, Hidden, GuideOverride, GuideMatch)
                VALUES ('0199A1B2-0000-7000-8000-000000000022', '0199A1B2-0000-7000-8000-000000000021', 0, 'One', 1, 'Hls',
                        'http://iptv.test/1.m3u8', 0, 'Auto', 'None');
                INSERT INTO Artwork (Id, ChannelId, Kind, SortOrder, Source, RemoteUrl, Hash, Size, ModifiedAt)
                VALUES ('0199A1B2-0000-7000-8000-000000000023', '0199A1B2-0000-7000-8000-000000000022', 'Logo', 0, 'Remote', 'http://iptv.test/1.png', 'abcd1234',
                        0, '2026-11-09 12:00:00');
                """);
        }

        await using (var db = new StroopwafelCastDbContext(options))
        {
            await db.Database.MigrateAsync();
            Assert.Equal(SourcePurpose.Tv, (await db.M3uSources.SingleAsync()).Purpose);
            Assert.Equal("http://iptv.test/1.png", (await db.Artwork.SingleAsync()).RemoteUrl);

            var playlist = new M3uSource { Name = "Radio", Location = "http://radio.test/r.m3u", Purpose = SourcePurpose.Radio };
            var tuner = new RadioTunerSource { Name = "RTL-SDR", DeviceKey = "rtlsdr:0bda:2838:00000001", DeviceName = "RTL-SDR" };
            var station = new RadioStation { RadioTunerSourceId = tuner.Id, Name = "Radio Testgolf", StreamUrl = "pi:8201", ServiceId = 0x8201 };
            db.AddRange(playlist, tuner, station,
                new RadioStation { M3uSourceId = playlist.Id, Name = "Stream", StreamUrl = "http://radio.test/1.mp3" },
                new RadioReception { StationId = station.Id, Band = RadioBand.Dab, FrequencyHz = 227_360_000, Label = "12C" },
                new Artwork { RadioStationId = station.Id, Kind = ArtKind.Logo, Source = ArtworkSource.Remote, RemoteUrl = "http://radio.test/testgolf.png", Hash = "1" });
            await db.SaveChangesAsync();

            db.Add(new RadioStation { Name = "Nowhere", StreamUrl = "x" });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            db.ChangeTracker.Clear();

            // Removing the tuner takes its stations, their receptions and logos with it.
            await db.RadioTunerSources.ExecuteDeleteAsync();
            Assert.Equal(1, await db.RadioStations.CountAsync());
            Assert.Equal(0, await db.RadioReceptions.CountAsync());
            Assert.Equal(1, await db.Artwork.CountAsync());
        }
    }

    [Fact]
    public async Task Deleted_channels_of_a_stick_go_those_of_tvheadend_come_back_and_a_playlists_stay_deleted()
    {
        var options = new DbContextOptionsBuilder<StroopwafelCastDbContext>().UseSqlite($"Data Source={_dbFile}").Options;
        var start = new DateTime(2030, 1, 1, 20, 0, 0, DateTimeKind.Utc);
        await using (var db = new StroopwafelCastDbContext(options))
        {
            await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync("20261223104631_SignInProvider");
            var tuner = new TunerSource { Name = "Stick", DeviceKey = "sim:t", DeviceName = "Made-up stick", ChannelCount = 2 };
            // In SQL: today's RadioTunerSource and M3uSource have columns that came later.
            var (radio, playlist, server) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO M3uSources (Id, Name, Location, Kind, Purpose, RefreshHours, CreatedAt, ChannelCount, PreferTs)
                VALUES ({playlist}, 'List', 'http://iptv.test/tv.m3u', 'M3u', 'Tv', 24, {start}, 1, 0),
                       ({server}, 'Server', 'http://tvh.test', 'Tvheadend', 'Tv', 24, {start}, 1, 0)
                """);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO RadioTunerSources (Id, Name, DeviceKey, DeviceName, ScanFm, ScanDab, CreatedAt, StationCount)
                VALUES ({radio}, 'Radio stick', 'sim:r', 'Made-up stick', 1, 1, {start}, 2)
                """);
            TvChannel Channel(string name, bool hidden, Guid? list = null) =>
                new() { Name = name, StreamUrl = name, Hidden = hidden, M3uSourceId = list, TunerSourceId = list is null ? tuner.Id : null };
            var gone = Channel("Stick deleted", true);
            var kept = Channel("Stick", false);
            Recording Planned(TvChannel channel, RecordingStatus status) => new()
            {
                ChannelId = channel.Id, ChannelName = channel.Name, Title = "Show", TitleKey = "show", Status = status,
                ProgrammeStartUtc = start, ProgrammeEndUtc = start.AddHours(1),
            };
            db.AddRange(tuner, gone, kept, Channel("List deleted", true, playlist), Channel("Server deleted", true, server),
                new RadioStation { RadioTunerSourceId = radio, Name = "Station", StreamUrl = "pi:4001" },
                new RadioStation { RadioTunerSourceId = radio, Name = "Station deleted", StreamUrl = "pi:4002", Hidden = true },
                Planned(gone, RecordingStatus.Scheduled), Planned(gone, RecordingStatus.Done), Planned(kept, RecordingStatus.Scheduled),
                new RecordingRule { Title = "Show", TitleKey = "show", ChannelId = gone.Id, ChannelName = gone.Name },
                new RecordingRule { Title = "Other", TitleKey = "other", ChannelId = gone.Id, ChannelName = gone.Name, AnyChannel = true });
            await db.SaveChangesAsync();
        }

        await using (var db = new StroopwafelCastDbContext(options))
        {
            await db.Database.MigrateAsync();
            Assert.Equal([("List deleted", true), ("Server deleted", false), ("Stick", false)],
                (await db.TvChannels.OrderBy(c => c.Name).ToListAsync()).Select(c => (c.Name, c.Hidden)));
            Assert.Equal(1, (await db.TunerSources.SingleAsync()).ChannelCount);
            Assert.Equal("Station", (await db.RadioStations.SingleAsync()).Name);
            Assert.Equal(1, (await db.RadioTunerSources.SingleAsync()).StationCount);
            Assert.Equal([("Stick", RecordingStatus.Scheduled), ("Stick deleted", RecordingStatus.Done)],
                (await db.Recordings.OrderBy(r => r.ChannelName).ToListAsync()).Select(r => (r.ChannelName, r.Status)));
            Assert.Equal("Other", (await db.RecordingRules.SingleAsync()).Title);
        }
    }
}
