using StroopwafelCast.Core.Configuration;
using SkiaSharp;

namespace StroopwafelCast.Core.Images;

/// <summary>
/// Images admins choose for collections: scaled to fit a poster's 1000×1500, saved as JPEG in data/images/collections
/// (<see cref="StoredPicture"/>).
/// </summary>
public sealed class CollectionImages(StroopwafelCastPaths paths)
{
    public StoredPicture.Saved? Save(byte[] bytes) =>
        StoredPicture.Save(bytes, paths.ImagesDir, ImageStore.CollectionImageFolder, 1000, 1500, SKEncodedImageFormat.Jpeg);
}
