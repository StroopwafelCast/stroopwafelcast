namespace StroopwafelCast.Core.Entities;

/// <summary>
/// Films that belong together: a TMDB collection ("Star Wars Collection", from the films' TMDB data; its overview and
/// how many films it has come from TMDB on the first visit of its page, <see cref="Metadata.CollectionDetailsService"/>)
/// or one an admin made ("Christmas"). Its films are <see cref="CollectionItem"/>s. See <c>CollectionRules</c> for when
/// one shows and when it goes.
/// </summary>
public sealed class Collection
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>TMDB's collection; null for one an admin made ("Christmas").</summary>
    public int? TmdbId { get; set; }
    public required string Name { get; set; }

    /// <summary>Renamed by an admin: TMDB's name no longer replaces it.</summary>
    public bool NameLocked { get; set; }

    /// <summary>The name for search (<see cref="Naming.SearchText"/>); kept up to date by <c>StroopwafelCastDbContext.SaveChanges</c>.</summary>
    public string SearchName { get; set; } = "";

    public string? Overview { get; set; }

    /// <summary>Written by an admin: TMDB's overview no longer replaces it.</summary>
    public bool OverviewLocked { get; set; }

    /// <summary>How many films TMDB counts in it (the page says "3 of 9").</summary>
    public int? PartCount { get; set; }

    /// <summary>The poster and backdrop: <see cref="Artwork"/> rows owned by this collection.</summary>
    public Guid? PosterImageId { get; set; }

    public string? PosterImageHash { get; set; }
    public Guid? BackdropImageId { get; set; }
    public string? BackdropImageHash { get; set; }

    public DateTime? DetailsRefreshedAt { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public enum CollectionSource
{
    /// <summary>Put there by the metadata pass (the film's TMDB collection, when its library adds them automatically).</summary>
    Auto,

    /// <summary>Added by an admin.</summary>
    Manual,
}

/// <summary>
/// A film in a collection. A film can be in several. An admin taking a film out of its TMDB collection leaves the row
/// with <see cref="Removed"/> set, so the metadata pass doesn't put it back.
/// </summary>
public sealed class CollectionItem
{
    public Guid CollectionId { get; set; }
    public Guid ItemId { get; set; }
    public CollectionSource Source { get; set; }
    public bool Removed { get; set; }
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}
