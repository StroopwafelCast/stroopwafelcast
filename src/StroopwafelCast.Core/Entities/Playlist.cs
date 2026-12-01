namespace StroopwafelCast.Core.Entities;

/// <summary>
/// A list of songs. Someone's own (<see cref="OwnerId"/>; <see cref="Shared"/> lets everyone play it, only its owner
/// edits it), or one of the music folder's .m3u files (<see cref="LibraryFolderId"/> + <see cref="RelativePath"/>, no
/// owner): read-only, everyone's, rebuilt by every scan.
/// </summary>
public sealed class Playlist
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid? OwnerId { get; set; }
    public required string Name { get; set; }
    public bool Shared { get; set; }

    /// <summary>A folder playlist: the .m3u file it's read from.</summary>
    public Guid? LibraryFolderId { get; set; }

    public string? RelativePath { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>A song in a playlist, at a place (0..n). A song that leaves the library leaves its playlists.</summary>
public sealed class PlaylistEntry
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid PlaylistId { get; set; }
    public Guid TrackId { get; set; }
    public int Position { get; set; }
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}
