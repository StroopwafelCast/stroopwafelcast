using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Logs;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>A daily log file; <c>Name</c> is what the other log endpoints take.</summary>
public sealed record LogFileResponse(string Name, DateOnly Day, long Size, DateTime ModifiedAt);

/// <summary>
/// Whole entries from a log file. <c>Start</c>: the first entry's offset (ask with <c>to=Start</c> for earlier ones);
/// <c>End</c>: where the last whole line ends (ask with <c>from=End</c> for newer ones); <c>Size</c>: the file's length.
/// </summary>
public sealed record LogPage(string Name, long Start, long End, long Size, IReadOnlyList<LogEntry> Entries);

/// <summary>Administration → System → Status: the app, today's log, tools and devices.</summary>
public sealed record SystemStatus(AppStatus App, LogCounts Log, ToolsStatus Tools, IReadOnlyList<TunerDeviceStatus>? TvTuners,
    IReadOnlyList<RadioStickStatus>? RadioSticks);

/// <param name="Container">Running in a container (the aspnet image says so).</param>
/// <param name="Service">Running as a Windows service (the Windows installer's way).</param>
/// <param name="TimeZone">The server's time zone (ServerTimeZone).</param>
public sealed record AppStatus(string Version, string? Commit, DateTime StartedAt, string Runtime, string Os, bool Container, bool Service,
    string DataDir, long MemoryBytes, int Processors, string TimeZone);

/// <summary>
/// What the server runs on, for the admin pages: how paths look (<c>/media/films</c> or <c>D:\Films</c>), and whether TV
/// and radio sticks can be added (on, and possible here: real ones only on Linux, docs/windows.md).
/// </summary>
/// <param name="Os">"windows" or "linux".</param>
/// <param name="Separator">The path separator: "/" or "\".</param>
/// <param name="Container">In a container (Docker), where media is usually mounted under <c>/media</c>.</param>
/// <param name="NetworkRadio">Radios on other devices (rtl_tcp, SpyServer, SoapySDRServer) can be added; also where this server's own can't.</param>
public sealed record PlatformResponse(string Os, string Separator, bool TvTuners, bool RadioTuners, bool Container, bool NetworkRadio);

/// <summary>Warnings and errors in today's log file (0 before anything was logged today).</summary>
public sealed record LogCounts(int Warnings, int Errors);

/// <param name="Dab">Whether radio tuners are on (DAB+ only matters then).</param>
/// <param name="DabProblem">Why DAB+ doesn't work; null when it does, or when radio tuners are off.</param>
/// <param name="WelleCliPath">Always null: DAB+ is decoded by StroopwafelCast itself. Kept because the API only grows.</param>
/// <param name="WelleCliProblem">The same as <paramref name="DabProblem"/>, for the same reason.</param>
/// <param name="Hardware">The choice of what converts video, and what there is to choose from.</param>
public sealed record ToolsStatus(string? FfmpegPath, string? FfprobePath, string? FfmpegVersion, TranscodingStatus Transcoding, TmdbStatusResponse Tmdb,
    bool Dab, string? DabProblem, string? WelleCliPath, string? WelleCliProblem, TranscodingChoice Hardware);

/// <param name="Choice"><c>auto</c>, <c>nvenc</c>, <c>vaapi:&lt;PCI address&gt;</c> or <c>cpu</c>: the saved choice, else the configuration's.</param>
/// <param name="Options">What was found, the CPU last; null while the hardware is still being tested.</param>
/// <param name="Hdr">Null when the hardware in use has no choice for it.</param>
/// <param name="Max">The chosen number of conversions at once; null: automatic.</param>
/// <param name="AutoMax">What automatic is on the hardware in use; null while that is still being tested.</param>
public sealed record TranscodingChoice(string Choice, IReadOnlyList<TranscodeOption>? Options, HdrChoice? Hdr = null, int? Max = null, int? AutoMax = null);

/// <summary>Where Intel or AMD graphics convert HDR to normal colours.</summary>
/// <param name="Choice"><c>auto</c>, <c>cpu</c> (better colours) or <c>graphics</c> (faster).</param>
/// <param name="AutoOnGraphics">What <c>auto</c> means here: the graphics, else the processor.</param>
public sealed record HdrChoice(string Choice, bool AutoOnGraphics);

/// <param name="Hardware"><c>auto</c>, <c>nvenc</c>, <c>vaapi:&lt;PCI address&gt;</c> or <c>cpu</c>; null keeps what it was.</param>
/// <param name="Hdr"><c>auto</c>, <c>cpu</c> or <c>graphics</c>; null keeps what it was.</param>
/// <param name="Max">Conversions at once, 1 to 12; 0 is automatic, null keeps what it was.</param>
public sealed record TranscodingChoiceRequest(string? Hardware = null, string? Hdr = null, int? Max = null);

/// <param name="Tuners">Each tuner's state: "Free", "Watching", "Guide", "Scanning", "Idle"; with the frequency when tuned.</param>
public sealed record TunerDeviceStatus(string Name, string? Error, IReadOnlyList<string> Tuners);

public sealed record RadioStickStatus(string Name, string? State);

/// <summary>Administration → System → Status: disks, the data folder and the database backups.</summary>
public sealed record SystemStorage(IReadOnlyList<DiskUsage> Disks, IReadOnlyList<DataFolderUsage> Data, IReadOnlyList<BackupFile> Backups);

/// <summary>
/// One filesystem and what's on it. <c>TotalBytes</c>/<c>FreeBytes</c> are null when it couldn't be asked in time (a
/// share whose server is gone) or every folder on it is offline.
/// </summary>
public sealed record DiskUsage(string MountPoint, string? Type, bool Network, long? TotalBytes, long? FreeBytes, IReadOnlyList<DiskUse> Uses);

/// <param name="Name">"Data", "Recordings", or the library's name.</param>
public sealed record DiskUse(string Name, string Path, bool Offline);

/// <param name="Clearable">Its files are made again when needed: <c>POST /api/system/caches/{key}/clear</c> empties it.</param>
public sealed record DataFolderUsage(string Key, string Name, long Bytes, int Files, bool Clearable);

/// <param name="Migration">The migration the database had when it was copied (before the next one).</param>
public sealed record BackupFile(string Name, DateTime MadeAt, string? Migration, long Bytes);

public sealed record ClearCacheResponse(long FreedBytes);

/// <summary>
/// A place the folder picker starts from. <c>Group</c>: places, libraries or disks. <c>ServerData</c>: the server's own
/// data folder, left out when a library's folder is picked.
/// </summary>
public sealed record BrowsePlaceResponse(string Label, string Path, string Group, bool Network, bool ServerData);

/// <summary>
/// A folder's contents for the picker: folders first, then the files asked for. <c>Selected</c>: the file the path
/// named; <c>Error</c>: why it couldn't be listed (it's still the folder shown).
/// </summary>
public sealed record BrowseResponse(string Path, string? Parent, IReadOnlyList<BrowseEntryResponse> Entries, bool Truncated, string? Selected, string? Error);

public sealed record BrowseEntryResponse(string Name, string Path, bool IsFolder, long? Size);

public sealed record CreateFolderRequest(string Parent, string Name);

public sealed record CreatedFolderResponse(string Path);
