using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StroopwafelCast.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class XtreamAccounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AccountJson",
                table: "M3uSources",
                type: "TEXT",
                maxLength: 4096,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GroupsJson",
                table: "M3uSources",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IncludedGroupsJson",
                table: "M3uSources",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "M3uSources",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "M3u"); // every playlist so far

            migrationBuilder.AddColumn<string>(
                name: "KnownGroupsJson",
                table: "M3uSources",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "PreferTs",
                table: "M3uSources",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ProtectedPassword",
                table: "M3uSources",
                type: "TEXT",
                maxLength: 2048,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Username",
                table: "M3uSources",
                type: "TEXT",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "M3uSourceId",
                table: "EpgSources",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_EpgSources_M3uSourceId",
                table: "EpgSources",
                column: "M3uSourceId");

            migrationBuilder.AddForeignKey(
                name: "FK_EpgSources_M3uSources_M3uSourceId",
                table: "EpgSources",
                column: "M3uSourceId",
                principalTable: "M3uSources",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_EpgSources_M3uSources_M3uSourceId",
                table: "EpgSources");

            migrationBuilder.DropIndex(
                name: "IX_EpgSources_M3uSourceId",
                table: "EpgSources");

            migrationBuilder.DropColumn(
                name: "AccountJson",
                table: "M3uSources");

            migrationBuilder.DropColumn(
                name: "GroupsJson",
                table: "M3uSources");

            migrationBuilder.DropColumn(
                name: "IncludedGroupsJson",
                table: "M3uSources");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "M3uSources");

            migrationBuilder.DropColumn(
                name: "KnownGroupsJson",
                table: "M3uSources");

            migrationBuilder.DropColumn(
                name: "PreferTs",
                table: "M3uSources");

            migrationBuilder.DropColumn(
                name: "ProtectedPassword",
                table: "M3uSources");

            migrationBuilder.DropColumn(
                name: "Username",
                table: "M3uSources");

            migrationBuilder.DropColumn(
                name: "M3uSourceId",
                table: "EpgSources");
        }
    }
}
