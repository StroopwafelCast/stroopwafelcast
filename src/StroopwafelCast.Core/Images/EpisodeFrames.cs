using System.Security.Cryptography;
using System.Text;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Scanning;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Core.Images;

/// <summary>
/// Gives episodes and extras without a picture one of their own video (<see cref="ArtworkSource.Frame"/>). Only the row is made
/// here: <see cref="ImageStore"/> takes the frame when someone first looks. Any other picture wins, and its frame goes.
/// </summary>
public static class EpisodeFrames
{
    /// <summary>Brings a library's frames up to date; returns how many episodes and extras show one.</summary>
    public static async Task<int> SyncAsync(StroopwafelCastDbContext db, Guid libraryId, CancellationToken ct)
    {
        var items = db.Items.Where(i => i.LibraryId == libraryId && (i.Kind == ItemKind.Episode || i.Kind == ItemKind.Extra));
        var frames = await db.Artwork.Where(a => a.Source == ArtworkSource.Frame && items.Any(i => i.Id == a.ItemId)).ToDictionaryAsync(a => a.ItemId!.Value, ct);
        var bare = await items.AsNoTracking().Where(i => i.PrimaryImageId == null || db.Artwork.Any(a => a.Id == i.PrimaryImageId && a.Source == ArtworkSource.Frame))
            .Select(i => i.Id).ToListAsync(ct);

        // Discs aren't a file ffmpeg can open at a moment.
        var files = (await db.MediaFiles.AsNoTracking()
                .Where(f => f.Item.LibraryId == libraryId && (f.Item.Kind == ItemKind.Episode || f.Item.Kind == ItemKind.Extra) && f.MissingSince == null && f.ProbeError == null
                            && f.StreamsJson != null && f.DurationTicks > 0 && f.Container != "dvd" && f.Container != "bluray"
                            && (f.Item.PrimaryImageId == null || db.Artwork.Any(a => a.Id == f.Item.PrimaryImageId && a.Source == ArtworkSource.Frame)))
                .Select(f => new { f.ItemId, f.LibraryFolderId, f.RelativePath, f.Size, f.ModifiedAt }).ToListAsync(ct))
            .GroupBy(f => f.ItemId).ToDictionary(g => g.Key, g => g.OrderBy(f => f.RelativePath, StringComparer.Ordinal).First());

        var shown = new List<Artwork>();
        foreach (var id in bare)
        {
            var row = frames.GetValueOrDefault(id);
            frames.Remove(id);
            // Its file is away (a disk that's off): a frame made earlier stays.
            if (files.TryGetValue(id, out var file))
            {
                if (row is null)
                {
                    row = new Artwork { ItemId = id, Kind = ArtKind.Primary, Source = ArtworkSource.Frame, Hash = "" };
                    db.Artwork.Add(row);
                }
                var hash = Hash(file.LibraryFolderId, file.RelativePath, file.Size, file.ModifiedAt);
                if (row.Hash != hash) (row.Width, row.Height) = (null, null);
                (row.Hash, row.LibraryFolderId, row.RelativePath, row.Size, row.ModifiedAt) = (hash, file.LibraryFolderId, file.RelativePath, file.Size, file.ModifiedAt);
            }
            if (row is not null) shown.Add(row);
        }
        db.Artwork.RemoveRange(frames.Values); // those have another picture now
        await db.SaveChangesAsync(ct);
        // Only where there's still none: TMDB may have brought a picture meanwhile.
        foreach (var row in shown)
            await db.Items.Where(i => i.Id == row.ItemId && (i.PrimaryImageId == null || i.PrimaryImageId == row.Id))
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.PrimaryImageId, row.Id).SetProperty(i => i.PrimaryImageHash, row.Hash), ct);
        return shown.Count;
    }

    private static string Hash(Guid folderId, string path, long size, DateTime modified) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"frame|{folderId:N}|{path}|{size}|{modified.Ticks}")).AsSpan(0, 4));
}
