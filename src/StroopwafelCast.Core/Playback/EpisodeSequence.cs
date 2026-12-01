namespace StroopwafelCast.Core.Playback;

/// <summary>An episode as the "what's next" rules need it.</summary>
public sealed record EpisodeRef(
    Guid Id, int? Season, int? Episode, int? EpisodeEnd, string SortTitle, bool Played, DateTime? LastPlayedAt, bool HasFile)
{
    public bool IsSpecial => Season == 0;

    /// <summary>The last episode number this one covers (multi-episode files: S01E01–E02 covers 2).</summary>
    public int? LastEpisode => EpisodeEnd ?? Episode;
}

/// <summary>
/// One definition of "the next episode" for Next Up, a show's Play button and the player's Next episode: the show
/// page's order (season, numbered before unnumbered, number, title), Specials on their own.
/// </summary>
public static class EpisodeSequence
{
    public static List<EpisodeRef> Sort(IEnumerable<EpisodeRef> episodes) =>
        episodes.OrderBy(e => e.Season ?? -1).ThenBy(e => e.Episode is null).ThenBy(e => e.Episode).ThenBy(e => e.SortTitle, StringComparer.Ordinal).ToList();

    /// <summary>
    /// The episode after <paramref name="current"/> that has a file: the next Special while watching Specials,
    /// otherwise the next regular episode, skipping any a multi-episode file already covered.
    /// </summary>
    public static EpisodeRef? After(IReadOnlyList<EpisodeRef> sorted, EpisodeRef current, bool unplayedOnly = false)
    {
        var index = sorted.ToList().FindIndex(e => e.Id == current.Id);
        if (index < 0) return null;
        foreach (var e in sorted.Skip(index + 1))
        {
            if (e.IsSpecial != current.IsSpecial || !e.HasFile || (unplayedOnly && e.Played)) continue;
            if (e.Season == current.Season && e.Episode is { } n && current.LastEpisode is { } covered && n <= covered) continue;
            return e;
        }
        return null;
    }

    /// <summary>
    /// Next Up: after the last-played regular episode (newest play first; the same moment, as when a whole show was
    /// marked played, goes to the later episode), the first unplayed one with a file. Null when nothing was played.
    /// </summary>
    public static EpisodeRef? NextUp(IReadOnlyList<EpisodeRef> sorted)
    {
        var anchor = sorted.Select((e, i) => (e, i))
            .Where(x => x.e.Played && !x.e.IsSpecial && x.e.LastPlayedAt is not null)
            .OrderByDescending(x => x.e.LastPlayedAt).ThenByDescending(x => x.i)
            .Select(x => x.e)
            .FirstOrDefault();
        return anchor is null ? null : After(sorted, anchor, unplayedOnly: true);
    }

    /// <summary>What a show's Play button plays: Next Up, else the first unplayed episode, else the first one.</summary>
    public static EpisodeRef? PlayNext(IReadOnlyList<EpisodeRef> sorted) =>
        NextUp(sorted)
        ?? sorted.FirstOrDefault(e => !e.IsSpecial && e.HasFile && !e.Played)
        ?? sorted.FirstOrDefault(e => !e.IsSpecial && e.HasFile)
        ?? sorted.FirstOrDefault(e => e.HasFile);
}
