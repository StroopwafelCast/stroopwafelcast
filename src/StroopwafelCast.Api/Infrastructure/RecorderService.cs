using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Recordings;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// Starts recordings on time (<see cref="Recorder"/>), 15 s before their padded start so the channel is ready. At
/// startup, recordings the app was making when it stopped resume into their files (or are finished with what's there
/// when their end has passed), and scheduled ones whose end passed while it wasn't running are marked failed.
/// </summary>
public sealed class RecorderService(
    Recorder recorder,
    RecordingFinisher finisher,
    RecorderSettingsStore settingsStore,
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    TimeProvider time,
    ILogger<RecorderService> logger) : BackgroundService
{
    /// <summary>How long before its padded start a recording takes its channel.</summary>
    public static TimeSpan Lead { get; set; } = TimeSpan.FromSeconds(15);

    public static TimeSpan StartupDelay { get; set; } = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartupDelay, time, stoppingToken);
            await RecoverAsync(stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), time);
            do
            {
                try
                {
                    await StartDueAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Could not start due recordings");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await recorder.DisposeAsync();
    }

    private async Task StartDueAsync(CancellationToken ct)
    {
        var settings = await settingsStore.GetAsync(ct);
        var now = time.GetUtcNow().UtcDateTime;
        // Padding is at most a few hours: anything starting within that and the lead is looked at.
        var horizon = now + Lead + TimeSpan.FromMinutes(Math.Max(settings.PaddingBeforeMinutes, 0) + 240);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var due = await db.Recordings.AsNoTracking().Where(r => r.Status == RecordingStatus.Scheduled && r.ProgrammeStartUtc <= horizon)
            .Select(r => new { r.Id, r.ProgrammeStartUtc, r.ProgrammeEndUtc, r.PaddingBeforeMinutes, r.PaddingAfterMinutes })
            .ToListAsync(ct);
        foreach (var r in due)
        {
            if (recorder.IsRunning(r.Id)) continue;
            var (start, end) = RecordingRules.Padded(r.ProgrammeStartUtc, r.ProgrammeEndUtc, r.PaddingBeforeMinutes ?? settings.PaddingBeforeMinutes,
                r.PaddingAfterMinutes ?? settings.PaddingAfterMinutes);
            if (start - Lead > now) continue;
            if (end <= now)
            {
                await db.Recordings.Where(x => x.Id == r.Id && x.Status == RecordingStatus.Scheduled)
                    .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, RecordingStatus.Failed)
                        .SetProperty(x => x.Problem, "StroopwafelCast wasn't running.")
                        .SetProperty(x => x.EndedAt, now), ct);
                continue;
            }
            await recorder.StartAsync(r.Id, ct);
        }
    }

    private async Task RecoverAsync(CancellationToken ct)
    {
        var settings = await settingsStore.GetAsync(ct);
        var now = time.GetUtcNow().UtcDateTime;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var interrupted = await db.Recordings.AsNoTracking().Where(r => r.Status == RecordingStatus.Recording)
            .Select(r => new { r.Id, r.Title, r.ProgrammeStartUtc, r.ProgrammeEndUtc, r.PaddingBeforeMinutes, r.PaddingAfterMinutes })
            .ToListAsync(ct);
        foreach (var r in interrupted)
        {
            var (_, end) = RecordingRules.Padded(r.ProgrammeStartUtc, r.ProgrammeEndUtc, r.PaddingBeforeMinutes ?? settings.PaddingBeforeMinutes,
                r.PaddingAfterMinutes ?? settings.PaddingAfterMinutes);
            if (end > now)
            {
                logger.LogInformation("Resuming the recording of {Title}", r.Title);
                await recorder.StartAsync(r.Id, ct);
            }
            else
            {
                await finisher.FinishAsync(r.Id, new RecordingOutcome(null, now, TimeSpan.Zero, StoppedEarly: true, Resumed: true,
                    ["Interrupted: StroopwafelCast stopped while recording."]), ct);
            }
        }
    }
}
