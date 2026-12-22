using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Libraries;
using StroopwafelCast.Core.Metadata;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Tests.Metadata;

/// <summary>What people with an age limit find: by rating, by an admin's age, and with or without what has no rating.</summary>
public sealed class AgeLimitTests : IAsyncLifetime
{
    private readonly string _dbFile = Path.Combine(Path.GetTempPath(), $"stroopwafelcast-age-{Guid.NewGuid():N}.db");
    private DbContextOptions<StroopwafelCastDbContext> _options = null!;
    private Guid _series;

    public async ValueTask InitializeAsync()
    {
        _options = new DbContextOptionsBuilder<StroopwafelCastDbContext>().UseSqlite($"Data Source={_dbFile}").Options;
        await using var db = new StroopwafelCastDbContext(_options);
        await db.Database.MigrateAsync();
        var library = new Library { Name = "Testfilms", MetadataLanguage = "en-US" };
        db.Libraries.Add(library);
        MediaItem Item(ItemKind kind, string title, string? rating = null, Guid? series = null, Guid? parent = null) => new()
        {
            Kind = kind, LibraryId = library.Id, Title = title, SortTitle = title, SearchTitle = title, OfficialRating = rating, SeriesId = series, ParentId = parent,
        };
        var series = Item(ItemKind.Series, "Serie", "TV-14");
        var season = Item(ItemKind.Season, "Seizoen", series: series.Id, parent: series.Id);
        var film = Item(ItemKind.Movie, "Film", "PG");
        db.AddRange(series, season, film, Item(ItemKind.Episode, "Aflevering", series: series.Id, parent: season.Id), Item(ItemKind.Extra, "Extra", parent: film.Id),
            Item(ItemKind.Movie, "Zonder", "NR"), Item(ItemKind.Track, "Liedje"));
        await db.SaveChangesAsync();
        await AgeRatings.SyncAsync(db, null, default);
        _series = series.Id;
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _dbFile, _dbFile + "-wal", _dbFile + "-shm" })
            File.Delete(file);
        return ValueTask.CompletedTask;
    }

    private async Task<string> SeenAsync(int? maxAge, bool unrated = false)
    {
        await using var db = new StroopwafelCastDbContext(_options) { Access = new LibraryAccess(null, true, true, maxAge, unrated) };
        return string.Join(" ", (await db.Items.Select(i => i.Title).ToListAsync()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Older_titles_are_hidden_with_their_episodes_and_extras_and_music_never()
    {
        Assert.Equal("Aflevering Extra Film Liedje Seizoen Serie Zonder", await SeenAsync(null));
        Assert.Equal("Aflevering Extra Film Liedje Seizoen Serie", await SeenAsync(14));
        Assert.Equal("Extra Film Liedje", await SeenAsync(13));
        Assert.Equal("Liedje", await SeenAsync(9));
    }

    [Fact]
    public async Task Titles_without_a_rating_show_only_when_chosen()
    {
        Assert.Equal("Liedje Zonder", await SeenAsync(0, unrated: true));
        Assert.Equal("Liedje", await SeenAsync(0));
    }

    [Fact]
    public async Task An_admins_age_goes_over_the_rating_and_back()
    {
        async Task ChooseAsync(int? age)
        {
            await using var db = new StroopwafelCastDbContext(_options);
            await db.Items.Where(i => i.Id == _series).ExecuteUpdateAsync(s => s.SetProperty(i => i.ChosenAge, age));
            await AgeRatings.SyncAsync(db, _series, default);
        }

        await ChooseAsync(6);
        Assert.Equal("Aflevering Liedje Seizoen Serie", await SeenAsync(6));
        await ChooseAsync(null);
        Assert.Equal("Liedje", await SeenAsync(6));
    }

    [Fact]
    public async Task A_new_episode_gets_its_shows_age()
    {
        await using (var db = new StroopwafelCastDbContext(_options))
        {
            var library = await db.Libraries.Select(l => l.Id).SingleAsync();
            db.Items.Add(new MediaItem { Kind = ItemKind.Episode, LibraryId = library, SeriesId = _series, ParentId = _series, Title = "Nieuw", SortTitle = "Nieuw", SearchTitle = "nieuw" });
            await db.SaveChangesAsync();
            await AgeRatings.SyncAsync(db, _series, default);
        }
        Assert.DoesNotContain("Nieuw", await SeenAsync(12, unrated: true));
        Assert.Contains("Nieuw", await SeenAsync(14));
    }
}
