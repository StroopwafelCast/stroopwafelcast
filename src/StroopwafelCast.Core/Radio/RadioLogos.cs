using System.Security.Cryptography;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.Scanning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Radio;

/// <summary>
/// DAB+ station logos, from the stations' own slideshow. Most stations send their logo as the slide (13 of the 14 on
/// 11C did); some send covers or programme pictures in between, or only those (BNR). So the logo is the picture that
/// keeps coming back: a station without a logo takes its first slide, and another slide replaces the logo once it has
/// come back at least twice, and more often than the logo, since StroopwafelCast started (a cover is on for one song).
/// Slides come from <see cref="RadioLogoCollector"/> (stations without a logo) and from listening (the station playing). The logo is kept in
/// data/images/radio (the slideshow can't be fetched again) as a <see cref="ArtworkSource.Stored"/> artwork row, so it is
/// served and resized like any other logo. Written by the database writer (<see cref="LiveTvQueue"/>).
/// </summary>
public sealed class RadioLogos(IDbContextFactory<StroopwafelCastDbContext> dbFactory, StroopwafelCastPaths paths, LiveTvQueue writer, ILogger<RadioLogos> logger)
{
    /// <summary>The slideshow allows 50 KB; anything far over that isn't a slide.</summary>
    private const int MaxBytes = 1024 * 1024;

    /// <summary>Pictures remembered per station (covers come and go; the logo, seen most, stays).</summary>
    private const int KeepPerStation = 8;

    public sealed record Sighting(RadioSlide Slide, int Count, long Order);

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Dictionary<string, Sighting>> _seen = [];
    private readonly HashSet<Guid> _changed = [];
    private long _order;

    private string Folder => Path.Combine(paths.ImagesDir, ImageStore.RadioLogoFolder);

    /// <summary>The station showed this picture (again): one more time it came back. The writer decides later.</summary>
    public void Saw(Guid stationId, RadioSlide slide, bool queue = true)
    {
        if (slide.Bytes.Length is 0 or > MaxBytes) return;
        lock (_gate)
        {
            if (!_seen.TryGetValue(stationId, out var seen)) _seen[stationId] = seen = [];
            if (!seen.TryGetValue(slide.Hash, out var sighting))
            {
                if (seen.Count >= KeepPerStation) seen.Remove(seen.Values.OrderBy(s => s.Count).ThenBy(s => s.Order).First().Slide.Hash);
                sighting = new Sighting(slide, 0, ++_order);
            }
            seen[slide.Hash] = sighting with { Slide = slide, Count = sighting.Count + 1 };
            _changed.Add(stationId);
        }
        if (queue) writer.Enqueue(new LiveTvJob(LiveTvJobKind.ApplyRadioLogos));
    }

    /// <summary>The station sent a picture since StroopwafelCast started.</summary>
    public bool HasSeen(Guid stationId)
    {
        lock (_gate) return _seen.ContainsKey(stationId);
    }

    /// <summary>The picture to make the logo, or null to keep the current one.</summary>
    public static RadioSlide? Choose(string? currentHash, IReadOnlyCollection<Sighting> seen)
    {
        if (seen.Count == 0) return null;
        var best = seen.OrderByDescending(s => s.Count).ThenBy(s => s.Order).First();
        if (currentHash is null) return best.Slide;
        if (best.Slide.Hash == currentHash) return null;
        var current = seen.FirstOrDefault(s => s.Slide.Hash == currentHash)?.Count ?? 0;
        return best.Count >= 2 && best.Count > current ? best.Slide : null;
    }

    /// <summary>Writes the logos that changed (the database writer runs this).</summary>
    public async Task ApplyAsync(CancellationToken ct)
    {
        List<(Guid Station, List<Sighting> Seen)> work;
        lock (_gate)
        {
            work = _changed.Select(id => (id, _seen.TryGetValue(id, out var s) ? s.Values.ToList() : [])).ToList();
            _changed.Clear();
        }
        if (work.Count == 0) return;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var ids = work.Select(w => w.Station).ToList();
        var stations = await db.RadioStations.Where(s => ids.Contains(s.Id) && s.RadioTunerSourceId != null).ToDictionaryAsync(s => s.Id, ct);
        var artwork = (await db.Artwork.Where(a => a.RadioStationId != null && ids.Contains(a.RadioStationId.Value)).ToListAsync(ct))
            .ToLookup(a => a.RadioStationId!.Value);
        var changed = 0;
        foreach (var (id, seen) in work)
        {
            if (!stations.TryGetValue(id, out var station))
            {
                lock (_gate) _seen.Remove(id); // the station went
                continue;
            }
            var rows = artwork[id].ToList();
            // An admin's logo keeps showing; the station's own is kept up to date next to it.
            var chosen = rows.FirstOrDefault(ChannelLogos.IsChosen);
            var current = rows.FirstOrDefault(a => !ChannelLogos.IsChosen(a));
            if (Choose(current?.Source == ArtworkSource.Stored ? current.Hash : null, seen) is not { } slide) continue;
            if (Save(slide) is not { } saved)
            {
                lock (_gate)
                    if (_seen.TryGetValue(id, out var s)) s.Remove(slide.Hash); // not a picture we can show
                continue;
            }
            if (current is null)
            {
                current = new Artwork { RadioStationId = id, Kind = ArtKind.Logo, Source = ArtworkSource.Stored, Hash = slide.Hash };
                db.Artwork.Add(current);
            }
            current.Source = ArtworkSource.Stored;
            current.RelativePath = saved.RelativePath;
            current.RemoteUrl = null;
            current.Hash = slide.Hash;
            current.Size = slide.Bytes.Length;
            current.ModifiedAt = slide.At;
            current.Width = saved.Width;
            current.Height = saved.Height;
            db.Artwork.RemoveRange(rows.Where(a => a != current && a != chosen));
            station.LogoImageId = (chosen ?? current).Id;
            station.LogoImageHash = (chosen ?? current).Hash;
            changed++;
            logger.LogInformation("Radio: {Station} has a logo from its slideshow ({Width}×{Height})", station.Name, saved.Width, saved.Height);
        }
        if (changed > 0) await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Saves the picture as a square PNG (named by the slide's contents) if Skia can read it; null otherwise. Slides
    /// are 320×240 with the logo on the station's own background: in a square (logo tiles, the lock screen) the
    /// background goes on, the slide's edge rows stretched out, instead of bars.
    /// </summary>
    private (string RelativePath, int Width, int Height)? Save(RadioSlide slide)
    {
        try
        {
            var name = $"{Convert.ToHexStringLower(SHA256.HashData(slide.Bytes).AsSpan(0, 8))}.png";
            var path = Path.Combine(Folder, name);
            if (Square(slide.Bytes) is not { } square) return null;
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(Folder);
                var temp = path + $".{Guid.NewGuid():N}.tmp";
                File.WriteAllBytes(temp, square.Png);
                SharedFile.Replace(temp, path);
            }
            return ($"{ImageStore.RadioLogoFolder}/{name}", square.Side, square.Side);
        }
        catch (IOException ex)
        {
            logger.LogWarning("Radio: a station logo couldn't be saved: {Message}", ex.Message);
            return null;
        }
    }

    /// <summary>The picture centred in a square whose rest is its edges drawn outwards (Skia's clamp tiling).</summary>
    public static (byte[] Png, int Side)? Square(byte[] bytes)
    {
        using var codec = SKCodec.Create(new MemoryStream(bytes)); // SKBitmap.Decode throws on what isn't a picture
        if (codec is null) return null;
        using var bitmap = SKBitmap.Decode(codec);
        if (bitmap is null || bitmap.Width <= 0 || bitmap.Height <= 0 || bitmap.Width > 4096 || bitmap.Height > 4096) return null;
        var side = Math.Max(bitmap.Width, bitmap.Height);
        using var surface = SKSurface.Create(new SKImageInfo(side, side, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (surface is null) return null;
        using var image = SKImage.FromBitmap(bitmap);
        using var shader = image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, SKSamplingOptions.Default,
            SKMatrix.CreateTranslation((side - bitmap.Width) / 2, (side - bitmap.Height) / 2));
        using var paint = new SKPaint();
        paint.Shader = shader;
        surface.Canvas.DrawRect(0, 0, side, side, paint);
        using var snapshot = surface.Snapshot();
        using var png = snapshot.Encode(SKEncodedImageFormat.Png, 100);
        return png is null ? null : (png.ToArray(), side);
    }
}
