using System.Text.RegularExpressions;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Metadata;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Infrastructure;

public static partial class DatabaseInitializer
{
    /// <summary>Backups kept in <see cref="StroopwafelCastPaths.BackupsDir"/>; older ones are deleted.</summary>
    public const int BackupsKept = 3;

    /// <summary>A backup's name: the last migration in it, and when it was made (UTC).</summary>
    [GeneratedRegex(@"^stroopwafelcast-(?<migration>.+)-(?<made>\d{8}-\d{6})\.db$")]
    public static partial Regex BackupName();

    /// <exception cref="NewerDatabaseException">A newer version changed the database; nothing was written.</exception>
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        var factory = services.GetRequiredService<IDbContextFactory<StroopwafelCastDbContext>>();
        await using var db = await factory.CreateDbContextAsync(ct);
        var paths = services.GetRequiredService<StroopwafelCastPaths>();
        await RefuseNewerAsync(db, paths, ct);
        await BackUpBeforeMigratingAsync(db, paths,
            services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DatabaseInitializer)), ct);
        await db.Database.MigrateAsync(ct);
        // WAL is persistent on the database file; readers don't block the scanner's writes.
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);
        await SearchIndex.BackfillAsync(db, ct);
        await AgeRatings.SyncAsync(db, null, ct);
    }

    /// <summary>
    /// Stops an older version from using a database with migrations it doesn't know: it could fail anywhere, or write what
    /// the newer version doesn't expect. Names the newest backup that this version can use.
    /// </summary>
    private static async Task RefuseNewerAsync(StroopwafelCastDbContext db, StroopwafelCastPaths paths, CancellationToken ct)
    {
        if (!File.Exists(paths.DatabaseFile)) return;
        var known = db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        if ((await db.Database.GetAppliedMigrationsAsync(ct)).All(known.Contains)) return;

        var backup = !Directory.Exists(paths.BackupsDir) ? null : new DirectoryInfo(paths.BackupsDir).GetFiles("stroopwafelcast-*.db")
            .Select(file => (file.FullName, Match: BackupName().Match(file.Name)))
            .Where(b => b.Match.Success && known.Contains(b.Match.Groups["migration"].Value))
            .OrderByDescending(b => b.Match.Groups["made"].Value, StringComparer.Ordinal).Select(b => b.FullName).FirstOrDefault();
        throw new NewerDatabaseException(paths.DatabaseFile, backup);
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

/// <summary>A newer version changed the database, so this one doesn't start. The message is for the administrator.</summary>
public sealed class NewerDatabaseException(string database, string? backup) : Exception(
    $"StroopwafelCast {AppVersion.Version} cannot start: a newer version changed the database. The database was not changed now. "
    + "Install the newer version again. "
    + (backup is null
        ? "There is no backup that this version can use."
        : $"Or go back to the backup from before that update: stop StroopwafelCast, move {database} and the files {Path.GetFileName(database)}-wal "
          + $"and {Path.GetFileName(database)}-shm (if they exist) to another folder, and copy {backup} to {database}."))
{
    public string? Backup { get; } = backup;
}
