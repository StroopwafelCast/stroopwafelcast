using StroopwafelCast.Core.Segments;
using static StroopwafelCast.Tests.Segments.FingerprintMatcherTests;

namespace StroopwafelCast.Tests.Segments;

public sealed class SeasonSegmentsTests
{
    private const double P = SegmentPlan.PointSeconds;
    private const double C = FingerprintMatcher.PointCentre;
    private const double Duration = 400; // head 100 s, tail from 300 s
    private const int Points = 808; // 100 s

    private static readonly uint[] Intro = Noise(162, 100); // 20 s
    private static readonly uint[] Credits = Noise(243, 101); // 30 s

    /// <summary>An episode whose intro starts <paramref name="introAt"/> points in and whose credits <paramref name="creditsAt"/> into the tail.</summary>
    private static EpisodePrint Episode(int season, int position, int? introAt, int? creditsAt, int seed)
    {
        var head = Noise(Points, seed);
        if (introAt is { } i) head = Put(head, Blur(Intro, 3, seed + 1), i);
        var tail = Noise(Points, seed + 2);
        if (creditsAt is { } c) tail = Put(tail, Blur(Credits, 3, seed + 3), c);
        return new EpisodePrint(Guid.NewGuid(), season, position, Duration, head, tail);
    }

    [Fact]
    public void Every_episode_gets_the_intro_and_credits_it_shares_with_the_others()
    {
        int[] at = [40, 200, 120, 500];
        var season = at.Select((a, i) => Episode(1, i, a, 300 + i * 50, i * 10)).ToList();

        var results = SeasonSegments.Decide(season, []);
        for (var i = 0; i < at.Length; i++)
        {
            var r = results.Single(x => x.FileId == season[i].FileId);
            Assert.Equal(at[i] * P + C, r.Intro!.Start, 0.3);
            Assert.Equal((at[i] + 162) * P + C, r.Intro.End, 0.3);
            Assert.Equal(SegmentPlan.TailStart(Duration) + (300 + i * 50) * P + C, r.Credits!.Start, 0.3);
        }
    }

    [Fact]
    public void A_stretch_only_one_other_episode_has_isnt_an_intro()
    {
        // Episodes 1 and 2 share a "previously on" clip; nothing else is shared.
        var clip = Noise(162, 200);
        var season = Enumerable.Range(0, 4).Select(i => Episode(1, i, null, null, 300 + i * 10)).ToList();
        season[1] = season[1] with { Head = Put(season[1].Head, clip, 10) };
        season[2] = season[2] with { Head = Put(season[2].Head, clip, 300) };

        Assert.All(SeasonSegments.Decide(season, []), r => Assert.Null(r.Intro));
    }

    [Fact]
    public void A_season_too_small_to_agree_asks_the_seasons_around_it()
    {
        var small = new List<EpisodePrint> { Episode(2, 0, 50, null, 400), Episode(2, 1, 90, null, 410) };
        Assert.All(SeasonSegments.Decide(small, []), r => Assert.Null(r.Intro));

        var others = new List<EpisodePrint> { Episode(1, 4, 70, null, 420), Episode(3, 0, 30, null, 430) };
        var results = SeasonSegments.Decide(small, others);
        Assert.Equal(50 * P + C, results[0].Intro!.Start, 0.3);
        Assert.Equal(90 * P + C, results[1].Intro!.Start, 0.3);
    }

    [Fact]
    public void Shared_sound_longer_than_an_intro_can_be_isnt_one()
    {
        var scene = Noise(1616, 500); // 200 s the episodes share (the same opening scene): not an intro
        var season = Enumerable.Range(0, 3).Select(i => Episode(1, i, null, null, 600 + i * 10) with
        {
            Head = Put(Noise(2400, 700 + i), scene, 10 + i * 100),
        }).ToList();
        Assert.All(SeasonSegments.Decide(season, []), r => Assert.Null(r.Intro));
    }

    [Fact]
    public void Agreeing_takes_the_largest_group_and_its_medians()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var c = Guid.NewGuid();
        var found = new List<(Guid, SegmentRange)>
        {
            (a, new SegmentRange(10, 30)),
            (b, new SegmentRange(11, 31)),
            (c, new SegmentRange(10.5, 29)),
            (a, new SegmentRange(200, 260)), // the same partner again elsewhere: one vote at most per partner
        };
        Assert.Equal(new SegmentRange(10.5, 30), SeasonSegments.Agreed(found));
        Assert.Null(SeasonSegments.Agreed([(a, new SegmentRange(10, 30)), (a, new SegmentRange(11, 31))]));
    }
}
