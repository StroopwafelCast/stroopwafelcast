using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using StroopwafelCast.Core.Configuration;

namespace StroopwafelCast.Api.Legacy;

/// <summary>
/// Renames the database, its backups and the logs of an install from before 0.9.0. Runs before anything opens them.
/// A failure stops the app: carrying on would make an empty database and offer the setup to whoever comes first.
/// </summary>
public static partial class LegacyFiles
{
    public const string BackupFolder = "pre-stroopwafelcast";

    [GeneratedRegex(@"^marquee-(\d{8})(?:_(\d{3}))?\.log$")]
    private static partial Regex OldLog();

    /// <summary>What was done, to be logged once logging is up. Nothing on a new or already upgraded install.</summary>
    public static IReadOnlyList<string> Upgrade(StroopwafelCastPaths paths)
    {
        var done = new List<string>();
        UpgradeDatabase(paths, done);
        RenameBackups(paths, done);
        RenameLogs(paths, done);
        return done;
    }

    private static void UpgradeDatabase(StroopwafelCastPaths paths, List<string> done)
    {
        var old = Path.Combine(paths.DataDir, LegacyNames.DatabaseFile);
        if (!File.Exists(old)) return;
        if (File.Exists(paths.DatabaseFile))
        {
            done.Add($"{old} is left alone: {paths.DatabaseFile} exists and is the one in use");
            return;
        }

        var folder = Path.Combine(paths.BackupsDir, BackupFolder);
        Directory.CreateDirectory(folder);
        var backup = Path.Combine(folder, "database.db");
        for (var n = 2; File.Exists(backup); n++)
            backup = Path.Combine(folder, $"database-{n}.db");

        using (var connection = new SqliteConnection($"Data Source={old};Pooling=False;Default Timeout=5"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA quick_check";
            if (command.ExecuteScalar() as string != "ok")
                throw new InvalidOperationException($"{old} is damaged; it was not touched.");

            // A copy to go back to (VACUUM INTO includes what is still in the WAL). Under another name until complete.
            var temp = backup + ".tmp";
            File.Delete(temp);
            command.CommandText = "VACUUM INTO $file";
            command.Parameters.AddWithValue("$file", temp);
            command.ExecuteNonQuery();
            File.Move(temp, backup);
            command.Parameters.Clear();

            // Folds the WAL into the file, so renaming that one file takes everything. Fails while another process has it.
            command.CommandText = "PRAGMA journal_mode=DELETE";
            if (command.ExecuteScalar() as string != "delete")
                throw new InvalidOperationException($"{old} is in use. Stop the other instance first.");
        }

        File.Move(old, paths.DatabaseFile);
        done.Add($"Database renamed to {paths.DatabaseFile}; a copy from before is in {backup}");
    }

    private static void RenameBackups(StroopwafelCastPaths paths, List<string> done)
    {
        if (!Directory.Exists(paths.BackupsDir)) return;
        var count = 0;
        foreach (var file in Directory.GetFiles(paths.BackupsDir, LegacyNames.FilePrefix + "*.db"))
        {
            var target = Path.Combine(paths.BackupsDir, "stroopwafelcast-" + Path.GetFileName(file)[LegacyNames.FilePrefix.Length..]);
            if (File.Exists(target)) continue;
            File.Move(file, target);
            count++;
        }
        if (count > 0) done.Add($"Renamed {count} database backups");
    }

    private static void RenameLogs(StroopwafelCastPaths paths, List<string> done)
    {
        if (!Directory.Exists(paths.LogsDir)) return;
        var count = 0;
        foreach (var file in Directory.GetFiles(paths.LogsDir, LegacyNames.FilePrefix + "*.log").Order(StringComparer.Ordinal))
        {
            var match = OldLog().Match(Path.GetFileName(file));
            if (!match.Success) continue;
            var stem = Path.Combine(paths.LogsDir, "stroopwafelcast-" + match.Groups[1].Value);
            var part = match.Groups[2].Success ? int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
            string Name(int p) => p == 0 ? $"{stem}.log" : $"{stem}_{p:000}.log";
            while (File.Exists(Name(part))) part++;
            File.Move(file, Name(part));
            count++;
        }
        if (count > 0) done.Add($"Renamed {count} log files");
    }
}
