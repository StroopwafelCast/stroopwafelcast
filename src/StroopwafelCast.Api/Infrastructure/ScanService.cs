using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Scanning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// Runs queued library scans one at a time, and queues libraries whose last scan is older than
/// StroopwafelCast:Scan:IntervalHours, and once after a start those whose last scan the stop interrupted. Folders on local disks are also watched (<see cref="LibraryWatcher"/>); network shares
/// (SMB, NFS, gvfs) don't report changes made on their server, so for them this is what picks up new files.
/// </summary>
public sealed class ScanService(
    ScanQueue queue,
    LibraryScanner scanner,
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    IOptions<StroopwafelCastOptions> options,
    ILogger<ScanService> logger) : BackgroundService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(15);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(queue.RunAsync(scanner.ScanAsync, stoppingToken), PeriodicAsync(stoppingToken));

    private async Task PeriodicAsync(CancellationToken ct)
    {
        var interval = options.Value.Scan.IntervalHours;
        if (interval <= 0) return;
        try
        {
            await Task.Delay(Startup.JobsDelay, ct);
            using var timer = new PeriodicTimer(CheckInterval);
            // Only the first time: a library asked for while it's being scanned is scanned once more.
            var interrupted = true;
            do
            {
                await QueueOverdueAsync(TimeSpan.FromHours(interval), interrupted, ct);
                interrupted = false;
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    private async Task QueueOverdueAsync(TimeSpan interval, bool interrupted, CancellationToken ct)
    {
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            foreach (var id in await Overdue(db.Libraries, DateTime.UtcNow - interval, interrupted).Select(l => l.Id).ToListAsync(ct))
                queue.Enqueue(id);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not check for libraries to rescan");
        }
    }

    /// <summary>The libraries never scanned or last scanned before <paramref name="due"/>, and with <paramref name="interrupted"/> those whose last scan was stopped.</summary>
    public static IQueryable<Library> Overdue(IQueryable<Library> libraries, DateTime due, bool interrupted) =>
        libraries.Where(l => l.Type != LibraryType.Recordings
            && (l.LastScanAt == null || l.LastScanAt < due || (interrupted && l.LastScanStatus == ScanStatus.Cancelled)));
}
