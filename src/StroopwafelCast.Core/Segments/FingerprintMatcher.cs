using System.Numerics;

namespace StroopwafelCast.Core.Segments;

/// <summary>A stretch two fingerprints share, in seconds from the start of each.</summary>
public sealed record SharedStretch(double AStart, double AEnd, double BStart, double BEnd)
{
    public double Length => AEnd - AStart;
}

/// <summary>
/// The longest stretch of sound two Chromaprint fingerprints share, at any offset between them (Jellyfin's Intro
/// Skipper's approach). Measured on the dev share: at most 8 of a point's 32 bits may differ (at 10, random scenes of
/// Silicon Valley matched); a stretch may skip 3.5 s of points that don't (dialogue over the theme); and its ends are
/// trimmed to where most points match, since a point hears ~2 s around it and an untrimmed stretch ran 4–5 s past the
/// shared audio on both sides (which would skip the first seconds of the episode).
/// </summary>
public static class FingerprintMatcher
{
    public const int MaxBitsDifferent = 8;
    public const double MaxGapSeconds = 3.5;

    /// <summary>An end of a stretch is where at least this many of the next (or last) <see cref="EdgeWindow"/> points match.</summary>
    public const int EdgeMatches = 6;
    public const int EdgeWindow = 8;

    /// <summary>
    /// Where in time a point's match is best placed, after its index × <see cref="SegmentPlan.PointSeconds"/>: a point
    /// sums up the ~2 s of sound after it, so stretches measured by index started 0.83 s and ended 1.27 s early (on
    /// generated intros at 7 offsets, every pair). Shifted by this, both are within ~0.2 s.
    /// </summary>
    public const double PointCentre = 1.05;

    /// <summary>The offsets looked at closely: the ones with the most matching points among every <see cref="Sample"/>th.</summary>
    private const int Shifts = 30;

    /// <summary>
    /// Every offset is scored on every this many points. Not only offsets where points are exactly equal (Intro Skipper's
    /// inverted index): The Simpsons' S01E02 and E04 share their 1:29 intro with 71 % of points within 8 bits and not one
    /// equal, so that offset was never tried. A true offset scores ~70 % of its stretch, a chance one well under 1 %.
    /// </summary>
    private const int Sample = 4;

    /// <summary>The longest shared stretch of at least <paramref name="minSeconds"/>, or null.</summary>
    public static SharedStretch? Longest(uint[] a, uint[] b, double minSeconds)
    {
        if (a.Length == 0 || b.Length == 0) return null;
        var minPoints = (int)(minSeconds / SegmentPlan.PointSeconds);
        var scored = new List<(int Shift, int Score)>();
        for (var shift = -(a.Length - 1); shift < b.Length; shift++)
        {
            var lo = Math.Max(0, -shift);
            var hi = Math.Min(a.Length, b.Length - shift);
            if (hi - lo < minPoints) continue;
            var score = 0;
            for (var i = lo; i < hi; i += Sample)
                if (BitOperations.PopCount(a[i] ^ b[i + shift]) <= MaxBitsDifferent)
                    score++;
            if (score > 0) scored.Add((shift, score));
        }

        var gap = (int)(MaxGapSeconds / SegmentPlan.PointSeconds);
        (int Start, int End, int Shift)? best = null;
        var matches = new bool[Math.Max(a.Length, b.Length)];
        foreach (var shift in scored.OrderByDescending(v => v.Score).ThenBy(v => Math.Abs(v.Shift)).ThenBy(v => v.Shift).Take(Shifts).Select(v => v.Shift))
        {
            var lo = Math.Max(0, -shift);
            var hi = Math.Min(a.Length, b.Length - shift);
            if (hi <= lo) continue;
            var n = hi - lo;
            for (var k = 0; k < n; k++)
                matches[k] = BitOperations.PopCount(a[lo + k] ^ b[lo + k + shift]) <= MaxBitsDifferent;

            int? runStart = null;
            var last = 0;
            for (var k = 0; k <= n; k++)
            {
                if (k < n && !matches[k]) continue;
                if (runStart is { } s && (k == n || k - last > gap))
                {
                    if (Trim(matches, s, last) is { } run && (best is null || run.End - run.Start > best.Value.End - best.Value.Start))
                        best = (lo + run.Start, lo + run.End, shift);
                    runStart = null;
                }
                if (k == n) break;
                runStart ??= k;
                last = k;
            }
        }
        if (best is not { } found) return null;
        var p = SegmentPlan.PointSeconds;
        var c = PointCentre;
        var stretch = new SharedStretch(found.Start * p + c, (found.End + 1) * p + c, (found.Start + found.Shift) * p + c,
            (found.End + 1 + found.Shift) * p + c);
        return stretch.Length >= minSeconds ? stretch : null;
    }

    /// <summary>A run's ends moved inwards to where most points match; null when nothing's left.</summary>
    private static (int Start, int End)? Trim(bool[] matches, int start, int end)
    {
        int Count(int from, int to)
        {
            var c = 0;
            for (var k = Math.Max(from, start); k <= Math.Min(to, end); k++)
                if (matches[k]) c++;
            return c;
        }
        while (start < end && (!matches[start] || Count(start, start + EdgeWindow - 1) < EdgeMatches)) start++;
        while (end > start && (!matches[end] || Count(end - EdgeWindow + 1, end) < EdgeMatches)) end--;
        return end > start ? (start, end) : null;
    }
}
