namespace StroopwafelCast.Core.LiveTv.Tuners;

/// <summary>A TV channel a scan found, on its multiplex.</summary>
public sealed record FoundChannel(ScannedMux Mux, ScannedService Service, ChannelIdentity Identity)
{
    /// <summary>
    /// What the list to pick from knows it by: the same while more multiplexes come in, unlike <see cref="Identity"/>, and
    /// unique, because the scan merged the same channel from two masts.
    /// </summary>
    public string Key => $"{DvbIds.StreamKey(Mux.OriginalNetworkId, Service.ServiceId)}/{Service.Name.ToLowerInvariant()}";

    /// <summary>In the order of their numbers, then by name.</summary>
    public static List<FoundChannel> Of(IReadOnlyList<ScannedMux> muxes)
    {
        var entries = muxes.SelectMany(m => m.Services.Select(s => (Mux: m, Service: s)))
            .OrderBy(e => e.Service.Lcn ?? int.MaxValue).ThenBy(e => e.Service.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        // The same triplet on two frequencies (the scan already merged the same channel from two masts): other channels
        // (regional slots), so their ids, and their guide channels, carry the frequency.
        var repeated = entries.GroupBy(e => DvbIds.Triplet(e.Mux.OriginalNetworkId, e.Mux.TransportStreamId, e.Service.ServiceId))
            .Where(g => g.Select(e => e.Mux.FrequencyHz).Distinct().Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        return [.. entries.Select(e =>
        {
            var triplet = DvbIds.Triplet(e.Mux.OriginalNetworkId, e.Mux.TransportStreamId, e.Service.ServiceId);
            var streamKey = DvbIds.StreamKey(e.Mux.OriginalNetworkId, e.Service.ServiceId);
            return new FoundChannel(e.Mux, e.Service, repeated.Contains(triplet)
                ? new ChannelIdentity(DvbIds.OnFrequency(triplet, e.Mux.FrequencyHz), DvbIds.OnFrequency(streamKey, e.Mux.FrequencyHz), e.Service.Name)
                : new ChannelIdentity(triplet, streamKey, e.Service.Name));
        })];
    }
}

/// <summary>What a tuner's scan found so far, for the admin to pick from.</summary>
/// <param name="Complete">The scan is over.</param>
public sealed record TunerFound(TunerScanResult Result, bool Complete, string? Problem);

/// <summary>The channels each tuner's scan found, to pick from.</summary>
public sealed class TunerFinds(TimeProvider time) : ScanFinds<TunerFound>(time, new TunerFound(new TunerScanResult([], 0, false), false, null));
