namespace StroopwafelCast.Core.Entities;

/// <summary>Estimate of whether Chrome/Firefox on Linux can play a file directly (the first thing that fails).</summary>
public enum Playability
{
    Unknown,
    DirectPlay,
    ContainerUnsupported,
    VideoUnsupported,
    AudioUnsupported,
}

/// <summary>A video or audio file on disk. Identified by its library folder plus a path relative to it.</summary>
public sealed class MediaFile
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid ItemId { get; set; }
    public MediaItem Item { get; set; } = null!;
    public Guid LibraryFolderId { get; set; }
    public required string RelativePath { get; set; }
    public long Size { get; set; }
    public DateTime ModifiedAt { get; set; }

    public string? Container { get; set; }
    public long? DurationTicks { get; set; }
    public long? Bitrate { get; set; }
    public string? VideoCodec { get; set; }
    public string? VideoProfile { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public int? BitDepth { get; set; }
    public string? Hdr { get; set; }
    public List<string> AudioCodecs { get; set; } = [];
    public string? DefaultAudioCodec { get; set; }
    public int? AudioChannels { get; set; }

    /// <summary>Normalised ffprobe stream list (JSON). Never queried.</summary>
    public string? StreamsJson { get; set; }

    /// <summary>The file's chapters (JSON list of <see cref="Probing.Chapter"/>, file-relative), probe version 5. Never queried.</summary>
    public string? ChaptersJson { get; set; }

    /// <summary>The file's own start time (ffprobe's format start_time). Playback times are relative to it.</summary>
    public long? StartTimeTicks { get; set; }

    public Playability Playability { get; set; }
    public string? ProbeError { get; set; }
    public DateTime? LastProbedAt { get; set; }

    /// <summary>Which <see cref="Probing.FfprobeService.CurrentVersion"/> filled the stream details (0 = probed before M4).</summary>
    public int ProbeVersion { get; set; }

    /// <summary>Music: the tags as read (JSON of <see cref="Music.AudioTags"/>). Never queried: the scan maps them again every time.</summary>
    public string? TagsJson { get; set; }

    /// <summary>Music: which <see cref="Music.TagReader.Version"/> read <see cref="TagsJson"/> (0 = not read).</summary>
    public int TagsVersion { get; set; }

    /// <summary>
    /// Episodes: which decision (<see cref="Segments.SeasonSegments.Version"/>) and which state of the file (its size and
    /// time) its intro and credits were last looked for with. Null or another key: the background pass still has to.
    /// </summary>
    public string? SegmentsKey { get; set; }

    /// <summary>
    /// Music: the gain in dB that brings the song to ReplayGain 2's −18 LUFS, from its tags or measured
    /// (<see cref="Music.LoudnessService"/>); null when not known (yet, or silent, or it couldn't be read).
    /// </summary>
    public double? TrackGain { get; set; }

    /// <summary>Music: the song's highest sample, 1 = full scale (it can be over: a loud master's decoded peaks).</summary>
    public double? TrackPeak { get; set; }

    /// <summary>Music: the album's gain in dB, from its songs' loudness once every one of them is known; null until then.</summary>
    public double? AlbumGain { get; set; }

    /// <summary>Music: the album's highest sample.</summary>
    public double? AlbumPeak { get; set; }

    /// <summary>
    /// Music: which <see cref="Music.LoudnessService.Version"/> and which state of the file (size and time) its
    /// <see cref="TrackGain"/> is for. Null or another key: the background pass still has to look.
    /// </summary>
    public string? LoudnessKey { get; set; }

    public DateTime? MissingSince { get; set; }
    public int MissingScans { get; set; }
}
