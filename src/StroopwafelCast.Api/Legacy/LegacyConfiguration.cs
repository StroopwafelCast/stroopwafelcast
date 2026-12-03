using StroopwafelCast.Core.Configuration;

namespace StroopwafelCast.Api.Legacy;

/// <summary>Settings and environment variables under the old name (see <see cref="LegacyNames"/>).</summary>
public static class LegacyConfiguration
{
    /// <summary>
    /// Copies every <c>Marquee:*</c> setting (so <c>Marquee__*</c> variables too) onto <c>StroopwafelCast:*</c>, unless the
    /// new environment variable is set. Empty values are copied: they turn things off. Returns the keys copied.
    /// </summary>
    public static IReadOnlyList<string> Map(ConfigurationManager configuration)
    {
        var mapped = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in configuration.GetSection(LegacyNames.ConfigSection).AsEnumerable(makePathsRelative: true))
        {
            if (value is null || key.Length == 0) continue;
            var variable = $"{StroopwafelCastOptions.Section}__{key.Replace(":", "__")}";
            if (Environment.GetEnvironmentVariable(variable) is not null) continue;
            mapped[$"{StroopwafelCastOptions.Section}:{key}"] = value;
        }
        if (mapped.Count > 0) configuration.AddInMemoryCollection(mapped);
        return mapped.Keys.ToList();
    }

    /// <summary>
    /// The data folder: the new variable, the old one, the setting, else <see cref="StroopwafelCastPaths.DefaultDataDir"/>
    /// (<c>/config</c> in a container: the image sets no variable, which would override an old one). When this file goes
    /// in 1.0.0, the order stays without the old variable.
    /// </summary>
    public static string DataDir(string? variable, string? legacyVariable, string? setting, string defaultDir) =>
        variable ?? legacyVariable ?? setting ?? defaultDir;
}
