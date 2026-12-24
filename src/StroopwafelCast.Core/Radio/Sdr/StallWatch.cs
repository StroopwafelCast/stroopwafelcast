namespace StroopwafelCast.Core.Radio.Sdr;

/// <summary>
/// Notices a stick that says it's reading but sends nothing: a command that failed while it was set can leave it that way. Setting it
/// again helps, so that's tried a few times before it counts as gone.
/// </summary>
public sealed class StallWatch(TimeProvider time)
{
    public static readonly TimeSpan Quiet = TimeSpan.FromSeconds(1);
    public const int Tries = 3;

    public enum Step
    {
        Fine,
        Restart,
        GiveUp,
    }

    private long _last = time.GetTimestamp();
    private int _restarts;

    /// <summary>The stick starts reading (again).</summary>
    public void Started() => Volatile.Write(ref _last, time.GetTimestamp());

    /// <summary>Samples came in.</summary>
    public void Heard()
    {
        Volatile.Write(ref _last, time.GetTimestamp());
        if (Volatile.Read(ref _restarts) != 0) Volatile.Write(ref _restarts, 0);
    }

    /// <summary>What to do now, while the stick should be reading.</summary>
    public Step Check()
    {
        if (time.GetElapsedTime(Volatile.Read(ref _last)) < Quiet) return Step.Fine;
        return Interlocked.Increment(ref _restarts) > Tries ? Step.GiveUp : Step.Restart;
    }
}
