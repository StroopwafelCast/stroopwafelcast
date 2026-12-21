using System.Globalization;
using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Core.LiveTv;

/// <summary>
/// Channel numbers, unique over every source. A number the source gives (a playlist's tvg-chno, the broadcast's LCN)
/// goes to the first channel that claims it (<see cref="ClaimOrder"/>); a number an admin gave claims before those. The others (no number, or theirs was claimed
/// first) follow the highest number kept: first those of sources that number their channels, then sources that don't,
/// deleted channels last. So the antenna keeps 1, 2, 3, a playlist without numbers follows it, and of the regional
/// channels every mast calls 23, the one from the strongest mast is 23.
/// </summary>
public static class ChannelNumbering
{
    public static bool IsNumber(string? value) =>
        value is not null && double.TryParse(value.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) && n >= 0;

    /// <summary>The number a source gives, trimmed; null when it isn't one.</summary>
    public static string? Given(string? value) => IsNumber(value) && value!.Trim().Length <= 16 ? value.Trim() : null;

    /// <summary>Sets every channel's <see cref="TvChannel.Number"/> and <see cref="TvChannel.SortNumber"/>.</summary>
    public static void Apply(IEnumerable<TvChannel> channels, IReadOnlyDictionary<Guid, DateTime> sourceCreated,
        IReadOnlyDictionary<Guid, double?> muxQuality)
    {
        var ordered = ClaimOrder(channels, sourceCreated, muxQuality);
        var numbering = ordered.Where(c => IsNumber(c.SourceNumber)).Select(SourceOf).ToHashSet();
        var numbers = Assign(ordered.Select(c => c.ChosenNumber ?? c.SourceNumber).ToList(),
            ordered.Select(c => (c.Hidden ? 2 : 0) + (numbering.Contains(SourceOf(c)) ? 0 : 1)).ToList(),
            ordered.Select(c => c.ChosenNumber is not null).ToList());
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].Number = numbers[i].Number;
            ordered[i].SortNumber = numbers[i].Sort;
        }
    }

    /// <summary>
    /// The number to show and to sort by, per entry of <paramref name="given"/> (in claim order). Entries without a
    /// number of their own are numbered after the highest kept, lowest <paramref name="rank"/> first, then in claim order.
    /// An admin's number (<paramref name="chosen"/>) doesn't count as that highest: the others go around it.
    /// </summary>
    public static IReadOnlyList<(string Number, double Sort)> Assign(IReadOnlyList<string?> given, IReadOnlyList<int>? rank = null,
        IReadOnlyList<bool>? chosen = null)
    {
        var taken = new HashSet<double>();
        var result = given.Select(g => IsNumber(g) && taken.Add(double.Parse(g!.Trim(), CultureInfo.InvariantCulture))
            ? (g!.Trim(), double.Parse(g!.Trim(), CultureInfo.InvariantCulture))
            : ((string, double)?)null).ToArray();
        var next = Math.Floor(result.Where((r, i) => r is not null && chosen?[i] != true).Select(r => r!.Value.Item2).DefaultIfEmpty(0).Max()) + 1;
        foreach (var i in Enumerable.Range(0, given.Count).Where(i => result[i] is null).OrderBy(i => rank?[i] ?? 0))
        {
            while (taken.Contains(next)) next++;
            result[i] = (next.ToString(CultureInfo.InvariantCulture), next);
            next++;
        }
        return result.Select(r => r!.Value).ToList();
    }

    /// <summary>
    /// Who claims a number first: shown channels before deleted ones (nobody sees those), admins' numbers, older sources first; within a
    /// tuner the stronger multiplex (signal quality), then scan order; within a playlist its order.
    /// </summary>
    public static IReadOnlyList<TvChannel> ClaimOrder(IEnumerable<TvChannel> channels, IReadOnlyDictionary<Guid, DateTime> sourceCreated,
        IReadOnlyDictionary<Guid, double?> muxQuality) =>
        channels
            .OrderBy(c => c.Hidden)
            .ThenBy(c => c.ChosenNumber is null)
            .ThenBy(c => sourceCreated.GetValueOrDefault(SourceOf(c)))
            .ThenBy(SourceOf)
            .ThenByDescending(c => c.TunerMuxId is { } mux ? muxQuality.GetValueOrDefault(mux) ?? double.MinValue : 0)
            .ThenBy(c => c.Position)
            .ToList();

    private static Guid SourceOf(TvChannel c) => c.M3uSourceId ?? c.TunerSourceId ?? Guid.Empty;
}

/// <summary>The fields that identify a channel across refreshes.</summary>
public sealed record ChannelIdentity(string? TvgId, string StreamUrl, string Name);

/// <summary>
/// Finds which existing channel each playlist entry is, so a refresh keeps ids and settings (hidden, guide override,
/// learned proxy) when a provider rotates URLs or renames a channel: by tvg-id where it's unique on both sides, then
/// by stream URL, then by name (ignoring case). Each existing channel is used once.
/// </summary>
public static class ChannelMatcher
{
    public static IReadOnlyList<Guid?> Match(IReadOnlyList<(Guid Id, ChannelIdentity Identity)> existing, IReadOnlyList<ChannelIdentity> entries)
    {
        var result = new Guid?[entries.Count];
        var used = new HashSet<Guid>();

        void Pass(Func<ChannelIdentity, string?> key, StringComparer comparer, bool uniqueOnly)
        {
            var newCounts = entries.Select(key).Where(k => k is not null).GroupBy(k => k!, comparer).ToDictionary(g => g.Key, g => g.Count(), comparer);
            var candidates = existing.Where(e => !used.Contains(e.Id) && key(e.Identity) is not null)
                .GroupBy(e => key(e.Identity)!, comparer).ToDictionary(g => g.Key, g => g.Select(e => e.Id).ToList(), comparer);
            for (var i = 0; i < entries.Count; i++)
            {
                if (result[i] is not null || key(entries[i]) is not { } k) continue;
                if (!candidates.TryGetValue(k, out var ids)) continue;
                if (uniqueOnly && (ids.Count != 1 || newCounts[k] != 1)) continue;
                var id = ids.FirstOrDefault(x => !used.Contains(x));
                if (id == Guid.Empty) continue;
                result[i] = id;
                used.Add(id);
            }
        }

        Pass(c => string.IsNullOrWhiteSpace(c.TvgId) ? null : c.TvgId, StringComparer.OrdinalIgnoreCase, uniqueOnly: true);
        Pass(c => c.StreamUrl, StringComparer.Ordinal, uniqueOnly: false);
        Pass(c => c.Name, StringComparer.OrdinalIgnoreCase, uniqueOnly: false);
        return result;
    }
}

/// <summary>A channel as the guide mapper sees it.</summary>
public sealed record MappableChannel(Guid Id, string? TvgId, GuideOverride Override, Guid? OverrideSourceId, string? OverrideXmltvId);

/// <summary>A guide's channel ids, in the guides' order.</summary>
public sealed record GuideChannels(Guid SourceId, IReadOnlyCollection<string> XmltvIds);

public sealed record GuideRef(Guid SourceId, string XmltvId, GuideMatch Match);

/// <summary>
/// Which guide channel a channel shows: the admin's choice (a guide channel, or none); else the first guide, in order,
/// with a channel id equal to the tvg-id (ignoring case); else none. A manual choice whose guide was removed falls
/// back to the tvg-id.
/// </summary>
public static class GuideMapper
{
    public static IReadOnlyDictionary<Guid, GuideRef?> Resolve(IEnumerable<MappableChannel> channels, IReadOnlyList<GuideChannels> guides)
    {
        var lookup = guides
            .Select(g => (g.SourceId, Ids: g.XmltvIds.GroupBy(id => id, StringComparer.OrdinalIgnoreCase).ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase)))
            .ToList();
        var result = new Dictionary<Guid, GuideRef?>();
        foreach (var channel in channels)
        {
            if (channel.Override == GuideOverride.None)
            {
                result[channel.Id] = null;
                continue;
            }
            if (channel.Override == GuideOverride.Manual && channel.OverrideSourceId is { } sourceId && !string.IsNullOrWhiteSpace(channel.OverrideXmltvId)
                && lookup.FirstOrDefault(g => g.SourceId == sourceId) is { Ids: not null } guide)
            {
                // The guide may not list the channel today; keep the admin's choice (it just has no programmes).
                var id = guide.Ids.TryGetValue(channel.OverrideXmltvId, out var actual) ? actual : channel.OverrideXmltvId;
                result[channel.Id] = new GuideRef(sourceId, id, GuideMatch.Manual);
                continue;
            }
            GuideRef? match = null;
            if (!string.IsNullOrWhiteSpace(channel.TvgId))
                foreach (var (source, ids) in lookup)
                    if (ids.TryGetValue(channel.TvgId.Trim(), out var actual))
                    {
                        match = new GuideRef(source, actual, GuideMatch.TvgId);
                        break;
                    }
            result[channel.Id] = match;
        }
        return result;
    }
}
