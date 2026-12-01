namespace StroopwafelCast.Core.Configuration;

/// <summary>Resolved locations inside the data directory. Created on startup.</summary>
public sealed class StroopwafelCastPaths
{
    public StroopwafelCastPaths(string dataDir)
    {
        DataDir = Path.GetFullPath(dataDir);
        DatabaseFile = Path.Combine(DataDir, "stroopwafelcast.db");
        KeysDir = Path.Combine(DataDir, "keys");
        LogsDir = Path.Combine(DataDir, "logs");
        ImagesDir = Path.Combine(DataDir, "images");
        CacheDir = Path.Combine(DataDir, "cache");
        BackupsDir = Path.Combine(DataDir, "backups");
    }

    public string DataDir { get; }
    public string DatabaseFile { get; }
    public string KeysDir { get; }
    public string LogsDir { get; }
    public string ImagesDir { get; }
    public string CacheDir { get; }

    /// <summary>Copies of the database made before migrating it (made when needed, not at startup).</summary>
    public string BackupsDir { get; }

    public void EnsureCreated()
    {
        foreach (var dir in new[] { DataDir, KeysDir, LogsDir, ImagesDir, CacheDir })
            Directory.CreateDirectory(dir);
    }
}
