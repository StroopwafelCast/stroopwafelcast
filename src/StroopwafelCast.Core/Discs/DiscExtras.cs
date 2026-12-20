using System.Collections.Concurrent;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.Probing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Core.Discs;

/// <summary>
/// A disc's videos besides its film, for the item page: a DVD's titles (<see cref="DvdExtras"/>) or a Blu-ray's playlists
/// (<see cref="BlurayDisc.ExtrasOf"/>), and a picture of each, taken from the video when someone first looks
/// (<see cref="VideoFrames"/>) and kept with the disc's menus.
/// </summary>
public sealed class DiscExtras(
    DvdMenuPreparer preparer, DvdCatalog dvds, BlurayCatalog blurays, FfprobeService ffprobe, VideoFrames frames,
    IOptions<StroopwafelCastOptions> options, TimeProvider time, ILogger<DiscExtras> logger)
{
    private const int MaxSide = 640;
    private static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<string, Lazy<Task<bool>>> _running = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTime> _failures = new(StringComparer.Ordinal);

    /// <summary>
    /// The extras, and the disc copy's stamp (it versions their pictures). A Blu-ray doesn't number its videos for people:
    /// they're counted in the order of their playlists.
    /// </summary>
    public async Task<(IReadOnlyList<DvdExtra> Extras, string Stamp)> ListAsync(Guid fileId, CancellationToken ct)
    {
        var (path, size, modified) = await preparer.DiscFileAsync(fileId, ct);
        var minSeconds = options.Value.Discs.MinExtraSeconds;
        var extras = await Task.Run<IReadOnlyList<DvdExtra>>(() =>
        {
            try
            {
                return DvdExtras.Of(dvds.Get(path, size, modified).Disc, minSeconds);
            }
            catch (BlurayImageException)
            {
                return [.. blurays.Get(path, size, modified).Extras(minSeconds).Select((p, i) => new DvdExtra(
                    i + 1, DvdTitleRef.OfPlaylist(p.Number), Math.Round(p.Length / (double)BlurayDisc.Clock, 1), p.Marks.Count))];
            }
        }, ct);
        return (extras, DvdCatalog.Stamp(size, modified));
    }

    /// <summary>The picture of a disc's title (a JPEG file), or null when it gives none or <paramref name="stamp"/> is another copy's.</summary>
    public async Task<string?> PictureAsync(Guid fileId, DvdTitleRef title, string stamp, CancellationToken ct)
    {
        var (path, size, modified) = await preparer.DiscFileAsync(fileId, ct);
        if (stamp != DvdCatalog.Stamp(size, modified)) return null;
        var picture = Path.Combine(preparer.DirOf(fileId, size, modified), $"extra-{title.Vts}-{title.Pgcn}.jpg");
        if (File.Exists(picture)) return picture;
        if (_failures.TryGetValue(picture, out var until) && until > time.GetUtcNow().UtcDateTime) return null;
        // Once for everyone asking; it goes on when the one who asked leaves.
        var take = _running.GetOrAdd(picture, _ => new Lazy<Task<bool>>(() => Task.Run(() => TakeAsync(path, size, modified, title, picture), CancellationToken.None)));
        return await take.Value.WaitAsync(ct) ? picture : null;
    }

    private async Task<bool> TakeAsync(string path, long size, DateTime modified, DvdTitleRef title, string picture)
    {
        try
        {
            ProbeResult probe;
            Func<double, Stream> open;
            if (title.Playlist is { } playlist)
            {
                var disc = blurays.Get(path, size, modified, playlist);
                probe = await disc.DetailsAsync(ffprobe, CancellationToken.None);
                open = at => new BlurayStream(disc, [disc.Tracks[0]], at, onePicture: true);
            }
            else
            {
                var (source, disc) = dvds.Get(path, size, modified);
                probe = DvdProbe.ForTitle(disc, title);
                open = at => new DvdTitleStream(source, disc.TitleSet(title.Vts), title.Pgcn, 0, at);
            }
            var duration = (probe.DurationTicks ?? 0) / (double)TimeSpan.TicksPerSecond;
            if (probe.Video is { } video &&
                await frames.SaveDiscAsync(path, open, title.Playlist is null ? "mpeg" : "mpegts", video, duration, MaxSide, picture, CancellationToken.None))
                return true;
        }
        catch (Exception ex) when (ex is DvdException or ProbeException or IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
        {
            logger.LogWarning("No picture of title {Title} of {Path}: {Error}", title, path, ex.Message);
        }
        finally
        {
            _running.TryRemove(picture, out _);
        }
        _failures[picture] = time.GetUtcNow().UtcDateTime + RetryAfter;
        return false;
    }
}
