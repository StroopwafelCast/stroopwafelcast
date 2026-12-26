using StroopwafelCast.Core.Radio.Sdr;

namespace StroopwafelCast.Tests.Radio;

public sealed class GainControlTests
{
    /// <summary>A device: its noise, what one step does, and where it clips.</summary>
    private static double Rms(double signalDb, int step, double dbPerStep) => Math.Min(0.7, Math.Sqrt(1e-6 + Math.Pow(10, (signalDb + step * dbPerStep) / 10)));

    [Theory]
    [InlineData(28, 1.7)] // an RTL-SDR
    [InlineData(21, 2.5)] // an Airspy
    [InlineData(8, 6)]
    [InlineData(76, 1)] // a LimeSDR
    public void It_settles_in_a_few_steps(int last, double dbPerStep)
    {
        for (var signal = -60; signal <= 0; signal += 3)
        {
            var gain = new GainControl(last);
            var changes = 0;
            while (gain.Update(Rms(signal, gain.Step, dbPerStep))) Assert.True(++changes <= 12, $"{signal} dB: still changing at step {gain.Step}");
            var rms = Rms(signal, gain.Step, dbPerStep);
            Assert.True(rms is >= GainControl.Low and <= GainControl.High || gain.Step == last || gain.Step == 0, $"{signal} dB: {rms:0.000} at step {gain.Step}");
        }
    }

    [Fact]
    public void A_signal_that_changes_a_little_changes_nothing()
    {
        var gain = new GainControl(28);
        while (gain.Update(Rms(-45, gain.Step, 1.7))) { }
        var step = gain.Step;
        foreach (var fade in new[] { -4, 3, -3, 4 }) Assert.False(gain.Update(Rms(-45 + fade, gain.Step, 1.7)));
        Assert.Equal(step, gain.Step);
    }

    [Fact]
    public void For_FM_it_only_goes_down()
    {
        var gain = new GainControl(28) { Up = false };
        Assert.Equal(17, gain.Step); // 30 dB on an RTL-SDR
        Assert.False(gain.Update(0.001));
        Assert.True(gain.Update(0.5));
        Assert.InRange(gain.Step, 9, 16);
    }

    [Fact]
    public void A_device_without_steps_stays_as_it_is()
    {
        var gain = new GainControl(0);
        Assert.False(gain.Update(0.7));
        Assert.False(gain.Update(0));
        Assert.Equal(0, gain.Step);
    }
}
