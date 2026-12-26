using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.LiveTv.Tuners;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Recordings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using StroopwafelCast.Core.Tasks;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// Runs Live TV jobs one at a time and queues playlists and guides that are due: their own refresh interval after
/// the last attempt, or an hour after a failed one. Also ends converted playlist channels nobody watches any more.
/// </summary>
public sealed class LiveTvRefreshService(
    LiveTvQueue queue,
    LiveTvRefresher refresher,
    PlaylistHub playlists,
    TunerStore tuners,
    RadioStore radio,
    RadioLogos radioLogos,
    RadioLogoCollector logoCollector,
    RecordingScheduler scheduler,
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    IOptions<StroopwafelCastOptions> options,
    TimeProvider time,
    ILogger<LiveTvRefreshService> logger,
    TaskBoard board) : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromHours(1);

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        playlists.ClearCache();
        return Task.WhenAll(queue.RunAsync(RunAsync, stoppingToken), PeriodicAsync(stoppingToken), SweepAsync(stoppingToken), LearnHomeAsync(stoppingToken));
    }

    /// <summary>At once: until it's known, a source from an earlier version at home doesn't play.</summary>
    private async Task LearnHomeAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                try
                {
                    if (await refresher.LearnHomeAsync(ct)) return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Could not see which Live TV sources are at home");
                }
                await Task.Delay(TimeSpan.FromMinutes(1), ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct)) playlists.Sweep();
        }
        catch (OperationCanceledException)
        {
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await playlists.DisposeAsync();
    }

    private async Task ApplyRadioScanAsync(Guid sourceId, CancellationToken ct)
    {
        await radio.ApplyScanAsync(sourceId, ct);
        await logoCollector.CollectAsync(sourceId, ct);
    }

    /// <summary>Every Live TV database write runs here, one at a time: refreshes, remaps, and what tuners found.</summary>
    private async Task RunAsync(LiveTvJob job, CancellationToken ct)
    {
        await (job.Kind switch
        {
            LiveTvJobKind.ApplyTunerScan => tuners.ApplyScanAsync(job.SourceId!.Value, ct),
            LiveTvJobKind.WriteTunerGuide => tuners.WriteGuideAsync(job.SourceId!.Value, ct),
            LiveTvJobKind.ApplyRadioScan => ApplyRadioScanAsync(job.SourceId!.Value, ct),
            LiveTvJobKind.ApplyRadioLogos => radioLogos.ApplyAsync(ct),
            LiveTvJobKind.SaveRadioSticks => radio.SaveSticksAsync(ct),
            LiveTvJobKind.PlanRecordings => PlanAsync(ct),
            _ => refresher.RunAsync(job, ct),
        });
        // The guide may have changed: recordings follow their programmes.
        if (job.Kind is LiveTvJobKind.RefreshGuide or LiveTvJobKind.RefreshPlaylist or LiveTvJobKind.Remap or LiveTvJobKind.ApplyTunerScan
            or LiveTvJobKind.WriteTunerGuide)
            queue.Enqueue(new LiveTvJob(LiveTvJobKind.PlanRecordings));
    }

    /// <summary>The <see cref="TaskBoard"/>'s name for planning recordings.</summary>
    public const string PlanTaskKey = "plan-recordings";

    private async Task PlanAsync(CancellationToken ct)
    {
        using var run = board.Begin(PlanTaskKey);
        try
        {
            await scheduler.PlanAsync(ct);
            run.Finish(TaskResult.Ok, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            run.Finish(TaskResult.Failed, ex.Message);
            throw;
        }
    }

    private async Task PeriodicAsync(CancellationToken ct)
    {
        if (!options.Value.LiveTv.AutoRefresh) return;
        try
        {
            await Task.Delay(StartupDelay, ct);
            using var timer = new PeriodicTimer(CheckInterval);
            do
            {
                await QueueDueAsync(ct);
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    private async Task QueueDueAsync(CancellationToken ct)
    {
        try
        {
            var now = time.GetUtcNow().UtcDateTime;
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var playlists = await db.M3uSources.AsNoTracking().Select(s => new { s.Id, s.LastAttemptAt, s.LastError, s.RefreshHours }).ToListAsync(ct);
            foreach (var s in playlists.Where(s => IsDue(s.LastAttemptAt, s.LastError, s.RefreshHours, now)))
                queue.Enqueue(new LiveTvJob(LiveTvJobKind.RefreshPlaylist, s.Id));
            // Guides from the air are grabbed by the tuner service.
            var guides = await db.EpgSources.AsNoTracking().Where(s => s.Kind == EpgSourceKind.Xmltv)
                .Select(s => new { s.Id, s.LastAttemptAt, s.LastError, s.RefreshHours }).ToListAsync(ct);
            foreach (var s in guides.Where(s => IsDue(s.LastAttemptAt, s.LastError, s.RefreshHours, now)))
                queue.Enqueue(new LiveTvJob(LiveTvJobKind.RefreshGuide, s.Id));
            queue.Enqueue(new LiveTvJob(LiveTvJobKind.PlanRecordings));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not check for Live TV sources to refresh");
        }
    }

    private static bool IsDue(DateTime? lastAttempt, string? lastError, int refreshHours, DateTime now) =>
        NextDue(lastAttempt, lastError, refreshHours) is not { } due || due <= now;

    /// <summary>
    /// When a playlist or guide is due again (refreshed at the first check after it, every 15 minutes): its interval
    /// after the last attempt, or an hour after a failure; null when it was never tried.
    /// </summary>
    public static DateTime? NextDue(DateTime? lastAttempt, string? lastError, int refreshHours)
    {
        if (lastAttempt is null) return null;
        var interval = TimeSpan.FromHours(Math.Max(1, refreshHours));
        if (lastError is not null && RetryAfterFailure < interval) interval = RetryAfterFailure;
        return lastAttempt.Value + interval;
    }
}
