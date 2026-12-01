using System.Reflection;

namespace StroopwafelCast.Core.Import;

/// <summary>How StroopwafelCast names itself to the servers it imports from: Plex's product, Jellyfin's and Emby's client.</summary>
public static class ImportClient
{
    public const string Product = "StroopwafelCast";

    public static readonly string Version =
        (typeof(ImportClient).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];
}

/// <summary>
/// An id this install gives itself towards another server (Plex's client identifier, Jellyfin's device id): made once,
/// kept in <paramref name="file"/>, the same across restarts, so the other server lists one device.
/// </summary>
public sealed class InstallId(string file)
{
    private readonly Lock _gate = new();
    private string? _value;

    public string Value
    {
        get
        {
            lock (_gate)
            {
                if (_value is not null) return _value;
                try
                {
                    var saved = File.Exists(file) ? File.ReadAllText(file).Trim() : "";
                    if (saved.Length is >= 16 and <= 64)
                        return _value = saved;
                }
                catch (IOException) { }
                _value = Guid.NewGuid().ToString("N");
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllText(file, _value);
                }
                catch (IOException) { }
                return _value;
            }
        }
    }
}
