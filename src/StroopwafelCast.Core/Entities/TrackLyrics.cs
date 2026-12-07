namespace StroopwafelCast.Core.Entities;

public enum LyricsState
{
    /// <summary>Lyrics were found (or chosen): <see cref="TrackLyrics.Synced"/> and/or <see cref="TrackLyrics.Plain"/>.</summary>
    Found,

    /// <summary>LRCLIB had nothing (asked again after <c>RefreshDays</c>), or an admin chose No lyrics.</summary>
    NotFound,

    /// <summary>LRCLIB says the song has no words.</summary>
    Instrumental,
}

/// <summary>
/// A song's lyrics from LRCLIB, or an admin's choice. Lyrics in the file or in a <c>.lrc</c> next to it are read when
/// asked for and never stored here.
/// </summary>
public sealed class TrackLyrics
{
    public Guid ItemId { get; set; }
    public LyricsState State { get; set; }

    /// <summary>An admin chose these (a search result, or No lyrics): they win over everything and are never looked up again.</summary>
    public bool Chosen { get; set; }

    public long? LrclibId { get; set; }

    /// <summary>LRC text: lines with their times.</summary>
    public string? Synced { get; set; }

    public string? Plain { get; set; }
    public DateTime CheckedAt { get; set; } = DateTime.UtcNow;
}
