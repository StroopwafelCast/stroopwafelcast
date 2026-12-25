namespace StroopwafelCast.Core.Radio.Sdr;

/// <summary>
/// Finds the gain step of a device without an automatic gain that we can use: strong enough to use its bits, without
/// clipping. How much a step does differs between devices, so it learns that from its own steps.
/// </summary>
public sealed class GainControl
{
    // RMS of I and of Q, of 1. Between the first and the last it leaves the gain alone: a step costs a click.
    public const double Low = 0.07, Aim = 0.15, High = 0.3;

    private const int MostAtOnce = 8;

    private readonly int _last;
    private double _dbPerStep = 2;
    private (int Step, double Rms)? _before;

    /// <param name="last">The highest step; they count from 0.</param>
    public GainControl(int last)
    {
        _last = Math.Max(0, last);
        Step = Middle;
    }

    /// <summary>Where it starts, and what suits FM: about 30 dB on an RTL-SDR.</summary>
    public int Middle => (int)Math.Round(_last * 0.6);

    public int Step { get; private set; }

    /// <summary>Up when the signal is too weak too. Without it (FM) the gain only goes down, when the signal clips.</summary>
    public bool Up { get; set; } = true;

    public void Set(int step)
    {
        Step = Math.Clamp(step, 0, _last);
        _before = null;
    }

    /// <summary>What a measurement at the current step says; true when there is a new step.</summary>
    public bool Update(double rms)
    {
        rms = Math.Max(rms, 1e-6);
        if (_before is { } b && b.Step != Step)
            _dbPerStep = Math.Clamp(20 * Math.Log10(rms / b.Rms) / (Step - b.Step), 1, 12);
        _before = null;
        if (rms is >= Low and <= High || (rms < Low && !Up)) return false;
        var steps = Math.Clamp((int)Math.Round(20 * Math.Log10(Aim / rms) / _dbPerStep), -MostAtOnce, MostAtOnce);
        if (steps == 0) steps = rms < Aim ? 1 : -1;
        var next = Math.Clamp(Step + steps, 0, _last);
        if (next == Step) return false;
        _before = (Step, rms);
        Step = next;
        return true;
    }
}
