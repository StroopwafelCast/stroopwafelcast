using System.Runtime.InteropServices;
using StroopwafelCast.Core.Radio.Dab;

namespace StroopwafelCast.Tests.Radio.Dab;

/// <summary>What a station sounds like when units get lost.</summary>
public sealed class DabSoundTests
{
    private static double Level(ReadOnlySpan<short> samples)
    {
        double sum = 0;
        foreach (var s in samples) sum += (double)s * s;
        return Math.Sqrt(sum / samples.Length);
    }

    /// <summary>The level of each unit of a steady tone with some units lost (1 = as without a loss).</summary>
    private static double[] Units(params int[] lost) => [.. Levels(lost).Zip(Levels([]), (l, usual) => usual == 0 ? 0 : l / usual)];

    private static double[] Levels(int[] lost)
    {
        DabListener.NeedsSound();
        var format = new DabSoundFormat(48000, false, true, false);
        var tone = new AacTone(format, (440, 880));
        using var sound = new DabSound();
        var pcm = new List<byte>();
        var unit = new byte[200];
        for (var n = 0; n < 40; n++)
        {
            tone.Next(unit);
            sound.Decode(format, lost.Contains(n) ? default : unit, pcm);
        }
        var samples = MemoryMarshal.Cast<byte, short>(CollectionsMarshal.AsSpan(pcm)).ToArray();
        Assert.Equal(40 * 2 * 960, samples.Length);
        return [.. samples.Chunk(2 * 960).Select(u => Level(u))];
    }

    [Fact]
    public void One_lost_unit_leaves_no_hole()
    {
        var levels = Units(20);
        Assert.InRange(levels[20], 0.6, 1.1);
        Assert.All(levels[22..], l => Assert.InRange(l, 0.97, 1.03));
    }

    [Fact]
    public void More_lost_units_fade_to_silence_and_the_sound_comes_back()
    {
        var levels = Units([.. Enumerable.Range(20, 8)]);
        Assert.True(levels[20] > levels[21] && levels[21] > levels[22], string.Join(" ", levels[20..23]));
        Assert.All(levels[23..28], l => Assert.Equal(0, l));
        Assert.All(levels[30..], l => Assert.InRange(l, 0.97, 1.03));
    }

    [Fact]
    public void Nothing_before_the_first_unit_is_silence()
    {
        var levels = Units(0, 1, 2);
        Assert.All(levels[..3], l => Assert.Equal(0, l));
        Assert.InRange(levels[5], 0.97, 1.03);
    }

    // ---- The high tones after a loss ----

    private const int UnitSize = 1920;

    /// <summary>A low tone, with high noise at <paramref name="high"/> for each unit, through the guard.</summary>
    private static (short[] In, short[] Out) Guard(int units, Func<int, double> high, params int[] lost)
    {
        var guard = new HighToneGuard(new DabSoundFormat(48000, true, true, false));
        var random = new Random(3);
        var input = new short[units * UnitSize * 2];
        var output = new short[input.Length];
        for (var u = 0; u < units; u++)
        {
            var unit = input.AsSpan(u * UnitSize * 2, UnitSize * 2);
            for (var n = 0; n < UnitSize; n++)
            {
                var t = (u * UnitSize + n) / 48000.0;
                var noise = high(u) * (random.NextDouble() - 0.5) * Math.Sin(2 * Math.PI * 12000 * t + 0.5);
                unit[2 * n] = (short)(4000 * Math.Sin(2 * Math.PI * 500 * t) + noise);
                unit[2 * n + 1] = (short)(4000 * Math.Sin(2 * Math.PI * 700 * t) - noise);
            }
            unit.CopyTo(output.AsSpan(u * UnitSize * 2));
            guard.Process(output.AsSpan(u * UnitSize * 2, UnitSize * 2), lost.Contains(u));
        }
        return (input, output);
    }

    /// <summary>What a unit has above the low tones: the difference of neighbours, twice.</summary>
    private static double High(short[] samples, int unit)
    {
        double sum = 0;
        for (var n = 2; n < UnitSize; n++)
        {
            var at = (unit * UnitSize + n) * 2;
            var d = samples[at] - 2.0 * samples[at - 2] + samples[at - 4];
            sum += d * d;
        }
        return Math.Sqrt(sum / UnitSize);
    }

    /// <summary>How strong a unit's low tone on the left is: 500 Hz fits 20 times.</summary>
    private static double Low(short[] samples, int unit)
    {
        var (real, imaginary) = (0.0, 0.0);
        for (var n = 0; n < UnitSize; n++)
        {
            var (sin, cos) = Math.SinCos(2 * Math.PI * 500 * n / 48000);
            real += cos * samples[(unit * UnitSize + n) * 2];
            imaginary += sin * samples[(unit * UnitSize + n) * 2];
        }
        return 2 * Math.Sqrt(real * real + imaginary * imaginary) / UnitSize;
    }

    [Fact]
    public void Without_a_loss_the_sound_stays_as_it_is()
    {
        var (before, after) = Guard(40, u => u < 20 ? 2000 : 20000); // even when it gets ten times louder
        var late = HighToneGuard.Delay * 2;
        Assert.Equal(before[..^late], after[late..]);
    }

    [Fact]
    public void After_a_loss_the_high_tones_get_no_louder_than_they_were()
    {
        var (before, after) = Guard(80, u => u is > 30 and < 50 ? 20000 : 2000, lost: 31);
        var usual = High(after, 20);
        for (var u = 31; u < 50; u++)
        {
            Assert.True(High(before, u) > 8 * usual);
            Assert.InRange(High(after, u), 0, 3 * usual);
        }
        // The low tone doesn't suffer, and a second later everything is as it was.
        Assert.InRange(Low(after, 40), 3950, 4050);
        var late = HighToneGuard.Delay * 2;
        Assert.Equal(before[(60 * UnitSize * 2)..^late], after[(60 * UnitSize * 2 + late)..]);
    }
}
