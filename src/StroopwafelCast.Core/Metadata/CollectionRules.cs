using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Core.Metadata;

/// <summary>
/// When a collection shows: with <see cref="MinFilms"/> films (one film alone isn't a TMDB collection worth browsing),
/// or with one when an admin made it or put a film in it by hand. Films an admin took out don't count.
/// </summary>
public static class CollectionRules
{
    public const int MinFilms = 2;

    /// <summary>The collections that show, as a query to build on.</summary>
    public static IQueryable<Collection> Shown(StroopwafelCastDbContext db) =>
        db.Collections.Where(c =>
            db.CollectionItems.Count(m => m.CollectionId == c.Id && !m.Removed) >= MinFilms
            || (db.CollectionItems.Any(m => m.CollectionId == c.Id && !m.Removed)
                && (c.TmdbId == null || db.CollectionItems.Any(m => m.CollectionId == c.Id && !m.Removed && m.Source == CollectionSource.Manual))));

    /// <summary>The films in collections (not the ones an admin took out).</summary>
    public static IQueryable<CollectionItem> Members(StroopwafelCastDbContext db) => db.CollectionItems.Where(m => !m.Removed);
}
