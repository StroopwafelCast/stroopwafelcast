namespace StroopwafelCast.Core.Entities;

/// <summary>
/// One user's state for one movie or episode (played, favourite; resume position from M4). A series' or season's
/// played state isn't stored: it's derived from its episodes. Favourites and the subtitle choice can also be on a series.
/// </summary>
public sealed class UserItemData
{
    public Guid UserId { get; set; }
    public Guid ItemId { get; set; }

    public bool Played { get; set; }
    public int PlayCount { get; set; }
    public DateTime? LastPlayedAt { get; set; }

    /// <summary>Resume position (M4). Reset when the item is marked played or unplayed.</summary>
    public long PositionTicks { get; set; }

    /// <summary>
    /// When the watch state (played, unplayed, the resume point) last changed, by the server's clock: a phone's late
    /// report of something older is ignored (docs/playback.md, "Progress"). Favourites and music plays leave it.
    /// </summary>
    public DateTime? WatchChangedAt { get; set; }

    public bool IsFavorite { get; set; }

    /// <summary>
    /// A DVD's player state when a title was last left (M14, JSON written by the browser's DVD virtual machine:
    /// registers and where to resume), so the disc's own Resume works on the next visit. Never queried.
    /// </summary>
    public string? DiscState { get; set; }

    /// <summary>
    /// On a series: the subtitles last picked in one of its episodes (JSON of the API's <c>SubtitleChoice</c>, written
    /// by the player), so its next episodes start with the same. Never queried.
    /// </summary>
    public string? SubtitleChoice { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
