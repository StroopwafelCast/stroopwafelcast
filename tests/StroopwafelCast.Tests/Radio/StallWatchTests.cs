using StroopwafelCast.Core.Radio.Sdr;

namespace StroopwafelCast.Tests.Radio;

public class StallWatchTests
{
    private sealed class Clock : TimeProvider
    {
        private long _now;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _now;
        public void Pass(int milliseconds) => _now += milliseconds;
    }

    [Fact]
    public void A_stick_that_sends_is_fine()
    {
        var clock = new Clock();
        var watch = new StallWatch(clock);
        for (var i = 0; i < 50; i++)
        {
            clock.Pass(500);
            Assert.Equal(StallWatch.Step.Fine, watch.Check());
            watch.Heard();
        }
    }

    [Fact]
    public void A_silent_stick_starts_again_and_then_counts_as_gone()
    {
        var clock = new Clock();
        var watch = new StallWatch(clock);
        for (var i = 0; i < StallWatch.Tries; i++)
        {
            clock.Pass(500);
            Assert.Equal(StallWatch.Step.Fine, watch.Check());
            clock.Pass(500);
            Assert.Equal(StallWatch.Step.Restart, watch.Check());
            watch.Started();
        }
        clock.Pass(1000);
        Assert.Equal(StallWatch.Step.GiveUp, watch.Check());
    }

    [Fact]
    public void Samples_after_a_restart_give_all_tries_back()
    {
        var clock = new Clock();
        var watch = new StallWatch(clock);
        for (var i = 0; i < 3 * StallWatch.Tries; i++)
        {
            clock.Pass(1000);
            Assert.Equal(StallWatch.Step.Restart, watch.Check());
            watch.Started();
            clock.Pass(100);
            watch.Heard();
        }
    }
}
