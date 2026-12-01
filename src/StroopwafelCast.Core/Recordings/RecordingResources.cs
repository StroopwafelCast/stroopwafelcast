using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv.Tuners;
using StroopwafelCast.Core.LiveTv.Xtream;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Core.Recordings;

/// <summary>What a channel's recording needs: a tuner device (its multiplex) or a playlist with a connection limit (the channel).</summary>
public sealed record ChannelResource(string Resource, string Unit, int Capacity);

/// <summary>What conflicts compare: a channel's tuner device or limited playlist. Channels of unlimited playlists need nothing.</summary>
public static class RecordingResources
{
    public static async Task<Dictionary<Guid, ChannelResource>> LoadAsync(StroopwafelCastDbContext db, TunerPool pool, IReadOnlyCollection<Guid> channelIds,
        CancellationToken ct)
    {
        if (channelIds.Count == 0) return [];
        var channels = await db.TvChannels.AsNoTracking().Where(c => channelIds.Contains(c.Id))
            .Select(c => new
            {
                c.Id, c.TunerMuxId, c.M3uSourceId,
                DeviceKey = db.TunerMuxes.Where(m => m.Id == c.TunerMuxId).Join(db.TunerSources, m => m.TunerSourceId, s => s.Id, (m, s) => s.DeviceKey)
                    .FirstOrDefault(),
            })
            .ToListAsync(ct);
        var sourceIds = channels.Where(c => c.M3uSourceId != null).Select(c => c.M3uSourceId!.Value).Distinct().ToList();
        var limits = (await db.M3uSources.AsNoTracking().Where(s => sourceIds.Contains(s.Id)).ToListAsync(ct))
            .ToDictionary(s => s.Id, s => XtreamSources.Limit(s.MaxStreams, s.Kind == PlaylistKind.Xtream ? XtreamSources.Account(s.AccountJson) : null));
        var result = new Dictionary<Guid, ChannelResource>();
        foreach (var c in channels)
        {
            if (c.DeviceKey is { } device && c.TunerMuxId is { } mux)
                result[c.Id] = new ChannelResource("tuner:" + device, mux.ToString(), pool.Device(device)?.Tuners.Count ?? 1);
            else if (c.M3uSourceId is { } source && limits.GetValueOrDefault(source) is { } limit)
                result[c.Id] = new ChannelResource("playlist:" + source, c.Id.ToString(), limit);
        }
        return result;
    }

    /// <summary>
    /// A recording for <see cref="RecordingConflicts.Find"/>: its programme's times, not the padding (padding never wins
    /// over a programme: a recording past its programme's end gives its tuner up to one that needs it).
    /// </summary>
    public static ConflictItem? Item(Guid id, Guid? channelId, DateTime start, DateTime end, IReadOnlyDictionary<Guid, ChannelResource> resources) =>
        channelId is { } c && resources.TryGetValue(c, out var r) ? new ConflictItem(id, start, end, r.Resource, r.Unit, r.Capacity) : null;
}
