using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Core.Import;

/// <summary>A user's state for one item here (<see cref="UserItemData"/> without the keys).</summary>
public sealed record UserDataState(bool Played, int PlayCount, DateTime? LastPlayedAt, long PositionTicks, bool IsFavorite)
{
    public static UserDataState From(UserItemData row) => new(row.Played, row.PlayCount, row.LastPlayedAt, row.PositionTicks, row.IsFavorite);
}

public enum MergeChange
{
    None,
    Played,
    Resume,
    Favorite,
    Other,
}

/// <summary>
/// How another server's watch data joins ours (M11). Nothing is ever lost, so a second import changes nothing:
/// played is ours or theirs, the play count the higher, last played the later; their resume point only when they
/// played it later than we did (a later finish there clears ours); a favourite is ours or theirs (an import never
/// unfavourites). Shows only take the favourite: their played state follows from the episodes.
/// </summary>
public static class WatchMerge
{
    /// <returns>The new state, or null when ours stays as it is.</returns>
    public static UserDataState? Merge(UserDataState? ours, WatchData theirs, ItemKind kind, DateTime now)
    {
        var current = ours ?? new UserDataState(false, 0, null, 0, false);
        UserDataState merged;
        if (kind is ItemKind.Series)
        {
            merged = current with { IsFavorite = current.IsFavorite || theirs.IsFavorite };
        }
        else
        {
            var played = current.Played || theirs.Played;
            var lastPlayed = Later(current.LastPlayedAt, theirs.LastPlayedAt);
            // Played there without a date (marked played): dated now, as Mark played does, so Next Up counts it.
            if (lastPlayed is null && theirs.Played && !current.Played)
                lastPlayed = now;

            var theirsNewer = ours is null || current.LastPlayedAt is null
                || (theirs.LastPlayedAt is { } at && at > current.LastPlayedAt);
            var position = theirsNewer && (theirs.PositionTicks > 0 || theirs.Played) ? theirs.PositionTicks : current.PositionTicks;

            merged = new UserDataState(
                played,
                Math.Max(Math.Max(current.PlayCount, theirs.PlayCount), played && !current.Played ? 1 : 0),
                lastPlayed,
                position,
                current.IsFavorite || theirs.IsFavorite);
        }

        return merged == current ? null : merged;
    }

    /// <summary>What a merge mostly did, for the preview's counts (one per item).</summary>
    public static MergeChange Classify(UserDataState? ours, UserDataState? merged)
    {
        if (merged is null) return MergeChange.None;
        var before = ours ?? new UserDataState(false, 0, null, 0, false);
        if (merged.Played && !before.Played) return MergeChange.Played;
        if (merged.PositionTicks > 0 && merged.PositionTicks != before.PositionTicks) return MergeChange.Resume;
        if (merged.IsFavorite && !before.IsFavorite) return MergeChange.Favorite;
        return MergeChange.Other;
    }

    /// <summary>Several items there that are one item here (versions, a two-episode file): their data as one.</summary>
    public static WatchData Combine(IReadOnlyList<WatchData> data)
    {
        if (data.Count == 1) return data[0];
        var latest = data.OrderByDescending(d => d.LastPlayedAt ?? DateTime.MinValue).First();
        return new WatchData(
            data.Any(d => d.Played),
            data.Max(d => d.PlayCount),
            data.Max(d => d.LastPlayedAt),
            latest.PositionTicks,
            data.Any(d => d.IsFavorite));
    }

    private static DateTime? Later(DateTime? a, DateTime? b) => a is null ? b : b is null ? a : a > b ? a : b;
}
