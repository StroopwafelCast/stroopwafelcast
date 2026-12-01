using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StroopwafelCast.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class PlaylistConversions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MaxStreams",
                table: "M3uSources",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Convert",
                table: "Channels",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SniffedKind",
                table: "Channels",
                type: "TEXT",
                maxLength: 32,
                nullable: true);

            // .ts links were Unsupported until now; they play converted (the next refresh would say so too).
            migrationBuilder.Sql("""
                UPDATE "Channels" SET "Kind" = 'Ts'
                WHERE "Kind" = 'Unsupported' AND "M3uSourceId" IS NOT NULL
                  AND (lower("StreamUrl") LIKE 'http%.ts' OR lower("StreamUrl") LIKE 'http%.ts?%')
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MaxStreams",
                table: "M3uSources");

            migrationBuilder.DropColumn(
                name: "Convert",
                table: "Channels");

            migrationBuilder.DropColumn(
                name: "SniffedKind",
                table: "Channels");
        }
    }
}
