using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StroopwafelCast.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class RecheckArchiveCovers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Albums got the Cover Art Archive's front-500 of a release group the archive had no front for, which answers
            // 404 forever (docs/music-online-info.md). Their artists are looked up again at the next pass, which now
            // checks the archive and drops a cover it doesn't have.
            migrationBuilder.Sql("""
                UPDATE "Items" SET "MatchAttemptedAt" = NULL
                WHERE "Kind" = 'Artist' AND "Id" IN (
                    SELECT a."ParentId" FROM "Items" a JOIN "Artwork" w ON w."Id" = a."PrimaryImageId"
                    WHERE a."Kind" = 'Album' AND w."Source" = 'Remote' AND w."RemoteUrl" LIKE '%/release-group/%')
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
