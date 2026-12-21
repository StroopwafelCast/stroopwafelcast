using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StroopwafelCast.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ChannelEdits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "GroupLocked",
                table: "RadioStations",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SourceGroup",
                table: "RadioStations",
                type: "TEXT",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceName",
                table: "RadioStations",
                type: "TEXT",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ChosenNumber",
                table: "Channels",
                type: "TEXT",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "GroupLocked",
                table: "Channels",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "NameLocked",
                table: "Channels",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SourceGroup",
                table: "Channels",
                type: "TEXT",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceName",
                table: "Channels",
                type: "TEXT",
                maxLength: 256,
                nullable: true);

            // What the sources gave so far: a channel edited before its next refresh can go back to it. The own name of a
            // station renamed earlier isn't known; its next refresh or scan fills it in.
            migrationBuilder.Sql("UPDATE Channels SET SourceName = Name, SourceGroup = \"Group\";");
            migrationBuilder.Sql("UPDATE RadioStations SET SourceGroup = \"Group\";");
            migrationBuilder.Sql("UPDATE RadioStations SET SourceName = Name WHERE NOT NameLocked;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "GroupLocked",
                table: "RadioStations");

            migrationBuilder.DropColumn(
                name: "SourceGroup",
                table: "RadioStations");

            migrationBuilder.DropColumn(
                name: "SourceName",
                table: "RadioStations");

            migrationBuilder.DropColumn(
                name: "ChosenNumber",
                table: "Channels");

            migrationBuilder.DropColumn(
                name: "GroupLocked",
                table: "Channels");

            migrationBuilder.DropColumn(
                name: "NameLocked",
                table: "Channels");

            migrationBuilder.DropColumn(
                name: "SourceGroup",
                table: "Channels");

            migrationBuilder.DropColumn(
                name: "SourceName",
                table: "Channels");
        }
    }
}
