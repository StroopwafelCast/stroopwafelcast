using System.Security.Cryptography;
using System.Text;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Scanning;

namespace StroopwafelCast.Core.Images;

/// <summary>
/// Picks the image an item shows per kind from all its artwork rows (local and TMDB) and sets the denormalised
/// Primary/Backdrop/Logo pointers. With PreferLocalArt, art next to the media wins; otherwise TMDB wins, then local.
/// The scanner and the metadata service both call this, so neither wipes the other's choice.
/// </summary>
public static class ArtworkSelector
{
    public static void Apply(MediaItem item, IReadOnlyCollection<Artwork> rows, bool preferLocal)
    {
        var primary = Pick(rows, ArtKind.Primary, preferLocal);
        var backdrop = Pick(rows, ArtKind.Backdrop, preferLocal);
        var logo = Pick(rows, ArtKind.Logo, preferLocal);
        item.PrimaryImageId = primary?.Id;
        item.PrimaryImageHash = primary?.Hash;
        item.BackdropImageId = backdrop?.Id;
        item.BackdropImageHash = backdrop?.Hash;
        item.LogoImageId = logo?.Id;
        item.LogoImageHash = logo?.Hash;
    }

    private static Artwork? Pick(IReadOnlyCollection<Artwork> rows, ArtKind kind, bool preferLocal)
    {
        // A picture in the file's own tags (an album's cover) counts as local, ahead of the folder's images.
        var local = rows.Where(r => r.Kind == kind && r.Source is ArtworkSource.Local or ArtworkSource.Embedded)
            .OrderBy(r => r.Source == ArtworkSource.Embedded ? 0 : 1).ThenBy(r => r.SortOrder).FirstOrDefault();
        var remote = rows.Where(r => r.Kind == kind && r.Source is not (ArtworkSource.Local or ArtworkSource.Embedded or ArtworkSource.Frame)).MinBy(r => r.SortOrder);
        return (preferLocal ? local ?? remote : remote ?? local) ?? rows.FirstOrDefault(r => r.Kind == kind && r.Source == ArtworkSource.Frame);
    }

    /// <summary>8 hex characters of a TMDB file path: a different TMDB image means a different URL.</summary>
    public static string TmdbHash(string remotePath) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("tmdb|" + remotePath)).AsSpan(0, 4));
}
