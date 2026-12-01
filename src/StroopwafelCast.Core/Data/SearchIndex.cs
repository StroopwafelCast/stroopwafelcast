using StroopwafelCast.Core.Naming;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Core.Data;

/// <summary>
/// Brings every stored <c>SearchTitle</c>/<c>SearchName</c> in line with <see cref="SearchText"/>. Runs at startup and
/// only writes rows that differ, so a change to the search rules needs no version bump and an up-to-date database
/// costs one read (milliseconds for a few thousand rows).
/// </summary>
public static class SearchIndex
{
    public static async Task<int> BackfillAsync(StroopwafelCastDbContext db, CancellationToken ct = default)
    {
        var items = await db.Items.AsNoTracking()
            .Select(i => new { i.Id, i.Kind, i.Title, i.OriginalTitle, i.LocalTitle, i.SearchTitle })
            .ToListAsync(ct);
        var people = await db.People.AsNoTracking().Select(p => new { p.Id, p.Name, p.SearchName }).ToListAsync(ct);
        var collections = await db.Collections.AsNoTracking().Select(c => new { c.Id, c.Name, c.SearchName }).ToListAsync(ct);

        var itemUpdates = items
            .Select(i => (i.Id, Old: i.SearchTitle, New: SearchText.ForItem(i.Kind, i.Title, i.OriginalTitle, i.LocalTitle)))
            .Where(u => u.Old != u.New)
            .ToList();
        var personUpdates = people
            .Select(p => (p.Id, Old: p.SearchName, New: SearchText.Normalize(p.Name)))
            .Where(u => u.Old != u.New)
            .ToList();
        var collectionUpdates = collections
            .Select(c => (c.Id, Old: c.SearchName, New: SearchText.Normalize(c.Name)))
            .Where(u => u.Old != u.New)
            .ToList();
        if (itemUpdates.Count == 0 && personUpdates.Count == 0 && collectionUpdates.Count == 0) return 0;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var (id, _, value) in itemUpdates)
            await db.Items.Where(i => i.Id == id).ExecuteUpdateAsync(s => s.SetProperty(i => i.SearchTitle, value), ct);
        foreach (var (id, _, value) in personUpdates)
            await db.People.Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.SearchName, value), ct);
        foreach (var (id, _, value) in collectionUpdates)
            await db.Collections.Where(c => c.Id == id).ExecuteUpdateAsync(s => s.SetProperty(c => c.SearchName, value), ct);
        await tx.CommitAsync(ct);
        return itemUpdates.Count + personUpdates.Count + collectionUpdates.Count;
    }
}
