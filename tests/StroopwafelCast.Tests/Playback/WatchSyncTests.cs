using StroopwafelCast.Api.Endpoints;
using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace StroopwafelCast.Tests.Playback;

/// <summary>
/// Watch changes an app sends late (watched or marked offline): dated to when they happened, and ignored when the
/// item's watch state changed since.
/// </summary>
public sealed class WatchSyncTests : IAsyncLifetime
{
    private static readonly DateTime Noon = new(2026, 4, 11, 12, 0, 0, DateTimeKind.Utc);
    private static readonly long Minute = TimeSpan.TicksPerMinute;

    private readonly string _dbFile = Path.Combine(Path.GetTempPath(), $"stroopwafelcast-watchsync-{Guid.NewGuid():N}.db");
    private DbContextOptions<StroopwafelCastDbContext> _options = null!;
    private Guid _user;
    private Guid _film;
    private Guid _series;
    private Guid[] _episodes = [];

    public async ValueTask InitializeAsync()
    {
        _options = new DbContextOptionsBuilder<StroopwafelCastDbContext>().UseSqlite($"Data Source={_dbFile}").Options;
        await using var db = new StroopwafelCastDbContext(_options);
        await db.Database.MigrateAsync();
        var user = new User { Username = "kijker", NormalizedUsername = User.Normalize("kijker") };
        var library = new Library { Name = "Testfilms" };
        db.Users.Add(user);
        db.Libraries.Add(library);
        MediaItem Item(ItemKind kind, string title, Guid? series = null) =>
            new() { Kind = kind, LibraryId = library.Id, SeriesId = series, ParentId = series, Title = title, SortTitle = title, SearchTitle = title };
        var film = Item(ItemKind.Movie, "De Verzonnen Film");
        var series = Item(ItemKind.Series, "Een Bedachte Serie");
        db.Items.AddRange(film, series);
        var episodes = new[] { Item(ItemKind.Episode, "Aflevering Een", series.Id), Item(ItemKind.Episode, "Aflevering Twee", series.Id) };
        db.Items.AddRange(episodes);
        await db.SaveChangesAsync();
        (_user, _film, _series, _episodes) = (user.Id, film.Id, series.Id, episodes.Select(e => e.Id).ToArray());
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _dbFile, _dbFile + "-wal", _dbFile + "-shm" })
            File.Delete(file);
        return ValueTask.CompletedTask;
    }

    private async Task<UserItemData> RowAsync(Guid item)
    {
        await using var db = new StroopwafelCastDbContext(_options);
        return await db.UserItemData.AsNoTracking().SingleAsync(u => u.UserId == _user && u.ItemId == item);
    }

    private async Task ProgressAsync(Guid item, long resume, DateTime at, DateTime now, bool played = false)
    {
        await using var db = new StroopwafelCastDbContext(_options);
        await UserDataWrites.SaveProgressAsync(db, _user, item, played, resume, at, now, default);
    }

    private async Task PlayedAsync(Guid item, bool played, DateTime at, DateTime now)
    {
        await using var db = new StroopwafelCastDbContext(_options);
        await UserDataWrites.SetPlayedAsync(db, _user, item, played, at, now, default);
    }

    [Fact]
    public void A_late_report_is_dated_by_the_servers_clock()
    {
        Assert.Equal(Noon.AddMinutes(-90), UserDataWrites.HappenedAt(Noon, 5400));
        Assert.Equal(Noon, UserDataWrites.HappenedAt(Noon, null));
        Assert.Equal(Noon, UserDataWrites.HappenedAt(Noon, -30)); // from the future: now
        Assert.Equal(Noon, UserDataWrites.HappenedAt(Noon, double.NaN));
        Assert.Equal(Noon - UserDataWrites.MaxLate, UserDataWrites.HappenedAt(Noon, double.PositiveInfinity));
    }

    [Fact]
    public async Task Progress_watched_offline_loses_to_a_later_mark_played()
    {
        await PlayedAsync(_film, true, Noon, Noon);
        // Watched to 40 minutes an hour before, sent now.
        await ProgressAsync(_film, 40 * Minute, Noon.AddHours(-1), Noon.AddMinutes(5));

        var row = await RowAsync(_film);
        Assert.True(row.Played);
        Assert.Equal(0, row.PositionTicks);
        Assert.Equal(Noon, row.WatchChangedAt);
        Assert.Equal(Noon, row.LastPlayedAt);
    }

    [Fact]
    public async Task Progress_watched_offline_after_the_last_change_is_written_with_its_own_time()
    {
        await ProgressAsync(_film, 10 * Minute, Noon.AddHours(-3), Noon.AddHours(-3));
        await ProgressAsync(_film, 40 * Minute, Noon.AddHours(-1), Noon);

        var row = await RowAsync(_film);
        Assert.Equal(40 * Minute, row.PositionTicks);
        Assert.Equal(Noon.AddHours(-1), row.LastPlayedAt);
        Assert.Equal(Noon.AddHours(-1), row.WatchChangedAt);
        Assert.Equal(Noon, row.UpdatedAt);
    }

    [Fact]
    public async Task A_report_without_an_age_always_writes()
    {
        await PlayedAsync(_film, true, Noon, Noon);
        await ProgressAsync(_film, 25 * Minute, Noon.AddMinutes(1), Noon.AddMinutes(1));

        var row = await RowAsync(_film);
        Assert.True(row.Played); // progress never unplays
        Assert.Equal(25 * Minute, row.PositionTicks);
    }

    [Fact]
    public async Task Unplayed_offline_loses_to_newer_progress_and_wins_over_older()
    {
        await ProgressAsync(_film, 30 * Minute, Noon, Noon, played: true);
        await PlayedAsync(_film, false, Noon.AddMinutes(-10), Noon.AddMinutes(1));
        Assert.True((await RowAsync(_film)).Played);

        await PlayedAsync(_film, false, Noon.AddMinutes(10), Noon.AddMinutes(11));
        var row = await RowAsync(_film);
        Assert.False(row.Played);
        Assert.Equal(0, row.PositionTicks);
        Assert.Equal(Noon.AddMinutes(10), row.WatchChangedAt);
    }

    [Fact]
    public async Task A_late_mark_on_a_series_skips_the_episodes_watched_since()
    {
        await ProgressAsync(_episodes[1], 12 * Minute, Noon, Noon);
        await PlayedAsync(_series, true, Noon.AddMinutes(-30), Noon.AddMinutes(1));

        Assert.True((await RowAsync(_episodes[0])).Played);
        var second = await RowAsync(_episodes[1]);
        Assert.False(second.Played);
        Assert.Equal(12 * Minute, second.PositionTicks);
    }

    [Fact]
    public async Task A_favourite_leaves_the_watch_time()
    {
        await ProgressAsync(_film, 5 * Minute, Noon, Noon);
        await using (var db = new StroopwafelCastDbContext(_options))
            await UserDataWrites.SetFavoriteAsync(db, _user, _film, true, Noon.AddHours(1), default);

        var row = await RowAsync(_film);
        Assert.True(row.IsFavorite);
        Assert.Equal(Noon, row.WatchChangedAt);
        // So a report from before the favourite but after the progress still counts.
        await ProgressAsync(_film, 9 * Minute, Noon.AddMinutes(30), Noon.AddHours(2));
        Assert.Equal(9 * Minute, (await RowAsync(_film)).PositionTicks);
    }

    [Fact]
    public async Task Rows_from_before_get_their_last_change_as_the_watch_time()
    {
        await ProgressAsync(_film, 5 * Minute, Noon, Noon);
        await using (var db = new StroopwafelCastDbContext(_options))
        {
            await UserDataWrites.SetFavoriteAsync(db, _user, _film, true, Noon.AddHours(1), default);
            await UserDataWrites.SetFavoriteAsync(db, _user, _series, true, Noon.AddHours(2), default);
            // Down to the migration before, and up again.
            var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
            await migrator.MigrateAsync("20261210201251_AppSessions");
            await migrator.MigrateAsync();
        }

        Assert.Equal(Noon.AddHours(1), (await RowAsync(_film)).WatchChangedAt); // its UpdatedAt: no later than that
        Assert.Null((await RowAsync(_series)).WatchChangedAt); // only a favourite: no watch state
    }

    [Fact]
    public void Watch_sync_is_listed()
    {
        Assert.Contains("watch-sync", ServerFeatures.All);
    }
}
