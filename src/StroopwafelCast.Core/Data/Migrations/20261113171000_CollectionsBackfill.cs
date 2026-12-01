using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StroopwafelCast.Core.Data.Migrations
{
    /// <summary>
    /// Films matched before collections existed become pending again, so the next scan fetches them by their TMDB id (no
    /// search; as "Refresh metadata" does) and fills in their collection. Locked ones aren't refreshed anyway. Its own
    /// migration: in <c>Collections</c> it ran while SQLite table rebuilds were pending (EF warns about that).
    /// </summary>
    [DbContext(typeof(StroopwafelCastDbContext))]
    [Migration("20261113171000_CollectionsBackfill")]
    public partial class CollectionsBackfill : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE \"Items\" SET \"MatchAttemptedAt\" = NULL WHERE \"Kind\" = 'Movie' AND \"TmdbId\" IS NOT NULL AND \"MetadataLocked\" = 0;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
