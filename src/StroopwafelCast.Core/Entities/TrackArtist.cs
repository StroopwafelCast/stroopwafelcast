namespace StroopwafelCast.Core.Entities;

/// <summary>
/// An artist a track names (<see cref="ItemKind.Track"/> → <see cref="ItemKind.Artist"/>): "Kings of Günter, Immer Hansi"
/// is two rows. Order 0 is the primary artist. An artist's "Appears on" comes from here.
/// </summary>
public sealed class TrackArtist
{
    public Guid TrackId { get; set; }
    public Guid ArtistId { get; set; }
    public int Order { get; set; }
}
