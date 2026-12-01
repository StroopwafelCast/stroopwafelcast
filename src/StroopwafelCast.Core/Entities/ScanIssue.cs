namespace StroopwafelCast.Core.Entities;

public enum ScanIssueKind
{
    /// <summary>A video below a series that has no season or episode number.</summary>
    Unparsed,

    /// <summary>A video with a season (from its folder) but no episode number.</summary>
    Unnumbered,

    Duplicate,
    OnlyExtras,
    EmptyFolder,
    MultipleVideos,
    YearMismatch,
    Unreadable,
    Offline,

    /// <summary>A playlist file in a music folder naming songs that aren't in the library.</summary>
    PlaylistIncomplete,

    /// <summary>Not stored: derived from files whose probe failed.</summary>
    ProbeFailed,

    /// <summary>Not stored: a movie or series TMDB was asked about but couldn't match.</summary>
    NoMatch,

    /// <summary>Not stored: numbered episodes of a matched series that TMDB doesn't list (one entry per season).</summary>
    EpisodesNotOnTmdb,
}

/// <summary>Something the scanner couldn't place cleanly; shown under Administration → Needs attention.</summary>
public sealed class ScanIssue
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid LibraryId { get; set; }
    public Guid LibraryFolderId { get; set; }

    /// <summary>The top-level entry this issue belongs to; issues are rewritten per entry. "" for the folder itself.</summary>
    public required string TopLevelPath { get; set; }

    public required string RelativePath { get; set; }
    public ScanIssueKind Kind { get; set; }
    public required string Message { get; set; }
    public Guid? ItemId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
