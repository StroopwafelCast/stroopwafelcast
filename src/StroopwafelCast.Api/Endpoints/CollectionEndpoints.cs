using System.Security.Claims;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.Metadata;
using StroopwafelCast.Core.Naming;
using StroopwafelCast.Core.Scanning;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>
/// Collections: TMDB's ("Star Wars Collection", filled by the metadata pass where the library allows it) and ones an
/// admin made ("Christmas"). Everyone sees the ones that show (<see cref="CollectionRules"/>); admins edit them: make,
/// rename, delete, put films in and take them out. A film taken out of its TMDB collection stays out (the metadata pass
/// sees <see cref="CollectionItem.Removed"/>); a collection an admin made goes when its last film does.
/// </summary>
public static class CollectionEndpoints
{
    public static void MapCollectionEndpoints(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("").WithTags("Collections").RequireAuthorization();
        group.MapGet("/collections/{id:guid}", DetailAsync);
        group.MapGet("/libraries/{id:guid}/collections", ForLibraryAsync);

        var admin = group.MapGroup("").RequireAuthorization(Policies.Admin);
        admin.MapGet("/collections", OptionsAsync);
        admin.MapPost("/collections", CreateAsync);
        admin.MapPut("/collections/{id:guid}", UpdateAsync);
        // The image itself as the body (any picture Skia reads); the client sends the file as is.
        admin.MapPut("/collections/{id:guid}/image", SetImageAsync).ExcludeFromDescription();
        admin.MapDelete("/collections/{id:guid}/image", RemoveImageAsync);
        admin.MapDelete("/collections/{id:guid}", DeleteAsync);
        admin.MapPut("/collections/{id:guid}/items/{itemId:guid}", AddAsync);
        admin.MapDelete("/collections/{id:guid}/items/{itemId:guid}", RemoveAsync);
    }

    private static ValidationProblem Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    // ---- Seeing them ------------------------------------------------------------------------------------------------

    /// <summary>A collection with its overview (TMDB's, fetched on the first visit) and its films here, by release.</summary>
    private static async Task<Results<Ok<CollectionDetail>, NotFound>> DetailAsync(
        Guid id, ClaimsPrincipal principal, StroopwafelCastDbContext db, CollectionDetailsService details, CancellationToken ct)
    {
        var collection = await CollectionRules.Shown(db).AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (collection is null) return TypedResults.NotFound();
        var films = db.Items.AsNoTracking()
            .Where(i => i.Kind == ItemKind.Movie && db.CollectionItems.Any(m => m.CollectionId == id && m.ItemId == i.Id && !m.Removed));

        // Fetched only for a collection with a film in a library that fetches from the internet.
        var fetching = await films.Join(db.Libraries.Where(l => l.FetchFromInternet), i => i.LibraryId, l => l.Id, (_, l) => l.MetadataLanguage)
            .FirstOrDefaultAsync(ct);
        if (collection.TmdbId is { } tmdbId && fetching is { } language)
        {
            await details.EnsureAsync(collection.Id, tmdbId, collection.DetailsRefreshedAt, language, ct);
            if (collection.DetailsRefreshedAt is null)
                collection = await db.Collections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) ?? collection;
        }

        var items = await ItemQueries.SummariesAsync(db,
            films.OrderBy(i => i.PremiereDate == null).ThenBy(i => i.PremiereDate).ThenBy(i => i.Year).ThenBy(i => i.SortTitle),
            principal.GetUserId(), ct);
        return TypedResults.Ok(new CollectionDetail(collection.Id, collection.Name, collection.Overview,
            ItemQueries.Ref(collection.PosterImageId, collection.PosterImageHash),
            ItemQueries.Ref(collection.BackdropImageId, collection.BackdropImageHash),
            collection.PartCount, collection.TmdbId, collection.NameLocked, collection.OverviewLocked,
            await db.Artwork.AnyAsync(a => a.CollectionId == id && a.Source == ArtworkSource.Stored, ct), items));
    }

    /// <summary>
    /// The collections that show with films in this library, by name (sorted like titles: "The Bourne…" under B).
    /// Without a poster of its own (one an admin made), a collection shows its first film's.
    /// </summary>
    private static async Task<Results<Ok<List<CollectionSummary>>, NotFound>> ForLibraryAsync(
        Guid id, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var library = await db.Libraries.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (library is null) return TypedResults.NotFound();
        var userId = principal.GetUserId();
        var shown = CollectionRules.Shown(db);
        var films = await CollectionRules.Members(db)
            .Join(db.Items.Where(i => i.LibraryId == id && i.Kind == ItemKind.Movie), m => m.ItemId, i => i.Id, (m, i) => new
            {
                m.CollectionId, i.PremiereDate, i.Year, i.PrimaryImageId, i.PrimaryImageHash,
                Played = db.UserItemData.Any(u => u.UserId == userId && u.ItemId == i.Id && u.Played),
            })
            .Where(x => shown.Any(c => c.Id == x.CollectionId))
            .ToListAsync(ct);
        var groups = films.GroupBy(f => f.CollectionId).ToList();
        var ids = groups.Select(g => g.Key).ToList();
        var collections = await db.Collections.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        return TypedResults.Ok(groups
            .Where(g => collections.ContainsKey(g.Key))
            .Select(g =>
            {
                var c = collections[g.Key];
                var first = g.OrderBy(f => f.PremiereDate == null).ThenBy(f => f.PremiereDate).ThenBy(f => f.Year).First();
                return new CollectionSummary(c.Id, c.Name,
                    ItemQueries.Ref(c.PosterImageId, c.PosterImageHash) ?? ItemQueries.Ref(first.PrimaryImageId, first.PrimaryImageHash),
                    g.Count(), g.Count(f => !f.Played));
            })
            .OrderBy(s => NameParser.SortTitle(s.Name, library.MetadataLanguage), StringComparer.OrdinalIgnoreCase)
            .ToList());
    }

    // ---- Editing them (admins) --------------------------------------------------------------------------------------

    /// <summary>
    /// Every collection for the "Collections" picker, by name, also ones that don't show yet (a TMDB collection with
    /// one film here), with whether <paramref name="itemId"/> is in it.
    /// </summary>
    private static async Task<List<CollectionOption>> OptionsAsync(Guid? itemId, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var rows = await db.Collections.AsNoTracking()
            .Select(c => new
            {
                c.Id, c.Name, Custom = c.TmdbId == null,
                Count = db.CollectionItems.Count(m => m.CollectionId == c.Id && !m.Removed),
                Contains = itemId != null && db.CollectionItems.Any(m => m.CollectionId == c.Id && m.ItemId == itemId && !m.Removed),
            })
            .ToListAsync(ct);
        return rows
            .Where(r => r.Count > 0 || r.Custom)
            .OrderBy(r => NameParser.SortTitle(r.Name), StringComparer.OrdinalIgnoreCase)
            .Select(r => new CollectionOption(r.Id, r.Name, r.Count, r.Custom, r.Contains))
            .ToList();
    }

    /// <summary>A description as written: trimmed, null when empty; too long is refused.</summary>
    private static (string? Text, bool TooLong) Overview(string? text)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return (null, false);
        return trimmed.Length > 4096 ? (null, true) : (trimmed, false);
    }

    /// <summary>A collection of an admin's own ("Christmas"), with a description and these films in it.</summary>
    private static async Task<Results<Created<CollectionRef>, ValidationProblem>> CreateAsync(
        CreateCollectionRequest request, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var name = request.Name?.Trim() ?? "";
        if (name.Length == 0) return Invalid("name", "Give the collection a name.");
        if (name.Length > 256) return Invalid("name", "At most 256 characters.");
        var (overview, tooLong) = Overview(request.Overview);
        if (tooLong) return Invalid("overview", "At most 4096 characters.");
        var ids = (request.ItemIds ?? []).Distinct().ToList();
        if (ids.Count == 0) return Invalid("itemIds", "Pick at least one film.");
        if (await db.Items.CountAsync(i => ids.Contains(i.Id) && i.Kind == ItemKind.Movie, ct) != ids.Count)
            return Invalid("itemIds", "Only films go in a collection.");

        var collection = new Collection { Name = name, NameLocked = true, Overview = overview, OverviewLocked = overview is not null };
        db.Collections.Add(collection);
        db.CollectionItems.AddRange(ids.Select(i => new CollectionItem { CollectionId = collection.Id, ItemId = i, Source = CollectionSource.Manual }));
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/collections/{collection.Id}", new CollectionRef(collection.Id, collection.Name));
    }

    /// <summary>
    /// The name and description. For a TMDB collection an empty field gives it TMDB's back (the description at the next
    /// visit of its page), and TMDB's text sent back unchanged stays TMDB's (so saving the dialog locks nothing).
    /// </summary>
    private static async Task<Results<NoContent, NotFound, ValidationProblem>> UpdateAsync(
        Guid id, UpdateCollectionRequest request, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var collection = await db.Collections.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (collection is null) return TypedResults.NotFound();
        var name = request.Name?.Trim() ?? "";
        if (name.Length > 256) return Invalid("name", "At most 256 characters.");
        var (overview, tooLong) = Overview(request.Overview);
        if (tooLong) return Invalid("overview", "At most 4096 characters.");
        var tmdb = collection.TmdbId is not null;
        if (name.Length == 0 && !tmdb) return Invalid("name", "Give the collection a name.");

        if (name.Length == 0) collection.NameLocked = false; // TMDB's name comes back with the next refresh of a film
        else if (name != collection.Name || collection.NameLocked)
        {
            collection.Name = name;
            collection.NameLocked = true;
        }

        if (overview is null)
        {
            if (collection.OverviewLocked && tmdb) collection.DetailsRefreshedAt = null; // TMDB's again at the next visit
            if (!tmdb || collection.OverviewLocked) collection.Overview = null;
            collection.OverviewLocked = false;
        }
        else if (overview != collection.Overview || collection.OverviewLocked)
        {
            collection.Overview = overview;
            collection.OverviewLocked = true;
        }
        collection.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// The image an admin chose (the request body: a picture Skia reads, up to 20 MB): the collection's poster from now
    /// on, also over TMDB's.
    /// </summary>
    private static async Task<Results<NoContent, NotFound, ValidationProblem>> SetImageAsync(
        Guid id, HttpRequest http, StroopwafelCastDbContext db, CollectionImages images, CancellationToken ct)
    {
        var collection = await db.Collections.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (collection is null) return TypedResults.NotFound();
        if (http.ContentLength > CollectionImages.MaxBytes) return Invalid("image", "At most 20 MB.");
        using var buffer = new MemoryStream();
        await http.Body.CopyToAsync(buffer, ct);
        if (buffer.Length > CollectionImages.MaxBytes) return Invalid("image", "At most 20 MB.");
        if (images.Save(buffer.ToArray()) is not { } saved) return Invalid("image", "That isn't a picture this server can read.");

        var row = await db.Artwork.FirstOrDefaultAsync(a => a.CollectionId == id && a.Source == ArtworkSource.Stored && a.Kind == ArtKind.Primary, ct);
        if (row is null)
        {
            row = new Artwork { CollectionId = id, Kind = ArtKind.Primary, Source = ArtworkSource.Stored, Hash = saved.Hash };
            db.Artwork.Add(row);
        }
        row.RelativePath = saved.RelativePath;
        row.Hash = saved.Hash;
        row.Width = saved.Width;
        row.Height = saved.Height;
        row.ModifiedAt = DateTime.UtcNow;
        collection.PosterImageId = row.Id;
        collection.PosterImageHash = row.Hash;
        collection.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>Back to TMDB's poster (or none: a collection an admin made then shows its first film's).</summary>
    private static async Task<Results<NoContent, NotFound>> RemoveImageAsync(Guid id, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var collection = await db.Collections.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (collection is null) return TypedResults.NotFound();
        await db.Artwork.Where(a => a.CollectionId == id && a.Source == ArtworkSource.Stored).ExecuteDeleteAsync(ct);
        var tmdb = await db.Artwork.AsNoTracking()
            .FirstOrDefaultAsync(a => a.CollectionId == id && a.Source == ArtworkSource.Tmdb && a.Kind == ArtKind.Primary, ct);
        collection.PosterImageId = tmdb?.Id;
        collection.PosterImageHash = tmdb?.Hash;
        collection.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// One an admin made goes. A TMDB collection can't go while its films say they're in it: every film is taken out
    /// instead (and stays out), so it doesn't show.
    /// </summary>
    private static async Task<Results<NoContent, NotFound>> DeleteAsync(Guid id, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var collection = await db.Collections.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (collection is null) return TypedResults.NotFound();
        if (collection.TmdbId is null)
        {
            db.Collections.Remove(collection);
            await db.SaveChangesAsync(ct);
            return TypedResults.NoContent();
        }
        await db.CollectionItems.Where(m => m.CollectionId == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.Removed, true), ct);
        return TypedResults.NoContent();
    }

    /// <summary>Puts a film in (by hand: it stays when its library doesn't add films automatically).</summary>
    private static async Task<Results<NoContent, NotFound, ValidationProblem>> AddAsync(
        Guid id, Guid itemId, StroopwafelCastDbContext db, CancellationToken ct)
    {
        if (!await db.Collections.AnyAsync(c => c.Id == id, ct)) return TypedResults.NotFound();
        var kind = await db.Items.Where(i => i.Id == itemId).Select(i => (ItemKind?)i.Kind).FirstOrDefaultAsync(ct);
        if (kind is null) return TypedResults.NotFound();
        if (kind != ItemKind.Movie) return Invalid("itemId", "Only films go in a collection.");
        var row = await db.CollectionItems.FirstOrDefaultAsync(m => m.CollectionId == id && m.ItemId == itemId, ct);
        if (row is null) db.CollectionItems.Add(new CollectionItem { CollectionId = id, ItemId = itemId, Source = CollectionSource.Manual });
        else
        {
            row.Source = CollectionSource.Manual;
            row.Removed = false;
        }
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Takes a film out. Out of its own TMDB collection it stays out (the metadata pass would put it back otherwise);
    /// a collection an admin made goes with its last film. <c>Gone</c>: it's deleted or doesn't show any more.
    /// </summary>
    private static async Task<Results<Ok<CollectionChange>, NotFound>> RemoveAsync(
        Guid id, Guid itemId, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var collection = await db.Collections.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (collection is null) return TypedResults.NotFound();
        var row = await db.CollectionItems.FirstOrDefaultAsync(m => m.CollectionId == id && m.ItemId == itemId, ct);
        if (row is null || row.Removed) return TypedResults.Ok(new CollectionChange(!await CollectionRules.Shown(db).AnyAsync(c => c.Id == id, ct)));

        var itsOwn = collection.TmdbId is { } tmdbId && await db.Items.AnyAsync(i => i.Id == itemId && i.TmdbCollectionId == tmdbId, ct);
        if (itsOwn || row.Source == CollectionSource.Auto) row.Removed = true;
        else db.CollectionItems.Remove(row);
        await db.SaveChangesAsync(ct);

        if (collection.TmdbId is null && !await db.CollectionItems.AnyAsync(m => m.CollectionId == id && !m.Removed, ct))
        {
            db.Collections.Remove(collection);
            await db.SaveChangesAsync(ct);
            return TypedResults.Ok(new CollectionChange(true));
        }
        return TypedResults.Ok(new CollectionChange(!await CollectionRules.Shown(db).AnyAsync(c => c.Id == id, ct)));
    }
}
