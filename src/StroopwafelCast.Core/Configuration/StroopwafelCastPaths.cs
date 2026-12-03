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

    /// <summary>
    /// Where the data lives when nothing says otherwise: <c>/config</c> in a container, the machine's ProgramData on
    /// Windows (the service's home, kept apart from the program so upgrades and uninstalls leave it), else <c>data</c>
    /// next to the app.
    /// </summary>
    public static string DefaultDataDir(bool inContainer, string baseDirectory) =>
        inContainer ? "/config"
        : OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "StroopwafelCast")
        : Path.Combine(baseDirectory, "data");

    /// <summary>Optional settings in the data folder (same shape as appsettings.json): how a Windows install is set up.</summary>
    public static string SettingsFile(string dataDir) => Path.Combine(dataDir, "settings.json");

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
