using StroopwafelCast.Core.Network;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Metadata;
using StroopwafelCast.Core.Metadata.Tmdb;
using StroopwafelCast.Core.Scanning;
using StroopwafelCast.Core.Trickplay;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Images;

public abstract record ImageLookup
{
    public sealed record Found(string Path) : ImageLookup;

    public sealed record Moved(string CurrentHash) : ImageLookup;

    public sealed record Missing : ImageLookup;
}

/// <summary>A TMDB image file at one of TMDB's sizes (<see cref="ImageStore.TmdbSize"/>).</summary>
public sealed record TmdbImage(string Size, string RemotePath)
{
    public string Key => Size + RemotePath;
}

public enum TmdbDownload
{
    Saved,

    /// <summary>TMDB answered 404: the picture isn't there any more.</summary>
    Gone,

    /// <summary>TMDB or the network failed, or the answer wasn't an image: worth trying again later.</summary>
    Failed,
}

/// <summary>
/// Serves artwork resized to a few width buckets as WebP, cached under data/cache/images. Local sources (and the
/// pictures in audio files' tags) are opened read-only; nothing is ever written next to the media. TMDB sources are downloaded once into data/cache/tmdb, other
/// remote images (channel logos) into data/cache/remote.
/// Concurrent requests for the same image share one render (and one download), and decoding is limited to the CPU
/// count so a first grid paint can't flood the machine.
/// </summary>
public sealed partial class ImageStore(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    StroopwafelCastPaths paths,
    TmdbClient tmdb,
    IHttpClientFactory http,
    TimeProvider time,
    ILogger<ImageStore> logger,
    IRemoteImageLogins? logins = null,
    VideoFrames? frames = null)
{
    /// <summary>Remote images (channel logos); no loggers, sends a User-Agent (Wikimedia refuses requests without one).</summary>
    public const string RemoteHttpClientName = "images-remote";
    private const int MaxRemoteBytes = 10 * 1024 * 1024;
    private static readonly TimeSpan RemoteTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan RemoteRetryAfter = TimeSpan.FromHours(1);

    public static readonly int[] Buckets = [160, 240, 342, 500, 780, 1280, 1920];
    private const int WebpQuality = 80;

    private readonly ConcurrentDictionary<string, Lazy<Task<bool>>> _inflight = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<bool>>> _downloads = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<TmdbDownload>>> _tmdbDownloads = new();
    private readonly SemaphoreSlim _decodeLimit = new(Math.Max(2, Environment.ProcessorCount));
    private readonly string _cacheDir = Path.Combine(paths.CacheDir, "images");
    private readonly string _tmdbDir = Path.Combine(paths.CacheDir, "tmdb");
    private readonly string _remoteDir = Path.Combine(paths.CacheDir, "remote");
    /// <summary>Rendered programme images (no Artwork row: programmes come and go with every guide refresh).</summary>
    private readonly string _programmeDir = Path.Combine(paths.CacheDir, "programmes");
    /// <summary>DAB+ station logos (<see cref="ArtworkSource.Stored"/>): kept, not cache; the slideshow can't be fetched again.</summary>
    private readonly string _radioLogoDir = Path.Combine(paths.ImagesDir, RadioLogoFolder);
    public const string RadioLogoFolder = "radio";
    /// <summary>Images admins chose for collections (<see cref="ArtworkSource.Stored"/>).</summary>
    private readonly string _collectionImageDir = Path.Combine(paths.ImagesDir, CollectionImageFolder);
    public const string CollectionImageFolder = "collections";
    /// <summary>Logos admins chose for TV channels and radio stations (<see cref="ArtworkSource.Stored"/>).</summary>
    private readonly string _logoDir = Path.Combine(paths.ImagesDir, LogoFolder);
    public const string LogoFolder = "logos";
    /// <summary>Recordings' pictures: the programme's, and a frame of the recording (<see cref="ArtworkSource.Stored"/>).</summary>
    private readonly string _recordingImageDir = Path.Combine(paths.ImagesDir, RecordingImageFolder);
    public const string RecordingImageFolder = "recordings";
    private readonly ConcurrentDictionary<string, DateTime> _remoteFailures = new(StringComparer.Ordinal);

    /// <summary>A stored image's file (under data/images), or null for a path that would leave it.</summary>
    public string? StoredPath(string? relativePath)
    {
        if (string.IsNullOrEmpty(relativePath)) return null;
        var root = Path.GetFullPath(paths.ImagesDir) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, relativePath));
        return full.StartsWith(root, StringComparison.Ordinal) ? full : null;
    }

    /// <summary>Where a remote image's download lives: named by a hash of its URL.</summary>
    private string RemoteSourcePath(string url) => Path.Combine(_remoteDir, UrlName(url));

    private static string UrlName(string url) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url)));

    /// <summary>
    /// A guide programme's image (its XMLTV icon), downloaded once and rendered per bucket like any other image, so
    /// the browser never fetches it from the guide's image host. Kept while a programme in the guide uses it.
    /// </summary>
    public async Task<ImageLookup> GetProgrammeImageAsync(string url, int? width, CancellationToken ct)
    {
        var name = UrlName(url);
        var bucket = Bucket(width);
        var cachePath = Path.Combine(_programmeDir, $"{name}-{bucket}.webp");
        if (File.Exists(cachePath)) return new ImageLookup.Found(cachePath);
        var source = RemoteSourcePath(url);
        if (!File.Exists(source) && !await DownloadRemoteAsync(url, source, ct)) return new ImageLookup.Missing();
        var key = $"programme/{name}-{bucket}";
        var render = _inflight.GetOrAdd(key, k => new Lazy<Task<bool>>(() => RenderAsync(k, null, source, cachePath, bucket)));
        return await render.Value.WaitAsync(ct) ? new ImageLookup.Found(cachePath) : new ImageLookup.Missing();
    }

    /// <summary>A remote image's bytes (a programme's picture for a recording), downloaded once; null when it can't be had.</summary>
    public async Task<byte[]?> RemoteBytesAsync(string url, CancellationToken ct)
    {
        var source = RemoteSourcePath(url);
        if (!File.Exists(source) && !await DownloadRemoteAsync(url, source, ct)) return null;
        try
        {
            return await File.ReadAllBytesAsync(source, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The TMDB size downloaded per kind of image; every bucket is rendered from it.</summary>
    public static string TmdbSize(ArtKind kind, ItemKind? owner) => (kind, owner) switch
    {
        (ArtKind.Primary, null) => "h632", // a person's photo
        (ArtKind.Primary, ItemKind.Episode) => "original", // stills only come in w92/w185/w300/original
        (ArtKind.Primary, _) => "w780",
        (ArtKind.Backdrop, _) => "w1280",
        (ArtKind.Logo, _) => "w500",
        _ => "w780",
    };

    private string TmdbSourcePath(string size, string remotePath) =>
        Path.Combine(_tmdbDir, size, TmdbName(remotePath));

    /// <summary>
    /// TMDB's paths are one file name ("/abc123.jpg"). Anything else is named by its hash, like a remote image: TMDB
    /// doesn't choose where a file goes.
    /// </summary>
    public static string TmdbName(string remotePath) =>
        TmdbFileName().Match(remotePath) is { Success: true } name ? name.Groups[1].Value : UrlName(remotePath);

    [GeneratedRegex(@"^/?([A-Za-z0-9_-]+(\.[A-Za-z0-9_-]+)*)\z")]
    private static partial Regex TmdbFileName();

    /// <summary>The smallest bucket at least as wide as requested (the largest bucket without a width).</summary>
    public static int Bucket(int? width) =>
        width is not { } w || w <= 0 ? Buckets[^1] : Buckets.FirstOrDefault(b => b >= w, Buckets[^1]);

    /// <summary>
    /// The image as PNG or JPEG (<paramref name="format"/> "png" or "jpg") instead of WebP: for the lock screen and media
    /// keys' artwork (GNOME's media notification, which Firefox feeds, can't read WebP). Made once from the WebP render
    /// and kept next to it (swept with it).
    /// </summary>
    public async Task<ImageLookup> GetAsAsync(Guid id, string hash, int? width, string format, CancellationToken ct)
    {
        var lookup = await GetAsync(id, hash, width, ct);
        if (lookup is not ImageLookup.Found found) return lookup;
        var jpeg = format == "jpg";
        var path = Path.ChangeExtension(found.Path, jpeg ? ".jpg" : ".png");
        if (File.Exists(path)) return new ImageLookup.Found(path);
        return await Task.Run<ImageLookup>(() =>
        {
            using var bitmap = SKBitmap.Decode(found.Path);
            if (bitmap is null) return new ImageLookup.Missing();
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, jpeg ? 88 : 100);
            if (data is null) return new ImageLookup.Missing();
            var temp = path + $".{Guid.NewGuid():N}.tmp";
            using (var output = File.Create(temp))
                data.SaveTo(output);
            SharedFile.Replace(temp, path);
            return new ImageLookup.Found(path);
        }, ct);
    }

    public async Task<ImageLookup> GetAsync(Guid id, string hash, int? width, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var art = await db.Artwork.AsNoTracking().Where(a => a.Id == id)
            .Select(a => new
            {
                a.Hash, a.RelativePath, a.Source, a.RemotePath, a.RemoteUrl, a.Kind,
                Root = db.LibraryFolders.Where(f => f.Id == a.LibraryFolderId).Select(f => f.Path).FirstOrDefault(),
                // A collection's poster and backdrop are sized like a movie's.
                Owner = a.CollectionId != null ? ItemKind.Movie : db.Items.Where(i => i.Id == a.ItemId).Select(i => (ItemKind?)i.Kind).FirstOrDefault(),
                // Whether it may be downloaded: not for a library that doesn't fetch from the internet (channels and
                // stations aren't in a library).
                Fetches = a.ItemId != null
                    ? db.Items.Any(i => i.Id == a.ItemId && db.Libraries.Any(l => l.Id == i.LibraryId && l.FetchFromInternet))
                    : a.PersonId != null
                        ? db.Credits.Any(c => c.PersonId == a.PersonId && db.Items.Any(i => i.Id == c.ItemId && db.Libraries.Any(l => l.Id == i.LibraryId && l.FetchFromInternet)))
                        : a.CollectionId == null
                          || db.CollectionItems.Any(m => m.CollectionId == a.CollectionId
                                                         && db.Items.Any(i => i.Id == m.ItemId && db.Libraries.Any(l => l.Id == i.LibraryId && l.FetchFromInternet))),
            })
            .FirstOrDefaultAsync(ct);
        if (art is null) return new ImageLookup.Missing();
        if (!string.Equals(art.Hash, hash, StringComparison.Ordinal)) return new ImageLookup.Moved(art.Hash);

        var bucket = Bucket(width);
        var cachePath = Path.Combine(_cacheDir, id.ToString("N"), $"{art.Hash}-{bucket}.webp");
        if (File.Exists(cachePath)) return new ImageLookup.Found(cachePath); // also while the media folder is offline

        string source;
        if (art.Source == ArtworkSource.Tmdb)
        {
            if (art.RemotePath is null) return new ImageLookup.Missing();
            var size = TmdbSize(art.Kind, art.Owner);
            source = TmdbSourcePath(size, art.RemotePath);
            if (!File.Exists(source) && (!art.Fetches || await DownloadAsync(size, art.RemotePath, source, ct) != TmdbDownload.Saved))
                return new ImageLookup.Missing();
        }
        else if (art.Source == ArtworkSource.Remote)
        {
            if (art.RemoteUrl is null) return new ImageLookup.Missing();
            source = RemoteSourcePath(art.RemoteUrl);
            if (!File.Exists(source) && (!art.Fetches || !await DownloadRemoteAsync(art.RemoteUrl, source, ct))) return new ImageLookup.Missing();
        }
        else if (art.Source == ArtworkSource.Stored)
        {
            if (StoredPath(art.RelativePath) is not { } stored || !File.Exists(stored)) return new ImageLookup.Missing();
            source = stored;
        }
        else if (art.Source == ArtworkSource.Embedded)
        {
            // An album's cover in its track's tags: read from the audio file (read-only) when rendered, never copied out.
            if (art.Root is null || art.RelativePath is null) return new ImageLookup.Missing();
            var audio = Path.Combine(art.Root, art.RelativePath);
            if (!File.Exists(audio)) return new ImageLookup.Missing();
            var embeddedKey = $"{id:N}/{art.Hash}-{bucket}";
            var embedded = _inflight.GetOrAdd(embeddedKey, k => new Lazy<Task<bool>>(() =>
                RenderAsync(k, id, audio, cachePath, bucket, () => Music.TagReader.ReadPicture(audio) is { } bytes ? new MemoryStream(bytes) : null)));
            return await embedded.Value.WaitAsync(ct) ? new ImageLookup.Found(cachePath) : new ImageLookup.Missing();
        }
        else if (art.Source == ArtworkSource.Frame)
        {
            // Next to its renders, so it's swept and cleared with them.
            source = Path.Combine(_cacheDir, id.ToString("N"), $"{art.Hash}-frame.jpg");
            if (!File.Exists(source) && !await TakeFrameAsync(id, source, ct)) return new ImageLookup.Missing();
        }
        else
        {
            if (art.Root is null || art.RelativePath is null) return new ImageLookup.Missing();
            source = Path.Combine(art.Root, art.RelativePath);
            if (!File.Exists(source)) return new ImageLookup.Missing();
        }

        var key = $"{id:N}/{art.Hash}-{bucket}";
        var render = _inflight.GetOrAdd(key, k => new Lazy<Task<bool>>(() => RenderAsync(k, id, source, cachePath, bucket)));
        var ok = await render.Value.WaitAsync(ct);
        return ok ? new ImageLookup.Found(cachePath) : new ImageLookup.Missing();
    }

    /// <summary>
    /// Takes the frame an episode without a picture shows, once for everyone asking. A failure is remembered for an hour,
    /// so a broken video isn't opened on every view.
    /// </summary>
    private async Task<bool> TakeFrameAsync(Guid artworkId, string destination, CancellationToken ct)
    {
        var key = "frame|" + destination;
        if (frames is null || (_remoteFailures.TryGetValue(key, out var until) && until > time.GetUtcNow().UtcDateTime)) return false;
        var take = _downloads.GetOrAdd(key, k => new Lazy<Task<bool>>(async () =>
        {
            try
            {
                await using var db = await dbFactory.CreateDbContextAsync(CancellationToken.None);
                var file = await (
                        from a in db.Artwork.AsNoTracking()
                        where a.Id == artworkId
                        join f in db.MediaFiles on new { Folder = a.LibraryFolderId, Path = a.RelativePath } equals new { Folder = (Guid?)f.LibraryFolderId, Path = (string?)f.RelativePath }
                        join folder in db.LibraryFolders on f.LibraryFolderId equals folder.Id
                        select new { Root = folder.Path, f.RelativePath, f.Container, f.StreamsJson, f.DurationTicks })
                    .FirstOrDefaultAsync(CancellationToken.None);
                if (file is null || TrickplayService.VideoOf(file.StreamsJson) is not { } video) return false;
                var path = Path.Combine(file.Root, file.RelativePath);
                if (!File.Exists(path)) return false; // its disk is off: not a failure of the video
                var duration = file.DurationTicks / (double)TimeSpan.TicksPerSecond ?? 0;
                if (await frames.SaveAsync(path, file.Container, video, duration, destination, CancellationToken.None)) return true;
                _remoteFailures[key] = time.GetUtcNow().UtcDateTime + RemoteRetryAfter;
                return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                logger.LogWarning("Could not take a picture from a video: {Message}", ex.Message);
                return false;
            }
            finally
            {
                _downloads.TryRemove(k, out _);
            }
        }));
        return await take.Value.WaitAsync(ct);
    }

    /// <summary>
    /// Downloads a TMDB image once for everyone asking (all buckets render from it), outside the decode limit. Only a
    /// file Skia can decode is kept, so an error page can't poison the cache. Failures are a missing image, not an error.
    /// </summary>
    private async Task<TmdbDownload> DownloadAsync(string size, string remotePath, string destination, CancellationToken ct)
    {
        var key = size + remotePath;
        var download = _tmdbDownloads.GetOrAdd(key, k => new Lazy<Task<TmdbDownload>>(async () =>
        {
            try
            {
                var bytes = await tmdb.DownloadImageAsync(size, remotePath, CancellationToken.None);
                if (bytes is null) return TmdbDownload.Gone;
                using (var codec = SKCodec.Create(new MemoryStream(bytes)))
                {
                    if (codec is null)
                    {
                        logger.LogWarning("TMDB image {Path} isn't a readable image; not cached", remotePath);
                        return TmdbDownload.Failed;
                    }
                }
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                var temp = destination + $".{Guid.NewGuid():N}.tmp";
                await File.WriteAllBytesAsync(temp, bytes, CancellationToken.None);
                SharedFile.Replace(temp, destination);
                return TmdbDownload.Saved;
            }
            catch (Exception ex) when (ex is TmdbException or HttpRequestException or IOException or OperationCanceledException)
            {
                logger.LogWarning("Could not download TMDB image {Path}: {Message}", remotePath, ex.Message);
                return TmdbDownload.Failed;
            }
            finally
            {
                _tmdbDownloads.TryRemove(k, out _);
            }
        }));
        return await download.Value.WaitAsync(ct);
    }

    /// <summary>
    /// Downloads a remote image (a channel logo) once for everyone asking. Only an image Skia can decode is kept; a
    /// failure is remembered for an hour, so a dead logo URL isn't fetched on every view.
    /// </summary>
    private async Task<bool> DownloadRemoteAsync(string url, string destination, CancellationToken ct)
    {
        if (_remoteFailures.TryGetValue(url, out var until) && until > time.GetUtcNow().UtcDateTime) return false;
        var download = _downloads.GetOrAdd("url|" + url, k => new Lazy<Task<bool>>(async () =>
        {
            try
            {
                using var timeout = new CancellationTokenSource(RemoteTimeout);
                var client = http.CreateClient(RemoteHttpClientName);
                var uri = new Uri(url);
                // A tvheadend server's logos are behind its login, which only that server gets.
                var login = logins is null ? null : await logins.FindAsync(uri, timeout.Token);
                var atHome = logins is not null && await HomeAddresses.ContainsAsync(uri.IdnHost, timeout.Token) == true
                                                && await logins.IsFromHomeAsync(url, timeout.Token);
                using var request = new HttpRequestMessage(HttpMethod.Get, uri).MayGoHome(atHome);
                using var response = login is null
                    ? await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                    : (await LiveTvHttp.GetAsync(client, uri, null, null, timeout.Token, login: login, atHome: atHome)).Response;
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength > MaxRemoteBytes) throw new IOException("larger than 10 MB");
                await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
                var buffer = new MemoryStream();
                var chunk = new byte[81920];
                int n;
                while ((n = await body.ReadAsync(chunk, timeout.Token)) > 0)
                {
                    if (buffer.Length + n > MaxRemoteBytes) throw new IOException("larger than 10 MB");
                    buffer.Write(chunk, 0, n);
                }
                buffer.Position = 0;
                using (var codec = SKCodec.Create(buffer))
                {
                    if (codec is null) throw new IOException("not an image this server can read");
                }
                Directory.CreateDirectory(_remoteDir);
                var temp = destination + $".{Guid.NewGuid():N}.tmp";
                await File.WriteAllBytesAsync(temp, buffer.ToArray(), CancellationToken.None);
                SharedFile.Replace(temp, destination);
                _remoteFailures.TryRemove(url, out _);
                return true;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or UriFormatException or InvalidOperationException or LiveTvException)
            {
                logger.LogWarning("Could not download image {Host}: {Message}", Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "?", ex.Message);
                _remoteFailures[url] = time.GetUtcNow().UtcDateTime + RemoteRetryAfter;
                return false;
            }
            finally
            {
                _downloads.TryRemove(k, out _);
            }
        }));
        return await download.Value.WaitAsync(ct);
    }

    /// <summary>
    /// The TMDB images pages show that aren't downloaded yet (for <see cref="ArtworkPrefetcher"/>), most wanted first:
    /// grid posters, backdrops, season posters, episode stills, cast photos; the newest items first within each. Only
    /// the images items and people actually show (title logos aren't shown anywhere).
    /// </summary>
    public async Task<List<TmdbImage>> TmdbImagesToFetchAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var fetching = db.Libraries.Where(l => l.FetchFromInternet).Select(l => l.Id);
        var items = await db.Artwork.AsNoTracking()
            .Where(a => a.Source == ArtworkSource.Tmdb && a.RemotePath != null && a.ItemId != null)
            .Join(db.Items.Where(i => fetching.Contains(i.LibraryId)), a => a.ItemId, i => (Guid?)i.Id,
                (a, i) => new { a.Id, a.Kind, a.RemotePath, Owner = i.Kind, i.DateAdded, i.PrimaryImageId, i.BackdropImageId })
            .Where(x => x.Id == x.PrimaryImageId || x.Id == x.BackdropImageId)
            .Select(x => new { x.Kind, x.RemotePath, x.Owner, x.DateAdded })
            .ToListAsync(ct);
        var people = await db.People.AsNoTracking()
            .Where(p => db.Credits.Any(c => c.PersonId == p.Id && db.Items.Any(i => i.Id == c.ItemId && fetching.Contains(i.LibraryId))))
            .Join(db.Artwork.Where(a => a.Source == ArtworkSource.Tmdb && a.RemotePath != null), p => p.ImageId, a => a.Id, (p, a) => a.RemotePath!)
            .ToListAsync(ct);
        // Collections that show: their posters and backdrops, after the films'.
        var shown = await CollectionRules.Shown(db)
            .Where(c => db.CollectionItems.Any(m => m.CollectionId == c.Id && db.Items.Any(i => i.Id == m.ItemId && fetching.Contains(i.LibraryId))))
            .Select(c => (Guid?)c.Id).ToListAsync(ct);
        var collections = await db.Artwork.AsNoTracking()
            .Where(a => a.Source == ArtworkSource.Tmdb && a.RemotePath != null && shown.Contains(a.CollectionId))
            .Select(a => new { a.Kind, a.RemotePath })
            .ToListAsync(ct);
        return items
            .OrderBy(x => PrefetchRank(x.Owner, x.Kind)).ThenByDescending(x => x.DateAdded)
            .Select(x => new TmdbImage(TmdbSize(x.Kind, x.Owner), x.RemotePath!))
            .Concat(collections.Select(c => new TmdbImage(TmdbSize(c.Kind, ItemKind.Movie), c.RemotePath!)))
            .Concat(people.Select(p => new TmdbImage(TmdbSize(ArtKind.Primary, null), p)))
            .DistinctBy(i => i.Key)
            .Where(i => !File.Exists(TmdbSourcePath(i.Size, i.RemotePath)))
            .ToList();
    }

    /// <summary>Cast photos (not items) come after all of these.</summary>
    private static int PrefetchRank(ItemKind owner, ArtKind kind) => (owner, kind) switch
    {
        (ItemKind.Movie or ItemKind.Series, ArtKind.Primary) => 0, // library grids
        (ItemKind.Movie or ItemKind.Series, _) => 1, // their pages
        (ItemKind.Season, _) => 2,
        _ => 3, // episode stills (and an extra's art)
    };

    /// <summary>Downloads one TMDB image unless it's there already, shared with anyone viewing it at the same time.</summary>
    public async Task<TmdbDownload> DownloadTmdbAsync(TmdbImage image, CancellationToken ct)
    {
        var destination = TmdbSourcePath(image.Size, image.RemotePath);
        return File.Exists(destination) ? TmdbDownload.Saved : await DownloadAsync(image.Size, image.RemotePath, destination, ct);
    }

    /// <summary>The cache folders <see cref="Clear"/> empties: everything in them is made again when it's next shown.</summary>
    public enum ClearableCache
    {
        /// <summary>Resized artwork (<c>cache/images</c>).</summary>
        Renders,
        /// <summary>Downloaded logos and pictures (<c>cache/remote</c>): a logo changed upstream comes in anew.</summary>
        Remote,
        /// <summary>Rendered guide pictures (<c>cache/programmes</c>).</summary>
        Programmes,
    }

    /// <summary>
    /// Empties a cache folder (Administration → System → Status). Files being written (<c>.tmp</c>) and folders stay, so a
    /// render or download in progress still lands. Returns the bytes freed.
    /// </summary>
    public long Clear(ClearableCache cache)
    {
        var dir = cache switch
        {
            ClearableCache.Renders => _cacheDir,
            ClearableCache.Remote => _remoteDir,
            _ => _programmeDir,
        };
        if (cache == ClearableCache.Remote) _remoteFailures.Clear();
        return CacheFiles.Delete(dir, f => !f.EndsWith(".tmp", StringComparison.Ordinal));
    }

    /// <summary>
    /// Removes cached renders of images that no longer exist or changed, and TMDB downloads nothing points at any more.
    /// </summary>
    public async Task SweepAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var art = await db.Artwork.AsNoTracking().Select(a => new { a.Id, a.Hash, a.Source, a.RemotePath, a.RemoteUrl, a.RelativePath }).ToListAsync(ct);
        var storedFiles = art.Where(a => a.Source == ArtworkSource.Stored).Select(a => StoredPath(a.RelativePath)).OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        var hashes = art.ToDictionary(a => a.Id.ToString("N"), a => a.Hash);
        var remote = art.Where(a => a.Source == ArtworkSource.Tmdb && a.RemotePath != null).Select(a => TmdbName(a.RemotePath!)).ToHashSet(StringComparer.Ordinal);
        var remoteFiles = art.Where(a => a.Source == ArtworkSource.Remote && a.RemoteUrl != null)
            .Select(a => UrlName(a.RemoteUrl!)).ToHashSet(StringComparer.Ordinal);
        var programmeFiles = (await db.Programmes.AsNoTracking().Where(p => p.IconUrl != null).Select(p => p.IconUrl!).Distinct().ToListAsync(ct))
            .Select(UrlName).ToHashSet(StringComparer.Ordinal);
        try
        {
            if (Directory.Exists(_cacheDir))
            {
                foreach (var dir in Directory.EnumerateDirectories(_cacheDir))
                {
                    if (!hashes.TryGetValue(Path.GetFileName(dir), out var hash))
                    {
                        Directory.Delete(dir, recursive: true);
                        continue;
                    }
                    foreach (var file in Directory.EnumerateFiles(dir).Where(f => !Path.GetFileName(f).StartsWith(hash + "-", StringComparison.Ordinal)))
                        File.Delete(file);
                }
            }
            if (Directory.Exists(_tmdbDir))
            {
                foreach (var file in Directory.EnumerateFiles(_tmdbDir, "*", SearchOption.AllDirectories))
                {
                    if (file.EndsWith(".tmp", StringComparison.Ordinal)) continue; // a download in progress
                    if (!remote.Contains(Path.GetFileName(file))) File.Delete(file);
                }
            }
            if (Directory.Exists(_remoteDir))
            {
                foreach (var file in Directory.EnumerateFiles(_remoteDir))
                {
                    if (file.EndsWith(".tmp", StringComparison.Ordinal)) continue;
                    var name = Path.GetFileName(file);
                    if (!remoteFiles.Contains(name) && !programmeFiles.Contains(name)) File.Delete(file);
                }
            }
            if (Directory.Exists(_programmeDir))
            {
                foreach (var file in Directory.EnumerateFiles(_programmeDir))
                {
                    var name = Path.GetFileName(file);
                    var dash = name.LastIndexOf('-');
                    if (dash < 0 || !programmeFiles.Contains(name[..dash])) File.Delete(file);
                }
            }
            // Stored images nothing shows any more (the station or collection went, or another image replaced it). A new
            // one is saved just before its artwork row is written, possibly by another writer: those are left alone for a while.
            var settled = time.GetUtcNow().UtcDateTime - TimeSpan.FromMinutes(10);
            foreach (var dir in new[] { _radioLogoDir, _collectionImageDir, _logoDir, _recordingImageDir }.Where(Directory.Exists))
            {
                foreach (var file in Directory.EnumerateFiles(dir))
                    if (!storedFiles.Contains(Path.GetFullPath(file)) && File.GetLastWriteTimeUtc(file) < settled) File.Delete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Image cache sweep stopped: {Message}", ex.Message);
        }
    }

    /// <summary>Renders once for everyone asking at the same time; the entry removes itself when done.</summary>
    private async Task<bool> RenderAsync(string key, Guid? id, string source, string cachePath, int bucket, Func<Stream?>? open = null)
    {
        try
        {
            return await RenderThrottledAsync(id, source, cachePath, bucket, open);
        }
        finally
        {
            _inflight.TryRemove(key, out _);
        }
    }

    private async Task<bool> RenderThrottledAsync(Guid? id, string source, string cachePath, int bucket, Func<Stream?>? open)
    {
        await _decodeLimit.WaitAsync();
        try
        {
            var size = await Task.Run(() =>
            {
                using var stream = open is null ? new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 81920) : open();
                return stream is null ? null : Render(stream, cachePath, bucket);
            });
            if (size is { } s && id is { } artworkId)
            {
                await using var db = await dbFactory.CreateDbContextAsync();
                await db.Artwork.Where(a => a.Id == artworkId && a.Width == null)
                    .ExecuteUpdateAsync(u => u.SetProperty(a => a.Width, s.Width).SetProperty(a => a.Height, s.Height));
            }
            return size is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            logger.LogWarning("Could not render image {Source}: {Message}", source, ex.Message);
            return false;
        }
        finally
        {
            _decodeLimit.Release();
        }
    }

    /// <summary>Decodes (scaled down where the format allows), resizes to the bucket width and writes WebP atomically.</summary>
    private static (int Width, int Height)? Render(Stream stream, string cachePath, int bucket)
    {
        using var picture = SafePicture.Decode(stream, size => size.Width >= bucket, keepColors: false);
        if (picture is null) return null;
        var (decoded, original) = (picture.Bitmap, picture.Original);

        var targetWidth = Math.Min(bucket, decoded.Width);
        var targetHeight = Math.Max(1, (int)Math.Round(decoded.Height * (targetWidth / (double)decoded.Width)));
        using var resized = targetWidth == decoded.Width
            ? decoded.Copy()
            : decoded.Resize(new SKImageInfo(targetWidth, targetHeight), new SKSamplingOptions(SKCubicResampler.Mitchell));
        if (resized is null) return null;

        using var image = SKImage.FromBitmap(resized);
        using var webp = image.Encode(SKEncodedImageFormat.Webp, WebpQuality);
        if (webp is null) return null;

        Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
        var temp = cachePath + $".{Guid.NewGuid():N}.tmp";
        using (var output = File.Create(temp))
            webp.SaveTo(output);
        SharedFile.Replace(temp, cachePath);
        return (original.Width, original.Height);
    }
}
