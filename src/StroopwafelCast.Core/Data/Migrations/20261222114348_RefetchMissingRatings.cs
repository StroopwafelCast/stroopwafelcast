using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StroopwafelCast.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class RefetchMissingRatings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The next scan asks TMDB again for these: ratings of more countries count now.
            migrationBuilder.Sql("""
                UPDATE Items SET MatchAttemptedAt = NULL
                WHERE Kind IN ('Movie', 'Series') AND MetadataRefreshedAt IS NOT NULL
                  AND (OfficialRating IS NULL OR OfficialRating IN ('', 'NR', 'UR'))
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
