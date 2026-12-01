namespace StroopwafelCast.Core.Segments;

/// <summary>
/// End credits when the sound gives none (Silicon Valley ends each episode on another song): the final run of dark
/// keyframes, white text on black. Measured: Silicon Valley's, Psych's and Lucifer's credits are 85–100 % dark keyframe
/// after keyframe, with a brighter one now and then (a logo flash) and closing logos after them; within a second or a
/// few of where the shared sound says they start.
/// </summary>
public static class DarkCredits
{
    /// <summary>A keyframe this dark or darker (share of pixels with a luma of 24 or less) counts.</summary>
    public const int DarkPercent = 85;

    /// <summary>
    /// Brighter keyframes between dark ones may span this long (a logo flash). Measured from the first bright keyframe
    /// to the last, not between the dark ones: static credits have a keyframe every ~10 s (Silicon Valley).
    /// </summary>
    public const double MaxBrightGapSeconds = 8;

    /// <summary>The run must last this long, of at least <see cref="MinSamples"/> dark keyframes.</summary>
    public const double MinSeconds = 15;
    public const int MinSamples = 3;

    /// <summary>The run must end this close to the end (closing logos may follow it).</summary>
    public const double EndSlackSeconds = 30;

    /// <summary>Where the credits start (the run's first dark keyframe), or null.</summary>
    public static double? Find(IReadOnlyList<DarkSample> samples, double duration)
    {
        var last = -1;
        for (var i = samples.Count - 1; i >= 0; i--)
            if (samples[i].Black >= DarkPercent)
            {
                last = i;
                break;
            }
        if (last < 0 || samples[last].Time < duration - EndSlackSeconds) return null;

        var first = last;
        var count = 1;
        double? brightSince = null; // the latest of the brighter keyframes before the run (walking back)
        for (var i = last - 1; i >= 0; i--)
        {
            if (samples[i].Black < DarkPercent)
            {
                brightSince ??= samples[i].Time;
                if (brightSince - samples[i].Time > MaxBrightGapSeconds) break; // a scene, not a flash: the run starts after it
                continue;
            }
            first = i;
            count++;
            brightSince = null;
        }
        return count >= MinSamples && samples[last].Time - samples[first].Time >= MinSeconds ? samples[first].Time : null;
    }

    /// <summary>
    /// Keyframes this dark lead into the sound's credits. Text on black reads 91–100 % (with a dip now and then to the high
    /// 80s); Spider-Noir S01E03's last shot, a dark close-up, 79–89 %, and Chernobyl's fading one 76–92 %.
    /// </summary>
    public const int LeadPercent = 90;

    /// <summary>
    /// Dark keyframes leading in at most this far apart; brighter ones between them are bridged (Spider-Noir's studio
    /// logo). Farther apart, what's between them is unknown (Tulsa King has 31 s without a keyframe over its last scene).
    /// </summary>
    public const double LeadGapSeconds = 12;

    /// <summary>
    /// A lead this much longer than the sound's credits moves their start. Less is the last shot fading out (Chernobyl:
    /// 19 s), where the sound's start is the better one.
    /// </summary>
    public const double MinLeadSeconds = 30;

    /// <summary>How far before the sound's credits a lead is looked for (the dark keyframes are read from there).</summary>
    public const double MaxLeadSeconds = 300;

    /// <summary>
    /// Where credits the sound found at <paramref name="soundStart"/> really start, when the episodes share only their end:
    /// Spider-Noir's credits roll for five minutes over each episode's own music, and only the last two and a half (the
    /// studio logo and the dubbing credits) sound alike, so Up next came halfway through them. The run of dark keyframes
    /// leading into the sound's start, when it's at least <see cref="MinLeadSeconds"/> long; else null.
    /// </summary>
    public static double? Lead(IReadOnlyList<DarkSample> samples, double soundStart)
    {
        var start = soundStart;
        for (var i = samples.Count - 1; i >= 0; i--)
        {
            var sample = samples[i];
            if (sample.Time >= soundStart) continue;
            if (start - sample.Time > LeadGapSeconds) break;
            if (sample.Black >= LeadPercent) start = sample.Time;
        }
        return soundStart - start >= MinLeadSeconds ? start : null;
    }
}
