using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Metadata;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Infrastructure;

public static class DatabaseInitializer
{
    /// <summary>Backups kept in <see cref="StroopwafelCastPaths.BackupsDir"/>; older ones are deleted.</summary>
    public const int BackupsKept = 3;

    public static async Task InitializeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        var factory = services.GetRequiredService<IDbContextFactory<StroopwafelCastDbContext>>();
        await using var db = await factory.CreateDbContextAsync(ct);
        await BackUpBeforeMigratingAsync(db, services.GetRequiredService<StroopwafelCastPaths>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DatabaseInitializer)), ct);
        await db.Database.MigrateAsync(ct);
        // WAL is persistent on the database file; readers don't block the scanner's writes.
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);
        await SearchIndex.BackfillAsync(db, ct);
        await AgeRatings.SyncAsync(db, null, ct);
    }

    /// <summary>
    /// An update that brings migrations first copies the database (<c>VACUUM INTO</c>: consistent, WAL included) to
    /// <c>backups/stroopwafelcast-{its last migration}-{time}.db</c>, so a bad update can be undone by putting the copy back and
    /// running the previous image. A new database has nothing to back up.
    /// </summary>
    private static async Task BackUpBeforeMigratingAsync(StroopwafelCastDbContext db, StroopwafelCastPaths paths, ILogger logger, CancellationToken ct)
    {
        if (!File.Exists(paths.DatabaseFile)) return;
        var current = (await db.Database.GetAppliedMigrationsAsync(ct)).LastOrDefault();
        if (current is null || !(await db.Database.GetPendingMigrationsAsync(ct)).Any()) return;

        Directory.CreateDirectory(paths.BackupsDir);
        var file = Path.Combine(paths.BackupsDir, $"stroopwafelcast-{current}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.db");
        await db.Database.ExecuteSqlAsync($"VACUUM INTO {file}", ct);
        logger.LogInformation("Database backed up to {File} before migrating", file);

        foreach (var old in new DirectoryInfo(paths.BackupsDir).GetFiles("stroopwafelcast-*.db").OrderByDescending(f => f.LastWriteTimeUtc).Skip(BackupsKept))
            old.Delete();
    }
}
