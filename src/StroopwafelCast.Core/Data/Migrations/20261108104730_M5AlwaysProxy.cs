using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StroopwafelCast.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class M5AlwaysProxy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AlwaysProxy",
                table: "M3uSources");

            migrationBuilder.DropColumn(
                name: "ProxyNeededAt",
                table: "Channels");

            migrationBuilder.DropColumn(
                name: "ProxyReason",
                table: "Channels");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AlwaysProxy",
                table: "M3uSources",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "ProxyNeededAt",
                table: "Channels",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProxyReason",
                table: "Channels",
                type: "TEXT",
                maxLength: 32,
                nullable: true);
        }
    }
}
