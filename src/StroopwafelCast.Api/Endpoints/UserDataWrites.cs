using StroopwafelCast.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>
/// The per-user writes the web and music apps share, each one INSERT … ON CONFLICT statement, so double clicks and a
/// scan removing the item meanwhile can't collide on the key. A user removed meanwhile fails with SQLite error 19.
/// </summary>
internal static class UserDataWrites
{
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
}
