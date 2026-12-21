using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Radio.Dab;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// Keeps radio going: clears what an earlier run left (HLS folders, welle-cli processes), runs radio scans, looks for
/// sticks every 10 s while a radio tuner exists (and hands the pool the sticks' stored frequency corrections, storing
/// the ones it learned), and every second ends station streams nobody listens to and closes sticks nobody uses.
/// </summary>
public sealed class RadioService(
    RadioHub hub,
    RadioPool pool,
    AntennaMeter meter,
    RadioQueue queue,
    WelleDecoders welle,
    LiveTvQueue writer,
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    ILogger<RadioService> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        hub.ClearCache();
        welle.KillLeftovers();
        return Task.WhenAll(queue.RunAsync(stoppingToken), LoopAsync(stoppingToken));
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
                                writer.Enqueue(new LiveTvJob(LiveTvJobKind.SaveRadioCorrections));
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

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await hub.DisposeAsync();
        meter.Dispose();
        pool.Dispose();
    }
}
