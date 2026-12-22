using StroopwafelCast.Core.Naming;

namespace StroopwafelCast.Core.Entities;

public enum ItemKind
{
    Movie,
    Series,
    Season,
    Episode,
    Extra,

    /// <summary>A TV recording (<see cref="Entities.Recording"/>), in the Recordings library.</summary>
    Recording,

    /// <summary>Music: an artist (an album artist, or someone a track names). Not tied to a folder.</summary>
    Artist,

    /// <summary>Music: an album, a single or a compilation. ParentId is its album artist.</summary>
    Album,

    /// <summary>Music: a song, with one file. ParentId is its album; its artists are <see cref="TrackArtist"/> rows.</summary>
    Track,
}

public enum MetadataSource
{
    None,
    Nfo,
    Tmdb,
    Manual,
}

/// <summary>Whether an item is tied to a TMDB/IMDb entry. NFO ids and automatic matches count as Matched; Identify sets Manual.</summary>
public enum MatchState
{
    Unmatched,
    Matched,
    Manual,
}

/// <summary>
/// A movie, series, season, episode or extra. One table with a <see cref="Kind"/> column (no TPH), so shared columns
/// such as SeasonNumber stay single columns.
/// </summary>
public sealed class MediaItem
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public ItemKind Kind { get; set; }
    public Guid LibraryId { get; set; }

    /// <summary>Season → series, episode → season, extra → movie, series or season, album → album artist, track → album.</summary>
    public Guid? ParentId { get; set; }

    public Guid? SeriesId { get; set; }

    /// <summary>Folder of a movie or series (null for loose movie files, seasons and episodes).</summary>
    public Guid? LibraryFolderId { get; set; }

    public string? RelativePath { get; set; }

    public required string Title { get; set; }
    public string? OriginalTitle { get; set; }
    public required string SortTitle { get; set; }
    /// <summary>What search matches against (<see cref="Naming.SearchText.ForItem"/>); recomputed by <c>StroopwafelCastDbContext.SaveChanges</c>.</summary>
    public required string SearchTitle { get; set; }
    public string? Overview { get; set; }
    public string? Tagline { get; set; }

    public int? Year { get; set; }

    /// <summary>A second year when folder and file disagree (Leon 1974 vs 1994); used for the TMDB search later.</summary>
    public int? AltYear { get; set; }

    public DateOnly? PremiereDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public string? Status { get; set; }
    public long? RuntimeTicks { get; set; }
    public double? CommunityRating { get; set; }
    public string? OfficialRating { get; set; }

    /// <summary>Films and shows: the minimum age an admin chose, over the rating's; scans and TMDB never touch it.</summary>
    public int? ChosenAge { get; set; }

    /// <summary>
    /// The minimum age people with an age limit are held to: <see cref="ChosenAge"/>, else the rating's; a season's,
    /// episode's or extra's is its film's or show's. Null: no rating. Kept by <see cref="Metadata.AgeRatings.SyncAsync"/>.
    /// </summary>
    public int? MinAge { get; set; }
    public List<string> Genres { get; set; } = [];
    public List<string> Studios { get; set; } = [];

    public int? SeasonNumber { get; set; }

    /// <summary>Null for an episode = unnumbered (sorted after the numbered ones).</summary>
    public int? EpisodeNumber { get; set; }

    public int? EpisodeNumberEnd { get; set; }
    public ExtraType? ExtraType { get; set; }

    /// <summary>Music: a track's number on its disc.</summary>
    public int? TrackNumber { get; set; }

    /// <summary>Music: a track's disc (null = the only one).</summary>
    public int? DiscNumber { get; set; }

    /// <summary>Music: what an album is (<see cref="Music.AlbumType"/>), and for an artist or a track, nothing.</summary>
    public Music.AlbumType? AlbumType { get; set; }

    /// <summary>Music: the MusicBrainz artist (an artist) or release group (an album) it was matched to.</summary>
    public string? MusicBrainzId { get; set; }

    /// <summary>Music: an artist's country (ISO 3166-1, "NL").</summary>
    public string? Country { get; set; }

    /// <summary>Music: the year an artist stopped (a group split, a person died); <see cref="Year"/> is when they began.</summary>
    public int? EndYear { get; set; }

    /// <summary>Music: an artist's other names on MusicBrainz (JSON list): spellings here that are one of them merge into it.</summary>
    public string? AliasesJson { get; set; }

    /// <summary>Where <see cref="Overview"/> comes from (an artist's Wikipedia page): shown as its source.</summary>
    public string? InfoUrl { get; set; }

    public int? TmdbId { get; set; }
    public string? ImdbId { get; set; }
    public int? TvdbId { get; set; }

    /// <summary>The TMDB collection TMDB says a movie belongs to (whether or not it's in it here: see <see cref="CollectionItem"/>).</summary>
    public int? TmdbCollectionId { get; set; }

    /// <summary>Series: the TMDB episode group (alternative episode order) the files follow; null = TMDB's default.</summary>
    public string? TmdbEpisodeGroupId { get; set; }

    public MetadataSource MetadataSource { get; set; }
    public MatchState MatchState { get; set; }

    /// <summary>Locked items keep their metadata; scans only fill in missing ids.</summary>
    public bool MetadataLocked { get; set; }

    /// <summary>Which naming fallback produced the identity ("nfo", "folder", "SxxEyy", ...).</summary>
    public string? ResolvedBy { get; set; }

    /// <summary>The title from the file or NFO, always written by the scanner. TMDB falls back to it; a reset restores it.</summary>
    public string? LocalTitle { get; set; }

    /// <summary>A fingerprint of the ids found locally (NFO, hint tags). A change means the item gets matched again.</summary>
    public string? LocalIdsKey { get; set; }

    /// <summary>The last successful TMDB fetch. Null on an item that was tried but not matched.</summary>
    public DateTime? MetadataRefreshedAt { get; set; }

    /// <summary>The last time TMDB was asked about this item, whatever the outcome. Null = waiting to be fetched.</summary>
    public DateTime? MatchAttemptedAt { get; set; }

    public Guid? PrimaryImageId { get; set; }
    public string? PrimaryImageHash { get; set; }
    public Guid? BackdropImageId { get; set; }
    public string? BackdropImageHash { get; set; }
    public Guid? LogoImageId { get; set; }
    public string? LogoImageHash { get; set; }

    public DateTime DateAdded { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public List<MediaFile> Files { get; set; } = [];
}
