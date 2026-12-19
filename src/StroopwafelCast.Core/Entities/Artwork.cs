using StroopwafelCast.Core.Scanning;

namespace StroopwafelCast.Core.Entities;

public enum ArtworkSource
{
    Local,
    Tmdb,
    Remote,

    /// <summary>An image StroopwafelCast keeps itself, in data/images (a DAB+ station's logo from its slideshow): <c>RelativePath</c> under it.</summary>
    Stored,

    /// <summary>
    /// The picture in an audio file's tags (an album's cover): <c>LibraryFolderId</c> + <c>RelativePath</c> are the audio
    /// file, read when the image is rendered. Nothing is copied out of the media folder.
    /// </summary>
    Embedded,

    /// <summary>
    /// A frame of an episode's own video, when it has no picture: <c>LibraryFolderId</c> + <c>RelativePath</c> are the
    /// video, read when the image is rendered. Any other picture wins.
    /// </summary>
    Frame,
}

/// <summary>
/// An image of an item, a person or a live channel. Local images are read from the media folder on request; TMDB and
/// other remote images (channel logos) are downloaded into the data directory on first use; stored ones (DAB+ station
/// logos) were saved there when they came in. All are cached resized.
/// </summary>
public sealed class Artwork
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>Exactly one of ItemId, PersonId, ChannelId, RadioStationId and CollectionId is set.</summary>
    public Guid? ItemId { get; set; }

    public Guid? PersonId { get; set; }
    public Guid? ChannelId { get; set; }
    public Guid? RadioStationId { get; set; }
    public Guid? CollectionId { get; set; }
    public ArtKind Kind { get; set; }
    public int SortOrder { get; set; }
    public ArtworkSource Source { get; set; }

    /// <summary>Local images: the folder and the path relative to it. Stored images: the path under data/images.</summary>
    public Guid? LibraryFolderId { get; set; }

    public string? RelativePath { get; set; }

    /// <summary>TMDB images: the file path ("/abc.jpg") and the image's language (null = no text).</summary>
    public string? RemotePath { get; set; }

    /// <summary>Remote images (channel logos): the full URL.</summary>
    public string? RemoteUrl { get; set; }

    public string? Language { get; set; }
    public long Size { get; set; }
    public DateTime ModifiedAt { get; set; }

    /// <summary>8 hex characters of the source identity, size and mtime: part of the image URL, so changed art busts caches.</summary>
    public required string Hash { get; set; }

    public int? Width { get; set; }
    public int? Height { get; set; }
}
