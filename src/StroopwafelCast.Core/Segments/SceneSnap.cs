namespace StroopwafelCast.Core.Segments;

/// <summary>
/// A scene cut: its time (file seconds) and how the frame after it looks (the averages of Y, U and V and Y's spread, of
/// a small 8-bit copy), which is enough to tell the same frame in another encode from a different one.
/// </summary>
public sealed record SceneCut(double Time, double[] Look)
{
    /// <summary>Whether two frames look the same (each value within a few steps of 255).</summary>
    public bool LooksLike(SceneCut other) =>
        Look.Length == other.Look.Length && Look.Zip(other.Look).All(p => Math.Abs(p.First - p.Second) <= SceneSnap.LookTolerance);
}

/// <summary>An episode's scene cuts as far as they were read: the stretches looked at (file seconds), and the cuts in them.</summary>
public sealed record SceneCuts(IReadOnlyList<double[]> Ranges, IReadOnlyList<SceneCut> Cuts)
{
    public static readonly SceneCuts None = new([], []);

    public bool Covers(double t) => Ranges.Any(r => t >= r[0] && t <= r[1]);

    /// <summary>Whether the whole stretch was read.</summary>
    public bool Covers(double[] range) => Ranges.Any(r => range[0] >= r[0] && range[1] <= r[1]);

    /// <summary>The cut at <paramref name="t"/>, give or take <paramref name="tolerance"/>.</summary>
    public SceneCut? At(double t, double tolerance) => Cuts.Where(c => Math.Abs(c.Time - t) <= tolerance).MinBy(c => Math.Abs(c.Time - t));

    /// <summary>These cuts and the ones read in <paramref name="range"/>, the stretches merged.</summary>
    public SceneCuts With(double[] range, IEnumerable<SceneCut> cuts)
    {
        var merged = new List<double[]>();
        foreach (var r in Ranges.Append(range).OrderBy(r => r[0]))
            if (merged.Count > 0 && r[0] <= merged[^1][1]) merged[^1] = [merged[^1][0], Math.Max(merged[^1][1], r[1])];
            else merged.Add([r[0], r[1]]);
        return new SceneCuts(merged, Cuts.Concat(cuts).DistinctBy(c => c.Time).OrderBy(c => c.Time).ToList());
    }
}

/// <summary>
/// Moves the edges of what the sound found onto the scene cuts the episodes share. The sound gives what's shared, not
/// what's on screen: Silicon Valley's title animation runs 3:10–3:20 in S02E03, its theme 3:14.6–3:25.6 (the tail over
/// the next shot). The animation is the same in every episode, so its cuts sit at the same place in each one's intro;
/// cuts in the episode around it don't.
/// <list type="bullet">
/// <item>The start goes to the earliest shared cut before it (or at most a second after: a cut well after the music
/// starts is inside the intro; Death Note's opening fades in, its first cut is 1.7 s in).</item>
/// <item>The end goes to the latest shared cut near it that leads out of the shared pictures: the frame after it looks
/// different in the other episodes (Silicon Valley's 3:20 leads into each episode's own scene). One that leads into a
/// shot they all have is inside the intro (Death Note's 1:21 leads into the closing logo, which then fades out).</item>
/// </list>
/// With no such cut, the sound's edge stays.
/// </summary>
public static class SceneSnap
{
    /// <summary>How far from the sound's edge a cut may be.</summary>
    public const double Window = 6;

    /// <summary>How far after the sound's start the start may move.</summary>
    public const double StartInward = 1;

    /// <summary>How close a partner's cut must be to the same moment of its stretch (cuts are frame-exact; offsets ±1 point).</summary>
    public const double Tolerance = 0.25;

    /// <summary>
    /// How far from where the sound puts it a partner's cut into the same frame may be (pictures against music: Silicon
    /// Valley S02E03's are 5.7 s and 6.6 s off two partners'). Wider than <see cref="Window"/>: the same frame is specific.
    /// </summary>
    public const double PairWindow = 10;

    /// <summary>How far two frames' averages may be apart and still look the same (out of 255).</summary>
    public const double LookTolerance = 6;

    /// <summary>The fewest partners that must have read that moment (and all of those must have the cut).</summary>
    public const int MinShared = 2;

    /// <summary>The stretches around a range's edges to read cuts in (a little wider than the window, merged).</summary>
    public static List<double[]> Needed(SegmentRange range, bool end, double duration)
    {
        var edges = end ? new[] { range.Start, range.End } : [range.Start];
        var ranges = edges.Select(e => new[] { Math.Round(Math.Max(0, e - Window - 0.5), 3), Math.Round(Math.Min(duration, e + Window + 0.5), 3) })
            .OrderBy(r => r[0]).ToList();
        var merged = new List<double[]>();
        foreach (var r in ranges)
            if (merged.Count > 0 && r[0] <= merged[^1][1]) merged[^1][1] = Math.Max(merged[^1][1], r[1]);
            else merged.Add(r);
        return merged;
    }

    /// <summary>
    /// <paramref name="range"/> with its start (and end, when <paramref name="end"/>) on shared cuts where there are any;
    /// an intro that would come out shorter than the shortest intro, or longer than the longest, stays as it was.
    /// </summary>
    public static SegmentRange Snap(SegmentRange range, SceneCuts own, IReadOnlyList<(SceneCuts Cuts, double Offset)> partners, bool end,
        double minSeconds, double maxSeconds)
    {
        partners = partners.Select(p => (p.Cuts, PictureOffset(own, p.Cuts, p.Offset))).ToList();
        var shared = own.Cuts.Select(c => (Cut: c, Theirs: Theirs(c, partners))).Where(x => x.Theirs is not null).ToList();
        var start = shared.Where(x => x.Cut.Time >= range.Start - Window && x.Cut.Time <= range.Start + StartInward)
            .Select(x => (double?)x.Cut.Time).Min() ?? range.Start;
        var finish = end
            ? shared.Where(x => Math.Abs(x.Cut.Time - range.End) <= Window && !x.Theirs!.Any(t => t.LooksLike(x.Cut)))
                .Select(x => (double?)x.Cut.Time).Max() ?? range.End
            : range.End;
        var length = finish - start;
        return length >= minSeconds && length <= maxSeconds ? new SegmentRange(Math.Round(start, 3), Math.Round(finish, 3)) : range;
    }

    /// <summary>
    /// Where this episode's pictures sit in a partner's: the sound's offset, unless cuts into the same frame (it looks the
    /// same) pair up within <see cref="PairWindow"/>, then the offset most of those pairs agree on. The music needn't sit
    /// in the same place against the pictures: in Silicon Valley S02E03 the theme plays ~6 s later against the title
    /// animation than in the episodes around it.
    /// </summary>
    private static double PictureOffset(SceneCuts own, SceneCuts theirs, double soundOffset)
    {
        var pairs = (from c in own.Cuts
                     from t in theirs.Cuts
                     where Math.Abs(t.Time - (c.Time + soundOffset)) <= PairWindow && c.LooksLike(t)
                     select t.Time - c.Time).ToList();
        return pairs.Count == 0
            ? soundOffset
            : pairs.OrderByDescending(o => pairs.Count(x => Math.Abs(x - o) <= Tolerance)).ThenBy(o => Math.Abs(o - soundOffset)).First();
    }

    /// <summary>
    /// The partners' cuts at the same moment, when every partner that read it has one there and at least
    /// <see cref="MinShared"/> did; null otherwise.
    /// </summary>
    private static List<SceneCut>? Theirs(SceneCut cut, IReadOnlyList<(SceneCuts Cuts, double Offset)> partners)
    {
        var read = partners.Where(p => p.Cuts.Covers(cut.Time + p.Offset)).ToList();
        if (read.Count < MinShared) return null;
        var theirs = read.Select(p => p.Cuts.At(cut.Time + p.Offset, Tolerance)).ToList();
        return theirs.All(t => t is not null) ? theirs.OfType<SceneCut>().ToList() : null;
    }
}
