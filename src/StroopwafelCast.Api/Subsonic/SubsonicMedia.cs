using StroopwafelCast.Api.Endpoints;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.Music;
using Microsoft.EntityFrameworkCore;
using StroopwafelCast.Api.Infrastructure;

namespace StroopwafelCast.Api.Subsonic;

/// <summary>
/// Songs, covers and pictures. A song streams as its file (range requests), unless the app asks for a lower bitrate
/// or another format, or phones can't play it: then a conversion (AAC, or MP3 when asked) made whole and kept, so it
/// still has a length and range requests (<see cref="AudioConversions"/>).
/// </summary>
public static class SubsonicMedia
{
    /// <summary>
    /// What a stream request gets: null for the file itself, else the conversion. <paramref name="format"/> and
    /// <paramref name="maxBitRate"/> (kbps, 0 = no limit) are the app's; <c>raw</c> is always the file.
    /// </summary>
    public static AudioTarget? Target(string? container, string? codec, long? bitrate, string? format, int maxBitRate)
    {
        format = format?.ToLowerInvariant();
        if (format == "raw") return null;
        var kbps = (int)((bitrate ?? 0) / 1000);
        var asked = maxBitRate > 0 ? AudioTarget.Round(maxBitRate) : 256;
        var isMp3 = container == "mp3";
        var isAac = container is "m4a" or "aac" or "mp4" && codec is null or "aac";
        if (format == "mp3" && !isMp3) return new AudioTarget("mp3", asked);
        if (format is "aac" or "m4a" && !isAac) return new AudioTarget("aac", asked);
        if (maxBitRate > 0 && kbps > maxBitRate) return new AudioTarget(isMp3 || format == "mp3" ? "mp3" : "aac", AudioTarget.Round(maxBitRate));
        if (SubsonicMapping.NeedsConversion(container, codec)) return new AudioTarget("aac", Math.Min(asked, 256));
        return null;
    }

    public static async Task<IResult> StreamAsync(SubsonicRequest r)
    {
        var file = await MusicEndpoints.TrackFileAsync(r.Db, r.RequiredId(), r.Ct) ?? throw new SubsonicException(70, "No such song.");
        r.Http.Response.Headers.XContentTypeOptions = "nosniff";
        var conversions = r.Service<AudioConversions>();
        if (Target(file.Container, file.Codec, file.Bitrate, r.P.Get("format"), r.P.Int("maxBitRate") ?? 0) is { } target && conversions.IsAvailable
            && File.Exists(file.Path)
            && await conversions.GetAsync(file.Id, file.Size, file.ModifiedAt, file.Path, target, r.Ct) is { } converted)
            return new SharedFileResult(converted, target.Mime, enableRangeProcessing: true);
        return await OriginalAsync(file, r.Ct);
    }

    /// <summary>The song's file as it is (for keeping offline): songs only, not whole albums or playlists.</summary>
    public static async Task<IResult> DownloadAsync(SubsonicRequest r)
    {
        var file = await MusicEndpoints.TrackFileAsync(r.Db, r.RequiredId(), r.Ct) ?? throw new SubsonicException(70, "Only songs download here.");
        r.Http.Response.Headers.XContentTypeOptions = "nosniff";
        return await OriginalAsync(file, r.Ct);
    }

    private static async Task<IResult> OriginalAsync(MusicEndpoints.TrackFile file, CancellationToken ct)
    {
        var (stream, problem) = await MusicEndpoints.OpenAsync(file.Path, ct);
        return stream is null ? throw new SubsonicException(problem!.Value.Status == StatusCodes.Status404NotFound ? 70 : 0, problem.Value.Title)
            : MusicEndpoints.FileResult(stream, file);
    }

    /// <summary>
    /// A cover as JPEG (every app reads it), <c>size</c> pixels wide or the nearest size kept: an album's, a song's
    /// album's, an artist's picture (else their newest album's cover), a playlist's first song's album's, or a radio
    /// station's logo (PNG).
    /// </summary>
    public static async Task<IResult> CoverArtAsync(SubsonicRequest r)
    {
        var id = r.RequiredId();
        var db = r.Db;
        var item = await db.Items.AsNoTracking().Where(i => i.Id == id).Select(i => new { i.Kind, i.ParentId, i.PrimaryImageId, i.PrimaryImageHash })
            .FirstOrDefaultAsync(r.Ct);
        Endpoints.ImageRef? image = item?.Kind switch
        {
            ItemKind.Album => ItemQueries.Ref(item.PrimaryImageId, item.PrimaryImageHash),
            ItemKind.Track => await db.Items.AsNoTracking().Where(a => a.Id == item.ParentId)
                .Select(a => a.PrimaryImageId != null && a.PrimaryImageHash != null ? new Endpoints.ImageRef(a.PrimaryImageId.Value, a.PrimaryImageHash) : null)
                .FirstOrDefaultAsync(r.Ct),
            ItemKind.Artist => (await MusicQueries.ArtistsAsync(db, db.Items.AsNoTracking().Where(a => a.Id == id), r.UserId, r.Ct)).FirstOrDefault()?.Image,
            null => await db.PlaylistEntries.AsNoTracking().Where(e => e.PlaylistId == id).OrderBy(e => e.Position)
                .Join(db.Items, e => e.TrackId, t => t.Id, (e, t) => t.ParentId)
                .Join(db.Items.Where(a => a.PrimaryImageId != null), albumId => albumId, a => a.Id,
                    (_, a) => new Endpoints.ImageRef(a.PrimaryImageId!.Value, a.PrimaryImageHash!))
                .FirstOrDefaultAsync(r.Ct),
            _ => null,
        };
        // A radio station's logo (getInternetRadioStations gives the station's id): a PNG, logos are see-through.
        var png = false;
        if (image is null && item is null)
        {
            image = await db.RadioStations.AsNoTracking().Where(s => s.Id == id && s.LogoImageId != null && s.LogoImageHash != null)
                .Select(s => new Endpoints.ImageRef(s.LogoImageId!.Value, s.LogoImageHash!)).FirstOrDefaultAsync(r.Ct);
            png = image is not null;
        }
        if (image is null) throw new SubsonicException(70, "No cover.");
        var lookup = await r.Service<ImageStore>().GetAsAsync(image.Id, image.Hash, r.P.Int("size"), png ? "png" : "jpg", r.Ct);
        if (lookup is not ImageLookup.Found found) throw new SubsonicException(70, "No cover.");
        r.Http.Response.Headers.CacheControl = "private, max-age=86400";
        return new SharedFileResult(found.Path, png ? "image/png" : "image/jpeg");
    }

    /// <summary>A person's picture (JPEG), as in the top bar.</summary>
    public static async Task<IResult> AvatarAsync(SubsonicRequest r)
    {
        var name = User.Normalize(r.P.Get("username") ?? r.User.Username);
        var hash = await r.Db.Users.AsNoTracking().Where(u => u.NormalizedUsername == name).Select(u => u.ImageHash).FirstOrDefaultAsync(r.Ct);
        if (r.Service<UserImages>().PathOf(hash) is not { } path || !File.Exists(path)) throw new SubsonicException(70, "No picture.");
        return new SharedFileResult(path, "image/jpeg");
    }
}
