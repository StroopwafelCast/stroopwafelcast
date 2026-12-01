using System.Text.RegularExpressions;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Probing;

namespace StroopwafelCast.Core.Segments;

/// <summary>A stretch of a file, in file-relative seconds.</summary>
public sealed record SegmentRange(double Start, double End);

/// <summary>An episode's intro and end credits, as far as they're known.</summary>
public sealed record FileSegments(SegmentRange? Intro, SegmentRange? Credits)
{
    public static readonly FileSegments None = new(null, null);
}

/// <summary>
/// The one rule for a file's intro and credits, used by the player's endpoint and by progress (played at the credits):
/// chapters named so come first (whoever authored them knew), then what the background pass found (shared sound, then
/// dark frames).
/// </summary>
public static partial class SegmentRules
{
    /// <summary>An intro chapter is at least this long (the user's call, 2026-11-23: shorter title cards get no button) and at most 3 minutes.</summary>
    public const double MinIntroSeconds = 10;
    public const double MaxIntroSeconds = 180;

    /// <summary>
    /// End credits from chapters: the last chapter, named like credits (English, Dutch, French, German), in the last 15 %.
    /// An "Opening Credits" chapter elsewhere isn't the end.
    /// </summary>
    public static SegmentRange? CreditsFromChapters(IReadOnlyList<Chapter> chapters, double duration)
    {
        if (chapters.Count < 2 || duration <= 0) return null;
        var last = chapters[^1];
        if (last.Title is not { } title || !CreditsName().IsMatch(title)) return null;
        return last.Start >= duration * 0.85 ? new SegmentRange(last.Start, duration) : null;
    }

    /// <summary>The intro from chapters: one named like an intro or opening, in the first quarter, 10 s to 3 minutes long.</summary>
    public static SegmentRange? IntroFromChapters(IReadOnlyList<Chapter> chapters, double duration)
    {
        if (chapters.Count < 2 || duration <= 0) return null;
        for (var i = 0; i < chapters.Count - 1; i++)
        {
            var c = chapters[i];
            if (c.Title is not { } title || !IntroName().IsMatch(title) || c.Start > duration * 0.25) continue;
            var length = chapters[i + 1].Start - c.Start;
            if (length is >= MinIntroSeconds and <= MaxIntroSeconds) return new SegmentRange(c.Start, chapters[i + 1].Start);
        }
        return null;
    }

    /// <summary>A file's intro and credits: chapters first, then the stored ones (one of each kind).</summary>
    public static FileSegments Resolve(IReadOnlyList<Chapter> chapters, double duration, IEnumerable<MediaSegment> stored)
    {
        var list = stored as IReadOnlyCollection<MediaSegment> ?? stored.ToList();
        SegmentRange? Stored(SegmentKind kind) => list.Where(s => s.Kind == kind)
            .Select(s => new SegmentRange(s.StartTicks / (double)TimeSpan.TicksPerSecond, s.EndTicks / (double)TimeSpan.TicksPerSecond))
            .FirstOrDefault();
        return new FileSegments(IntroFromChapters(chapters, duration) ?? Stored(SegmentKind.Intro),
            CreditsFromChapters(chapters, duration) ?? Stored(SegmentKind.Credits));
    }

    [GeneratedRegex(@"\b(end ?)?credits\b|aftiteling|g[ée]n[ée]rique|abspann|end titles", RegexOptions.IgnoreCase)]
    private static partial Regex CreditsName();

    [GeneratedRegex(@"^\s*(intro|opening( (credits|titles|theme|song))?|title sequence|main titles?|op|g[ée]n[ée]rique( de d[ée]but| d'ouverture)?|vorspann|begintune|titelsong)\s*$",
        RegexOptions.IgnoreCase)]
    private static partial Regex IntroName();
}
