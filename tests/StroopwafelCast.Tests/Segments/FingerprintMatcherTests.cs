using StroopwafelCast.Core.Segments;

namespace StroopwafelCast.Tests.Segments;

public sealed class FingerprintMatcherTests
{
    private const double P = SegmentPlan.PointSeconds;
    private const double C = FingerprintMatcher.PointCentre;

    /// <summary>Random points (no two fingerprints of different sound share much), seeded.</summary>
    internal static uint[] Noise(int count, int seed)
    {
        var random = new Random(seed);
        return Enumerable.Range(0, count).Select(_ => (uint)random.NextInt64(0, 1L << 32)).ToArray();
    }

    /// <summary>A copy of <paramref name="points"/> with up to <paramref name="bits"/> random bits flipped in each (another encode).</summary>
    internal static uint[] Blur(uint[] points, int bits, int seed)
    {
        var random = new Random(seed);
        return points.Select(p =>
        {
            for (var i = random.Next(bits + 1); i > 0; i--) p ^= 1u << random.Next(32);
            return p;
        }).ToArray();
    }

    internal static uint[] Put(uint[] into, uint[] stretch, int at)
    {
        var copy = (uint[])into.Clone();
        stretch.CopyTo(copy, at);
        return copy;
    }

    [Fact]
    public void Finds_a_shared_stretch_at_different_places_in_each()
    {
        var intro = Noise(162, 1); // 20 s
        var a = Put(Noise(800, 2), intro, 100);
        var b = Put(Noise(800, 3), Blur(intro, 4, 4), 400);

        var s = FingerprintMatcher.Longest(a, b, 10)!;
        Assert.Equal(100 * P + C, s.AStart, 0.2);
        Assert.Equal(262 * P + C, s.AEnd, 0.2);
        Assert.Equal(400 * P + C, s.BStart, 0.2);
        Assert.Equal(562 * P + C, s.BEnd, 0.2);
    }

    [Fact]
    public void Different_sound_shares_nothing()
    {
        Assert.Null(FingerprintMatcher.Longest(Noise(800, 5), Noise(800, 6), 10));
        Assert.Null(FingerprintMatcher.Longest([], Noise(800, 6), 10));
    }

    [Fact]
    public void A_stretch_shorter_than_asked_for_doesnt_count()
    {
        var shared = Noise(65, 7); // 8 s
        Assert.Null(FingerprintMatcher.Longest(Put(Noise(800, 8), shared, 50), Put(Noise(800, 9), shared, 300), 10));
        Assert.NotNull(FingerprintMatcher.Longest(Put(Noise(800, 8), shared, 50), Put(Noise(800, 9), shared, 300), 5));
    }

    [Fact]
    public void Dialogue_over_the_theme_is_bridged_but_a_long_break_isnt()
    {
        var intro = Noise(162, 10);
        // 2 s of other sound inside it: still one stretch.
        var b = Put(Noise(800, 11), intro, 300);
        Array.Copy(Noise(16, 12), 0, b, 380, 16);
        var s = FingerprintMatcher.Longest(Put(Noise(800, 13), intro, 100), b, 10)!;
        Assert.Equal(20, s.Length, 0.3);

        // 5 s of it (points 100–139 of the intro): only the longer part, its first 100 points.
        b = Put(Noise(800, 11), intro, 300);
        Array.Copy(Noise(40, 14), 0, b, 400, 40);
        s = FingerprintMatcher.Longest(Put(Noise(800, 13), intro, 100), b, 5)!;
        Assert.Equal(100 * P + C, s.AStart, 0.2);
        Assert.Equal(100 * P, s.Length, 0.3);
    }

    [Fact]
    public void A_chance_match_just_past_the_end_doesnt_stretch_it()
    {
        var intro = Noise(162, 20);
        var a = Put(Noise(800, 21), intro, 100);
        var b = Put(Noise(800, 22), intro, 300);
        b[300 + 162 + 5] = a[100 + 162 + 5]; // one point that happens to agree, 0.6 s after the intro
        var s = FingerprintMatcher.Longest(a, b, 10)!;
        Assert.Equal(262 * P + C, s.AEnd, 0.2);
    }
}
