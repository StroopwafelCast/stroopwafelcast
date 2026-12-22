using StroopwafelCast.Core.Music;

namespace StroopwafelCast.Api.Endpoints;

public sealed record ArtistRef(Guid Id, string Name);

/// <param name="Cover">Its cover (the first track's embedded picture, else its folder's image).</param>
public sealed record AlbumSummary(
    Guid Id,
    Guid LibraryId,
    string Title,
    ArtistRef Artist,
    int? Year,
    AlbumType Type,
    int TrackCount,
    long? DurationTicks,
    ImageRef? Cover,
    DateTime DateAdded,
    IReadOnlyList<string> Genres,
    bool IsFavorite);

/// <param name="Image">Their picture, else the cover of their newest album (or of one they're on).</param>
/// <param name="AlbumCount">Albums under their name.</param>
/// <param name="TrackCount">Songs that name them.</param>
public sealed record ArtistSummary(
    Guid Id,
    Guid LibraryId,
    string Name,
    int AlbumCount,
    int TrackCount,
    ImageRef? Image,
    DateTime DateAdded,
    bool IsFavorite);

/// <param name="Container">The file's container ("mp3", "m4a", "flac", …) and <paramref name="Codec"/> its audio: the browser decides whether it plays them itself.</param>
/// <param name="IsMissing">Its file wasn't there at the last scan.</param>
/// <param name="TrackGain">dB that bring the song to −18 LUFS (ReplayGain 2), from its tags or measured; null when not known yet.</param>
/// <param name="TrackPeak">The song's highest sample (1 = full scale; can be over).</param>
/// <param name="AlbumGain">The same for its album as a whole, once every song on it is known.</param>
/// <param name="AlbumPeak">The album's highest sample.</param>
public sealed record TrackSummary(
    Guid Id,
    string Title,
    IReadOnlyList<ArtistRef> Artists,
    Guid AlbumId,
    string AlbumTitle,
    ArtistRef AlbumArtist,
    ImageRef? Cover,
    int? DiscNumber,
    int? TrackNumber,
    long? DurationTicks,
    int? Year,
    IReadOnlyList<string> Genres,
    string? Container,
    string? Codec,
    DateTime DateAdded,
    bool IsMissing,
    bool IsFavorite,
    int PlayCount,
    DateTime? LastPlayedAt,
    double? TrackGain = null,
    double? TrackPeak = null,
    double? AlbumGain = null,
    double? AlbumPeak = null);

public sealed record AlbumDetail(AlbumSummary Album, IReadOnlyList<TrackSummary> Tracks, IReadOnlyList<AlbumSummary> MoreByArtist);

/// <param name="Albums">Their own albums, singles and compilations, newest first.</param>
/// <param name="AppearsOn">Others' albums with a song of theirs.</param>
/// <param name="Popular">Their songs this user played most.</param>
/// <param name="Tracks">Every song naming them: their albums' (newest album first, in track order), then the ones on others' albums.</param>
/// <param name="Info">What the internet says about them (null until looked up, or when nothing was found).</param>
public sealed record ArtistDetail(ArtistSummary Artist, IReadOnlyList<AlbumSummary> Albums, IReadOnlyList<AlbumSummary> AppearsOn,
    IReadOnlyList<TrackSummary> Popular, IReadOnlyList<TrackSummary> Tracks, ArtistInfo? Info);

/// <param name="Bio">The first paragraph of their Wikipedia page, from <paramref name="BioUrl"/>.</param>
/// <param name="Country">ISO 3166-1 ("NL").</param>
/// <param name="BeginYear">When they began (born, formed) and <paramref name="EndYear"/> stopped (died, split up).</param>
public sealed record ArtistInfo(string? Bio, string? BioUrl, string? Country, int? BeginYear, int? EndYear, IReadOnlyList<string> Genres, string? MusicBrainzId);

public sealed record TrackLookupRequest(IReadOnlyList<Guid> Ids);

public sealed record TrackPlayedRequest(Guid TrackId);

// ---- Playlists -----------------------------------------------------------------------------------

/// <summary>Whose a playlist is: the user's own, someone else's they shared, or a playlist file in the music folder.</summary>
public enum PlaylistOwnership
{
    Own,
    Shared,
    Folder,
}

/// <param name="Owner">Who made it (null: a playlist file in the music folder).</param>
/// <param name="CanEdit">Only its owner renames, shares, fills and orders it.</param>
/// <param name="Covers">Up to four album covers of its songs, in order, for its picture.</param>
public sealed record PlaylistSummary(
    Guid Id,
    string Name,
    PlaylistOwnership Ownership,
    string? Owner,
    bool Shared,
    bool CanEdit,
    int TrackCount,
    long DurationTicks,
    IReadOnlyList<ImageRef> Covers,
    DateTime UpdatedAt);

/// <param name="EntryId">The song's place in the playlist (a song can be in it twice): what reordering and removing name.</param>
public sealed record PlaylistEntryResponse(Guid EntryId, TrackSummary Track);

public sealed record PlaylistDetail(PlaylistSummary Playlist, IReadOnlyList<PlaylistEntryResponse> Entries);

public sealed record CreatePlaylistRequest(string Name, IReadOnlyList<Guid>? TrackIds);

public sealed record UpdatePlaylistRequest(string Name, bool Shared);

public sealed record PlaylistTracksRequest(IReadOnlyList<Guid> TrackIds);

/// <param name="Added">Songs put at the end.</param>
/// <param name="Already">Songs left out because they were in it already.</param>
public sealed record PlaylistAddResponse(int Added, int Already);

/// <summary>The playlist's songs in their new order: entries left out are removed.</summary>
public sealed record PlaylistOrderRequest(IReadOnlyList<Guid> EntryIds);

/// <summary>Lyrics on LRCLIB, for an admin picking other ones.</summary>
/// <param name="Preview">The first lines of the words.</param>
public sealed record LyricsSearchResult(long LrclibId, string Title, string Artist, string? Album, double DurationSeconds, bool Synced, bool Instrumental, string? Preview);

/// <summary>An admin's choice of lyrics for a song: an LRCLIB record, no lyrics, or neither to find them by themselves again.</summary>
public sealed record ChooseLyricsRequest(long? LrclibId, bool None);

/// <summary>Administration → Music.</summary>
/// <param name="ConversionGigabytes">The space converted songs may take.</param>
/// <param name="ConversionBytes">The space they take now.</param>
/// <param name="ListenBrainz">People may have their plays sent to their ListenBrainz account.</param>
public sealed record MusicSettingsDto(bool MusicApps, int ConversionGigabytes, long ConversionBytes, bool ListenBrainz);

/// <summary>What is null stays as it is.</summary>
public sealed record SaveMusicSettingsRequest(bool? MusicApps = null, int? ConversionGigabytes = null, bool? ListenBrainz = null);

/// <summary>Someone with an app password.</summary>
/// <param name="App">The music app they last used, as it calls itself; null when none has signed in yet.</param>
public sealed record MusicAppUser(Guid Id, string Username, string DisplayName, string? ImageHash, string? App, DateTime? LastUsedAt);
