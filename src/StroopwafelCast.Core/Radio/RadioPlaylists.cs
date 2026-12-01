using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.Scanning;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Core.Radio;

/// <summary>
/// A radio playlist's entries become its stations. Stations keep their id (and so Hidden and an admin's name) across
/// refreshes by tvg-id, then stream URL, then name, like TV channels (<see cref="ChannelMatcher"/>).
/// </summary>
public static class RadioPlaylists
{
    public static async Task ApplyAsync(StroopwafelCastDbContext db, M3uSource source, M3uPlaylist playlist, CancellationToken ct)
    {
        var existing = await db.RadioStations.Where(s => s.M3uSourceId == source.Id).ToListAsync(ct);
        var matches = ChannelMatcher.Match(
            existing.Select(s => (s.Id, new ChannelIdentity(s.TvgId, s.StreamUrl, s.Name))).ToList(),
            playlist.Entries.Select(e => new ChannelIdentity(e.TvgId, e.Url, e.Name)).ToList());
        var byId = existing.ToDictionary(s => s.Id);
        var kept = new HashSet<Guid>();
        var stations = new List<RadioStation>();
        for (var i = 0; i < playlist.Entries.Count; i++)
        {
            var entry = playlist.Entries[i];
            RadioStation station;
            if (matches[i] is { } id)
            {
                station = byId[id];
            }
            else
            {
                station = new RadioStation { M3uSourceId = source.Id, Name = Limit(entry.Name, 256)!, StreamUrl = entry.Url };
                db.RadioStations.Add(station);
            }
            kept.Add(station.Id);
            stations.Add(station);
            station.StreamUrl = Limit(entry.Url, 4096)!;
            station.Position = i;
            station.TvgId = Limit(entry.TvgId, 256);
            if (!station.NameLocked) station.Name = Limit(entry.Name, 256)!;
            station.Group = Limit(entry.Group, 256);
            station.LogoUrl = entry.Logo is { Length: <= 2048 } logo && LiveTvHttp.AsUrl(logo) is not null ? logo : null;
            station.UserAgent = Limit(entry.UserAgent, 512);
            station.Referrer = Limit(entry.Referrer, 2048);
        }
        db.RadioStations.RemoveRange(existing.Where(s => !kept.Contains(s.Id)));
        await SyncLogosAsync(db, stations, ct);
    }

    /// <summary>One Remote artwork row per station with a logo URL (served and cached like channel logos).</summary>
    public static async Task SyncLogosAsync(StroopwafelCastDbContext db, IReadOnlyList<RadioStation> stations, CancellationToken ct)
    {
        var ids = stations.Select(s => s.Id).ToList();
        var byStation = (await db.Artwork.Where(a => a.RadioStationId != null && ids.Contains(a.RadioStationId.Value)).ToListAsync(ct))
            .GroupBy(a => a.RadioStationId!.Value).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var station in stations)
        {
            var rows = byStation.GetValueOrDefault(station.Id) ?? [];
            if (station.LogoUrl is not { } url)
            {
                db.Artwork.RemoveRange(rows);
                station.LogoImageId = null;
                station.LogoImageHash = null;
                continue;
            }
            var art = rows.FirstOrDefault();
            db.Artwork.RemoveRange(rows.Skip(1));
            var hash = LiveTvRefresher.UrlHash(url);
            if (art is null)
            {
                art = new Artwork { RadioStationId = station.Id, Kind = ArtKind.Logo, Source = ArtworkSource.Remote, Hash = hash, RemoteUrl = url };
                db.Artwork.Add(art);
            }
            else if (art.RemoteUrl != url)
            {
                art.RemoteUrl = url;
                art.Hash = hash;
                art.Width = null;
                art.Height = null;
            }
            station.LogoImageId = art.Id;
            station.LogoImageHash = art.Hash;
        }
    }

    private static string? Limit(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}
