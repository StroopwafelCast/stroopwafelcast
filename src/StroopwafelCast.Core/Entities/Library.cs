namespace StroopwafelCast.Core.Entities;

public enum LibraryType
{
    Movies,
    Shows,

    /// <summary>TV recordings (<see cref="Recordings.RecordingLibrary"/>): one hidden library, never scanned or listed.</summary>
    Recordings,

    /// <summary>Music: artists, albums and tracks from audio files' tags (<see cref="Music.MusicScanner"/>).</summary>
    Music,
}

public enum ScanStatus
{
    Ok,
    Partial,
    Offline,
    Failed,
    Cancelled,
}

public sealed class Library
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Name { get; set; }
    public LibraryType Type { get; set; }

    /// <summary>TMDB language for this library; empty fields fall back to English.</summary>
    public string MetadataLanguage { get; set; } = "en-US";

    /// <summary>Prefer artwork found next to the media (folder.jpg, backdrop.jpg, ...) over downloaded art.</summary>
    public bool PreferLocalArt { get; set; } = true;

    /// <summary>Scan by itself when files in its folders change (<see cref="Scanning.LibraryWatcher"/>; local disks only).</summary>
    public bool WatchFolders { get; set; } = true;

    /// <summary>
    /// Movies: the metadata pass puts films in their TMDB collection. Off: films aren't added any more; what's there stays.
    /// </summary>
    public bool AutoCollections { get; set; } = true;

    /// <summary>
    /// Look things up on the internet for this library: TMDB for films and shows (posters, descriptions, cast), MusicBrainz,
    /// Wikipedia, Deezer and the Cover Art Archive for music (artist pictures, info and album covers; lyrics are
    /// <see cref="FetchLyrics"/>). Off: nothing new is fetched; what was stays.
    /// </summary>
    public bool FetchFromInternet { get; set; } = true;

    /// <summary>
    /// Music: lyrics are looked up on LRCLIB when a song without a <c>.lrc</c> file or lyrics in its tags is played
    /// (<see cref="Music.Online.LyricsService"/>). Off: nothing new is looked up; what was found stays, and files and tags still work.
    /// </summary>
    public bool FetchLyrics { get; set; } = true;

    /// <summary>
    /// Films and shows: thumbnails for the seek bar are made in the background (<see cref="Trickplay.TrickplayService"/>).
    /// Off: none are made any more; what's there stays.
    /// </summary>
    public bool SeekPreviews { get; set; } = true;

    /// <summary>
    /// Shows: episodes' intros and end credits are found in the background (<see cref="Segments.SegmentService"/>), for
    /// the player's Skip intro and Up next. Off: nothing new is looked for; what was found stays.
    /// </summary>
    public bool FindIntros { get; set; } = true;

    /// <summary>
    /// Music: songs without ReplayGain tags have their loudness measured in the background
    /// (<see cref="Music.LoudnessService"/>), so they play about as loud. Off: nothing new is measured; what was stays,
    /// and the files' own tags still count.
    /// </summary>
    public bool MeasureLoudness { get; set; } = true;

    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>When the last scan finished.</summary>
    public DateTime? LastScanAt { get; set; }

    public ScanStatus? LastScanStatus { get; set; }

    /// <summary>Counts of the last scan as JSON (<see cref="Scanning.ScanSummary"/>).</summary>
    public string? LastScanSummary { get; set; }

    public List<LibraryFolder> Folders { get; set; } = [];
}

/// <summary>
/// A root folder of a library. Media files store a path relative to this root, so the root can be
/// edited (e.g. gvfs mount in dev to /media/... in Docker) without losing items or watch state.
/// </summary>
public sealed class LibraryFolder
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid LibraryId { get; set; }
    public Library Library { get; set; } = null!;
    public required string Path { get; set; }

    /// <summary>The folder was missing, unreadable or empty at the last scan; its items were left alone.</summary>
    public bool IsOffline { get; set; }

    public DateTime? LastSeenAt { get; set; }
}
