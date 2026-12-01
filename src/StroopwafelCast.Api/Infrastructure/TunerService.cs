using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv.Tuners;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// Keeps the tuners going: runs tuner jobs (scans, guide grabs), looks for devices every 10 s (plugged in, unplugged)
/// and opens the tuners of devices that are a source (their firmware loads once, ~8 s), ends idle multiplex sessions
/// and channel streams, feeds the guide from multiplexes people watch, and grabs each source's guide every
/// <see cref="TunerOptions.GuideHours"/>.
/// </summary>
public sealed class TunerService(
    TunerQueue queue,
    TunerWorker worker,
    TunerPool pool,
    TunerHub hub,
    TunerGuideFeed feed,
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    IOptions<StroopwafelCastOptions> options,
    TimeProvider time,
    ILogger<TunerService> logger) : BackgroundService
{
    private static readonly TimeSpan DiscoverEvery = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan GuideCheckEvery = TimeSpan.FromMinutes(5);

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.LiveTv.Tuners.Enabled) return Task.CompletedTask;
        hub.ClearCache();
        return Task.WhenAll(queue.RunAsync(worker.RunAsync, stoppingToken), DevicesAsync(stoppingToken), SweepAsync(stoppingToken));
    }

    private async Task DevicesAsync(CancellationToken ct)
    {
        var nextGuideCheck = DateTime.MinValue;
        var nextFeed = DateTime.MinValue;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var nextDiscover = DateTime.MinValue;
        try
        {
            do
            {
                var now = time.GetUtcNow().UtcDateTime;
                if (now < nextDiscover && now < nextFeed) continue;
                Dictionary<string, Guid> sources;
                await using (var db = await dbFactory.CreateDbContextAsync(ct))
                    sources = (await db.TunerSources.AsNoTracking().Select(s => new { s.DeviceKey, s.Id }).ToListAsync(ct))
                        .ToDictionary(s => s.DeviceKey, s => s.Id);
                if (now >= nextDiscover)
                {
                    nextDiscover = now + DiscoverEvery;
                    pool.Discover();
                    foreach (var key in sources.Keys) pool.WarmUp(key);
                    pool.Release([.. sources.Keys]); // a removed tuner's stick is free for other programs again
                }
                if (now >= nextFeed)
                {
                    nextFeed = now.AddMinutes(1);
                    feed.Update(sources, sources.Keys.SelectMany(pool.Sessions));
                }
                if (now >= nextGuideCheck)
                {
                    nextGuideCheck = now + GuideCheckEvery;
                    await QueueDueGuidesAsync(now, ct);
                }
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The tuner loop stopped");
        }
    }

    /// <summary>A tuner source's guide from the air is due every GuideHours since the last attempt (and right after startup).</summary>
    private async Task QueueDueGuidesAsync(DateTime now, CancellationToken ct)
    {
        var every = TimeSpan.FromHours(Math.Max(0.25, options.Value.LiveTv.Tuners.GuideHours));
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var guides = await db.EpgSources.AsNoTracking().Where(g => g.Kind == EpgSourceKind.OverTheAir && g.TunerSourceId != null)
            .Select(g => new { SourceId = g.TunerSourceId!.Value, g.LastAttemptAt }).ToListAsync(ct);
        foreach (var guide in guides.Where(g => g.LastAttemptAt is null || g.LastAttemptAt + every <= now))
            queue.Enqueue(new TunerJob(TunerJobKind.Grab, guide.SourceId));
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                pool.Sweep();
                hub.Sweep();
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
        pool.Dispose();
    }
}
