using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StroopwafelCast.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class LibraryFetchLyrics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "FetchLyrics",
                table: "Libraries",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            // Lyrics followed "Fetch from the internet" until they got a switch of their own: keep each library's choice.
            migrationBuilder.Sql("UPDATE Libraries SET FetchLyrics = FetchFromInternet;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FetchLyrics",
                table: "Libraries");
        }
    }
}
