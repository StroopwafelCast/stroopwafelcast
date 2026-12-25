using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.Radio;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// Keeps radio going: clears what an earlier run left (HLS folders), runs radio scans, looks for
/// sticks every 10 s while a radio tuner exists (and hands the pool the sticks' stored frequency corrections, storing
/// the ones it learned), and every second ends station streams nobody listens to, looks for
/// missing logos and closes sticks nobody uses. Sticks that are always on have a loop of their own: opening one on another
/// device can take seconds.
/// </summary>
public sealed class RadioService(
    RadioHub hub,
    RadioPool pool,
    AntennaMeter meter,
    RadioLogoCollector logos,
    RadioKeeper keeper,
    RadioQueue queue,
    LiveTvQueue writer,
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    ILogger<RadioService> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        hub.ClearCache();
        return Task.WhenAll(queue.RunAsync(stoppingToken), LoopAsync(stoppingToken), KeepAsync(stoppingToken));
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var nextDiscover = DateTime.MinValue;
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try
                {
                    hub.Sweep();
                    await logos.TickAsync(ct);
                    await pool.SweepAsync();
                    if (DateTime.UtcNow >= nextDiscover)
                    {
                        nextDiscover = DateTime.UtcNow.AddSeconds(10);
                        await using var db = await dbFactory.CreateDbContextAsync(ct);
                        var tuners = await db.RadioTunerSources.AsNoTracking().Select(s => new { s.DeviceKey, s.FrequencyCorrectionPpm }).ToListAsync(ct);
                        if (tuners.Count > 0) pool.Discover();
                        foreach (var tuner in tuners)
                        {
                            pool.Known(tuner.DeviceKey, tuner.FrequencyCorrectionPpm);
                            if (pool.CorrectionOf(tuner.DeviceKey) is { } ppm && ppm != tuner.FrequencyCorrectionPpm)
                                writer.Enqueue(new LiveTvJob(LiveTvJobKind.SaveRadioSticks));
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "The radio loop failed once");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task KeepAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try
                {
                    await keeper.TickAsync(ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Keeping the radio tuners on failed once");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await hub.DisposeAsync();
        meter.Dispose();
        pool.Dispose();
    }
}
