using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>
/// A recording for the Recordings view: its programme (<c>Start</c>/<c>End</c>), when it records
/// (<c>RecordFrom</c>/<c>RecordUntil</c>, with padding), how it went, and, once done, the item that plays it with this
/// user's played state; <c>Format</c>: converted or as broadcast. <c>Image</c> is the item's picture; before that, <c>HasProgrammeImage</c> says
/// <c>/api/recordings/{id}/image</c> has the guide's. <c>Conflict</c>: it won't fit with other recordings on its
/// tuner or playlist.
/// </summary>
public sealed record RecordingResponse(
    Guid Id,
    Guid? RuleId,
    Guid? ChannelId,
    string ChannelName,
    string? ChannelNumber,
    ImageRef? ChannelLogo,
    string Title,
    string? SubTitle,
    string? Description,
    int? Season,
    int? Episode,
    DateTime Start,
    DateTime End,
    DateTime RecordFrom,
    DateTime RecordUntil,
    RecordingStatus Status,
    RecordingFormat Format,
    bool Complete,
    string? Problem,
    long Bytes,
    Guid? ItemId,
    ImageRef? Image,
    bool HasProgrammeImage,
    bool Played,
    long? PositionTicks,
    double? Progress,
    long? RuntimeTicks,
    bool Conflict,
    bool CreatedByMe,
    string? CreatedBy);

/// <summary>Record this programme of the guide, on this channel (several channels can share a guide channel).</summary>
public sealed record ScheduleRecordingRequest(long ProgrammeId, Guid ChannelId);

/// <summary>A programme's recording, for the guide and the live player: scheduled or recording now.</summary>
public sealed record ProgrammeRecording(Guid Id, RecordingStatus Status, Guid? RuleId, bool CreatedByMe);

/// <summary>The series rule that covers a programme of the guide (its title, on its channel or any).</summary>
public sealed record ProgrammeSeries(Guid Id, bool CreatedByMe);

/// <summary>
/// A series rule for the Recordings view: its title, where (<c>AnyChannel</c>, else <c>ChannelName</c>;
/// <c>ChannelGone</c>: that channel was removed), what it keeps, and what it scheduled (<c>Next</c>: the soonest,
/// <c>Scheduled</c> in all) and recorded. Null padding: the recorder's.
/// </summary>
public sealed record RecordingRuleResponse(
    Guid Id,
    string Title,
    bool AnyChannel,
    Guid? ChannelId,
    string ChannelName,
    ImageRef? ChannelLogo,
    bool ChannelGone,
    int? KeepLast,
    int? PaddingBeforeMinutes,
    int? PaddingAfterMinutes,
    bool SkipRepeats,
    int Scheduled,
    int Recorded,
    DateTime? Next,
    bool CreatedByMe,
    string? CreatedBy);

/// <summary>Record this programme's show from now on: on this channel, or on any channel when <c>AnyChannel</c>.</summary>
public sealed record CreateRecordingRuleRequest(long ProgrammeId, Guid ChannelId, bool AnyChannel);

/// <summary>A series rule's options. Null <c>KeepLast</c>: keep all; null padding: the recorder's.</summary>
public sealed record UpdateRecordingRuleRequest(bool AnyChannel, int? KeepLast, int? PaddingBeforeMinutes, int? PaddingAfterMinutes, bool SkipRepeats);

/// <summary>
/// The recorder's settings (Administration → Live TV → Recording). <c>Folder</c> null: the default (<c>DefaultFolder</c>, in the
/// data directory). <c>FreeBytes</c>: free space where recordings go now.
/// </summary>
public sealed record RecorderSettingsResponse(
    string? Folder,
    string DefaultFolder,
    int PaddingBeforeMinutes,
    int PaddingAfterMinutes,
    RecorderPolicy Policy,
    int MinFreeGb,
    RecordingFormat Format,
    long? FreeBytes,
    string? FolderProblem);

public sealed record RecorderSettingsRequest(
    string? Folder,
    int PaddingBeforeMinutes,
    int PaddingAfterMinutes,
    RecorderPolicy Policy,
    int MinFreeGb,
    RecordingFormat Format);
