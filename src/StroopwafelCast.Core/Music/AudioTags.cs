namespace StroopwafelCast.Core.Music;

/// <summary>What an album is: shown in separate rows on an artist's page.</summary>
public enum AlbumType
{
    Album,

    /// <summary>A song without an album (its own album, named after it), or one track titled like its album.</summary>
    Single,

    /// <summary>An album of Various Artists.</summary>
    Compilation,
}

/// <summary>
/// The tags of one audio file as read (<see cref="TagReader"/>), kept as JSON on its <see cref="Entities.MediaFile"/>:
/// every scan maps them again (<see cref="MusicResolver"/>), so a change to the rules never reads the files again.
/// Values are trimmed; empty ones are null. Multi-value fields keep their values apart.
/// </summary>
public sealed record AudioTags
{
    public string? Title { get; init; }
    public List<string> Artists { get; init; } = [];
    public string? Album { get; init; }
    public List<string> AlbumArtists { get; init; } = [];
    public string? SortArtist { get; init; }
    public string? SortAlbumArtist { get; init; }
    public int? Track { get; init; }
    public int? Disc { get; init; }
    public int? Year { get; init; }
    public List<string> Genres { get; init; } = [];
    public bool Compilation { get; init; }

    public long DurationMs { get; init; }

    /// <summary>Bits per second.</summary>
    public long? Bitrate { get; init; }

    public int? SampleRate { get; init; }
    public int? Channels { get; init; }

    /// <summary>mp3, aac, alac, flac, vorbis, opus, wmav2, pcm, ape, wavpack, or null when unknown.</summary>
    public string? Codec { get; init; }

    /// <summary>The song's ReplayGain from its tags (dB to −18 LUFS; Opus's R128 gain converted), or null.</summary>
    public double? TrackGain { get; init; }

    /// <summary>The song's peak from its ReplayGain tags (1 = full scale), or null.</summary>
    public double? TrackPeak { get; init; }

    /// <summary>The tags hold a picture (a cover).</summary>
    public bool HasPicture { get; init; }

    /// <summary>The file couldn't be read as audio: it's listed under its file name.</summary>
    public bool Unreadable { get; init; }

    /// <summary>Nothing that names the song: the file name has to.</summary>
    public bool Untagged => Title is null && Artists.Count == 0 && Album is null;
}
