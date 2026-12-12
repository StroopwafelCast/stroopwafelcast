using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Core.Segments;

namespace StroopwafelCast.Tests.Segments;

public sealed class SegmentRulesTests
{
    private static readonly List<Chapter> Chapters = [new(0, "Opening"), new(300, null), new(1500, "End Credits")];

    [Fact]
    public void Only_credits_named_so_as_the_last_chapter_near_the_end_count()
    {
        Assert.Equal(new SegmentRange(1500, 1600), SegmentRules.CreditsFromChapters(Chapters, 1600));
        Assert.Null(SegmentRules.CreditsFromChapters(Chapters, 3000)); // halfway: not the end credits
        Assert.Null(SegmentRules.CreditsFromChapters([new(0, "Opening Credits"), new(100, "Story")], 1600));
        Assert.Equal(1450, SegmentRules.CreditsFromChapters([new(0, null), new(1450, "Aftiteling")], 1600)!.Start);
        Assert.Null(SegmentRules.CreditsFromChapters([new(1500, "Credits")], 1600)); // one chapter says nothing
    }

    [Fact]
    public void An_intro_chapter_is_named_so_early_on_and_as_long_as_an_intro()
    {
        Assert.Equal(new SegmentRange(95, 125),
            SegmentRules.IntroFromChapters([new(0, "Cold open"), new(95, "Opening Credits"), new(125, "Part 1"), new(2000, "Credits")], 2400));
        Assert.Equal(new SegmentRange(60, 150), SegmentRules.IntroFromChapters([new(0, null), new(60, "OP"), new(150, "A part")], 1440));
        Assert.Null(SegmentRules.IntroFromChapters([new(0, "Intro"), new(5, "Story")], 2400)); // a 5 s title card
        Assert.Null(SegmentRules.IntroFromChapters([new(0, "Prologue"), new(30, "Story")], 2400)); // a cold open isn't one
        Assert.Null(SegmentRules.IntroFromChapters([new(0, "Story"), new(1500, "Intro"), new(1530, "More")], 2400)); // not early
        Assert.Null(SegmentRules.IntroFromChapters([new(0, "Introduction to the case"), new(60, "Story")], 2400));
    }

    [Fact]
    public void Chapters_come_before_what_the_pass_found()
    {
        MediaSegment Stored(SegmentKind kind, double start, double end) => new()
        {
            Kind = kind, StartTicks = (long)(start * TimeSpan.TicksPerSecond), EndTicks = (long)(end * TimeSpan.TicksPerSecond),
        };
        var stored = new[] { Stored(SegmentKind.Intro, 200, 222), Stored(SegmentKind.Credits, 1490, 1600) };

        var resolved = SegmentRules.Resolve(Chapters, 1600, stored);
        Assert.Equal(new SegmentRange(200, 222), resolved.Intro); // "Opening" isn't an intro chapter here (it's 300 s)
        Assert.Equal(new SegmentRange(1500, 1600), resolved.Credits); // the chapter wins

        Assert.Equal(new FileSegments(new SegmentRange(200, 222), new SegmentRange(1490, 1600)), SegmentRules.Resolve([], 1600, stored));
        Assert.Equal(FileSegments.None, SegmentRules.Resolve([], 1600, []));
    }
}
