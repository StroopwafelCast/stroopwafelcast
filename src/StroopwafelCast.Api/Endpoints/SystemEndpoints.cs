using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting.WindowsServices;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Discs;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.Libraries;
using StroopwafelCast.Core.LiveTv.Tuners;
using StroopwafelCast.Core.Logs;
using StroopwafelCast.Core.Metadata;
using StroopwafelCast.Core.Music;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Radio.Dab;
using StroopwafelCast.Core.Recordings;
using StroopwafelCast.Core.Scanning;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>Administration → System: status and storage, and the logs.</summary>
public static partial class SystemEndpoints
{
    public static void MapSystemEndpoints(this IEndpointRouteBuilder api)
    {
        var system = api.MapGroup("/system").WithTags("System").RequireAuthorization(Policies.Admin);

        system.MapGet("/status", Status);
        system.MapPut("/transcoding", async Task<Results<Ok<TranscodingChoice>, ValidationProblem>> (TranscodingChoiceRequest request,
            TranscodeHardware hardware, FfmpegLocator ffmpeg, IOptions<StroopwafelCastOptions> options, CancellationToken ct) =>
        {
            var choice = request.Hardware?.Trim().ToLowerInvariant();
            var hdr = request.Hdr?.Trim().ToLowerInvariant();
            if (choice is not null && !TranscodeHardware.IsValidChoice(choice))
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["hardware"] = ["Choose auto, nvenc, vaapi:<device> or cpu."] });
            if (hdr is not null && !TranscodeHardware.IsValidHdrChoice(hdr))
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["hdr"] = ["Choose auto, cpu or graphics."] });
            if (request.Max is < 0 or > TranscodeHardware.MostTranscodes)
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["max"] = [$"Choose 1 to {TranscodeHardware.MostTranscodes}, or 0 for automatic."] });
            await hardware.ChooseAsync(choice, hdr, request.Max, ct);
            return TypedResults.Ok(HardwareChoice(hardware, options.Value, ffmpeg));
        });
        system.MapGet("/platform", (IOptions<StroopwafelCastOptions> options) => new PlatformResponse(
            OperatingSystem.IsWindows() ? "windows" : "linux", Path.DirectorySeparatorChar.ToString(),
            options.Value.LiveTv.Tuners.Usable, options.Value.Radio.Tuners.Usable,
            Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true", options.Value.Radio.Tuners.Enabled));
        system.MapGet("/storage", StorageAsync);
        system.MapPost("/caches/{key}/clear", ClearAsync);
        system.MapGet("/backups/{name}", Results<FileStreamHttpResult, NotFound> (string name, StroopwafelCastPaths paths) =>
            BackupPath(paths, name) is { } path
                ? TypedResults.File(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), "application/vnd.sqlite3", name)
                : TypedResults.NotFound()).ExcludeFromDescription();

        system.MapGet("/logs", (StroopwafelCastPaths paths) =>
            LogFiles.List(paths.LogsDir).Select(f => new LogFileResponse(f.Name, f.Day, f.Size, f.ModifiedAt)).ToList());

        system.MapGet("/logs/{name}", Results<Ok<LogPage>, NotFound> (string name, long? from, long? to, StroopwafelCastPaths paths) =>
        {
            if (LogFiles.PathOf(paths.LogsDir, name) is not { } path) return TypedResults.NotFound();
            var window = LogFiles.Read(path, from, to);
            return TypedResults.Ok(new LogPage(name, window.Start, window.End, window.Size, window.Entries));
        });

        // Plain links in the page (GET with the cookie), so not in the API types.
        system.MapGet("/logs/{name}/download", Results<FileStreamHttpResult, NotFound> (string name, StroopwafelCastPaths paths) =>
            LogFiles.PathOf(paths.LogsDir, name) is { } path
                ? TypedResults.File(LogFiles.Open(path), "text/plain; charset=utf-8", DownloadName(name) + ".log")
                : TypedResults.NotFound()).ExcludeFromDescription();

        system.MapGet("/logs/download", (StroopwafelCastPaths paths, TimeProvider time) =>
        {
            // ZipArchive writes its directory synchronously when it's disposed, which Kestrel's response doesn't allow:
            // the zip is made in a temporary file that goes when the response is done.
            var temp = Path.Combine(Path.GetTempPath(), $"stroopwafelcast-logs-{Guid.NewGuid():N}.zip");
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                foreach (var file in LogFiles.List(paths.LogsDir))
                {
                    if (LogFiles.PathOf(paths.LogsDir, file.Name) is not { } path) continue;
                    using var source = LogFiles.Open(path);
                    using var entry = zip.CreateEntry(DownloadName(file.Name) + ".log").Open();
                    source.CopyTo(entry);
                }
            }
            var stream = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.None, 64 * 1024, FileOptions.DeleteOnClose);
            var today = time.GetLocalNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return TypedResults.File(stream, "application/zip", $"stroopwafelcast-logs-{today}.zip");
        }).ExcludeFromDescription();
    }

    /// <summary><c>stroopwafelcast-20261116</c> → <c>stroopwafelcast-2026-11-16</c> (and <c>_001</c> kept): the name people see.</summary>
    private static string DownloadName(string name)
    {
        var digits = name["stroopwafelcast-".Length..];
        return $"stroopwafelcast-{digits[..4]}-{digits[4..6]}-{digits[6..]}";
    }

    // ---- Status ------------------------------------------------------------------------------------

    /// <summary>The saved choice (else the configuration's, a bare "vaapi" as the first such device) and the options; starts detection if no one has yet.</summary>
    private static TranscodingChoice HardwareChoice(TranscodeHardware hardware, StroopwafelCastOptions options, FfmpegLocator ffmpeg)
    {
        if (ffmpeg.FfmpegPath is not null) hardware.EnsureDetecting(CancellationToken.None);
        var found = hardware.KnownOptions;
        var choice = (hardware.KnownChoice ?? options.Transcoding.Hardware).Trim().ToLowerInvariant();
        if (choice == "vaapi") choice = found?.FirstOrDefault(o => o.Encoder == TranscodeEncoder.Vaapi)?.Id ?? TranscodeHardware.Auto;
        if (!TranscodeHardware.IsValidChoice(choice)) choice = TranscodeHardware.Auto;
        var hdr = hardware.Known?.Vaapi is { CanHdr: true } vaapi ? new HdrChoice(hardware.KnownHdrChoice, vaapi.AutoHdrOnChip) : null;
        return new TranscodingChoice(choice, found, hdr, hardware.KnownMaxChoice,
            hardware.Known is { } known ? hardware.AutoMax(known.Encoder) : null);
    }

    private static SystemStatus Status(StroopwafelCastPaths paths, FfmpegLocator ffmpeg, TranscodeHardware hardware, Remuxer remuxer, MetadataService metadata,
        TmdbStatus tmdb, IDabDecoders dab, TunerPool tuners, RadioPool radio, IOptions<StroopwafelCastOptions> options, TimeProvider time)
    {
        using var process = Process.GetCurrentProcess();
        var app = new AppStatus(AppVersion.Version, AppVersion.Commit, process.StartTime.ToUniversalTime(), RuntimeInformation.FrameworkDescription,
            RuntimeInformation.OSDescription, Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true",
            WindowsServiceHelpers.IsWindowsService(), paths.DataDir, Environment.WorkingSet, Environment.ProcessorCount, TimeZoneInfo.Local.Id);

        var log = new LogCounts(0, 0);
        if (LogFiles.List(paths.LogsDir) is [var newest, ..] && newest.Day == DateOnly.FromDateTime(time.GetLocalNow().DateTime)
            && LogFiles.PathOf(paths.LogsDir, newest.Name) is { } path)
        {
            var counts = LogFiles.CountLevels(path);
            log = new LogCounts(counts.GetValueOrDefault(LogEntryLevel.Warning),
                counts.GetValueOrDefault(LogEntryLevel.Error) + counts.GetValueOrDefault(LogEntryLevel.Fatal));
        }

        var radioOn = options.Value.Radio.Tuners.Usable;
        var tools = new ToolsStatus(ffmpeg.FfmpegPath, ffmpeg.FfprobePath, ffmpeg.Version, ScanEndpoints.TranscodingOf(ffmpeg, hardware, remuxer),
            ScanEndpoints.TmdbOf(metadata, tmdb), radioOn, radioOn && dab is WelleDecoders welle ? welle.Locate().Exe : null, radioOn ? dab.Problem : null,
            HardwareChoice(hardware, options.Value, ffmpeg));

        var tvTuners = options.Value.LiveTv.Tuners.Usable
            ? tuners.Devices.Select(d => new TunerDeviceStatus(d.Name, d.Error,
                tuners.Status(d.Key).Select(t => t.Multiplex is { } mux ? $"{t.State} · {mux}" : t.State).ToList())).ToList()
            : null;
        var sticks = radioOn ? radio.Devices.Select(d => new RadioStickStatus(d.Name, radio.Describe(d.Key))).ToList() : null;
        return new SystemStatus(app, log, tools, tvTuners, sticks);
    }

    // ---- Storage -----------------------------------------------------------------------------------

    /// <summary>What's in the data folder, in the order the page lists it; <c>Clearable</c> ones can be emptied.</summary>
    private static IEnumerable<(string Key, string Name, string[] Paths, bool Clearable)> DataFolders(StroopwafelCastPaths paths)
    {
        string Cache(string name) => Path.Combine(paths.CacheDir, name);
        yield return ("database", "Database", [paths.DatabaseFile, paths.DatabaseFile + "-wal", paths.DatabaseFile + "-shm"], false);
        yield return ("pictures", "Saved pictures", [paths.ImagesDir], false);
        yield return ("tmdb", "TMDB artwork", [Cache("tmdb")], false);
        yield return ("images", "Resized artwork", [Cache("images")], true);
        yield return ("remote", "Logos and pictures", [Cache("remote")], true);
        yield return ("programmes", "Guide pictures", [Cache("programmes")], true);
        yield return ("subtitles", "Subtitles", [Cache("subtitles")], true);
        yield return ("music", "Music conversions", [Cache("music")], true);
        yield return ("downloads", "Downloads being made", [Cache("downloads")], true);
        yield return ("discs", "DVD menus", [Cache("discs")], true);
        yield return ("trickplay", "Seek previews", [Cache("trickplay")], false); // hours of work to make again
        yield return ("fingerprints", "Intro and credits fingerprints", [Cache("fingerprints")], false); // hours of reading to make again
        yield return ("epg", "TV guides", [Cache("epg")], false);
        yield return ("live", "Live streams", [Cache("live"), Cache("tuner"), Cache("radio")], false);
        yield return ("logs", "Logs", [paths.LogsDir], false);
        yield return ("backups", "Backups", [paths.BackupsDir], false);
    }

    private static async Task<SystemStorage> StorageAsync(StroopwafelCastPaths paths, StroopwafelCastDbContext db, RecorderSettingsStore recorder, CancellationToken ct)
    {
        var recordings = recorder.FolderOf(await recorder.GetAsync(ct));
        var folders = await db.LibraryFolders.AsNoTracking()
            .Where(f => f.Library.Type != LibraryType.Recordings)
            .OrderBy(f => f.Library.SortOrder).ThenBy(f => f.Path)
            .Select(f => new { f.Path, f.IsOffline, Library = f.Library.Name })
            .ToListAsync(ct);
        // The default recordings folder is made at the first recording: until then it's on the data folder's disk. One an
        // admin chose that isn't there is a disk that isn't mounted.
        var recordingsThere = Directory.Exists(recordings);
        var inData = IsInside(recordings, paths.DataDir);
        var uses = new List<(DiskUse Use, string Probe)>
        {
            (new DiskUse("Data", paths.DataDir, false), paths.DataDir),
            (new DiskUse("Recordings", recordings, !recordingsThere && !inData), recordingsThere ? recordings : paths.DataDir),
        };
        uses.AddRange(folders.Select(f => (new DiskUse(f.Library, f.Path, f.IsOffline), f.Path)));

        var disks = await DisksAsync(uses);
        var data = await Task.Run(() => DataFolders(paths).Select(f =>
        {
            var sizes = f.Paths.Select(CacheFiles.Size).ToList();
            return new DataFolderUsage(f.Key, f.Name, sizes.Sum(s => s.Bytes), sizes.Sum(s => s.Files), f.Clearable);
        }).ToList(), ct);
        // Recordings kept in the data folder (the default) count there too.
        if (inData && recordingsThere)
        {
            var (bytes, files) = await Task.Run(() => CacheFiles.Size(recordings), ct);
            data.Add(new DataFolderUsage("recordings", "Recordings", bytes, files, false));
        }
        return new SystemStorage(disks, data, Backups(paths));
    }

    private static bool IsInside(string path, string dir) => LibraryPaths.IsWithin(Path.GetFullPath(path), Path.GetFullPath(dir));

    /// <summary>
    /// The filesystems the uses are on, each asked for its size at most 2 s (a share whose server is gone can hang).
    /// Grouped by the mount's device and size: bind mounts of one disk are one, two shares of a server's one volume too.
    /// </summary>
    private static async Task<List<DiskUsage>> DisksAsync(List<(DiskUse Use, string Probe)> uses)
    {
        var looked = await Task.WhenAll(uses.Select(async u =>
        {
            var use = u.Use;
            if (use.Offline) return (Use: use, Mount: (Mount?)null, Total: (long?)null, Free: (long?)null);
            try
            {
                var (mount, total, free) = await Task.Run(() =>
                {
                    var found = MountTable.Find(u.Probe);
                    var drive = new DriveInfo(u.Probe);
                    return (found, drive.TotalSize, drive.AvailableFreeSpace);
                }).WaitAsync(TimeSpan.FromSeconds(2));
                return (Use: use, Mount: mount, Total: (long?)total, Free: (long?)free);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                return (Use: use, Mount: MountTable.Find(u.Probe), Total: (long?)null, Free: (long?)null);
            }
        }));
        return looked
            .GroupBy(l => l.Mount is null && l.Total is null ? "?" + l.Use.Path : $"{l.Mount?.Device}|{l.Total}")
            .Select(g =>
            {
                var first = g.FirstOrDefault(l => l.Mount is not null);
                var mount = first.Mount;
                return new DiskUsage(mount?.MountPoint ?? g.First().Use.Path, mount?.Type, mount is not null && MountTable.IsNetwork(mount.Type),
                    g.Max(l => l.Total), g.Min(l => l.Free), g.Select(l => l.Use).ToList());
            })
            .ToList();
    }

    [GeneratedRegex(@"^stroopwafelcast-(?<migration>.+)-(?<made>\d{8}-\d{6})\.db$")]
    private static partial Regex BackupName();

    private static List<BackupFile> Backups(StroopwafelCastPaths paths)
    {
        if (!Directory.Exists(paths.BackupsDir)) return [];
        return new DirectoryInfo(paths.BackupsDir).EnumerateFiles("stroopwafelcast-*.db")
            .Select(f =>
            {
                var match = BackupName().Match(f.Name);
                var made = match.Success && DateTime.TryParseExact(match.Groups["made"].Value, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : f.LastWriteTimeUtc;
                return new BackupFile(f.Name, made, match.Success ? match.Groups["migration"].Value : null, f.Length);
            })
            .OrderByDescending(b => b.MadeAt)
            .ToList();
    }

    /// <summary>A backup's file, by a name <see cref="Backups"/> lists (nothing else is ever opened).</summary>
    private static string? BackupPath(StroopwafelCastPaths paths, string name) =>
        Backups(paths).Any(b => b.Name == name) ? Path.Combine(paths.BackupsDir, name) : null;

    private static async Task<Results<Ok<ClearCacheResponse>, NotFound>> ClearAsync(string key, ImageStore images, SubtitleService subtitles,
        AudioConversions music, DownloadConversions downloads, DvdMenuPreparer discs, ILoggerFactory loggers)
    {
        long? freed = key switch
        {
            "images" => await Task.Run(() => images.Clear(ImageStore.ClearableCache.Renders)),
            "remote" => await Task.Run(() => images.Clear(ImageStore.ClearableCache.Remote)),
            "programmes" => await Task.Run(() => images.Clear(ImageStore.ClearableCache.Programmes)),
            "subtitles" => await Task.Run(subtitles.Clear),
            "music" => await Task.Run(music.Clear),
            "downloads" => await Task.Run(downloads.Clear),
            "discs" => await discs.ClearAsync(),
            _ => null,
        };
        if (freed is null) return TypedResults.NotFound();
        loggers.CreateLogger("StroopwafelCast.Api.System").LogInformation("Cleared the {Cache} cache: {Megabytes:0.#} MB", key, freed.Value / 1e6);
        return TypedResults.Ok(new ClearCacheResponse(freed.Value));
    }
}
