using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StroopwafelCast.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ChannelSourceNumbers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SourceNumber",
                table: "Channels",
                type: "TEXT",
                maxLength: 16,
                nullable: true);

            // Tuner channels' numbers are their LCNs. What a playlist gives isn't known from its rows (its own numbers
            // and "after the highest" look alike), so TV playlists refresh at startup and say; until then nothing is
            // renumbered (that only happens when channels are mapped, after a refresh).
            migrationBuilder.Sql("UPDATE Channels SET SourceNumber = Number WHERE TunerSourceId IS NOT NULL;");
            migrationBuilder.Sql("UPDATE M3uSources SET LastAttemptAt = NULL WHERE Purpose = 'Tv';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SourceNumber",
                table: "Channels");
        }
    }
}
