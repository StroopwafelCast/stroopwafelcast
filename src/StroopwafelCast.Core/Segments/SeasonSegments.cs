namespace StroopwafelCast.Core.Segments;

/// <summary>
/// An episode's fingerprints for <see cref="SeasonSegments.Decide"/>: <paramref name="Position"/> is its place in its
/// season (in episode order); the tail starts at <see cref="SegmentPlan.TailStart"/> of the duration.
/// </summary>
public sealed record EpisodePrint(Guid FileId, int Season, int Position, double Duration, uint[] Head, uint[] Tail);

/// <summary>An episode that shares a stretch: a moment t of this episode's stretch is t + <paramref name="Offset"/> in it.</summary>
public sealed record Partner(Guid FileId, double Offset);

/// <summary>
/// What sound gave an episode: its intro and its credits (either may be missing), and the episodes that agreed on each
/// (for <see cref="SceneSnap"/>).
/// </summary>
public sealed record EpisodeSegments(Guid FileId, SegmentRange? Intro, SegmentRange? Credits,
    IReadOnlyList<Partner>? IntroPartners = null, IReadOnlyList<Partner>? CreditsPartners = null);

/// <summary>
/// A season's intros and end credits from the sound its episodes share. Each episode's head (and tail) is compared with
/// its nearest episodes; a stretch counts when it's found with at least two of them at the same place, so a "previously
/// on" clip one other episode shares doesn't, nor a chance match. Where the season can't agree (too few episodes, an
/// episode whose intro changed), other seasons of the show are asked.
/// </summary>
public static class SeasonSegments
{
    /// <summary>
    /// Changes when the decision does: every season is decided again from the fingerprints already made (only what's
    /// missing is read: 3 reads the dark keyframes before the sound's credits, <see cref="DarkCredits.Lead"/>).
    /// </summary>
    public const int Version = 3;

    /// <summary>Episodes of the season each one is compared with, and of other seasons when those don't agree.</summary>
    public const int Partners = 4;

    /// <summary>The fewest other episodes that must have found a stretch at the same place.</summary>
    public const int Agreeing = 2;

    /// <summary>The shortest credits the sound may give (an intro's floor is <see cref="SegmentRules.MinIntroSeconds"/>).</summary>
    public const double MinCreditsSeconds = 10;

    /// <summary>
    /// The season's episodes' intros and credits (one result per episode of <paramref name="season"/>);
    /// <paramref name="others"/> are the show's other seasons' episodes that have fingerprints.
    /// </summary>
    public static List<EpisodeSegments> Decide(IReadOnlyList<EpisodePrint> season, IReadOnlyList<EpisodePrint> others)
    {
        var results = new List<EpisodeSegments>();
        foreach (var e in season)
        {
            var near = season.Where(p => p.FileId != e.FileId).OrderBy(p => Math.Abs(p.Position - e.Position)).ThenBy(p => p.Position)
                .Take(Partners).ToList();
            var further = others.OrderBy(p => Math.Abs(p.Season - e.Season))
                .ThenBy(p => p.Season < e.Season ? -p.Position : p.Position).Take(Partners).ToList();

            var (intro, introPartners) = Find(e, near, further, p => p.Head, _ => 0, SegmentRules.MinIntroSeconds);
            if (intro is not null && intro.End - intro.Start > SegmentRules.MaxIntroSeconds) (intro, introPartners) = (null, []);
            var (credits, creditsPartners) = Find(e, near, further, p => p.Tail, p => SegmentPlan.TailStart(p.Duration), MinCreditsSeconds);
            results.Add(new EpisodeSegments(e.FileId, intro, credits, introPartners, creditsPartners));
        }
        return results;
    }

    /// <summary>The stretch most partners agree on (the season's first, then other seasons'), at file times, and who agreed.</summary>
    private static (SegmentRange? Range, List<Partner> Partners) Find(EpisodePrint e, List<EpisodePrint> near, List<EpisodePrint> further,
        Func<EpisodePrint, uint[]> print, Func<EpisodePrint, double> offset, double minSeconds)
    {
        var found = new List<(Guid Partner, SegmentRange Range, double Offset)>();
        foreach (var group in new[] { near, further })
        {
            foreach (var p in group)
                if (FingerprintMatcher.Longest(print(e), print(p), minSeconds) is { } s)
                    found.Add((p.FileId, new SegmentRange(offset(e) + s.AStart, offset(e) + s.AEnd),
                        offset(p) + s.BStart - (offset(e) + s.AStart)));
            if (Group(found) is { } agreed && Length(Median(agreed.Select(a => a.Range).ToList())) >= minSeconds)
                return (Median(agreed.Select(a => a.Range).ToList()), agreed.Select(a => new Partner(a.Partner, a.Offset)).ToList());
        }
        return (null, []);
    }

    /// <summary>
    /// The largest group of stretches that overlap the same one by half the shorter of them, from at least
    /// <see cref="Agreeing"/> partners: its median start and end. Null when no group is that large.
    /// </summary>
    public static SegmentRange? Agreed(IReadOnlyList<(Guid Partner, SegmentRange Range)> found) =>
        Group(found.Select(f => (f.Partner, f.Range, 0.0)).ToList()) is { } group ? Median(group.Select(g => g.Range).ToList()) : null;

    private static List<(Guid Partner, SegmentRange Range, double Offset)>? Group(IReadOnlyList<(Guid Partner, SegmentRange Range, double Offset)> found)
    {
        List<(Guid Partner, SegmentRange Range, double Offset)>? best = null;
        foreach (var (_, anchor, _) in found)
        {
            var group = found.Where(f => Overlap(f.Range, anchor) >= 0.5 * Math.Min(Length(f.Range), Length(anchor)))
                .GroupBy(f => f.Partner).Select(g => g.First()).ToList();
            if (group.Count < Agreeing) continue;
            if (best is null || group.Count > best.Count ||
                (group.Count == best.Count && Length(Median(group.Select(g => g.Range).ToList())) > Length(Median(best.Select(b => b.Range).ToList()))))
                best = group;
        }
        return best;
    }

    private static double Length(SegmentRange r) => r.End - r.Start;

    private static double Overlap(SegmentRange a, SegmentRange b) => Math.Max(0, Math.Min(a.End, b.End) - Math.Max(a.Start, b.Start));

    private static SegmentRange Median(List<SegmentRange> ranges) =>
        new(Math.Round(MedianOf(ranges.Select(r => r.Start)), 3), Math.Round(MedianOf(ranges.Select(r => r.End)), 3));

    private static double MedianOf(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }
}
