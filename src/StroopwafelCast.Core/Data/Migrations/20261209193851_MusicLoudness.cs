using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StroopwafelCast.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class MusicLoudness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "AlbumGain",
                table: "MediaFiles",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "AlbumPeak",
                table: "MediaFiles",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LoudnessKey",
                table: "MediaFiles",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "TrackGain",
                table: "MediaFiles",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "TrackPeak",
                table: "MediaFiles",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "MeasureLoudness",
                table: "Libraries",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AlbumGain",
                table: "MediaFiles");

            migrationBuilder.DropColumn(
                name: "AlbumPeak",
                table: "MediaFiles");

            migrationBuilder.DropColumn(
                name: "LoudnessKey",
                table: "MediaFiles");

            migrationBuilder.DropColumn(
                name: "TrackGain",
                table: "MediaFiles");

            migrationBuilder.DropColumn(
                name: "TrackPeak",
                table: "MediaFiles");

            migrationBuilder.DropColumn(
                name: "MeasureLoudness",
                table: "Libraries");
        }
    }
}
