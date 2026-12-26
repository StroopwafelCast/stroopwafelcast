using StroopwafelCast.Core.LiveTv.Tuners;

namespace StroopwafelCast.Core.Entities;

/// <summary>
/// What a channel's stream is: HLS (relayed, or converted when browsers can't decode it), raw MPEG-TS (always
/// converted), or something StroopwafelCast can't play (DASH, files, RTMP…).
/// </summary>
public enum ChannelKind
{
    Hls,
    Unsupported,
    Ts,
}

/// <summary>How a channel's guide is chosen: by tvg-id, by the admin, or not at all.</summary>
public enum GuideOverride
{
    Auto,
    Manual,
    None,
}

/// <summary>How the channel's current guide mapping came about.</summary>
public enum GuideMatch
{
    None,
    TvgId,
    Manual,
}

/// <summary>Where a playlist's channels come from: an M3U file or URL, an Xtream Codes account or a tvheadend server.</summary>
public enum PlaylistKind
{
    M3u,
    Xtream,
    Tvheadend,
}

/// <summary>
/// An M3U playlist (a URL or a file on the server) that lists live channels or radio stations, an Xtream Codes
/// account or a tvheadend server (<see cref="Kind"/>; then <see cref="Location"/> is the server).
/// </summary>
public sealed class M3uSource
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Name { get; set; }

    /// <summary>An http(s) URL or an absolute file path. Files are only read.</summary>
    public required string Location { get; set; }

    /// <summary>
    /// It's at home (or a file), so its channels, logos and guide may be at home too (<see cref="LiveTv.SourceHome"/>).
    /// Looked up when an admin saves it, never by itself later. Null: not known yet, treated as on the internet.
    /// </summary>
    public bool? AtHome { get; set; }

    /// <summary>Sent when fetching the playlist and, through the proxy, its streams.</summary>
    public string? UserAgent { get; set; }

    public string? Referrer { get; set; }

    public int RefreshHours { get; set; } = 24;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastAttemptAt { get; set; }

    /// <summary>When the last successful refresh finished.</summary>
    public DateTime? LastRefreshAt { get; set; }

    public string? LastError { get; set; }
    public int ChannelCount { get; set; }

    /// <summary>The guide URLs the playlist's header names (url-tvg), as a JSON string array.</summary>
    public string? GuideUrlsJson { get; set; }

    /// <summary>TV channels (Live TV) or radio stations (Radio); fixed once the playlist is added.</summary>
    public SourcePurpose Purpose { get; set; }

    /// <summary>
    /// How many of its channels may stream at once, as the admin set it; null: no limit (an Xtream account's own
    /// <c>max_connections</c> applies too, the lower wins).
    /// </summary>
    public int? MaxStreams { get; set; }

    public PlaylistKind Kind { get; set; }

    /// <summary>An Xtream account's username; a tvheadend server's user, null when it asks for no login.</summary>
    public string? Username { get; set; }

    /// <summary>An Xtream account's or tvheadend user's password, encrypted (<see cref="Configuration.ISecretProtector"/>); never sent to a browser.</summary>
    public string? ProtectedPassword { get; set; }

    /// <summary>An Xtream account's channels as MPEG-TS links even when it offers HLS.</summary>
    public bool PreferTs { get; set; }

    /// <summary>
    /// What the provider said about the account at the last refresh (<see cref="LiveTv.Xtream.XtreamAccount"/>), or a
    /// tvheadend server about itself (<see cref="LiveTv.Tvheadend.TvheadendServer"/>), JSON.
    /// </summary>
    public string? AccountJson { get; set; }

    /// <summary>Every group the playlist had at the last refresh, with its channel count (<see cref="LiveTv.GroupCount"/>), JSON.</summary>
    public string? GroupsJson { get; set; }

    /// <summary>The groups whose channels are imported, JSON; null: every group.</summary>
    public string? IncludedGroupsJson { get; set; }

    /// <summary>The groups there were when the admin chose (JSON): a group not among them is new, and stays out.</summary>
    public string? KnownGroupsJson { get; set; }
}

/// <summary>Where a guide comes from: an XMLTV file or URL, or a tuner's broadcast (EIT).</summary>
public enum EpgSourceKind
{
    Xmltv,
    OverTheAir,
}

/// <summary>
/// A guide: an XMLTV file or URL (plain or gzip; downloaded copies live in data/cache/epg), or the guide a tuner
/// receives from the air (<see cref="Kind"/> OverTheAir, owned by <see cref="TunerSourceId"/>, written from the EIT,
/// never refreshed or edited like XMLTV).
/// </summary>
public sealed class EpgSource
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Name { get; set; }

    /// <summary>A URL or file for XMLTV; <c>tuner:{source id}</c> for a guide from the air.</summary>
    public required string Location { get; set; }

    public EpgSourceKind Kind { get; set; }
    public Guid? TunerSourceId { get; set; }

    /// <summary>
    /// The Xtream account (<c>xmltv.php</c>, <c>Location = xtream:{id}</c>) or tvheadend server (<c>/xmltv/channels</c>,
    /// <c>Location = tvh:{id}</c>) whose guide this is; it goes with it.
    /// </summary>
    public Guid? M3uSourceId { get; set; }

    /// <summary>As <see cref="M3uSource.AtHome"/>; of a guide that belongs to an account or server, that one's counts.</summary>
    public bool? AtHome { get; set; }

    public int RefreshHours { get; set; } = 12;

    /// <summary>When two guides have a channel with the same id, the lower order wins.</summary>
    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastAttemptAt { get; set; }
    public DateTime? LastRefreshAt { get; set; }
    public string? LastError { get; set; }
    public int ChannelCount { get; set; }
    public int ProgrammeCount { get; set; }
    public DateTime? CoverageStartUtc { get; set; }
    public DateTime? CoverageEndUtc { get; set; }
}

/// <summary>A channel as a guide lists it; kept for every guide channel so the admin can map channels by hand.</summary>
public sealed class EpgChannel
{
    public Guid EpgSourceId { get; set; }
    public required string XmltvId { get; set; }
    public string? DisplayName { get; set; }
    public string? IconUrl { get; set; }
}

/// <summary>
/// A live channel: from an M3U playlist (<see cref="M3uSourceId"/>) or a TV tuner (<see cref="TunerSourceId"/>,
/// exactly one of them). Named TvChannel to stay clear of System.Threading.Channels.
/// </summary>
public sealed class TvChannel
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid? M3uSourceId { get; set; }

    public Guid? TunerSourceId { get; set; }

    /// <summary>The multiplex a tuner channel is on, and its service id there.</summary>
    public Guid? TunerMuxId { get; set; }

    public int? ServiceId { get; set; }

    /// <summary>Order in the playlist.</summary>
    public int Position { get; set; }

    public string? TvgId { get; set; }
    public string? TvgName { get; set; }
    public required string Name { get; set; }

    /// <summary>Renamed by an admin: refreshes and rescans keep the name.</summary>
    public bool NameLocked { get; set; }

    /// <summary>The name the source gives, also while an admin's shows. Null until the next refresh for channels renamed before it was kept.</summary>
    public string? SourceName { get; set; }

    /// <summary>
    /// The channel number as shown ("5", "5.1"), unique over every source (<see cref="StroopwafelCast.Core.LiveTv.ChannelNumbering"/>, set when
    /// channels are mapped); <see cref="SortNumber"/> orders by it.
    /// </summary>
    public string? Number { get; set; }

    /// <summary>The number the source gives: the playlist's tvg-chno (or a numeric channel-id), the broadcast's LCN.</summary>
    public string? SourceNumber { get; set; }

    /// <summary>The number an admin gave: it claims before every source's.</summary>
    public string? ChosenNumber { get; set; }

    public double SortNumber { get; set; }
    public string? Group { get; set; }

    /// <summary>The group is an admin's: refreshes and rescans keep it.</summary>
    public bool GroupLocked { get; set; }

    /// <summary>The group the source gives, also while an admin's shows.</summary>
    public string? SourceGroup { get; set; }

    /// <summary>What the playlist's link says (its extension); <see cref="SniffedKind"/> overrides it.</summary>
    public ChannelKind Kind { get; set; }

    /// <summary>What the stream turned out to be when played (a link without .ts that sends raw MPEG-TS); cleared when the link changes.</summary>
    public ChannelKind? SniffedKind { get; set; }

    /// <summary>
    /// Played converted although it's HLS: its variants are all in codecs browsers can't decode, or a browser failed to
    /// decode it. Cleared when the link changes; the admin can turn it off.
    /// </summary>
    public bool Convert { get; set; }

    /// <summary>The playlist's logo URL. The logo shown (this, else the guide channel's icon) is <see cref="LogoImageId"/>.</summary>
    public string? LogoUrl { get; set; }

    public Guid? LogoImageId { get; set; }
    public string? LogoImageHash { get; set; }

    /// <summary>The stream (playlists), or <c>dvb:{onid}.{sid}</c> for a tuner channel (only used to recognise it in a rescan).</summary>
    public required string StreamUrl { get; set; }

    /// <summary>From #EXTVLCOPT; browsers can't send these, so such channels always play through the proxy.</summary>
    public string? UserAgent { get; set; }

    public string? Referrer { get; set; }

    /// <summary>
    /// Deleted by an admin. The row stays, so a refresh or rescan recognises the channel and leaves it deleted, and
    /// restoring brings everything back.
    /// </summary>
    public bool Hidden { get; set; }

    /// <summary>
    /// The admin's order (Administration → Live TV, drag and drop): lists go by it, then by number. Null: not placed
    /// (a channel that came after the last move goes after the placed ones). Refreshes and rescans never change it.
    /// </summary>
    public int? DisplayOrder { get; set; }

    public GuideOverride GuideOverride { get; set; }
    public Guid? OverrideEpgSourceId { get; set; }
    public string? OverrideXmltvId { get; set; }

    /// <summary>The guide channel in use, resolved from the override or the tvg-id.</summary>
    public Guid? EpgSourceId { get; set; }

    public string? XmltvId { get; set; }
    public GuideMatch GuideMatch { get; set; }
}

/// <summary>A guide entry for a mapped channel, in UTC.</summary>
public sealed class Programme
{
    public long Id { get; set; }
    public Guid EpgSourceId { get; set; }
    public required string XmltvId { get; set; }
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public required string Title { get; set; }
    public string? SubTitle { get; set; }
    public string? Description { get; set; }

    /// <summary>JSON string array.</summary>
    public string? CategoriesJson { get; set; }

    public string? IconUrl { get; set; }
    public int? Season { get; set; }
    public int? Episode { get; set; }
    public int? Year { get; set; }
    public bool IsLive { get; set; }
    public bool IsNew { get; set; }
    public bool IsRepeat { get; set; }
}

/// <summary>How a tuner receives: an antenna (DVB-T/T2) now; cable and satellite later.</summary>
public enum TunerSignal
{
    Antenna,
}

/// <summary>A TV tuner device (a DVB stick) whose channels are in Live TV. One per device.</summary>
public sealed class TunerSource
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Name { get; set; }

    /// <summary>The device's stable key (<c>usb:{vendor}:{product}:{serial}</c>).</summary>
    public required string DeviceKey { get; set; }

    /// <summary>The product as last seen ("Hauppauge WinTV-dualHD"), shown while it's unplugged.</summary>
    public required string DeviceName { get; set; }

    public TunerSignal Signal { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastScanAt { get; set; }
    public string? LastError { get; set; }
    public int ChannelCount { get; set; }

    /// <summary>What the last scan found (<see cref="StroopwafelCast.Core.LiveTv.Tuners.TunerScanSummary"/>), JSON.</summary>
    public string? ScanSummaryJson { get; set; }
}

/// <summary>A multiplex (one frequency, several channels) a tuner source found.</summary>
public sealed class TunerMux
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TunerSourceId { get; set; }
    public DeliverySystem System { get; set; }
    public long FrequencyHz { get; set; }
    public int BandwidthHz { get; set; }
    public int? PlpId { get; set; }
    public int TransportStreamId { get; set; }
    public int OriginalNetworkId { get; set; }
    public string? NetworkName { get; set; }
    public double? SignalDbm { get; set; }
    public double? CnrDb { get; set; }
    public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;

    public TuneRequest Tuning => new(System, FrequencyHz, BandwidthHz, PlpId);
}
