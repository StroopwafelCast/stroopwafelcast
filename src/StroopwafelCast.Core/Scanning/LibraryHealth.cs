using StroopwafelCast.Core.Entities;
using System.Collections.Concurrent;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Core.Scanning;

/// <summary>
/// Keeps <see cref="Entities.LibraryFolder.IsOffline"/> current between scans (every
/// <see cref="ScanOptions.CheckFoldersSeconds"/>): a share that's unmounted shows as offline in the sidebar and isn't
/// played from, and one that's back is usable again at once instead of after the next scan (up to 6 h). A folder that
/// comes back gets a scan (with AutoScan), because the scans while it was away changed nothing for it; at most one per
/// library every 10 minutes, so a folder the scanner can't list (it stays offline after its scan) can't loop.
/// </summary>
public sealed class LibraryHealth(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    ScanQueue queue,
    IOptions<StroopwafelCastOptions> options,
    TimeProvider time,
    ILogger<LibraryHealth> logger)
{
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RescanEvery = TimeSpan.FromMinutes(10);

    // A share whose server is gone can block a stat for minutes: one check per folder at a time, picked up next round.
    private readonly ConcurrentDictionary<Guid, Task<(bool Online, string? Reason)>> _running = new();
    private readonly ConcurrentDictionary<Guid, DateTime> _rescannedAt = new();

    /// <summary>Checks every library folder and records the ones that went offline or came back; returns how many changed.</summary>
    public async Task<int> CheckAsync(CancellationToken ct)
    {
        List<(Guid Id, Guid LibraryId, string Path, bool IsOffline)> folders;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
            // Not the recordings folders: an empty one isn't offline, and the Recordings library is never scanned.
            folders = (await db.LibraryFolders.AsNoTracking().Where(f => f.Library.Type != LibraryType.Recordings)
                    .Select(f => new { f.Id, f.LibraryId, f.Path, f.IsOffline }).ToListAsync(ct))
                .Select(f => (f.Id, f.LibraryId, f.Path, f.IsOffline)).ToList();

        var changed = 0;
        foreach (var folder in folders)
        {
            var check = _running.GetOrAdd(folder.Id, _ => Task.Run(() => FolderCheck.Check(folder.Path)));
            bool online;
            string? reason;
            try
            {
                (online, reason) = await check.WaitAsync(CheckTimeout, ct);
                _running.TryRemove(folder.Id, out _);
            }
            catch (TimeoutException)
            {
                (online, reason) = (false, "the folder isn't responding.");
            }
            if (online != folder.IsOffline) continue;

            var now = time.GetUtcNow().UtcDateTime;
            await using (var db = await dbFactory.CreateDbContextAsync(ct))
            {
                var row = await db.LibraryFolders.FirstOrDefaultAsync(f => f.Id == folder.Id, ct);
                if (row is null || row.IsOffline != online) continue; // removed, or a scan got there first
                row.IsOffline = !online;
                if (online) row.LastSeenAt = now;
                await db.SaveChangesAsync(ct);
            }
            changed++;

            if (!online)
            {
                logger.LogWarning("Library folder {Path} went offline: {Reason}", folder.Path, reason);
                continue;
            }
            logger.LogInformation("Library folder {Path} is back online", folder.Path);
            if (options.Value.Scan.AutoScan
                && (!_rescannedAt.TryGetValue(folder.LibraryId, out var last) || now - last >= RescanEvery)
                && queue.Enqueue(folder.LibraryId))
                _rescannedAt[folder.LibraryId] = now;
        }
        return changed;
    }
}
