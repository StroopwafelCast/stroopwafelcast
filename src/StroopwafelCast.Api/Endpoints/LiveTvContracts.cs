using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.LiveTv.Tuners;

namespace StroopwafelCast.Api.Endpoints;

// ---- Watching (any signed-in user) ---------------------------------------------------------------------------------

/// <summary>
/// What's on; <c>HasImage</c>: <c>/api/livetv/programmes/{id}/image?w=</c> serves the guide's picture for it.
/// <c>Recording</c>: it's scheduled or recording now. <c>Series</c>: a series rule records its show.
/// </summary>
public sealed record ProgrammeSummary(long Id, string Title, string? SubTitle, DateTime Start, DateTime End, int? Season, int? Episode, bool HasImage,
    ProgrammeRecording? Recording, ProgrammeSeries? Series);

/// <summary>Where a channel comes from: an M3U playlist (IPTV) or a TV tuner (antenna).</summary>
public enum ChannelSource
{
    Playlist,
    Tuner,
}

/// <summary>A channel with what's on; <c>Recording</c>: something is being recorded on it now (whatever the guide says).</summary>
public sealed record LiveChannel(
    Guid Id,
    string? Number,
    string Name,
    string? Group,
    ImageRef? Logo,
    bool HasGuide,
    ChannelKind Kind,
    ProgrammeSummary? Now,
    ProgrammeSummary? Next,
    ChannelSource Source,
    bool Favorite,
    bool Recording);

/// <summary>Star or unstar a channel or station, for the user asking.</summary>
public sealed record FavoriteRequest(bool Favorite);

/// <summary>An admin's move in the channel or station order: right after <c>After</c>, or first when it's null.</summary>
public sealed record MoveRequest(Guid? After);

public sealed record GuideProgramme(
    long Id,
    Guid ChannelId,
    DateTime Start,
    DateTime End,
    string Title,
    string? SubTitle,
    int? Season,
    int? Episode,
    IReadOnlyList<string> Categories,
    bool IsLive,
    bool IsNew,
    ProgrammeRecording? Recording,
    ProgrammeSeries? Series);

public sealed record GuideResponse(IReadOnlyList<LiveChannel> Channels, IReadOnlyList<GuideProgramme> Programmes, DateTime? CoverageStart, DateTime? CoverageEnd);

public sealed record ProgrammeDetail(
    long Id,
    string Title,
    string? SubTitle,
    string? Description,
    DateTime Start,
    DateTime End,
    int? Season,
    int? Episode,
    int? Year,
    IReadOnlyList<string> Categories,
    bool HasImage,
    bool IsLive,
    bool IsNew,
    bool IsRepeat);

/// <summary>
/// How to play a channel: always through StroopwafelCast (the proxy for playlists, a conversion for tuners and for playlist
/// channels browsers can't play as they are). <c>Converted</c>: the stream is StroopwafelCast's own HLS (a rewind window of up
/// to 30 minutes; the player says when it leaves). <c>Url</c> is null when a playlist stream's address is too long to
/// carry. A channel that can't start answers with a problem instead (503 tuners or the playlist's connections busy,
/// or scanning; 502 no signal or the stream unreachable; 409 encrypted, moved or unreadable), whose title is the
/// message to show.
/// </summary>
/// <param name="Subtitles">
/// A converted channel: subtitles came by on it. Its stream has a subtitle track whenever it has teletext, which is
/// often without subtitles; ask <c>/signal</c> again while it plays.
/// </param>
public sealed record LivePlayInfo(LiveChannel Channel, string? Url, bool Converted, bool Subtitles);

// ---- Administration ------------------------------------------------------------------------------------------------

/// <summary>An Xtream account as its provider described it at the last refresh or check.</summary>
public sealed record XtreamAccountResponse(string Status, DateTime? ExpiresAt, int? MaxConnections, int? ActiveConnections, DateTime CheckedAt);

/// <summary>A tvheadend server as it described itself at the last refresh or check.</summary>
public sealed record TvheadendServerResponse(string Name, string Version, DateTime CheckedAt);

/// <summary>
/// A playlist, an Xtream account or a tvheadend server (<c>Kind</c>; then <c>Location</c> is the server and the
/// password is never sent, only whether there is one; <c>Server</c>: what a tvheadend server said about itself). <c>Groups</c>: every group at the last refresh with its channel count;
/// <c>IncludedGroups</c>: the chosen ones (null: all); <c>NewGroups</c>: groups that appeared since the choice (left out).
/// </summary>
public sealed record PlaylistResponse(
    Guid Id,
    string Name,
    string Location,
    string? UserAgent,
    string? Referrer,
    int RefreshHours,
    DateTime CreatedAt,
    DateTime? LastAttemptAt,
    DateTime? LastRefreshAt,
    string? LastError,
    int ChannelCount,
    IReadOnlyList<string> GuideUrls,
    bool Refreshing,
    SourcePurpose Purpose,
    int? MaxStreams,
    PlaylistKind Kind,
    string? Username,
    bool HasPassword,
    bool PreferTs,
    XtreamAccountResponse? Account,
    IReadOnlyList<GroupCount> Groups,
    IReadOnlyList<string>? IncludedGroups,
    IReadOnlyList<string> NewGroups,
    TvheadendServerResponse? Server = null);

public sealed record GuideSourceResponse(
    Guid Id,
    string Name,
    string Location,
    int RefreshHours,
    int SortOrder,
    DateTime CreatedAt,
    DateTime? LastAttemptAt,
    DateTime? LastRefreshAt,
    string? LastError,
    int ChannelCount,
    int ProgrammeCount,
    DateTime? CoverageStart,
    DateTime? CoverageEnd,
    bool Refreshing,
    EpgSourceKind Kind,
    Guid? PlaylistId);

public sealed record LiveTvSourcesResponse(
    IReadOnlyList<PlaylistResponse> Playlists,
    IReadOnlyList<GuideSourceResponse> Guides,
    IReadOnlyList<string> SuggestedGuides,
    bool Refreshing,
    IReadOnlyList<TunerSourceResponse> Tuners);

// ---- TV tuners -----------------------------------------------------------------------------------------------------

/// <summary>A tuner device on this server; <c>SourceId</c> when it's already added.</summary>
public sealed record TunerDeviceResponse(string Key, string Name, int Tuners, IReadOnlyList<DeliverySystem> Systems, string? Error, Guid? SourceId);

/// <summary>One tuner of a device: Free, Watching, Guide (collecting the guide), Idle (just watched), Scanning.</summary>
public sealed record TunerStateResponse(int Index, string State, string? Multiplex, SignalLevel? Signal);

/// <summary>
/// What a channel sends while it plays: a TV-stick channel's signal (null when it isn't playing from a tuner), and
/// whether subtitles came by on a converted channel.
/// </summary>
public sealed record LiveSignalResponse(SignalLevel? Signal, bool Subtitles);

public sealed record TunerScanFound(string Name, string Frequency, SignalLevel Signal);

public sealed record TunerScanProgress(int Done, int Total, string? Current, IReadOnlyList<TunerScanFound> Found);

/// <summary>A tuner's scan, for the list to pick channels from. <c>Complete</c>: it is over, so channels can be added.</summary>
public sealed record TunerScanResponse(bool Scanning, bool Complete, TunerScanProgress? Progress, IReadOnlyList<TunerFoundChannel> Channels,
    int Encrypted, int Radio, string? Problem);

/// <summary>A channel a scan found. <c>Added</c>: the tuner has it already.</summary>
public sealed record TunerFoundChannel(string Key, string Name, string? Number, string? Group, string Frequency, SignalLevel Signal, bool Added);

/// <summary>The channels to add from a scan, by their <c>Key</c>.</summary>
public sealed record AddChannelsRequest(IReadOnlyList<string>? Channels);

public sealed record TunerSourceResponse(
    Guid Id,
    string Name,
    string DeviceKey,
    string DeviceName,
    bool Connected,
    int TunerCount,
    int ChannelCount,
    DateTime CreatedAt,
    DateTime? LastScanAt,
    string? LastError,
    bool Scanning,
    bool GrabbingGuide,
    TunerScanProgress? Progress,
    TunerScanSummary? Summary,
    IReadOnlyList<TunerStateResponse> Tuners,
    Guid? GuideSourceId,
    long PauseBufferBytes);

public sealed record TunerSourceRequest(string? Name, string? DeviceKey);

/// <summary>
/// A playlist or Xtream account to add or change. <c>Purpose</c> (default Tv) and <c>Kind</c> (default M3u) are fixed
/// once added: TV playlists are in Live TV, radio ones in Radio. <c>MaxStreams</c>: how many of its channels may stream
/// at once (a provider's connection limit; null or 0: no limit; an Xtream account's own limit applies too). For an
/// Xtream account <c>Location</c> is the server, <c>Username</c> and <c>Password</c> its login (an empty password on a
/// change keeps the old one), <c>PreferTs</c> asks for MPEG-TS links even when HLS is offered. <c>IncludedGroups</c>:
/// the groups to import (null: all).
/// </summary>
public sealed record PlaylistRequest(string? Name, string? Location, string? UserAgent, string? Referrer, int? RefreshHours, SourcePurpose? Purpose = null,
    int? MaxStreams = null, PlaylistKind? Kind = null, string? Username = null, string? Password = null, bool? PreferTs = null,
    IReadOnlyList<string>? IncludedGroups = null);

public sealed record GuideSourceRequest(string? Name, string? Location, int? RefreshHours, int? SortOrder);

public enum LiveSourceKind
{
    Playlist,
    Guide,
    Xtream,
    Tvheadend,
}

/// <summary>
/// A source to check before it's added. An Xtream account or a tvheadend server: <c>Location</c> is the server, the
/// login is <c>Username</c> and <c>Password</c>, or the stored password of <c>SourceId</c> when the password is left
/// empty (a tvheadend server without a user name: no login).
/// </summary>
public sealed record CheckSourceRequest(LiveSourceKind Kind, string? Location, string? UserAgent, string? Referrer, string? Username = null,
    string? Password = null, Guid? SourceId = null);

/// <summary>
/// <c>Groups</c>: a playlist's or account's groups with their channel counts; <c>Account</c>: an Xtream account's
/// status; <c>Server</c>: a tvheadend server's name and version.
/// </summary>
public sealed record CheckSourceResponse(bool Ok, string? Error, int ChannelCount, IReadOnlyList<string> GuideUrls, IReadOnlyList<GroupCount> Groups,
    XtreamAccountResponse? Account, TvheadendServerResponse? Server = null);

public sealed record AdminChannel(
    Guid Id,
    ChannelSource Source,
    Guid SourceId,
    string SourceName,
    string? Number,
    string Name,
    string? Group,
    ImageRef? Logo,
    string? TvgId,
    ChannelKind Kind,
    bool Convert,
    bool Hidden,
    GuideOverride GuideOverride,
    GuideMatch GuideMatch,
    Guid? GuideSourceId,
    string? GuideSourceName,
    string? XmltvId,
    string? GuideChannelName,
    int ProgrammeCount,
    SignalLevel? Signal,
    string? OwnName,
    string? OwnGroup,
    string? OwnNumber,
    string? ChosenNumber,
    bool CustomLogo,
    ImageRef? OwnLogo,
    bool CanDelete,
    int Planned);

/// <summary>
/// A channel streaming now: one upstream stream (or one conversion) shared by its viewers (devices seen in the last
/// 30 s). <c>DownloadedBytes</c>: from the provider or the stick. <c>Conversion</c>: what a conversion does
/// ("HEVC 1920×1080 → H.264 1920×1080", "H.264 1280×720 copied"); <c>SignalLost</c>: its input is interrupted.
/// </summary>
/// <summary><c>Recording</c>: a recording holds the stream (it keeps going without viewers).</summary>
public sealed record ActiveStream(Guid ChannelId, string ChannelName, DateTime StartedAt, int Viewers, long DownloadedBytes, long ServedBytes,
    ChannelSource Source, string? Conversion, bool SignalLost, bool Recording);

public sealed record ChannelGuideRequest(GuideOverride Mode, Guid? SourceId, string? XmltvId);

/// <summary>
/// An admin's change to a channel. A name, group or number stays over refreshes; an empty one gives the channel back its
/// own. <c>Hidden</c>: deleted (true) or restored (false). A tuner's channel can't be restored: a scan finds it again. A
/// tvheadend server's can't be deleted. <c>Convert</c>: play an HLS channel converted (true) or as it
/// is (false).
/// </summary>
public sealed record UpdateChannelRequest(bool? Hidden, ChannelGuideRequest? Guide, bool? Convert = null,
    string? Name = null, string? Group = null, string? Number = null);

public sealed record GuideChannelOption(Guid SourceId, string SourceName, string XmltvId, string? DisplayName);

/// <summary>The guide channels the picker shows (the first ones that match) and how many match in all.</summary>
public sealed record GuideChannelList(IReadOnlyList<GuideChannelOption> Items, int Total);
