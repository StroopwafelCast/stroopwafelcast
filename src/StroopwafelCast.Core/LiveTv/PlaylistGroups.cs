using System.Text.Json;

namespace StroopwafelCast.Core.LiveTv;

/// <summary>A playlist's group and how many channels it has. Channels without a group are in "".</summary>
public sealed record GroupCount(string Name, int Channels);

/// <summary>
/// Choosing a playlist's groups: an Xtream account or an <c>m3u_plus</c> link can list ten thousand channels in
/// hundreds of groups, of which a household wants a few. The groups and their counts are kept from the last refresh;
/// a selection imports only its groups, and a group that appears later (not among those there were when the admin
/// chose) stays out until it's chosen.
/// </summary>
public static class PlaylistGroups
{
    /// <summary>Above this many channels the admin picks groups before the playlist is added.</summary>
    public const int AskAbove = 1000;

    /// <summary>The groups in the order they first appear, with their channel counts.</summary>
    public static List<GroupCount> Count(IEnumerable<M3uEntry> entries)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var entry in entries)
        {
            var group = entry.Group ?? "";
            if (counts.TryGetValue(group, out var n)) counts[group] = n + 1;
            else
            {
                counts[group] = 1;
                order.Add(group);
            }
        }
        return order.Select(g => new GroupCount(g, counts[g])).ToList();
    }

    public static IReadOnlyList<GroupCount> Read(string? json) => Deserialize<List<GroupCount>>(json) ?? [];

    public static HashSet<string>? Names(string? json) =>
        Deserialize<List<string>>(json) is { } names ? names.ToHashSet(StringComparer.Ordinal) : null;

    public static string? Write(IEnumerable<string>? names) => names is null ? null : JsonSerializer.Serialize(names.Distinct(StringComparer.Ordinal));

    public static string Write(IEnumerable<GroupCount> groups) => JsonSerializer.Serialize(groups);

    private static T? Deserialize<T>(string? json) where T : class
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
