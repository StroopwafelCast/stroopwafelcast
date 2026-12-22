namespace StroopwafelCast.Core.Entities;

/// <summary>
/// A song someone played that ListenBrainz does not have yet (docs/listenbrainz.md). It has the song's own text, so it
/// can be sent after the song is gone; the row goes when it is sent.
/// </summary>
public sealed class PendingListen
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }

    /// <summary>When the song started.</summary>
    public DateTime PlayedAt { get; set; }
    public required string Artist { get; set; }
    public required string Title { get; set; }

    /// <summary>Null for a single, which is its own album here.</summary>
    public string? Album { get; set; }
    public int? TrackNumber { get; set; }
    public long? DurationMs { get; set; }
}
