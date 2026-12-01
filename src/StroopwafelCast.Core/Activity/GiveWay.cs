using StroopwafelCast.Core.Playback;

namespace StroopwafelCast.Core.Activity;

/// <summary>When background work over the media (seek previews, intros and credits) slows down for people watching.</summary>
public static class GiveWay
{
    /// <summary>Someone watches a video or TV, or anything is being converted.</summary>
    public static bool Needed(ActivityTracker activity, TranscodeSlots slots) =>
        slots.Running > 0 || activity.Sessions().Any(s => !s.Paused && s.Kind is ActivityKind.Video or ActivityKind.Live);
}
