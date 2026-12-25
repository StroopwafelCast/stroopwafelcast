using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Radio;

/// <summary>
/// Gets the logos of a tuner's DAB+ stations that have none, from their slideshow: after an admin added stations, and after a scan.
/// Nobody waits for it. It listens on an ensemble next to whoever plays a station of it, or tunes the stick itself while nobody
/// uses it; whoever wants the stick takes it, and this goes on later. One round per ensemble, until each station sent a picture,
/// at most <see cref="Listen"/>, or <see cref="Quiet"/> without a new one: a weak ensemble sends none.
/// </summary>
public sealed class RadioLogoCollector(IDbContextFactory<StroopwafelCastDbContext> dbFactory, RadioPool pool, RadioHub hub, RadioLogos logos,
    TimeProvider time, ILogger<RadioLogoCollector> logger)
{
    public static TimeSpan Listen { get; set; } = TimeSpan.FromSeconds(60);
    public static TimeSpan Quiet { get; set; } = TimeSpan.FromSeconds(25);

    private sealed class Round(Guid sourceId, string deviceKey, string channel, long frequencyHz, Dictionary<int, Guid> stations)
    {
        public Guid SourceId => sourceId;
        public string DeviceKey => deviceKey;
        public string Channel => channel;
        public long FrequencyHz => frequencyHz;
        public Dictionary<int, Guid> Stations => stations; // the ones still without a picture, by service
        public int Count { get; } = stations.Count;
        public TimeSpan Listened { get; set; }
        public TimeSpan SinceNew { get; set; }
    }

    private readonly Lock _gate = new();
    private readonly List<Round> _rounds = [];
    private DateTime _last;

    /// <summary>Stations of this tuner may still get a logo.</summary>
    public bool IsCollecting(Guid sourceId)
    {
        lock (_gate) return _rounds.Any(r => r.SourceId == sourceId);
    }

    /// <summary>Looks for the logos the tuner's stations miss.</summary>
    public async Task CollectAsync(Guid sourceId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var device = await db.RadioTunerSources.Where(s => s.Id == sourceId).Select(s => s.DeviceKey).FirstOrDefaultAsync(ct);
        var missing = await db.RadioStations.AsNoTracking().Where(s => s.RadioTunerSourceId == sourceId && s.LogoImageId == null && s.ServiceId != null)
            .Join(db.RadioReceptions.Where(r => r.Band == RadioBand.Dab), s => s.Id, r => r.StationId,
                (s, r) => new { r.StationId, ServiceId = s.ServiceId!.Value, r.Label, r.FrequencyHz, r.SignalDb }).ToListAsync(ct);
        // Each station where it comes in best, and the strongest ensemble first.
        var rounds = missing.GroupBy(r => r.StationId).Select(g => g.MaxBy(r => r.SignalDb)!)
            .GroupBy(r => (r.Label, r.FrequencyHz)).OrderByDescending(g => g.Max(r => r.SignalDb))
            .Select(g => new Round(sourceId, device!, g.Key.Label, g.Key.FrequencyHz, g.DistinctBy(r => r.ServiceId).ToDictionary(r => r.ServiceId, r => r.StationId)))
            .ToList();
        lock (_gate)
        {
            _rounds.RemoveAll(r => r.SourceId == sourceId);
            _rounds.AddRange(rounds);
        }
    }

    /// <summary>Takes a look (called every second).</summary>
    public async Task TickAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var passed = _last == default || now - _last > TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(1) : now - _last;
        _last = now;
        List<Round> rounds;
        lock (_gate) rounds = [.. _rounds];
        foreach (var device in rounds.GroupBy(r => r.DeviceKey))
        {
            try
            {
                // Where the stick is already, else the next ensemble if nobody uses the stick.
                Dab.DabDecoder? decoder = null;
                Round? round = null;
                foreach (var r in device)
                    if ((decoder = await pool.BorrowAsync(r.DeviceKey, r.Channel, r.FrequencyHz, tune: false, ct)) is not null)
                    {
                        round = r;
                        break;
                    }
                decoder ??= await pool.BorrowAsync(device.Key, (round = device.First()).Channel, round.FrequencyHz, tune: true, ct);
                if (decoder is not null && Look(round!, decoder, passed)) Done(round!);
            }
            catch (StationUnavailableException ex)
            {
                logger.LogInformation("Radio: no logos now: {Message}", ex.Message);
                foreach (var r in device) Done(r);
            }
        }
    }

    /// <summary>Takes the pictures that came in; true when the round is over.</summary>
    private bool Look(Round round, Dab.DabDecoder decoder, TimeSpan passed)
    {
        round.Listened += passed;
        round.SinceNew += passed;
        foreach (var (sid, station) in round.Stations.ToList())
        {
            // The pictures of a station that plays go to the logos by themselves.
            if (!hub.IsStreaming(station) && decoder.Slide(sid) is { } picture)
                logos.Saw(station, RadioSlide.Of(picture.Bytes, picture.ContentType, time.GetUtcNow().UtcDateTime));
            if (!logos.HasSeen(station)) continue;
            round.Stations.Remove(sid);
            round.SinceNew = TimeSpan.Zero;
        }
        var over = round.Stations.Count == 0 || round.Listened >= Listen || round.SinceNew >= Quiet;
        decoder.ReadPictures(over ? [] : [.. round.Stations.Keys]);
        if (over)
            logger.LogInformation("Radio: DAB+ {Channel} sent logos of {Logos} of {Count} stations in {Seconds:0} s",
                round.Channel, round.Count - round.Stations.Count, round.Count, round.Listened.TotalSeconds);
        return over;
    }

    private void Done(Round round)
    {
        lock (_gate) _rounds.Remove(round);
    }
}
