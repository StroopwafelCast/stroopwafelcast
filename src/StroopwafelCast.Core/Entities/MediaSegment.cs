namespace StroopwafelCast.Core.Entities;

public enum SegmentKind
{
    Intro,
    Credits,
}

/// <summary>How a segment was found: audio a season's episodes share, or a run of dark frames at the end.</summary>
public enum SegmentSource
{
    Audio,
    Dark,
}

/// <summary>
/// An episode's intro or end credits as the background pass found them (<see cref="Segments.SegmentService"/>), in
/// file-relative ticks like every playback time. At most one of each kind per file. Chapters named like an intro or credits
/// aren't stored: <see cref="Segments.SegmentRules.Resolve"/> reads them from the file and puts them first.
/// </summary>
public sealed class MediaSegment
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid MediaFileId { get; set; }
    public SegmentKind Kind { get; set; }
    public long StartTicks { get; set; }
    public long EndTicks { get; set; }
    public SegmentSource Source { get; set; }
}
