using StroopwafelCast.Core.Radio.Fm;
using Xunit;

namespace StroopwafelCast.Tests.Radio;

public sealed class FmMonoTests
{
    /// <summary>Without a stereo pilot the search for it must not end on the sound itself (it did within seconds).</summary>
    [Fact]
    public void A_mono_station_stays_mono()
    {
        var receiver = new FmReceiver(0, 1_920_000);
        var random = new Random(7);
        var pcm = new List<byte>();
        var i = new float[24_000]; // 0.1 s
        var q = new float[24_000];
        double phase = 0;
        long n = 0;
        for (var block = 0; block < 150; block++)
        {
            for (var k = 0; k < i.Length; k++, n++)
            {
                var t = (double)n / FmReceiver.MpxRate;
                var sound = 0.6 * Math.Sin(2 * Math.PI * 90 * t) + 0.25 * Math.Sin(2 * Math.PI * 700 * t) * Math.Sin(2 * Math.PI * 3 * t);
                phase += 2 * Math.PI * 75_000 / FmReceiver.MpxRate * sound;
                i[k] = (float)(Math.Cos(phase) + 0.05 * (random.NextDouble() - 0.5));
                q[k] = (float)(Math.Sin(phase) + 0.05 * (random.NextDouble() - 0.5));
            }
            receiver.ProcessBaseband(i, q, pcm);
            Assert.False(receiver.Stereo, $"stereo after {(block + 1) / 10.0} s");
        }
        for (var k = 0; k < pcm.Count; k += 4) Assert.True(pcm[k] == pcm[k + 2] && pcm[k + 1] == pcm[k + 3]);
    }
}
