using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Trickplay;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Naming;
using StroopwafelCast.Core.Scanning;

namespace StroopwafelCast.Api.Endpoints;

/// <param name="AtHome">This device is on the home network (docs/sign-in-security.md): setup needs no code.</param>
/// <param name="CodeSignIn">This device may sign in with a code.</param>
/// <param name="PhoneApp">Someone uses the phone app with this server (docs/phone-app.md): the web offers to open a
/// TV's code in it.</param>
/// <param name="Provider">What the sign-in provider is called (docs/sign-in-provider.md), or null without one.</param>
public sealed record SetupStatusResponse(bool IsSetupComplete, bool AtHome, bool CodeSignIn, bool PhoneApp, string? Provider);

/// <param name="TimeZone">The browser's IANA time zone (<c>Europe/Amsterdam</c>), kept as the server's (ServerTimeZone).</param>
/// <param name="SetupCode">Away from home: the setup code in the server's log.</param>
public sealed record SetupRequest(string Username, string Password, string? TimeZone = null, string? SetupCode = null);

/// <param name="Code">The authenticator app's code or a recovery code, for an account with two-factor authentication.
/// Without it (or with a wrong one) the answer is 401 with the type <c>urn:stroopwafelcast:two-factor-code</c>.</param>
/// <param name="LinkProvider">Also link the provider's account that was just refused (<c>GET /api/auth/provider/pending</c>).
/// 409 when it is no longer there.</param>
public sealed record LoginRequest(string Username, string Password, bool RememberMe, string? Code = null, bool LinkProvider = false);

/// <param name="DeviceName">What the app calls the device ("Pixel 8"), for the log; at most 64 characters are kept.</param>
/// <param name="Code">As in <see cref="LoginRequest"/>.</param>
/// <param name="LinkCode">Also link the provider's account that was just refused: the code the app came back with, and
/// its secret in <paramref name="LinkSecret"/>. 409 when it is no longer there.</param>
public sealed record TokenRequest(string Username, string Password, string? DeviceName = null, string? Code = null, string? LinkCode = null, string? LinkSecret = null);

/// <param name="Token">Sent as <c>Authorization: Bearer</c> with every request; it ends after 30 days unused.</param>
public sealed record TokenResponse(string Token, MeResponse Me);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

/// <param name="DisplayName">The name people see; empty gives the username.</param>
/// <param name="Password">The password music apps sign in with (with the username), or null when there's none.</param>
public sealed record AppPasswordResponse(string? Password);

public sealed record UpdateProfileRequest(string? DisplayName);

/// <param name="ImageHash">Their picture's version (<c>/api/users/{id}/image?v=…</c>), or null without one.</param>
/// <param name="TwoFactorSetup">They must set two-factor authentication up; until then every other request is 403.</param>
public sealed record MeResponse(Guid Id, string Username, string DisplayName, bool IsAdmin, string? ImageHash, bool TwoFactorSetup)
{
    /// <param name="external">The sign-in provider answers for this session (<see cref="Device.External"/>).</param>
    public static MeResponse From(User user, SignInSettings settings, bool external = false) => new(user.Id, user.Username, user.DisplayName, user.IsAdmin,
        user.ImageHash, !external && TwoFactor.MustSetUp(settings, user.IsAdmin, user.HasTwoFactor));
}

// ---- Libraries -----------------------------------------------------------------------------------

/// <param name="Watch">Whether new files in it are picked up as they arrive (<see cref="LibraryWatcher"/>).</param>
public sealed record LibraryFolderResponse(Guid Id, string Path, bool IsOffline, FolderWatchStatus Watch);

public sealed record LibraryCounts(int Movies, int Series, int Episodes, int Artists = 0, int Albums = 0, int Tracks = 0);

public sealed record LibraryResponse(
    Guid Id,
    string Name,
    LibraryType Type,
    string MetadataLanguage,
    bool PreferLocalArt,
    bool WatchFolders,
    bool AutoCollections,
    bool FetchFromInternet,
    bool FetchLyrics,
    bool SeekPreviews,
    bool FindIntros,
    bool MeasureLoudness,
    IReadOnlyList<string> Paths,
    IReadOnlyList<LibraryFolderResponse> Folders,
    LibraryCounts Counts,
    DateTime? LastScanAt,
    ScanStatus? LastScanStatus,
    ScanSummary? LastScanSummary);

/// <param name="WatchFolders">Scan by itself when files in the folders change (local disks only).</param>
/// <param name="AutoCollections">Movies: put films in their TMDB collection.</param>
/// <param name="FetchFromInternet">TMDB for films and shows, MusicBrainz, Wikipedia and Deezer for music.</param>
/// <param name="FetchLyrics">Music: lyrics from LRCLIB for songs without their own.</param>
/// <param name="SeekPreviews">Films and shows: thumbnails for the seek bar, made in the background.</param>
/// <param name="FindIntros">Shows: episodes' intros and end credits, found in the background.</param>
/// <param name="MeasureLoudness">Music: songs' loudness measured in the background, so they play about as loud.</param>
/// <param name="PreferLocalArt">Films and shows: pictures next to the media go before TMDB's.</param>
public sealed record CreateLibraryRequest(string Name, LibraryType Type, IReadOnlyList<string> Paths, string? MetadataLanguage, bool WatchFolders = true,
    bool AutoCollections = true, bool FetchFromInternet = true, bool SeekPreviews = true, bool FindIntros = true,
    bool FetchLyrics = true, bool MeasureLoudness = true, bool PreferLocalArt = true);

/// <summary>A folder in an update. An existing folder keeps its id, so repointing it keeps its items.</summary>
public sealed record LibraryFolderInput(Guid? Id, string Path);

public sealed record UpdateLibraryRequest(string Name, IReadOnlyList<LibraryFolderInput> Folders, string? MetadataLanguage, bool PreferLocalArt,
    bool WatchFolders = true, bool AutoCollections = true, bool FetchFromInternet = true, bool SeekPreviews = true, bool FindIntros = true,
    bool FetchLyrics = true, bool MeasureLoudness = true);

public sealed record ValidatePathRequest(string Path);

/// <summary>Administration → Metadata fetching.</summary>
/// <param name="DefaultLanguage">A new library's metadata language.</param>
/// <param name="Tmdb">Ask TMDB at all.</param>
/// <param name="TmdbApiKey">An own TMDB v3 key; null: the built-in one.</param>
/// <param name="Lyrics">Ask LRCLIB at all.</param>
/// <param name="LrclibUrl">A self-hosted LRCLIB; null: lrclib.net.</param>
public sealed record MetadataSettingsDto(string DefaultLanguage, bool Tmdb, string? TmdbApiKey, bool Lyrics, string? LrclibUrl);

/// <param name="NetworkShare">Its filesystem ("cifs") when it is on a network share, which cannot be watched for changes.</param>
public sealed record ValidatePathResponse(bool IsValid, string? Error, int? EntryCount, string? NetworkShare);

// ---- Scans and admin data ------------------------------------------------------------------------

public sealed record FfprobeStatus(bool Found, string? Version);

public sealed record TmdbStatusResponse(bool Configured, string? LastError, DateTime? LastErrorAt, bool KeyRejected);

/// <param name="Encoder">Null until the hardware test has run (a few seconds after startup).</param>
public sealed record TranscodingStatus(bool Available, TranscodeEncoder? Encoder, string? Device, int Running, int Max);

/// <param name="Waiting">Watched libraries with changes that are still settling (a copy in progress); each is scanned once they have.</param>
public sealed record ScansResponse(long Generation, FfprobeStatus Ffprobe, TmdbStatusResponse Tmdb, TranscodingStatus Transcoding, IReadOnlyList<ScanSnapshot> Scans,
    IReadOnlyList<WatchWait> Waiting);

public sealed record IssueResponse(Guid Id, Guid LibraryId, string LibraryName, ScanIssueKind Kind, string Path, string FolderPath, string Message, Guid? ItemId);

// ---- Items ---------------------------------------------------------------------------------------

public sealed record ImageRef(Guid Id, string Hash);

public sealed record ItemSummary(
    Guid Id,
    ItemKind Kind,
    string Title,
    int? Year,
    ImageRef? Primary,
    int ChildCount,
    long? RuntimeTicks,
    int? SeasonNumber,
    int? EpisodeNumber,
    int? EpisodeNumberEnd,
    ExtraType? ExtraType,
    string? VideoCodec,
    int? Height,
    string? AudioCodec,
    Playability? Playability,
    bool IsMissing,
    DateTime DateAdded,
    string? Overview,
    DateOnly? PremiereDate,
    double? CommunityRating,
    IReadOnlyList<string> Genres,
    string? SeriesTitle,
    bool Played,
    bool IsFavorite,
    int? UnplayedCount,
    int? PlayedCount,
    long? PositionTicks,
    double? Progress,
    Guid LibraryId);

public sealed record FileDetail(
    Guid Id,
    string Path,
    string FolderPath,
    long Size,
    string? Container,
    long? DurationTicks,
    long? Bitrate,
    string? VideoCodec,
    string? VideoProfile,
    int? Width,
    int? Height,
    int? BitDepth,
    string? Hdr,
    IReadOnlyList<string> AudioCodecs,
    string? DefaultAudioCodec,
    int? AudioChannels,
    Playability Playability,
    string? ProbeError,
    bool IsMissing,
    bool Disc);

public sealed record SeasonDetail(
    Guid Id,
    int Number,
    string Title,
    string? Overview,
    ImageRef? Primary,
    IReadOnlyList<ItemSummary> Episodes,
    IReadOnlyList<ItemSummary> Extras,
    bool Played,
    int UnplayedCount,
    int PlayedCount);

/// <summary>Someone in the cast or crew. Role is the character (actors) or the job (crew).</summary>
public sealed record CreditResponse(Guid PersonId, string Name, string? Role, CreditKind Kind, ImageRef? Image);

public sealed record ItemDetail(
    Guid Id,
    ItemKind Kind,
    Guid LibraryId,
    string Title,
    string? OriginalTitle,
    int? Year,
    string? Overview,
    string? Tagline,
    DateOnly? PremiereDate,
    DateOnly? EndDate,
    string? Status,
    long? RuntimeTicks,
    double? CommunityRating,
    string? OfficialRating,
    IReadOnlyList<string> Genres,
    IReadOnlyList<string> Studios,
    string? ImdbId,
    int? TmdbId,
    int? TvdbId,
    MetadataSource MetadataSource,
    MatchState MatchState,
    string? ResolvedBy,
    ImageRef? Primary,
    ImageRef? Backdrop,
    ImageRef? Logo,
    int? SeasonNumber,
    int? EpisodeNumber,
    int? EpisodeNumberEnd,
    ExtraType? ExtraType,
    Guid? ParentId,
    Guid? SeriesId,
    string? SeriesTitle,
    DateTime DateAdded,
    DateTime? MetadataRefreshedAt,
    string? TmdbEpisodeGroupId,
    IReadOnlyList<FileDetail> Files,
    IReadOnlyList<SeasonDetail> Seasons,
    IReadOnlyList<ItemSummary> Extras,
    IReadOnlyList<CreditResponse> Cast,
    IReadOnlyList<CreditResponse> Crew,
    bool Played,
    bool IsFavorite,
    int? UnplayedCount,
    int? PlayedCount,
    long? PositionTicks,
    double? Progress,
    ItemSummary? PlayNext,
    IReadOnlyList<CollectionRef> Collections,
    RecordingInfo? Recording,
    int? MinAge,
    int? ChosenAge);

/// <param name="Age">The minimum age (0 to 18), over the rating's; null goes back to the rating.</param>
public sealed record AgeRatingRequest(int? Age);

/// <summary>A TV recording's programme: its episode title, channel and air time, whether it's whole and what went wrong.</summary>
public sealed record RecordingInfo(
    Guid Id, string? SubTitle, Guid? ChannelId, string ChannelName, DateTime AiredAt, DateTime EndsAt, bool Complete, string? Problem, bool CreatedByMe);

/// <summary>A collection a movie is in (the ones that show).</summary>
public sealed record CollectionRef(Guid Id, string Name);

/// <summary>A collection in a library's Collections view: its films here, and how many of them are unwatched.</summary>
public sealed record CollectionSummary(Guid Id, string Name, ImageRef? Poster, int Count, int Unplayed);

/// <summary>
/// A collection's page: its films here (by release), how many TMDB counts (<c>PartCount</c>: "3 of 9"), TMDB's id
/// (null: one an admin made), whether an admin renamed it, wrote its description, or chose its image.
/// </summary>
public sealed record CollectionDetail(
    Guid Id,
    string Name,
    string? Overview,
    ImageRef? Poster,
    ImageRef? Backdrop,
    int? PartCount,
    int? TmdbId,
    bool Renamed,
    bool OverviewEdited,
    bool CustomImage,
    IReadOnlyList<ItemSummary> Items);

/// <summary>A collection in the admin's picker: its films, whether an admin made it, and whether the film asked about is in it.</summary>
public sealed record CollectionOption(Guid Id, string Name, int Count, bool Custom, bool Contains);

public sealed record CreateCollectionRequest(string Name, string? Overview, IReadOnlyList<Guid> ItemIds);

/// <summary>
/// A collection's name and description. For a TMDB collection an empty one gives it TMDB's back; TMDB's text sent
/// unchanged stays TMDB's.
/// </summary>
public sealed record UpdateCollectionRequest(string Name, string? Overview);

/// <summary>
/// After taking a film out: whether the collection is gone: deleted (one an admin made, with no films left) or no
/// longer shown (a TMDB collection with one film left).
/// </summary>
public sealed record CollectionChange(bool Gone);

public sealed record CollectionHit(Guid Id, string Name, ImageRef? Poster, int Count);

// ---- Home, search, people ------------------------------------------------------------------------

/// <summary>
/// A "Recently Added" entry. For shows: the series, how many of its episodes came in the week before its newest
/// one, and that newest episode.
/// </summary>
public sealed record LatestItem(ItemSummary Item, int NewEpisodes, ItemSummary? Episode);

/// <param name="Albums">A music library's newest albums (its <paramref name="Latest"/> is empty).</param>
public sealed record HomeLibrary(Guid LibraryId, string Name, LibraryType Type, IReadOnlyList<LatestItem> Latest, IReadOnlyList<AlbumSummary> Albums);

/// <summary>A Continue Watching / Next Up card: the item and a 16:9 picture (episode still, else backdrop, else poster).</summary>
public sealed record HomeEntry(ItemSummary Item, ImageRef? Thumb);

/// <param name="PlayedRecently">Albums this user played songs of, the latest first.</param>
public sealed record HomeResponse(
    IReadOnlyList<HomeEntry> ContinueWatching,
    IReadOnlyList<HomeEntry> NextUp,
    IReadOnlyList<HomeLibrary> Libraries,
    IReadOnlyList<AlbumSummary> PlayedRecently);

public sealed record SearchHit(
    Guid Id,
    ItemKind Kind,
    string Title,
    int? Year,
    ImageRef? Image,
    string? SeriesTitle,
    int? SeasonNumber,
    int? EpisodeNumber,
    int? EpisodeNumberEnd,
    /// <summary>Music: an album's artist, a song's artists.</summary>
    string? Subtitle = null,
    /// <summary>Music: a song's album.</summary>
    Guid? ParentId = null);

public sealed record PersonHit(Guid Id, string Name, ImageRef? Image);

public sealed record SearchResponse(
    IReadOnlyList<SearchHit> Movies,
    IReadOnlyList<SearchHit> Series,
    IReadOnlyList<SearchHit> Episodes,
    IReadOnlyList<PersonHit> People,
    IReadOnlyList<CollectionHit> Collections,
    IReadOnlyList<SearchHit> Artists,
    IReadOnlyList<SearchHit> Albums,
    IReadOnlyList<SearchHit> Tracks);

/// <summary>A movie or series a person is in, once, with all their parts in it (characters first, then jobs).</summary>
public sealed record PersonCredit(ItemSummary Item, IReadOnlyList<string> Roles);

public sealed record PersonDetail(
    Guid Id,
    string Name,
    ImageRef? Image,
    string? Biography,
    DateOnly? Birthday,
    DateOnly? Deathday,
    string? Birthplace,
    int TmdbId,
    IReadOnlyList<PersonCredit> Credits);

// ---- Playback ------------------------------------------------------------------------------------

/// <summary>
/// Everything the player needs to decide how to play an item in this browser: the streams with RFC 6381 codec strings,
/// the subtitle tracks (embedded and sidecar files), and what comes next. Times are seconds, file-relative.
/// For a DVD, <c>Disc</c> says which title; its duration, streams and chapters are that title's.
/// <c>Network</c> is where the request came from, coarsely (<c>ClientNetwork</c>): the player remembers its speed per
/// network, to know when to test the connection before a film starts on Auto. <c>ShowSubtitles</c>: for an episode,
/// the subtitles this user last picked in its show. <c>Version</c> is the file's (its id, size and modification time,
/// <c>FileVersion</c>): the phone app compares a download's with it to know whether the server's copy changed since.
/// <c>BlurayTitle</c>: a Blu-ray's video besides the film ("0:121"). It plays like a file, with this as <c>title</c> on every
/// request, and keeps no resume point (the item is the film).
/// </summary>
public sealed record PlaybackInfo(
    Guid ItemId,
    ItemKind Kind,
    string Title,
    string? SeriesTitle,
    Guid? SeriesId,
    int? SeasonNumber,
    int? EpisodeNumber,
    int? EpisodeNumberEnd,
    Guid FileId,
    IReadOnlyList<PlaybackFile> Files,
    string? Container,
    string Mime,
    double Duration,
    PlaybackVideo? Video,
    IReadOnlyList<PlaybackAudio> Audio,
    IReadOnlyList<PlaybackSubtitle> Subtitles,
    PlaybackNext? NextEpisode,
    ImageRef? Poster,
    ImageRef? Backdrop,
    bool CanTranscode,
    string Network,
    IReadOnlyList<PlaybackChapter> Chapters,
    PlaybackRecording? Recording,
    PlaybackDisc? Disc,
    SubtitleChoice? ShowSubtitles,
    string Version,
    string? BlurayTitle);

/// <summary>
/// The file is a DVD (an ISO image or a VIDEO_TS folder): <c>Title</c> is the title playing ("1:1", title set and PGC),
/// <c>IsMain</c> whether it's the main title (the one that keeps the film's resume point). Discs are always converted.
/// </summary>
/// <param name="Angle">The angle playing (1 to <c>Angles</c>; a title without angle blocks has 1).</param>
public sealed record PlaybackDisc(string Title, bool IsMain, int Angle, int Angles);

/// <summary>A TV recording's episode title, channel and air time (the player shows them under the title).</summary>
public sealed record PlaybackRecording(string? SubTitle, string ChannelName, DateTime AiredAt);

public sealed record PlaybackFile(Guid Id, string Label);

/// <param name="Interlaced">The probe says the fields are interlaced (TV, a recording as broadcast): browsers show them combed, a transcode deinterlaces.</param>
/// <param name="CodecTag">The codec's name in the container ("hvc1", "hev1"): Apple's players show no picture for HEVC tagged "hev1".</param>
public sealed record PlaybackVideo(
    int Index, string Codec, string? Profile, int? BitDepth, int? Width, int? Height, double? FrameRate, string? Hdr, int? DvProfile,
    string? CodecString, long? Bitrate, bool Interlaced, string? CodecTag);

/// <param name="BrowserSafe">False for AC-3, E-AC-3, DTS, TrueHD…: always converted, whatever the browser says.</param>
/// <param name="Copyable">Can be copied into fragmented MP4 as is (AAC, MP3, Opus, FLAC).</param>
public sealed record PlaybackAudio(
    int Index, string Codec, int? Channels, string? Language, string Label, bool IsDefault, string? CodecString, bool BrowserSafe, bool Copyable);

/// <param name="Text">Text subtitles are drawn by the player.</param>
/// <param name="Burnable">A picture subtitle (PGS, DVD, VobSub) that a transcode can draw into the video.</param>
/// <param name="DiscStream">
/// A DVD title's logical subpicture stream: the player draws it (from <c>/api/discs/{file}/subtitles</c>), or where its
/// full screen is the system's (the iPhone) has it drawn into the picture (<c>burn</c>).
/// </param>
/// <param name="Pictures">
/// A picture subtitle the player draws itself (PGS and DVD, embedded or a sidecar), from
/// <c>/api/files/{file}/subtitles/{key}/pictures</c>; where its full screen is the system's, it's still drawn into the
/// picture (<c>burn</c>). Feature <c>picture-subtitles</c>.
/// </param>
public sealed record PlaybackSubtitle(
    string Key, bool Text, bool External, string? Language, string Label, bool Forced, bool IsDefault, bool Burnable, int? DiscStream,
    bool Pictures);

/// <summary>
/// The subtitles picked in a show, so its next episodes start with the same: <c>Off</c>, or a track as it's described
/// (each episode's tracks have their own keys).
/// </summary>
public sealed record SubtitleChoice(bool Off, string? Language, string? Label, bool Forced);

/// <param name="ItemId">The episode they were picked in; the choice is kept for its show.</param>
public sealed record ShowSubtitlesRequest(Guid ItemId, SubtitleChoice Choice);

public sealed record PlaybackNext(Guid Id, string Title, int? SeasonNumber, int? EpisodeNumber, int? EpisodeNumberEnd);

/// <summary>A chapter: where it starts (seconds, like <c>Duration</c>) and its title if the file names it.</summary>
public sealed record PlaybackChapter(double Start, string? Title);

/// <summary>
/// A video's seek previews: <c>Count</c> of <c>Total</c> thumbnails made (complete when equal), one per <c>Interval</c>
/// seconds (thumbnail k stands for <c>[k · interval, (k + 1) · interval)</c>), each <c>Width</c> × <c>Height</c>, in
/// sheets of <c>Columns</c> × <c>Rows</c> at <c>/api/files/{id}/trickplay/{n}.webp?v={version}</c>.
/// <c>Picture</c> (feature <c>picture-area</c>): the part of the frame inside black bars, for players to fit to the
/// window; null without bars, and until every thumbnail is made.
/// <c>Finer</c>: all of these are made, and a set with more thumbnails is still to come, under another <c>Version</c>.
/// </summary>
public sealed record TrickplayInfo(double Interval, int Width, int Height, int Columns, int Rows, int Count, int Total, string Version, PictureArea? Picture, bool Finer);

/// <summary>A stretch of a file in file-relative seconds.</summary>
public sealed record SegmentSpan(double Start, double End);

/// <summary>
/// An episode's intro and end credits as far as they're known; <c>Complete</c> once the background pass is done with it
/// (always for anything but an episode, which has neither).
/// </summary>
public sealed record MediaSegmentsInfo(SegmentSpan? Intro, SegmentSpan? Credits, bool Complete);

public sealed record KeyframeResponse(double Time);

/// <summary>A converted stream as HLS: its <paramref name="Id"/> (to end it) and the path of its playlist.</summary>
public sealed record HlsStreamResponse(string Id, string Url);

public sealed record SubtitleStatusResponse(SubtitleState State, string? Message);

/// <summary>
/// Where playback is. <paramref name="Ended"/>: the video reached its end. <paramref name="SecondsAgo"/>: an app's
/// report sent late (watched offline): how long ago it was there. It's ignored when the item's watch state changed
/// since (watch-sync, docs/playback.md).
/// </summary>
public sealed record ProgressRequest(Guid ItemId, long PositionTicks, bool Ended, double? SecondsAgo = null);

public sealed record ProgressResponse(bool Played, long? PositionTicks, double? Progress, int PlayCount);

// ---- User data -----------------------------------------------------------------------------------

/// <summary>
/// Sets played and/or favourite; a field left out stays as it is. Played on a series or season sets all its episodes.
/// <paramref name="SecondsAgo"/>: an app's played or unplayed sent late (marked offline): how long ago; it's ignored for
/// an episode or film whose watch state changed since (watch-sync, docs/playback.md).
/// </summary>
public sealed record UserDataRequest(bool? Played, bool? IsFavorite, double? SecondsAgo = null);

/// <summary>
/// One user's state for an item. For a series or season, Played and the counts are derived from its episodes that have a
/// file (Specials don't count towards the series); Played needs at least one such episode.
/// </summary>
public sealed record UserDataResponse(bool Played, bool IsFavorite, int? UnplayedCount, int? PlayedCount);

// ---- Identify ------------------------------------------------------------------------------------

/// <summary>A TMDB entry Identify offers. The poster comes straight from TMDB (small, only shown in the dialog).</summary>
public sealed record IdentifyCandidateResponse(int TmdbId, string Title, string? OriginalTitle, int? Year, string? Overview, string? PosterUrl, bool IsCurrent);

public sealed record IdentifyRequest(int TmdbId);

/// <summary>One of TMDB's alternative episode orders for a series ("Absolute Order", "DVD", ...).</summary>
public sealed record EpisodeOrderOption(string Id, string Name, string Kind, int Seasons, int Episodes);

/// <summary>The orders on offer and the one in use (null = TMDB's default seasons).</summary>
public sealed record EpisodeOrdersResponse(string? Current, IReadOnlyList<EpisodeOrderOption> Orders);

public sealed record EpisodeOrderRequest(string? GroupId);
