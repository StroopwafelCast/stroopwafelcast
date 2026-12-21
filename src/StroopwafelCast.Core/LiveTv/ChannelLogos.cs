using System.Linq.Expressions;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using SkiaSharp;

namespace StroopwafelCast.Core.LiveTv;

/// <summary>
/// Logos of TV channels and radio stations. Each has at most one artwork row of its own (from the playlist, the guide or
/// the DAB+ slideshow) and one an admin chose. The chosen one shows. Refreshes and scans keep the own row up to date
/// next to it, so it is there when the admin goes back to it. Chosen logos are PNGs (see-through ones stay so) in
/// data/images/logos.
/// </summary>
public sealed class ChannelLogos(StroopwafelCastPaths paths)
{
    private const string Prefix = ImageStore.LogoFolder + "/";

    /// <summary>The rows admins chose, for queries.</summary>
    public static readonly Expression<Func<Artwork, bool>> Chosen =
        a => a.Source == ArtworkSource.Stored && a.RelativePath != null && a.RelativePath.StartsWith(Prefix);

    public static bool IsChosen(Artwork a) =>
        a.Source == ArtworkSource.Stored && a.RelativePath?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    public StoredPicture.Saved? Save(byte[] bytes) =>
        StoredPicture.Save(bytes, paths.ImagesDir, ImageStore.LogoFolder, 800, 800, SKEncodedImageFormat.Png);

    /// <summary>
    /// Makes the own logo the picture at <paramref name="url"/> (none: it goes). <paramref name="rows"/> are all of the
    /// channel's logos. Returns the one to show.
    /// </summary>
    public static Artwork? Sync(StroopwafelCastDbContext db, IReadOnlyList<Artwork> rows, string? url, Func<string, Artwork> create)
    {
        var own = rows.Where(a => !IsChosen(a)).ToList();
        var art = url is null ? null : own.FirstOrDefault();
        db.Artwork.RemoveRange(own.Where(a => a != art));
        if (url is not null)
        {
            var hash = LiveTvRefresher.UrlHash(url);
            if (art is null) db.Artwork.Add(art = create(hash));
            else if (art.RemoteUrl != url)
            {
                art.RemoteUrl = url;
                art.Hash = hash;
                art.Width = null;
                art.Height = null;
            }
        }
        return rows.FirstOrDefault(IsChosen) ?? art;
    }
}
