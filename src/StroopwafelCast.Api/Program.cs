using StroopwafelCast.Core.Network;
using System.Net;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Api.Endpoints;
using StroopwafelCast.Api.Subsonic;
using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.IO;
using StroopwafelCast.Core.Import;
using StroopwafelCast.Core.Import.Jellyfin;
using StroopwafelCast.Core.Import.Plex;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.LiveTv.Tuners;
using StroopwafelCast.Core.LiveTv.Tvheadend;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Recordings;
using StroopwafelCast.Core.Radio.Dab;
using StroopwafelCast.Core.Radio.Internet;
using StroopwafelCast.Core.Radio.Sdr;
using StroopwafelCast.Core.Metadata;
using StroopwafelCast.Core.Metadata.Tmdb;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Core.Scanning;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;
using Scalar.AspNetCore;
using Serilog;
using Serilog.Events;

// Build-time OpenAPI generation runs this Program with an inert server. Skip side effects
// (migrations, background services, file logging) in that mode.
var isGeneratingOpenApi = Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider";

// Every regular expression gives up in the end: some take ages on a text made for it, and texts come from outside.
AppContext.SetData("REGEX_DEFAULT_MATCH_TIMEOUT", TimeSpan.FromSeconds(10));
// First, before anything slow: under dotnet watch, the parent may be killed while the app is still starting.
ParentProcessWatch.Capture();
// A Windows service starts in System32: its content root (appsettings, wwwroot, relative settings) is the app's folder.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = WindowsServiceHelpers.IsWindowsService() ? AppContext.BaseDirectory : null,
});
// Started and stopped by the service manager on Windows (docs/windows.md); nothing elsewhere.
builder.Services.AddWindowsService(o => o.ServiceName = "StroopwafelCast");
// Finishing a recording can take up to 30 s (TsRecordingWriter); the default 30 s for everything isn't enough.
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(45));

// ---- Paths & options -------------------------------------------------------------------------
var stroopwafelCastSection = builder.Configuration.GetSection(StroopwafelCastOptions.Section);
builder.Services.Configure<StroopwafelCastOptions>(stroopwafelCastSection);
// The variable, the setting, else /config in a container and data/ next to the app elsewhere.
var dataDir = Environment.GetEnvironmentVariable("STROOPWAFELCAST_DATA_DIR")
    ?? stroopwafelCastSection.GetValue<string>(nameof(StroopwafelCastOptions.DataDir))
    ?? StroopwafelCastPaths.DefaultDataDir(Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true", AppContext.BaseDirectory);
// Fully qualified, not just rooted: on Windows \data is rooted but on whichever drive the process happens to be.
if (!Path.IsPathFullyQualified(dataDir))
    dataDir = Path.GetFullPath(dataDir, builder.Environment.ContentRootPath);
var paths = new StroopwafelCastPaths(dataDir);
// A command instead of the server (docs/two-factor.md).
if (args is ["turn-off-two-factor", var twoFactorUser])
{
    Environment.ExitCode = await TwoFactor.TurnOffFromCommandLineAsync(paths.DatabaseFile, twoFactorUser);
    return;
}
if (!isGeneratingOpenApi)
    paths.EnsureCreated();
// settings.json in the data folder (Windows installs are set up there; it survives upgrades): over appsettings, under
// environment variables and the command line.
var settingsFile = new JsonConfigurationSource { Path = StroopwafelCastPaths.SettingsFile(paths.DataDir), Optional = true };
settingsFile.ResolveFileProvider();
builder.Configuration.Sources.Insert(builder.Configuration.Sources.ToList().FindLastIndex(s => s is JsonConfigurationSource) + 1, settingsFile);
// Port 8097 unless something says otherwise: the image's ASPNETCORE_HTTP_PORTS, launchSettings or --urls in
// development, Urls in settings.json (applied here: the host read its addresses before that file was added).
if (builder.Configuration["urls"] is { Length: > 0 } urls)
    builder.WebHost.UseUrls(urls);
else if (string.IsNullOrEmpty(builder.Configuration["http_ports"]) && string.IsNullOrEmpty(builder.Configuration["https_ports"])
         && !builder.Configuration.GetSection("Kestrel:Endpoints").Exists())
    builder.WebHost.UseUrls("http://*:8097");
// On Windows the children (ffmpeg) end with the app even when it crashes: Docker does that for the container.
if (OperatingSystem.IsWindows() && !isGeneratingOpenApi && !EF.IsDesignTime)
    WindowsJob.KillChildrenWithThisProcess();
builder.Services.AddSingleton(paths);

// Relative to the content root, like the data dir (dev: the portable jellyfin-ffmpeg in .tools/ffmpeg). Without a
// setting: ffmpeg/ next to the app (the Windows package), then PATH.
var ffmpegDir = stroopwafelCastSection.GetValue<string>(nameof(StroopwafelCastOptions.FfmpegDir));
if (!string.IsNullOrWhiteSpace(ffmpegDir) && !Path.IsPathFullyQualified(ffmpegDir))
    ffmpegDir = Path.GetFullPath(ffmpegDir, builder.Environment.ContentRootPath);
builder.Services.AddSingleton(new FfmpegLocator(ffmpegDir, Path.Combine(AppContext.BaseDirectory, "ffmpeg")));

// ---- Logging ---------------------------------------------------------------------------------
builder.Services.AddSerilog(lc =>
{
    lc.ReadFrom.Configuration(builder.Configuration)
      .Enrich.FromLogContext()
      .Enrich.With<OneLineValues>()
      .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}");
    if (!isGeneratingOpenApi)
        // The category too (Administration → System → Logs shows and filters it); LogFiles reads this format.
        lc.WriteTo.File(Path.Combine(paths.LogsDir, "stroopwafelcast-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14,
            outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}");
    // Each host its own logger: otherwise Serilog makes this one the static logger every host logs through, and tests
    // running several apps at once wrote into each other's files.
}, preserveStaticLogger: true);

// ---- Data ------------------------------------------------------------------------------------
builder.Services.AddSingleton<SqlitePragmaInterceptor>();
builder.Services.AddDbContextFactory<StroopwafelCastDbContext>((sp, o) => o
    .UseSqlite($"Data Source={paths.DatabaseFile}")
    // SQLite table rebuilds turn foreign keys off outside the migration's transaction; EF warns about each one on
    // every new database. Expected, so not worth a warning in a friend's log.
    .ConfigureWarnings(w => w.Ignore(RelationalEventId.NonTransactionalMigrationOperationWarning)
        // A file or folder reached through its item or library is meant to go with it (the access filters).
        .Ignore(CoreEventId.PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning))
    .AddInterceptors(sp.GetRequiredService<SqlitePragmaInterceptor>()));
// A request's context sees what the signed-in person has (docs/users.md); outside a request, everything.
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped(sp =>
{
    var db = sp.GetRequiredService<IDbContextFactory<StroopwafelCastDbContext>>().CreateDbContext();
    if (sp.GetRequiredService<IHttpContextAccessor>().HttpContext is { } http)
        db.Access = sp.GetRequiredService<UserSessions>().AccessOf(http.User);
    return db;
});

// ---- Scanning & images -----------------------------------------------------------------------
// Always registered (endpoints resolve them, also during OpenAPI generation); only the hosted service is gated.
builder.Services.AddSingleton<FfprobeService>();
builder.Services.AddSingleton<ScanProgress>();
builder.Services.AddSingleton<ScanQueue>();
builder.Services.AddSingleton<LibraryScanner>();
builder.Services.AddSingleton<LibraryHealth>();
builder.Services.AddSingleton<LibraryWatcher>();
builder.Services.AddSingleton<VideoFrames>();
builder.Services.AddSingleton<ImageStore>();
builder.Services.AddSingleton<CollectionImages>();
builder.Services.AddSingleton<ChannelLogos>();
builder.Services.AddSingleton<UserImages>();
builder.Services.AddSingleton<StroopwafelCast.Core.Branding.BrandingStore>();
builder.Services.AddSingleton<ArtworkPrefetcher>();

// Every client says the same about us. A User-Agent set on a request (a playlist's, a channel's) replaces it.
// And every client goes through the guard (docs/outside-data.md): no server leads us to the home network, or sends without
// end. A client with settings of its own passes them to Guarded, never a bare SocketsHttpHandler.
builder.Services.AddSingleton<OutgoingGuard>();
builder.Services.AddSingleton<OutgoingProxy>();
builder.Services.ConfigureHttpClientDefaults(b => b
    .ConfigureHttpClient(c => c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", AppUserAgent.Value))
    .ConfigurePrimaryHttpMessageHandler(sp => sp.GetRequiredService<OutgoingGuard>().Handler()));
static Func<IServiceProvider, HttpMessageHandler> Guarded(Func<SocketsHttpHandler> create, bool unlimited = false,
    Func<HttpRequestMessage, Stream, Stream>? wrap = null) => sp => sp.GetRequiredService<OutgoingGuard>().Handler(create, unlimited, wrap);

// ---- Metadata (TMDB) -------------------------------------------------------------------------
// No HttpClient loggers: the API key travels in the query string. TmdbClient logs paths only.
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpClient(TmdbClient.HttpClientName, c =>
    {
        c.Timeout = Timeout.InfiniteTimeSpan; // per-attempt timeouts live in TmdbClient
        c.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient(TmdbClient.ImageHttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan)
    .RemoveAllLoggers();
builder.Services.AddSingleton<TmdbClient>();
builder.Services.AddSingleton<TmdbStatus>();
builder.Services.AddSingleton<MetadataSettingsStore>();
builder.Services.AddSingleton<MetadataService>();
builder.Services.AddSingleton<PersonDetailsService>();
builder.Services.AddSingleton<CollectionDetailsService>();

// ---- Watch-history import (M11) --------------------------------------------------------------
// No loggers: the API key or sign-in token travels in a header, and the logs name the other server's host only.
// Redirects are followed by JellyfinClient, and only before the key or token is attached (a handler would carry
// X-Emby-Token along to any host).
builder.Services.AddHttpClient(JellyfinClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(60))
    .ConfigurePrimaryHttpMessageHandler(Guarded(() => new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(15) }))
    .RemoveAllLoggers();
builder.Services.AddSingleton<WatchImporter>();
builder.Services.AddSingleton<PlexTv>();
builder.Services.AddSingleton<PlexSignIns>();
builder.Services.AddSingleton<JellyfinSignIns>();
builder.Services.AddSingleton<StroopwafelCast.Core.Discs.DvdCatalog>();
builder.Services.AddSingleton<StroopwafelCast.Core.Discs.BlurayCatalog>();
builder.Services.AddSingleton<StroopwafelCast.Core.Discs.DvdMenuPreparer>();
builder.Services.AddSingleton<StroopwafelCast.Core.Discs.DiscExtras>();
builder.Services.AddSingleton<StroopwafelCast.Core.Activity.MediaWorkGate>();
builder.Services.AddSingleton<StroopwafelCast.Core.Trickplay.TrickplayStore>();
builder.Services.AddSingleton<StroopwafelCast.Core.Trickplay.TrickplayService>();
builder.Services.AddSingleton<StroopwafelCast.Core.Segments.SegmentStore>();
builder.Services.AddSingleton<StroopwafelCast.Core.Segments.SegmentService>();
builder.Services.AddSingleton<StroopwafelCast.Core.Music.LoudnessService>();
builder.Services.AddSingleton<StroopwafelCast.Core.Discs.DvdSubtitles>();
builder.Services.AddSingleton<StroopwafelCast.Core.Music.AudioConversions>();
builder.Services.AddSingleton<StroopwafelCast.Api.Subsonic.SubsonicThrottle>();
builder.Services.AddSingleton<StroopwafelCast.Api.Subsonic.SubsonicRadioLinks>();
builder.Services.AddSingleton<StroopwafelCast.Core.Music.MusicSettingsStore>();
builder.Services.AddSingleton<StroopwafelCast.Api.Subsonic.MusicAppUse>();
builder.Services.AddSingleton<ServerIdentity>();
builder.Services.AddSingleton<ServerTimeZone>();
builder.Services.AddSingleton<ThirdPartyNotices>();
builder.Services.AddSingleton<StroopwafelCast.Core.Music.Online.MusicInfoClients>();
builder.Services.AddSingleton<StroopwafelCast.Core.Music.Online.MusicInfoService>();
builder.Services.AddSingleton<StroopwafelCast.Core.Music.Online.LyricsService>();
builder.Services.AddSingleton<StroopwafelCast.Core.Music.Online.ListenBrainzService>();
// MusicBrainz, Wikidata, Wikipedia, Deezer, LRCLIB: no keys, and no loggers (nothing logs a URL); redirects followed (Commons).
builder.Services.AddHttpClient(StroopwafelCast.Core.Music.Online.MusicInfoClients.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan)
    .RemoveAllLoggers();
builder.Services.AddSingleton<PlaybackService>();
builder.Services.AddSingleton<TranscodingSettingsStore>();
builder.Services.AddSingleton<TranscodeHardware>();
builder.Services.AddSingleton<TranscodeSlots>();
builder.Services.AddSingleton<Remuxer>();
builder.Services.AddSingleton<StroopwafelCast.Core.Playback.Hls.FilmStreams>();
builder.Services.AddSingleton(sp => new DownloadConversions(sp.GetRequiredService<FfmpegLocator>(),
    ct => sp.GetRequiredService<TranscodeHardware>().GetAsync(ct), sp.GetRequiredService<TranscodeSlots>(),
    sp.GetRequiredService<StroopwafelCastPaths>(), sp.GetRequiredService<ILogger<DownloadConversions>>(), sp.GetRequiredService<DownloadSizes>()));
builder.Services.AddSingleton<DownloadSizes>();
builder.Services.AddSingleton<StroopwafelCast.Core.Activity.ActivityTracker>();
builder.Services.AddSingleton<StroopwafelCast.Core.Tasks.TaskBoard>();
builder.Services.AddSingleton<SubtitleService>();

// ---- Live TV ---------------------------------------------------------------------------------
// Redirects are followed by LiveTvHttp (it needs the final URL, and IPTV links hop from https to http). No loggers:
// provider URLs can hold credentials. Timeouts are per request (streams last as long as someone watches).
SocketsHttpHandler LiveTvHandler(TimeSpan connect) => new()
{
    AllowAutoRedirect = false,
    AutomaticDecompression = DecompressionMethods.All,
    ConnectTimeout = connect,
    PooledConnectionLifetime = TimeSpan.FromMinutes(5),
};
builder.Services.AddHttpClient(LiveTvHttp.ClientName, c => c.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(Guarded(() => LiveTvHandler(TimeSpan.FromSeconds(15)), unlimited: true)) // each caller has its own limit
    .RemoveAllLoggers();
builder.Services.AddHttpClient(LiveTvHttp.StreamClientName, c => c.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(Guarded(() => LiveTvHandler(TimeSpan.FromSeconds(10)), unlimited: true))
    .RemoveAllLoggers();
builder.Services.AddHttpClient(RadioHttp.ClientName, c => c.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(Guarded(RadioHttp.CreateHandler, unlimited: true, RadioHttp.Wrap))
    .RemoveAllLoggers();
builder.Services.AddHttpClient(ImageStore.RemoteHttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(Guarded(() => new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(10) }))
    .RemoveAllLoggers();
builder.Services.AddSingleton<ISecretProtector, DataProtectionSecrets>();
builder.Services.AddSingleton<TvheadendImageLogins>();
builder.Services.AddSingleton<IRemoteImageLogins>(sp => sp.GetRequiredService<TvheadendImageLogins>());
builder.Services.AddSingleton<LiveTvQueue>();
builder.Services.AddSingleton<LiveTvRefresher>();
builder.Services.AddSingleton<LiveProxyTokens>();
builder.Services.AddSingleton<LiveStreamHub>();
builder.Services.AddSingleton<PlaylistHub>();

// ---- TV tuners (DVB sticks; a simulator for tests, e2e and trying the UI) -------------------------------------------
// Real TV and radio sticks only on Linux (docs/windows.md): elsewhere there are none, and the UI offers none.
builder.Services.AddSingleton<ITunerBackend>(sp =>
{
    var o = sp.GetRequiredService<IOptions<StroopwafelCastOptions>>().Value.LiveTv.Tuners;
    if (!o.Usable || isGeneratingOpenApi) return new NoTunerBackend();
    if (!string.IsNullOrWhiteSpace(o.Simulate))
    {
        var simulate = Path.GetFullPath(Path.Combine(sp.GetRequiredService<IWebHostEnvironment>().ContentRootPath, o.Simulate));
        sp.GetRequiredService<ILoggerFactory>().CreateLogger("StroopwafelCast.Tuners").LogWarning("TV tuners are simulated ({File})", simulate);
        return new SimulatedTunerBackend(SimulatedSetup.Load(simulate), sp.GetRequiredService<TimeProvider>());
    }
    return new LinuxDvbBackend(o.DevicePath);
});
builder.Services.AddSingleton<TunerPool>();
builder.Services.AddSingleton<TunerScanner>();
builder.Services.AddSingleton<TunerQueue>();
builder.Services.AddSingleton<TunerInbox>();
builder.Services.AddSingleton<TunerFinds>();
builder.Services.AddSingleton<TunerStore>();
builder.Services.AddSingleton<TunerWorker>();
builder.Services.AddSingleton<TunerGuideFeed>();
builder.Services.AddSingleton<TunerHub>();
// Radio tuners: RTL-SDR sticks through librtlsdr, simulated ones (StroopwafelCast:Radio:Tuners:Simulate), or none (tests).
builder.Services.AddSingleton<IRadioBackend>(sp =>
{
    var o = sp.GetRequiredService<IOptions<StroopwafelCastOptions>>().Value.Radio.Tuners;
    if (!o.Enabled) return new NoRadioBackend();
    var loggers = sp.GetRequiredService<ILoggerFactory>();
    if (!o.Usable) return new NetworkRadioBackend(new NoRadioBackend(), loggers); // Windows: only sticks on other devices
    if (o.Simulate is { Length: > 0 } simulate)
    {
        simulate = Path.GetFullPath(simulate, sp.GetRequiredService<IWebHostEnvironment>().ContentRootPath);
        loggers.CreateLogger("StroopwafelCast.Radio").LogWarning("Radio tuners are simulated ({File})", simulate);
        return new NetworkRadioBackend(new SimulatedRadioBackend(SimulatedRadioSetup.Load(simulate), loggers), loggers);
    }
    return new NetworkRadioBackend(new LibRtlSdrBackend(loggers), loggers);
});
builder.Services.AddSingleton<RadioPool>();
builder.Services.AddSingleton<IRadioTuners>(sp => sp.GetRequiredService<RadioPool>());
builder.Services.AddSingleton<RadioScanner>();
builder.Services.AddSingleton<AntennaMeter>();
builder.Services.AddSingleton<RadioInbox>();
builder.Services.AddSingleton<RadioFinds>();
builder.Services.AddSingleton<RadioStore>();
builder.Services.AddSingleton<RadioLogos>();
builder.Services.AddSingleton<RadioLogoCollector>();
builder.Services.AddSingleton<RadioKeeper>();
builder.Services.AddSingleton<RadioQueue>();
builder.Services.AddSingleton<RadioHub>();

// ---- Recording (M13) -------------------------------------------------------------------------
builder.Services.AddSingleton<RecorderSettingsStore>();
builder.Services.AddSingleton<RecordingImages>();
builder.Services.AddSingleton<RecordingFinisher>();
builder.Services.AddSingleton<RecordingScheduler>();
builder.Services.AddSingleton<IFreeSpace, DriveFreeSpace>();
builder.Services.AddSingleton<Recorder>();

if (!isGeneratingOpenApi)
{
    builder.Services.AddHostedService<ScanService>();
    builder.Services.AddHostedService<LibraryHealthService>();
    builder.Services.AddHostedService<LibraryWatchService>();
    builder.Services.AddHostedService<LiveTvRefreshService>();
    builder.Services.AddHostedService<TunerService>();
    builder.Services.AddHostedService<RadioService>();
    builder.Services.AddHostedService<ArtworkPrefetchService>();
    builder.Services.AddHostedService<MusicInfoBackgroundService>();
    builder.Services.AddHostedService<ListenBrainzBackgroundService>();
    builder.Services.AddHostedService<DvdMenuPrepareService>();
    builder.Services.AddHostedService<TrickplayBackgroundService>();
    builder.Services.AddHostedService<SegmentBackgroundService>();
    builder.Services.AddHostedService<LoudnessBackgroundService>();
    builder.Services.AddHostedService<DiscoveryService>();
    builder.Services.AddHostedService<DeviceCleanupService>();
    // Last, so it stops first: recordings let go of their channels before the hubs shut down.
    builder.Services.AddHostedService<RecorderService>();
}
if (builder.Environment.IsDevelopment() && ParentProcessWatch.Applies)
    builder.Services.AddHostedService<ParentProcessWatch>();

// ---- Auth ------------------------------------------------------------------------------------
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(paths.KeysDir))
    .SetApplicationName("StroopwafelCast");
builder.Services.AddSingleton<IPasswordHasher<User>>(_ => PasswordHashing.Create());
builder.Services.AddSingleton<UserSessions>();
builder.Services.AddSingleton<SignInCodes>();
// Sign-ins on the internet (docs/sign-in-security.md).
builder.Services.AddSingleton<HomeNetwork>();
builder.Services.AddSingleton<SignInGuard>();
builder.Services.AddSingleton<KnownDevices>();
builder.Services.AddSingleton<SetupCode>();
builder.Services.AddSingleton<SignInSettingsStore>();
builder.Services.AddSingleton<StroopwafelCast.Api.Auth.Oidc.OidcSettingsStore>();
builder.Services.AddSingleton<StroopwafelCast.Api.Auth.Oidc.OidcClient>();
builder.Services.AddSingleton<StroopwafelCast.Api.Auth.Oidc.AppSignIns>();
builder.Services.AddHttpClient(StroopwafelCast.Api.Auth.Oidc.OidcClient.HttpClientName, c =>
{
    c.Timeout = TimeSpan.FromSeconds(15);
    c.MaxResponseContentBufferSize = 1024 * 1024;
}).ConfigurePrimaryHttpMessageHandler(Guarded(() => new SocketsHttpHandler { AllowAutoRedirect = false }));
builder.Services.AddSingleton<TwoFactor>();
builder.Services.AddSingleton<AppTokens>();
builder.Services.AddSingleton<Devices>();
// The cookie for browsers; the phone app's Bearer token for requests that carry one (docs/phone-app.md).
const string cookieOrToken = "CookieOrToken";
builder.Services.AddAuthentication(cookieOrToken)
    .AddPolicyScheme(cookieOrToken, null, o => o.ForwardDefaultSelector = ctx =>
        AppTokenHandler.TokenOf(ctx.Request) is not null ? AppTokens.Scheme : CookieAuthenticationDefaults.AuthenticationScheme)
    .AddScheme<AuthenticationSchemeOptions, AppTokenHandler>(AppTokens.Scheme, null)
    .AddCookie(o =>
    {
        o.Cookie.Name = UserSessions.CookieName;
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.ExpireTimeSpan = TimeSpan.FromDays(30);
        o.SlidingExpiration = true;
        // The SPA owns the login page: API (incl. stream/image) requests get status codes, never redirects.
        o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
        o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
        o.Events.OnValidatePrincipal = UserSessions.ValidateAsync;
    });
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Policies.Admin, p => p.RequireRole(Roles.Admin));
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(AuthEndpoints.LoginRateLimitPolicy, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
    // New sign-in codes: their own count, so signing in with a password doesn't use it up.
    o.AddPolicy(CodeSignInEndpoints.RateLimitPolicy, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});

// ---- HTTP / OpenAPI --------------------------------------------------------------------------
builder.Services.ConfigureHttpJsonOptions(o =>
{
    // Strict: OpenAPI emits plain "integer" (not integer|string), so the generated TS types are numbers.
    o.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});
builder.Services.AddProblemDetails();
// Live playlists: with half an hour to rewind they are 120 KB, sent again every 2 s, more than a radio station's sound.
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true; // nothing a visitor sends comes back in them
    o.MimeTypes = ["application/vnd.apple.mpegurl"];
});
builder.Services.AddOpenApi("v1");

// Behind a reverse proxy (Caddy, Nginx, Traefik with HTTPS): the client's scheme and address come from the proxy's
// X-Forwarded-* headers, believed only from StroopwafelCast:KnownProxies (default: loopback and private networks).
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    // The host too: music apps' radio links are absolute, and a proxy that rewrites Host (nginx's $proxy_host) says it there.
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
    foreach (var network in KnownProxies.Parse(stroopwafelCastSection.GetValue<string>(nameof(StroopwafelCastOptions.KnownProxies)) ?? new StroopwafelCastOptions().KnownProxies))
        o.KnownIPNetworks.Add(network);
});

var app = builder.Build();

if (!isGeneratingOpenApi)
{
    app.Logger.LogInformation("StroopwafelCast {Version}{Commit}, data in {DataDir}", AppVersion.Version,
        AppVersion.Commit is { } commit ? $" ({commit})" : "", paths.DataDir);
    try
    {
        await DatabaseInitializer.InitializeAsync(app.Services);
    }
    catch (NewerDatabaseException ex)
    {
        app.Logger.LogCritical("{Message}", ex.Message);
        await app.DisposeAsync(); // writes the log
        Environment.ExitCode = 1;
        return;
    }
    app.Services.GetRequiredService<StroopwafelCast.Core.Playback.Hls.FilmStreams>().ClearCache();
    _ = app.Services.GetRequiredService<HomeNetwork>(); // a wrong StroopwafelCast:HomeNetworks stops the start, not a sign-in
    await LogSetupCodeAsync(app.Services);
    // The server's id, made now so health never writes (docs/discovery.md).
    await app.Services.GetRequiredService<ServerIdentity>().EnsureAsync(app.Lifetime.ApplicationStopping);
    await app.Services.GetRequiredService<ServerTimeZone>().ApplyStoredAsync(app.Lifetime.ApplicationStopping);
    // Test the GPUs now, so the first transcode doesn't wait for it (a second or two of CUDA start-up, VAAPI's tests).
    if (app.Services.GetRequiredService<IOptions<StroopwafelCastOptions>>().Value.Transcoding.DetectAtStartup)
        _ = Task.Run(() => app.Services.GetRequiredService<TranscodeHardware>().GetAsync(app.Lifetime.ApplicationStopping));
}

app.UseForwardedHeaders();
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseSerilogRequestLogging(o => o.GetLevel = (ctx, elapsed, ex) =>
    // The live proxy logs its own upstream failures (host only): its paths carry tokens (music apps' radio links keys),
    // and players retry a lot.
    ex is null && (ctx.Request.Path.StartsWithSegments("/api/livetv/proxy") || ctx.Request.Path.StartsWithSegments("/rest/radio")) ? LogEventLevel.Debug
    : ex is not null || ctx.Response.StatusCode >= 500 ? LogEventLevel.Error
    // Streams last as long as someone watches; only slow API calls are worth a warning.
    : elapsed > 2000 && !IsStream(ctx.Request.Path) ? LogEventLevel.Warning
    : LogEventLevel.Debug);
app.UseExceptionHandler();
app.UseStatusCodePages();

// Production: the built SPA lives in wwwroot. In development Vite serves it and proxies /api here. Vite's hashed
// assets never change, so browsers keep them; everything else (index.html) is checked on every load, so an update
// shows at once.
var spaFiles = new StaticFileOptions
{
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl =
        ctx.Context.Request.Path.StartsWithSegments("/assets") ? "public, max-age=31536000, immutable" : "no-cache",
};
app.UseDefaultFiles();
app.UseStaticFiles(spaFiles);

app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<TwoFactorSetupMiddleware>();
app.UseRateLimiter();
app.UseMiddleware<CsrfHeaderMiddleware>();
app.UseWhen(c => c.Request.Path.StartsWithSegments("/api/livetv/proxy"), live => live.UseResponseCompression());

if (app.Environment.IsDevelopment())
{
    // Scalar's page has scripts of its own in it.
    app.UseWhen(c => c.Request.Path.StartsWithSegments("/scalar"), scalar => scalar.Use((ctx, next) =>
    {
        ctx.Response.Headers.ContentSecurityPolicy = "frame-ancestors 'self'";
        return next(ctx);
    }));
    app.MapOpenApi();
    app.MapScalarApiReference();
}

// Everything needs someone signed in, unless it says AllowAnonymous: a forgotten RequireAuthorization opens nothing.
var api = app.MapGroup("/api").RequireAuthorization();
api.MapHealthEndpoints();
api.MapBrandingEndpoints();
api.MapLicenseEndpoints();
api.MapSetupEndpoints();
api.MapAuthEndpoints();
api.MapSignInAdminEndpoints();
api.MapUserEndpoints();
api.MapImportEndpoints();
api.MapLibraryEndpoints();
api.MapMetadataSettingsEndpoints();
api.MapScanEndpoints();
api.MapItemEndpoints();
api.MapBrowseEndpoints();
api.MapMusicEndpoints();
api.MapPlaylistEndpoints();
api.MapCollectionEndpoints();
api.MapPlaybackEndpoints();
api.MapDownloadEndpoints();
api.MapDiscEndpoints();
api.MapLiveTvEndpoints();
api.MapRecordingEndpoints();
api.MapRadioEndpoints();
api.MapNavigationEndpoints();
api.MapSystemEndpoints();
api.MapFolderEndpoints();
api.MapTrickplayEndpoints();
api.MapSegmentEndpoints();
api.MapActivityEndpoints();
api.MapTaskEndpoints();
api.MapLiveTvProxy();

// Music apps (the Subsonic API): outside /api, signed in per request with an app password, no cookie or CSRF header.
app.MapSubsonicEndpoints();

app.MapFallback("/api/{**path}", () => Results.NotFound()).AllowAnonymous();
app.MapFallbackToFile("index.html", spaFiles).AllowAnonymous();

app.Run();

// While no account exists, the setup code for setting up away from home (a server of its own on the internet).
static async Task LogSetupCodeAsync(IServiceProvider services)
{
    await using var scope = services.CreateAsyncScope();
    if (await scope.ServiceProvider.GetRequiredService<StroopwafelCastDbContext>().Users.AnyAsync()) return;
    SignInLog.Of(services.GetRequiredService<ILoggerFactory>()).LogWarning(
        "No account yet: set StroopwafelCast up from your own network, or from anywhere with the setup code {SetupCode}",
        services.GetRequiredService<SetupCode>().Display);
}

static bool IsStream(PathString path) =>
    (path.StartsWithSegments("/api/files") && (path.Value!.EndsWith("/stream", StringComparison.Ordinal) || path.Value.EndsWith("/remux", StringComparison.Ordinal)))
    || path.StartsWithSegments("/api/livetv/proxy") || path.StartsWithSegments("/rest/radio")
    // A speed test on a slow connection takes as long as the player lets it (its budget), not a slow server.
    || path.StartsWithSegments("/api/playback/speedtest");

public partial class Program;
