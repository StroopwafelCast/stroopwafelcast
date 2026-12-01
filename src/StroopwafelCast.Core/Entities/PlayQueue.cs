namespace StroopwafelCast.Core.Entities;

/// <summary>
/// A person's play queue as a music app last saved it (the Subsonic API's savePlayQueue), so another app or device
/// carries on where they left off: the songs in order, the one playing and where in it.
/// </summary>
public sealed class PlayQueue
{
    public Guid UserId { get; set; }
    public List<Guid> TrackIds { get; set; } = [];
    public Guid? CurrentId { get; set; }
    public long PositionMs { get; set; }

    /// <summary>The app that saved it (Subsonic's <c>c</c>).</summary>
    public string? Client { get; set; }
    public DateTime ChangedAt { get; set; } = DateTime.UtcNow;
}
