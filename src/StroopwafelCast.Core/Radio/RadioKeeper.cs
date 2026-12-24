using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Radio;

/// <summary>
/// Keeps the sticks of tuners that are always on (<see cref="RadioTunerSource.AlwaysOn"/>) tuned while nobody uses them: to what
/// someone listened to last, also after a restart, else to the DAB+ ensemble with the most of the tuner's stations. It holds
/// nothing: whoever wants the stick for a station, a scan or the logos takes it, and it goes back afterwards.
/// </summary>
public sealed class RadioKeeper(IDbContextFactory<StroopwafelCastDbContext> dbFactory, RadioPool pool, RadioLogoCollector logos, LiveTvQueue writer,
    TimeProvider time, ILogger<RadioKeeper> logger)
{
    public static readonly TimeSpan Reread = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan Retry = TimeSpan.FromSeconds(10);

    private sealed record Kept(Guid Id, string DeviceKey, long? FrequencyHz);

    private readonly Dictionary<string, DateTime> _failed = []; // the sticks that didn't open, and when to try again
    private List<Kept> _tuners = [];
    private DateTime _nextRead;
    private volatile bool _changed = true;

    /// <summary>A tuner's settings changed: look at once.</summary>
    public void Changed() => _changed = true;

    /// <summary>Takes a look (called every second).</summary>
    public async Task TickAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        if (_changed || now >= _nextRead)
        {
            _changed = false;
            _nextRead = now + Reread;
            await ReadAsync(ct);
        }
        foreach (var tuner in _tuners)
        {
            if (tuner.FrequencyHz is not { } frequency || logos.IsCollecting(tuner.Id)) continue;
            if (_failed.TryGetValue(tuner.DeviceKey, out var again) && now < again) continue;
            try
            {
                await pool.StandByAsync(tuner.DeviceKey, pool.LastTuned(tuner.DeviceKey) ?? frequency, ct);
                _failed.Remove(tuner.DeviceKey);
            }
            catch (StationUnavailableException ex)
            {
                // Said once, not every ten seconds while the stick is out.
                if (!_failed.ContainsKey(tuner.DeviceKey)) logger.LogInformation("Radio: a tuner that is always on can't be: {Message}", ex.Message);
                _failed[tuner.DeviceKey] = now + Retry;
            }
        }
    }

    private async Task ReadAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var kept = new List<Kept>();
        foreach (var source in await db.RadioTunerSources.AsNoTracking().Where(s => s.AlwaysOn).ToListAsync(ct))
        {
            pool.Known(source.DeviceKey, source.FrequencyCorrectionPpm);
            var last = pool.LastTuned(source.DeviceKey);
            if (last is not null && last != source.LastFrequencyHz) writer.Enqueue(new LiveTvJob(LiveTvJobKind.SaveRadioSticks));
            kept.Add(new Kept(source.Id, source.DeviceKey, last ?? source.LastFrequencyHz ?? await FirstAsync(db, source.Id, ct)));
        }
        _tuners = kept;
    }

    /// <summary>Where to wait when nobody listened yet; null without stations.</summary>
    private static async Task<long?> FirstAsync(StroopwafelCastDbContext db, Guid sourceId, CancellationToken ct)
    {
        var receptions = await db.RadioStations.AsNoTracking().Where(s => s.RadioTunerSourceId == sourceId)
            .Join(db.RadioReceptions, s => s.Id, r => r.StationId, (s, r) => new { r.Band, r.FrequencyHz, r.SignalDb }).ToListAsync(ct);
        if (receptions.Where(r => r.Band == RadioBand.Dab).GroupBy(r => r.FrequencyHz)
                .OrderByDescending(g => g.Count()).ThenByDescending(g => g.Max(r => r.SignalDb)).FirstOrDefault() is { } ensemble)
            return ensemble.Key;
        return receptions.MaxBy(r => r.SignalDb) is { } fm ? RadioPool.Centre(fm.FrequencyHz, [.. receptions.Select(r => r.FrequencyHz)]) : null;
    }
}
