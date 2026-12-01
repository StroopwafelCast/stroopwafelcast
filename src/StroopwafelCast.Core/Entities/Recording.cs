namespace StroopwafelCast.Core.Entities;

/// <summary>Where a recording is in its life.</summary>
public enum RecordingStatus
{
    /// <summary>Waiting for its start (follows the guide when the programme moves).</summary>
    Scheduled,

    /// <summary>Being written now.</summary>
    Recording,

    /// <summary>Finished: a file and an item to play (unless deleted since, <see cref="Recording.DeletedAt"/>).</summary>
    Done,

    /// <summary>Nothing usable came (the channel never started, the disk was full before it began).</summary>
    Failed,

    /// <summary>Cancelled before it started; kept so a series doesn't schedule that airing again.</summary>
    Cancelled,
}

/// <summary>What a recording keeps of the broadcast.</summary>
public enum RecordingFormat
{
    /// <summary>What viewers get: H.264 and AAC that plays everywhere (copied when it already is, else transcoded).</summary>
    Converted,

    /// <summary>The stream as broadcast, copied (every audio track and subtitle; HEVC is converted when watched).</summary>
    Original,
}

/// <summary>Who gets a tuner or a playlist connection when there aren't enough: a recording or someone watching.</summary>
public enum RecorderPolicy
{
    RecordingWins,
    ViewerWins,
}

/// <summary>
/// One airing to record, being recorded, or recorded: a copy of the guide's programme (programme rows are replaced on
/// every guide import), the channel, and, once done, the file and the item that plays it. Rows stay as history after
/// the recording is deleted, so a series doesn't record a deleted episode again.
/// </summary>
public sealed class Recording
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>The series rule that scheduled it; null for a one-off.</summary>
    public Guid? RuleId { get; set; }

    public Guid? ChannelId { get; set; }

    /// <summary>The channel's name when it was scheduled (shown after the channel is gone).</summary>
    public required string ChannelName { get; set; }

    public required string Title { get; set; }

    /// <summary><see cref="Naming.SearchText.Normalize"/> of the title: what series rules and repeats compare.</summary>
    public required string TitleKey { get; set; }

    public string? SubTitle { get; set; }
    public string? Description { get; set; }
    public string? CategoriesJson { get; set; }
    public int? Season { get; set; }
    public int? Episode { get; set; }
    public int? Year { get; set; }
    public string? ImageUrl { get; set; }

    /// <summary>Which episode it is, when the guide says (<see cref="Recordings.RecordingRules.EpisodeKey"/>).</summary>
    public string? EpisodeKey { get; set; }

    /// <summary>The programme's own times (they follow the guide until the recording starts).</summary>
    public DateTime ProgrammeStartUtc { get; set; }

    public DateTime ProgrammeEndUtc { get; set; }

    /// <summary>Minutes before the start and after the end; null: the rule's or the server's.</summary>
    public int? PaddingBeforeMinutes { get; set; }

    public int? PaddingAfterMinutes { get; set; }

    public RecordingFormat Format { get; set; }
    public RecordingStatus Status { get; set; }

    /// <summary>Done, and the whole programme is in it (started at most a minute late, no long gaps, not stopped early).</summary>
    public bool Complete { get; set; }

    /// <summary>What went wrong or differs ("Started 3 min late: all tuners were in use").</summary>
    public string? Problem { get; set; }

    public DateTime? StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
    public long Bytes { get; set; }

    /// <summary>The recordings folder it's written in, and its path there.</summary>
    public Guid? LibraryFolderId { get; set; }

    public string? RelativePath { get; set; }

    /// <summary>The item that plays it, once done.</summary>
    public Guid? ItemId { get; set; }

    /// <summary>When it was deleted (the file and the item went; the row stays as history).</summary>
    public DateTime? DeletedAt { get; set; }

    public Guid? CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Record a show continuously: every airing of this title (on one channel or any), each episode once.</summary>
public sealed class RecordingRule
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Title { get; set; }
    public required string TitleKey { get; set; }

    /// <summary>Airings on every channel count; else only <see cref="ChannelId"/>'s.</summary>
    public bool AnyChannel { get; set; }

    public Guid? ChannelId { get; set; }
    public required string ChannelName { get; set; }

    /// <summary>Keep this many recordings, the newest; null: all.</summary>
    public int? KeepLast { get; set; }

    public int? PaddingBeforeMinutes { get; set; }
    public int? PaddingAfterMinutes { get; set; }

    /// <summary>Skip airings of an episode already recorded (<see cref="Recordings.RecordingRules.IsRepeat"/>).</summary>
    public bool SkipRepeats { get; set; } = true;

    public Guid? CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
