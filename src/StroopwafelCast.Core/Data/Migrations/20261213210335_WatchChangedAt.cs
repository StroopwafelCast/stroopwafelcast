using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StroopwafelCast.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class WatchChangedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "WatchChangedAt",
                table: "UserItemData",
                type: "TEXT",
                nullable: true);

            // Rows that already had a watch state: its time is at most UpdatedAt (favourites move that too), so an
            // app's late report from before this only wins when it's newer than anything on the row.
            migrationBuilder.Sql(
                "UPDATE UserItemData SET WatchChangedAt = UpdatedAt WHERE Played OR PositionTicks > 0 OR LastPlayedAt IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "WatchChangedAt",
                table: "UserItemData");
        }
    }
}
