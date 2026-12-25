using StroopwafelCast.Core.Radio.Dsp;

namespace StroopwafelCast.Tests.Radio.Dsp;

public sealed class RateConverterTests
{
    /// <summary>What radio devices offer, to what the FM and DAB+ receivers need.</summary>
    public static TheoryData<int, int> Rates() => new()
    {
        { 2_400_000, 2_048_000 },
        { 2_500_000, 2_048_000 },
        { 3_000_000, 2_048_000 },
        { 10_000_000, 2_048_000 },
        { 2_500_000, 1_920_000 },
        { 3_000_000, 1_920_000 },
        { 6_000_000, 1_920_000 },
        { 912_000, 1_920_000 }, // up
        { 2_048_001, 1_920_000 }, // more places between two samples than it keeps
    };

    private static (float[] I, float[] Q) Tone(double hz, int rate, int count)
    {
        var (i, q) = (new float[count], new float[count]);
        for (var n = 0; n < count; n++)
        {
            var (sin, cos) = Math.SinCos(2 * Math.PI * (hz * n / rate % 1));
            (i[n], q[n]) = ((float)cos, (float)sin);
        }
        return (i, q);
    }

    private static (float[] I, float[] Q) Convert(RateConverter converter, float[] i, float[] q)
    {
        var (oi, oq) = (new float[converter.MaxOutput(i.Length)], new float[converter.MaxOutput(i.Length)]);
        var n = converter.Process(i, q, oi, oq);
        return (oi[..n], oq[..n]);
    }

    /// <summary>The level (1 is all of it) of a tone at a frequency, after the converter filled up.</summary>
    private static double LevelOf(float[] i, float[] q, double hz, int rate)
    {
        double re = 0, im = 0;
        const int from = 2000;
        for (var n = from; n < i.Length; n++)
        {
            var (sin, cos) = Math.SinCos(-2 * Math.PI * (hz * n / rate % 1));
            re += i[n] * cos - q[n] * sin;
            im += i[n] * sin + q[n] * cos;
        }
        return Math.Sqrt(re * re + im * im) / (i.Length - from);
    }

    [Theory]
    [MemberData(nameof(Rates))]
    public void A_tone_keeps_its_frequency_and_level(int from, int to)
    {
        var edge = RateConverter.Pass * Math.Min(from, to);
        foreach (var hz in new[] { -edge, -0.31 * edge, 1234, 0.6 * edge, edge })
        {
            var (i, q) = Tone(hz, from, from / 20);
            var (oi, oq) = Convert(new RateConverter(from, to), i, q);
            Assert.InRange(oi.Length, to / 20.0 - 2, to / 20.0 + 1);
            Assert.InRange(LevelOf(oi, oq, hz, to), 0.99, 1.01);
        }
    }

    [Theory]
    [MemberData(nameof(Rates))]
    public void What_lies_outside_does_not_fold_back_into_the_band(int from, int to)
    {
        if (from <= to) return;
        // The other half of the slope folds onto the slope; from here on it would land in the band.
        var (first, last) = ((1 - RateConverter.Pass) * to, from / 2.0);
        for (var part = 0.0; part <= 1; part += 0.25)
        {
            var (i, q) = Tone(first + part * (last - first), from, from / 40);
            var (oi, oq) = Convert(new RateConverter(from, to), i, q);
            var power = oi.Skip(2000).Zip(oq.Skip(2000), (a, b) => (double)a * a + b * b).Average();
            Assert.InRange(10 * Math.Log10(power + 1e-20), -200, -58);
        }
    }

    [Theory]
    [MemberData(nameof(Rates))]
    public void The_length_of_the_blocks_changes_nothing(int from, int to)
    {
        var (i, q) = Tone(200_000, from, from / 40);
        var (wholeI, wholeQ) = Convert(new RateConverter(from, to), i, q);
        var random = new Random(3);
        var converter = new RateConverter(from, to);
        var (partsI, partsQ) = (new List<float>(), new List<float>());
        for (var at = 0; at < i.Length;)
        {
            var n = Math.Min(random.Next(4) == 0 ? random.Next(3) : random.Next(20_000), i.Length - at);
            var (oi, oq) = Convert(converter, i[at..(at + n)], q[at..(at + n)]);
            partsI.AddRange(oi);
            partsQ.AddRange(oq);
            at += n;
        }
        Assert.Equal(wholeI, partsI);
        Assert.Equal(wholeQ, partsQ);
    }
}
