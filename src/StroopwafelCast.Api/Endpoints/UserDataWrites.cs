using StroopwafelCast.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>
/// The per-user writes the web and music apps share, each one INSERT … ON CONFLICT statement, so double clicks and a
/// scan removing the item meanwhile can't collide on the key. A user removed meanwhile fails with SQLite error 19.
/// </summary>
public static class UserDataWrites
{
    /// <summary>The oldest late report an app can send (watch-sync): anything older counts as this old.</summary>
    public static readonly TimeSpan MaxLate = TimeSpan.FromDays(90);

    /// <summary>
    /// When a watch change happened, by the server's clock: <paramref name="secondsAgo"/> before now (an app's report
    /// sent late), or now. The phone says how long ago rather than when, so its clock being off doesn't matter.
    /// </summary>
    public static DateTime HappenedAt(DateTime now, double? secondsAgo) =>
        secondsAgo is double ago && ago > 0 && !double.IsNaN(ago)
            ? now - TimeSpan.FromSeconds(Math.Min(ago, MaxLate.TotalSeconds))
            : now;

    /// <summary>Favourite or not; the row's UpdatedAt is when (music apps show it as when it was starred).</summary>
    public static Task<int> SetFavoriteAsync(StroopwafelCastDbContext db, Guid userId, Guid itemId, bool favorite, DateTime now, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO UserItemData (UserId, ItemId, Played, PlayCount, LastPlayedAt, PositionTicks, IsFavorite, UpdatedAt)
            SELECT {userId}, Id, 0, 0, NULL, 0, {favorite}, {now}
            FROM Items
            WHERE Id = {itemId}
            ON CONFLICT (UserId, ItemId) DO UPDATE SET IsFavorite = excluded.IsFavorite, UpdatedAt = excluded.UpdatedAt
            """, ct);

    /// <summary>
    /// A song played (the player decides when it counts): its play count goes up and <paramref name="at"/> is when it
    /// was last played. Music has no resume points or played state. 0 when it isn't a song.
    /// </summary>
    public static Task<int> CountPlayAsync(StroopwafelCastDbContext db, Guid userId, Guid trackId, DateTime at, DateTime now, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO UserItemData (UserId, ItemId, Played, PlayCount, LastPlayedAt, PositionTicks, IsFavorite, UpdatedAt)
            SELECT {userId}, Id, 0, 1, {at}, 0, 0, {now}
            FROM Items
            WHERE Id = {trackId} AND Kind = 'Track'
            ON CONFLICT (UserId, ItemId) DO UPDATE SET
                PlayCount = PlayCount + 1,
                LastPlayedAt = max(coalesce(LastPlayedAt, excluded.LastPlayedAt), excluded.LastPlayedAt),
                UpdatedAt = excluded.UpdatedAt
            """, ct);

    /// <summary>
    /// Where a film, episode or recording was watched to, <paramref name="at"/> (<see cref="HappenedAt"/>): its resume
    /// point (<paramref name="resumeTicks"/>, 0 for none), played once <paramref name="played"/> (never unplayed by
    /// progress), its play count up when it's watched through again. Changes nothing when the item's watch state changed
    /// after <paramref name="at"/>.
    /// </summary>
    public static Task<int> SaveProgressAsync(StroopwafelCastDbContext db, Guid userId, Guid itemId, bool played, long resumeTicks,
        DateTime at, DateTime now, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO UserItemData (UserId, ItemId, Played, PlayCount, LastPlayedAt, PositionTicks, IsFavorite, WatchChangedAt, UpdatedAt)
            SELECT {userId}, Id, {played}, {(played ? 1 : 0)}, {at}, {resumeTicks}, 0, {at}, {now}
            FROM Items
            WHERE Id = {itemId}
            ON CONFLICT (UserId, ItemId) DO UPDATE SET
                PlayCount = PlayCount + (excluded.Played AND (NOT Played OR PositionTicks > 0)),
                Played = Played OR excluded.Played,
                PositionTicks = excluded.PositionTicks,
                LastPlayedAt = excluded.LastPlayedAt,
                WatchChangedAt = excluded.WatchChangedAt,
                UpdatedAt = excluded.UpdatedAt
            WHERE WatchChangedAt IS NULL OR WatchChangedAt <= excluded.WatchChangedAt
            """, ct);

    /// <summary>
    /// Marked played or unplayed, <paramref name="at"/>: the film or episode <paramref name="id"/>, or every episode of
    /// the series or season. The resume point goes. Each film or episode whose watch state changed after
    /// <paramref name="at"/> stays as it is.
    /// </summary>
    public static Task<int> SetPlayedAsync(StroopwafelCastDbContext db, Guid userId, Guid id, bool played, DateTime at, DateTime now,
        CancellationToken ct)
    {
        DateTime? playedAt = played ? at : null;
        return db.Database.ExecuteSqlAsync($"""
            INSERT INTO UserItemData (UserId, ItemId, Played, PlayCount, LastPlayedAt, PositionTicks, IsFavorite, WatchChangedAt, UpdatedAt)
            SELECT {userId}, Id, {played}, {(played ? 1 : 0)}, {playedAt}, 0, 0, {at}, {now}
            FROM Items
            WHERE (Id = {id} OR SeriesId = {id} OR ParentId = {id}) AND Kind IN ('Movie', 'Episode')
            ON CONFLICT (UserId, ItemId) DO UPDATE SET
                PlayCount = PlayCount + (excluded.Played AND NOT Played),
                Played = excluded.Played,
                LastPlayedAt = coalesce(excluded.LastPlayedAt, LastPlayedAt),
                PositionTicks = 0,
                WatchChangedAt = excluded.WatchChangedAt,
                UpdatedAt = excluded.UpdatedAt
            WHERE WatchChangedAt IS NULL OR WatchChangedAt <= excluded.WatchChangedAt
            """, ct);
    }
}
