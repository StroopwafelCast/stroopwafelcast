namespace StroopwafelCast.Core.Configuration;

public sealed class StroopwafelCastOptions
{
    public const string Section = "StroopwafelCast";

    /// <summary>Config/state directory: database, image cache, keys, logs. /config in Docker.</summary>
    public string? DataDir { get; set; }

    /// <summary>Directory containing ffmpeg and ffprobe. Empty = look on PATH.</summary>
    public string? FfmpegDir { get; set; }

    /// <summary>
    /// Reverse proxies whose X-Forwarded-For/Proto are believed (so HTTPS gives Secure cookies and the login limit sees
    /// the real client): <c>private</c> (loopback and private networks, the default: a proxy on the same host, LAN or
    /// Docker network), a comma-separated list of addresses and networks (<c>172.18.0.0/16, 10.0.0.2</c>), or empty for none.
    /// </summary>
    public string KnownProxies { get; set; } = "private";

    /// <summary>
    /// Addresses that count as the home network (docs/sign-in-security.md): first-run setup, sign-in codes and
    /// administrators' passwords are allowed from there, and sign-ins from there are never paused. <c>private</c> (the
    /// default: private networks, loopback and Tailscale's 100.64.0.0/10), a comma-separated list that may include
    /// <c>private</c> (<c>private, 2a02:a46::/64</c>), or <c>none</c> (a server of its own on the internet: no one is home).
    /// </summary>
    public string HomeNetworks { get; set; } = "private";

    public TmdbOptions Tmdb { get; set; } = new();

    public ImageOptions Images { get; set; } = new();

    public ScanOptions Scan { get; set; } = new();

    public LiveTvOptions LiveTv { get; set; } = new();
    public RadioOptions Radio { get; set; } = new();

    public TranscodingOptions Transcoding { get; set; } = new();

    public ImportOptions Import { get; set; } = new();

    public DiscOptions Discs { get; set; } = new();

    public MusicInfoOptions MusicInfo { get; set; } = new();

    public TrickplayOptions Trickplay { get; set; } = new();

    public SegmentOptions Segments { get; set; } = new();

    public LoudnessOptions Loudness { get; set; } = new();

    public DiscoveryOptions Discovery { get; set; } = new();
}

/// <summary>
/// Answering apps that look for servers on the network (<c>DiscoveryService</c>, docs/discovery.md): a UDP question
/// on <see cref="Port"/>, answered with this server's id and HTTP port. Broadcasts don't cross Docker's bridge network,
/// so a container there is found by the apps' scan of port 8097 instead; this is for host networking and installs
/// without Docker.
/// </summary>
public sealed class DiscoveryOptions
{
    public bool Enabled { get; set; } = true;

    public int Port { get; set; } = 8097;
}

/// <summary>
/// Episodes' intros and end credits (<c>Segments/SegmentService</c>): found in the background after a scan from audio a
/// season's episodes share (and dark frames at the end), for the film player's Skip intro and Up next.
/// </summary>
public sealed class SegmentOptions
{
    /// <summary>Look for them (per library behind <c>Library.FindIntros</c>); off, only chapters named so count.</summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// Songs' loudness (<c>Music/LoudnessService</c>): measured in the background after a music scan (or taken from the
/// files' ReplayGain tags), so players can play every song about as loud.
/// </summary>
public sealed class LoudnessOptions
{
    /// <summary>Measure songs (per library behind <c>Library.MeasureLoudness</c>); off, only the files' own tags count.</summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// Seek previews (trickplay): thumbnails of a video every few seconds, made in the background after a scan
/// (<c>Trickplay/TrickplayService</c>) and shown above the film player's seek bar.
/// </summary>
public sealed class TrickplayOptions
{
    /// <summary>Make them (per library behind <c>Library.SeekPreviews</c>); off, nothing is made and nothing is shown.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// The first round: a thumbnail per this many seconds of video, for every video before any gets more (the user's
    /// call, 2026-11-21: every 10 s took ~17 hours for the dev library over SMB; a minute is ~3).
    /// </summary>
    public double IntervalSeconds { get; set; } = 60;

    /// <summary>The second round: a thumbnail per this many seconds. 0, or not less than the first round's: no second round.</summary>
    public double FineIntervalSeconds { get; set; } = 10;

    /// <summary>A thumbnail's width in pixels (its height follows the picture's shape).</summary>
    public int Width { get; set; } = 320;
}

/// <summary>
/// Music libraries' artist pictures and info from the internet (<c>Music/Online</c>): MusicBrainz, Wikidata, Wikipedia,
/// Deezer and the Cover Art Archive, no keys. Per library behind <c>Library.FetchFromInternet</c> (lyrics: <c>Library.FetchLyrics</c>); tests point the URLs at fakes.
/// LRCLIB's address and the server-wide lyrics switch are <c>Metadata.MetadataSettings</c> (Administration → Music).
/// </summary>
public sealed class MusicInfoOptions
{
    /// <summary>Look artists up in the background after a scan and on a first visit; tests turn it off.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// The app's contact in the User-Agent (MusicBrainz's and Wikimedia's rule: who to reach when a client misbehaves);
    /// the app's, not a user's: every install sends it.
    /// </summary>
    public string Contact { get; set; } = "https://github.com/StroopwafelCast/stroopwafelcast";

    public string MusicBrainzUrl { get; set; } = "https://musicbrainz.org/ws/2/";
    public string WikidataUrl { get; set; } = "https://www.wikidata.org/";

    /// <summary>A Wikipedia in a language: <c>{0}</c> is its code ("nl").</summary>
    public string WikipediaUrl { get; set; } = "https://{0}.wikipedia.org/";

    public string CommonsUrl { get; set; } = "https://commons.wikimedia.org/";
    public string DeezerUrl { get; set; } = "https://api.deezer.com/";
    public string CoverArtUrl { get; set; } = "https://coverartarchive.org/";
    public string ListenBrainzUrl { get; set; } = "https://api.listenbrainz.org/";

    /// <summary>MusicBrainz asks for at most one request a second.</summary>
    public double MusicBrainzPerSecond { get; set; } = 1;

    /// <summary>An artist is looked up again after this many days.</summary>
    public double RefreshDays { get; set; } = 90;

    /// <summary>A first visit to an artist page waits this long for their info (then shows the page; the lookup carries on).</summary>
    public double ArtistTimeoutSeconds { get; set; } = 6;

    /// <summary>Asking for a song's lyrics waits this long for LRCLIB (then answers "pending"; the lookup carries on).</summary>
    public double LyricsTimeoutSeconds { get; set; } = 6;
}

public sealed class DiscOptions
{
    /// <summary>Prepare every DVD's menus in the background after a scan (<c>DvdMenuPreparer</c>); otherwise on first open.</summary>
    public bool Prepare { get; set; } = true;

    /// <summary>A disc's other titles list as extras on the item page from this long (warnings and logos are shorter).</summary>
    public double MinExtraSeconds { get; set; } = 30;
}

/// <summary>The watch-history import (M11). Plex's sign-in goes through plex.tv; tests and the e2e point it at fakes.</summary>
public sealed class ImportOptions
{
    public string PlexTvUrl { get; set; } = "https://plex.tv/";

    /// <summary>Plex's sign-in page; the PIN's code and our client id go after its <c>#?</c>.</summary>
    public string PlexAuthUrl { get; set; } = "https://app.plex.tv/auth";
}

public sealed class ImageOptions
{
    /// <summary>Download the TMDB artwork pages show in the background after a scan (<c>ArtworkPrefetcher</c>).</summary>
    public bool Prefetch { get; set; } = true;

    /// <summary>Downloads at the same time; the TMDB client has 8 image slots, the rest stay free for what people view.</summary>
    public int PrefetchConcurrency { get; set; } = 2;
}

public sealed class TranscodingOptions
{
    /// <summary>
    /// "Auto" (NVENC when a test encode works, else Intel/AMD through VAAPI, else the CPU), "Nvenc", "Vaapi" or "Cpu".
    /// The choice in Administration → System → Transcoding overrides it once made.
    /// </summary>
    public string Hardware { get; set; } = "Auto";

    /// <summary>
    /// Video transcodes at once; null: 6 on NVENC (this driver allows 12 sessions), 4 on VAAPI (a UHD 630 ran three 4K HDR
    /// at 1.4× each, six 1080p at 3.5×), 2 on the CPU (each takes ~9 cores).
    /// The choice in Administration → System → Transcoding overrides it once made.
    /// </summary>
    public int? MaxTranscodes { get; set; }

    /// <summary>Test the hardware in the background at startup (off in tests: a first transcode tests it anyway).</summary>
    public bool DetectAtStartup { get; set; } = true;
}

public sealed class LiveTvOptions
{
    /// <summary>Refresh playlists and guides when they're due (each source has its own interval). Tests turn it off.</summary>
    public bool AutoRefresh { get; set; } = true;

    /// <summary>The refresh interval new playlists start with.</summary>
    public int DefaultPlaylistHours { get; set; } = 24;

    /// <summary>The refresh interval new guides start with.</summary>
    public int DefaultGuideHours { get; set; } = 12;

    /// <summary>How long a proxy URL handed to a player stays valid. Playlists hand out fresh ones on every reload.</summary>
    public double ProxyTokenHours { get; set; } = 12;

    /// <summary>How far back a converted playlist channel (raw MPEG-TS, HLS browsers can't decode) can be rewound, in minutes.</summary>
    public int PauseMinutes { get; set; } = 30;

    /// <summary>The bitrate cap of a converted playlist channel's transcode (a copied picture keeps its own).</summary>
    public int MaxrateKbps { get; set; } = 8000;

    public TunerOptions Tuners { get; set; } = new();
}

/// <summary>TV tuners (DVB sticks) built in: the Linux DVB API, or a simulator.</summary>
/// <summary>Radio: internet stations from playlists, FM and DAB+ from an RTL-SDR stick.</summary>
public sealed class RadioOptions
{
    /// <summary>How far back a station can be rewound, in minutes (the HLS window).</summary>
    public int PauseMinutes { get; set; } = 30;

    /// <summary>The AAC bitrate every station is converted to.</summary>
    public int BitrateKbps { get; set; } = 160;

    /// <summary>The DAB+ decoder (welle-cli). Default: <c>.tools/welle/welle-cli</c>, else <c>welle-cli</c> on the PATH.</summary>
    public string? WelleCli { get; set; }

    /// <summary>Decode DAB+ with StroopwafelCast's own decoder instead of welle-cli.</summary>
    public bool OwnDabDecoder { get; set; }

    public RadioTunerOptions Tuners { get; set; } = new();
}

public sealed class RadioTunerOptions
{
    /// <summary>Look for RTL-SDR sticks. Off in tests: they must never open a real stick.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>A JSON setup that replaces the sticks with simulated ones (tests, e2e, development).</summary>
    public string? Simulate { get; set; }

    /// <summary>On, and possible here: real sticks only on Linux (librtlsdr as the image has it), the simulator anywhere.</summary>
    public bool Usable => Enabled && (OperatingSystem.IsLinux() || !string.IsNullOrWhiteSpace(Simulate));
}

public sealed class TunerOptions
{
    /// <summary>Look for tuners and use them. Tests turn it off unless they simulate one.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Where the DVB devices are (/dev/dvb; in Docker pass --device /dev/dvb).</summary>
    public string DevicePath { get; set; } = "/dev/dvb";

    /// <summary>How far back a channel from a tuner can be paused or rewound (kept on disk while anyone watches).</summary>
    public int PauseMinutes { get; set; } = 30;

    /// <summary>How often an idle tuner collects the guide from the air.</summary>
    public double GuideHours { get; set; } = 6;

    /// <summary>The live conversion's bitrate cap at 1080p (8 Mbps ≈ 1.8 GB per channel per 30 minutes of pause buffer).</summary>
    public int MaxrateKbps { get; set; } = 8000;

    /// <summary>A JSON file describing simulated tuners (tests, e2e, trying the UI without an antenna); replaces the real ones.</summary>
    public string? Simulate { get; set; }

    /// <summary>On, and possible here: real tuners only on Linux (the DVB API), the simulator anywhere.</summary>
    public bool Usable => Enabled && (OperatingSystem.IsLinux() || !string.IsNullOrWhiteSpace(Simulate));
}

public sealed class ScanOptions
{
    /// <summary>Scan a library right after it's created or its folders change.</summary>
    public bool AutoScan { get; set; } = true;

    /// <summary>Rescan libraries whose last scan is older than this. 0 turns periodic scans off.</summary>
    public double IntervalHours { get; set; } = 6;

    /// <summary>How often library folders are checked for going offline or coming back (<see cref="Scanning.LibraryHealth"/>). 0 turns it off.</summary>
    public double CheckFoldersSeconds { get; set; } = 15;

    /// <summary>
    /// Watch library folders on this machine's own disks and scan a library once what changed has settled
    /// (<see cref="Scanning.LibraryWatcher"/>). Network shares aren't watched: their server doesn't tell us about changes.
    /// </summary>
    public bool Watch { get; set; } = true;

    /// <summary>A watched library is scanned only after this long without a file event (a copy writes all the time)...</summary>
    public double WatchQuietSeconds { get; set; } = 10;

    /// <summary>...and once no file that was added or written to has changed size or time for this long.</summary>
    public double WatchSettleSeconds { get; set; } = 5;

    /// <summary>A library that keeps changing (a download writing into it) is scanned anyway after this long.</summary>
    public double WatchMaxWaitMinutes { get; set; } = 30;

    /// <summary>Run ffprobe on new and changed files.</summary>
    public bool Probe { get; set; } = true;

    public int ProbeConcurrency { get; set; } = 2;
}

public sealed class TmdbOptions
{
    public string BaseUrl { get; set; } = "https://api.themoviedb.org/3/";

    public string ImageBaseUrl { get; set; } = "https://image.tmdb.org/t/p/";

    /// <summary>Global limit for API calls (TMDB tolerates about 50/s).</summary>
    public int RequestsPerSecond { get; set; } = 20;

    /// <summary>Items fetched at the same time during a scan.</summary>
    public int Concurrency { get; set; } = 4;

    /// <summary>Matched items are refreshed, and unmatched ones searched again, after this many days.</summary>
    public double RefreshDays { get; set; } = 30;

    /// <summary>Per attempt; retries get a fresh timeout.</summary>
    public double RequestTimeoutSeconds { get; set; } = 15;

    /// <summary>How long a person page waits for a first-time bio from TMDB before it shows what it has.</summary>
    public double PersonTimeoutSeconds { get; set; } = 2;
}
