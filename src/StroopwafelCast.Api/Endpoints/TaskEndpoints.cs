using System.Text.Json;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Discs;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.LiveTv.Tuners;
using StroopwafelCast.Core.Music;
using StroopwafelCast.Core.Music.Online;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Scanning;
using StroopwafelCast.Core.Tasks;
using StroopwafelCast.Core.Segments;
using StroopwafelCast.Core.Trickplay;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Api.Endpoints;

public enum SystemTaskState
{
    Idle,
    Queued,
    Running,
    Off,
}

/// <summary>
/// A background job for Administration → System → Tasks. <c>Group</c>: "Media" or "Live TV &amp; radio".
/// <c>Description</c>: what it's for, in a sentence or two. <c>Done</c>
/// of <c>Total</c> and <c>Progress</c> while it runs, and <c>Item</c>: what it works on now. <c>NextRunAt</c> when it's scheduled, else <c>Next</c> says when
/// ("After the next scan", "Every 15 minutes"). <c>CanRun</c>: it can be started here.
/// </summary>
public sealed record SystemTask(string Key, string Group, string Name, string Description, SystemTaskState State, int? Done, int? Total, string? Progress,
    DateTime? LastRunAt, TaskResult? LastResult, string? LastSummary, DateTime? NextRunAt, string? Next, TaskItem? Item = null, bool CanRun = true);

public static class TaskEndpoints
{
    private const string Media = "Media";
    private const string Live = "Live TV & radio";

    public static void MapTaskEndpoints(this IEndpointRouteBuilder api)
    {
        var tasks = api.MapGroup("/system/tasks").WithTags("System").RequireAuthorization(Policies.Admin);
        tasks.MapGet("/", ListAsync);
        tasks.MapPost("/{key}/run", RunAsync);
    }

    private static async Task<List<SystemTask>> ListAsync(StroopwafelCastDbContext db, TaskBoard board, ScanProgress scans, ArtworkPrefetcher artwork,
        MusicInfoService music, DvdMenuPreparer discs, TrickplayService trickplay, SegmentService segments, LoudnessService loudness, LiveTvQueue liveTv,
        TunerQueue tunerQueue, RadioQueue radioQueue, IOptions<StroopwafelCastOptions> options, CancellationToken ct)
    {
        var o = options.Value;
        var list = new List<SystemTask>();

        // Library scans: the database keeps how the last went.
        var libraries = await db.Libraries.AsNoTracking().Where(l => l.Type != LibraryType.Recordings).OrderBy(l => l.SortOrder)
            .Select(l => new { l.Id, l.Name, l.Type, l.FetchFromInternet, l.SeekPreviews, l.FindIntros, l.MeasureLoudness, l.LastScanAt, l.LastScanStatus, l.LastScanSummary })
            .ToListAsync(ct);
        var snapshots = scans.Snapshot().ToDictionary(s => s.LibraryId);
        foreach (var l in libraries)
        {
            var snapshot = snapshots.GetValueOrDefault(l.Id);
            var (done, total, progress) = snapshot is null ? (null, null, null) : ScanProgressOf(snapshot);
            var state = snapshot is null ? SystemTaskState.Idle : snapshot.Phase == ScanPhase.Queued ? SystemTaskState.Queued : SystemTaskState.Running;
            var interval = o.Scan.IntervalHours;
            list.Add(new SystemTask($"scan:{l.Id}", Media, $"Scan {l.Name}", ScanDescription(l.Type, l.FetchFromInternet), state, done, total, progress, l.LastScanAt, ResultOf(l.LastScanStatus),
                SummaryOf(l.LastScanStatus, l.LastScanSummary), interval > 0 ? l.LastScanAt?.AddHours(interval) ?? DateTime.UtcNow : null,
                interval > 0 ? null : "When its folders change"));
        }

        if (libraries.Any(l => l.Type is LibraryType.Movies or LibraryType.Shows && l.FetchFromInternet))
            list.Add(Pass(ArtworkPrefetcher.TaskKey, Media, "Download artwork",
                "Saves posters and other pictures on the server, so pages open faster.", artwork.Enabled, artwork.Busy, artwork.RetryAt, board));
        if (libraries.Any(l => l.Type == LibraryType.Music && l.FetchFromInternet))
            list.Add(Pass(MusicInfoService.TaskKey, Media, "Look up music artists",
                "Gets pictures and biographies of the singers and bands in your music.", music.Enabled, music.Busy, music.RetryAt, board,
                "After the next music scan"));
        if (await db.MediaFiles.AnyAsync(f => f.Container == "dvd" && f.MissingSince == null, ct))
            list.Add(Pass(DvdMenuPreparer.TaskKey, Media, "Prepare DVD menus",
                "Makes the menus of your DVDs ready, so they open right away.", discs.Enabled, discs.Busy, null, board));
        if (libraries.Any(l => l.Type is LibraryType.Movies or LibraryType.Shows && l.SeekPreviews))
            list.Add(Pass(TrickplayService.TaskKey, Media, "Make seek previews",
                "Makes the small pictures above the seek bar. For a big library, this takes hours.", trickplay.Enabled, trickplay.Busy, trickplay.RetryAt, board));
        if (libraries.Any(l => l.Type == LibraryType.Shows && l.FindIntros))
            list.Add(Pass(SegmentService.TaskKey, Media, "Find intros and credits",
                "Finds where intros and credits start and end, for Skip intro and Up next.", segments.Enabled, segments.Busy, segments.RetryAt, board,
                "After the next scan of shows"));
        if (libraries.Any(l => l.Type == LibraryType.Music && l.MeasureLoudness) && loudness.Measures)
            list.Add(Pass(LoudnessService.TaskKey, Media, "Measure music loudness",
                "Measures how loud each song is, so your music plays at an even volume.", true, loudness.Busy, loudness.RetryAt, board,
                "After the next music scan"));

        // Live TV and radio: playlists and guides keep their last refresh themselves.
        var auto = o.LiveTv.AutoRefresh;
        var playlists = await db.M3uSources.AsNoTracking().OrderBy(s => s.Purpose).ThenBy(s => s.Name)
            .Select(s => new { s.Id, s.Name, s.Purpose, s.LastAttemptAt, s.LastRefreshAt, s.LastError, s.ChannelCount, s.RefreshHours }).ToListAsync(ct);
        foreach (var p in playlists)
            list.Add(Source($"playlist:{p.Id}", $"Refresh {p.Name}",
                p.Purpose == SourcePurpose.Radio ? "Gets the newest list of radio stations." : "Gets the newest list of channels.", liveTv.IsBusy(new LiveTvJob(LiveTvJobKind.RefreshPlaylist, p.Id)), p.LastAttemptAt,
                p.LastError, p.Purpose == SourcePurpose.Radio ? $"{p.ChannelCount} stations" : $"{p.ChannelCount} channels",
                auto ? LiveTvRefreshService.NextDue(p.LastAttemptAt, p.LastError, p.RefreshHours) ?? DateTime.UtcNow : null, auto));
        var guides = await db.EpgSources.AsNoTracking().OrderBy(s => s.Kind).ThenBy(s => s.Name)
            .Select(s => new { s.Id, s.Name, s.Kind, s.TunerSourceId, s.LastAttemptAt, s.LastError, s.ProgrammeCount, s.RefreshHours }).ToListAsync(ct);
        foreach (var g in guides)
        {
            if (g.Kind == EpgSourceKind.OverTheAir && g.TunerSourceId is { } tuner)
                list.Add(Source($"air-guide:{g.Id}", $"Receive {g.Name}", "Receives the TV guide with the tuner.", tunerQueue.IsGrabbing(tuner), g.LastAttemptAt, g.LastError,
                    $"{g.ProgrammeCount} programmes", (g.LastAttemptAt ?? DateTime.UtcNow).AddHours(Math.Max(0.25, o.LiveTv.Tuners.GuideHours)), true));
            else
                list.Add(Source($"guide:{g.Id}", $"Refresh {g.Name}", "Gets the newest TV guide.", liveTv.IsBusy(new LiveTvJob(LiveTvJobKind.RefreshGuide, g.Id)), g.LastAttemptAt,
                    g.LastError, $"{g.ProgrammeCount} programmes",
                    auto ? LiveTvRefreshService.NextDue(g.LastAttemptAt, g.LastError, g.RefreshHours) ?? DateTime.UtcNow : null, auto));
        }
        foreach (var t in await db.TunerSources.AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct))
            list.Add(TunerScan(t, tunerQueue));
        foreach (var t in await db.RadioTunerSources.AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct))
            list.Add(RadioScan(t, radioQueue));
        if (playlists.Any(p => p.Purpose == SourcePurpose.Tv) || await db.TunerSources.AnyAsync(ct))
        {
            var last = board.Last(LiveTvRefreshService.PlanTaskKey);
            list.Add(new SystemTask("plan-recordings", Live, "Plan recordings",
                "Looks in the TV guide for what to record, and when.",
                liveTv.IsBusy(new LiveTvJob(LiveTvJobKind.PlanRecordings)) ? SystemTaskState.Running : SystemTaskState.Idle, null, null, null,
                last?.FinishedAt, last?.Result, last?.Summary, null, auto ? "Every 15 minutes and after guide updates" : "After guide updates"));
        }
        return list;
    }

    private static SystemTask Pass(string key, string group, string name, string description, bool enabled, bool busy, DateTime? retryAt, TaskBoard board,
        string next = "After the next scan")
    {
        var running = board.Running(key);
        var last = board.Last(key);
        var state = !enabled ? SystemTaskState.Off : running is { Waiting: false } ? SystemTaskState.Running
            : running is not null || busy ? SystemTaskState.Queued : SystemTaskState.Idle;
        if (running is { Waiting: true }) running = null; // queued: no progress to show
        return new SystemTask(key, group, name, description, state, running?.Total > 0 ? running.Done : null, running?.Total > 0 ? running.Total : null,
            running?.Total > 0 ? $"{running.Done} of {running.Total}" : null, last?.FinishedAt, last?.Result, last?.Summary,
            enabled ? retryAt : null, enabled ? (retryAt is null ? next : null) : "Off", running?.Item);
    }

    private static SystemTask Source(string key, string name, string description, bool busy, DateTime? lastAttempt, string? error, string summary, DateTime? next, bool auto) =>
        new(key, Live, name, description, busy ? SystemTaskState.Running : SystemTaskState.Idle, null, null, null, lastAttempt,
            lastAttempt is null ? null : error is null ? TaskResult.Ok : TaskResult.Failed, lastAttempt is null ? null : error ?? summary, next,
            auto ? null : "Off");

    private static SystemTask TunerScan(TunerSource t, TunerQueue queue)
    {
        var scanning = queue.IsScanning(t.Id);
        var progress = queue.Progress(t.Id) is { Total: > 0 } p ? p : null; // without a total, it still waits for the tuners
        TaskResult? last = t.LastScanAt is null ? null : t.LastError is null ? TaskResult.Ok
            : t.LastError != TunerStore.NoChannelsMessage && TunerStore.Summary(t.ScanSummaryJson)?.At == t.LastScanAt ? TaskResult.Partial : TaskResult.Failed;
        return new SystemTask($"tuner-scan:{t.Id}", Live, $"Scan {t.Name}", "Looks for the TV channels that the stick receives.",
            !scanning ? SystemTaskState.Idle : progress is null ? SystemTaskState.Queued : SystemTaskState.Running, progress?.Done, progress?.Total,
            progress?.Found.Count switch { null => null, 0 => progress.Current ?? "Looking for channels", 1 => "1 channel found", var n => $"{n} channels found" },
            t.LastScanAt, last, t.LastScanAt is null ? null : t.LastError ?? $"{t.ChannelCount} channels", null, "When you start it",
            // Someone has to be there to pick channels: Administration → Live TV starts it.
            CanRun: false);
    }

    private static SystemTask RadioScan(RadioTunerSource t, RadioQueue queue)
    {
        var scanning = queue.IsScanning(t.Id);
        // Without a total, it still waits for its turn.
        var progress = queue.Progress(t.Id) is { Total: > 0 } p ? p : null;
        TaskResult? last = t.LastScanAt is null ? null : t.LastError is null ? TaskResult.Ok
            // An error next to stations found, or a scan someone stopped, is no failure.
            : t.LastError == RadioStore.Stopped || RadioStore.Summary(t.ScanSummaryJson)?.At == t.LastScanAt ? TaskResult.Partial : TaskResult.Failed;
        return new SystemTask($"radio-scan:{t.Id}", Live, $"Scan {t.Name}", "Looks for the radio stations that the stick receives.",
            !scanning ? SystemTaskState.Idle : progress is null ? SystemTaskState.Queued : SystemTaskState.Running,
            progress?.Done, progress?.Total,
            // Where it is, until there is something to count: FM is measured whole before the first station.
            progress?.Found switch { null => null, 0 => progress.Current, 1 => "1 station found", var n => $"{n} stations found" },
            t.LastScanAt, last, t.LastScanAt is null ? null : t.LastError ?? $"{t.StationCount} stations", null, "When you start it",
            // Someone has to be there to pick stations: Administration → Radio starts it.
            CanRun: false);
    }

    private static string ScanDescription(LibraryType type, bool online) => type switch
    {
        LibraryType.Music => "Looks for new, changed and removed songs.",
        LibraryType.Shows when online => "Looks for new, changed and removed episodes, and gets their descriptions and cast.",
        LibraryType.Shows => "Looks for new, changed and removed episodes.",
        _ when online => "Looks for new, changed and removed movies, and gets their descriptions and cast.",
        _ => "Looks for new, changed and removed movies.",
    };

    private static (int? Done, int? Total, string? Text) ScanProgressOf(ScanSnapshot s) => s.Phase switch
    {
        ScanPhase.Walking => (null, null, "Looking for files"),
        ScanPhase.Saving => (s.FoldersDone, s.FoldersTotal, $"Saving {s.FoldersDone} of {s.FoldersTotal}"),
        ScanPhase.Metadata => (s.MetadataDone, s.MetadataTotal, $"Fetching info {s.MetadataDone} of {s.MetadataTotal}"),
        ScanPhase.Probing => (s.ProbesDone, s.ProbesTotal, $"Reading files {s.ProbesDone} of {s.ProbesTotal}"),
        _ => (null, null, null),
    };

    private static TaskResult? ResultOf(ScanStatus? status) => status switch
    {
        null => null,
        ScanStatus.Ok => TaskResult.Ok,
        ScanStatus.Failed => TaskResult.Failed,
        _ => TaskResult.Partial,
    };

    private static string? SummaryOf(ScanStatus? status, string? json)
    {
        ScanSummary? s = null;
        try
        {
            if (json is not null) s = JsonSerializer.Deserialize<ScanSummary>(json);
        }
        catch (JsonException)
        {
        }
        var changes = s is null ? null
            : s.NewFiles + s.ChangedFiles + s.MissingFiles == 0 ? "No changes"
            : string.Join(", ", new[] { (s.NewFiles, "new"), (s.ChangedFiles, "changed"), (s.MissingFiles, "missing") }
                .Where(c => c.Item1 > 0).Select(c => $"{c.Item1} {c.Item2}")) + " files";
        return status switch
        {
            ScanStatus.Offline => "A folder was offline",
            ScanStatus.Failed => "Failed (see the log)",
            ScanStatus.Cancelled => "Stopped",
            ScanStatus.Partial => changes is null ? "Partly done" : $"{changes}; partly done",
            _ => changes,
        };
    }

    private static async Task<Results<Accepted, NotFound, Conflict<string>>> RunAsync(string key, StroopwafelCastDbContext db, ScanQueue scans,
        ArtworkPrefetcher artwork, MusicInfoService music, DvdMenuPreparer discs, TrickplayService trickplay, SegmentService segments,
        LoudnessService loudness, LiveTvQueue liveTv, TunerQueue tunerQueue, CancellationToken ct)
    {
        var colon = key.IndexOf(':');
        var (kind, idText) = colon < 0 ? (key, null) : (key[..colon], key[(colon + 1)..]);
        Guid? id = Guid.TryParse(idText, out var parsed) ? parsed : null;
        switch (kind)
        {
            case "scan" when id is { } libraryId && await db.Libraries.AnyAsync(l => l.Id == libraryId && l.Type != LibraryType.Recordings, ct):
                scans.Enqueue(libraryId);
                break;
            case ArtworkPrefetcher.TaskKey:
                if (!artwork.Enabled) return TypedResults.Conflict("Artwork downloads are off.");
                artwork.Request();
                break;
            case MusicInfoService.TaskKey:
                if (!music.Enabled) return TypedResults.Conflict("Artist lookups are off.");
                music.Request();
                break;
            case DvdMenuPreparer.TaskKey:
                if (!discs.Enabled) return TypedResults.Conflict("Preparing DVD menus is off.");
                discs.Request();
                break;
            case TrickplayService.TaskKey:
                if (!trickplay.Enabled) return TypedResults.Conflict("Seek previews are off.");
                trickplay.Request();
                break;
            case SegmentService.TaskKey:
                if (!segments.Enabled) return TypedResults.Conflict("Finding intros and credits is off.");
                segments.Request();
                break;
            case LoudnessService.TaskKey:
                loudness.Request();
                break;
            case "playlist" when id is { } source && await db.M3uSources.AnyAsync(s => s.Id == source, ct):
                liveTv.Enqueue(new LiveTvJob(LiveTvJobKind.RefreshPlaylist, source));
                break;
            case "guide" when id is { } guide && await db.EpgSources.AnyAsync(s => s.Id == guide && s.Kind == EpgSourceKind.Xmltv, ct):
                liveTv.Enqueue(new LiveTvJob(LiveTvJobKind.RefreshGuide, guide));
                break;
            case "air-guide" when id is { } air
                                  && await db.EpgSources.Where(s => s.Id == air && s.Kind == EpgSourceKind.OverTheAir).Select(s => s.TunerSourceId)
                                      .FirstOrDefaultAsync(ct) is { } tuner:
                tunerQueue.Enqueue(new TunerJob(TunerJobKind.Grab, tuner));
                break;
            case "plan-recordings":
                liveTv.Enqueue(new LiveTvJob(LiveTvJobKind.PlanRecordings));
                break;
            default:
                return TypedResults.NotFound();
        }
        return TypedResults.Accepted((string?)null);
    }
}
