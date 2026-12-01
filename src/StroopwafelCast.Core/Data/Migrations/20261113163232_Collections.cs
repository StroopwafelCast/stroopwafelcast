using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StroopwafelCast.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class Collections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Artwork_Owner",
                table: "Artwork");

            migrationBuilder.AddColumn<Guid>(
                name: "CollectionId",
                table: "Items",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CollectionId",
                table: "Artwork",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Collections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    TmdbId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    SearchName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    Overview = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: true),
                    PartCount = table.Column<int>(type: "INTEGER", nullable: true),
                    PosterImageId = table.Column<Guid>(type: "TEXT", nullable: true),
                    PosterImageHash = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                    BackdropImageId = table.Column<Guid>(type: "TEXT", nullable: true),
                    BackdropImageHash = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                    DetailsRefreshedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Collections", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Items_CollectionId",
                table: "Items",
                column: "CollectionId");

            migrationBuilder.CreateIndex(
                name: "IX_Artwork_CollectionId",
                table: "Artwork",
                column: "CollectionId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Artwork_Owner",
                table: "Artwork",
                sql: "(\"ItemId\" IS NOT NULL) + (\"PersonId\" IS NOT NULL) + (\"ChannelId\" IS NOT NULL) + (\"RadioStationId\" IS NOT NULL) + (\"CollectionId\" IS NOT NULL) = 1");

            migrationBuilder.CreateIndex(
                name: "IX_Collections_TmdbId",
                table: "Collections",
                column: "TmdbId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Artwork_Collections_CollectionId",
                table: "Artwork",
                column: "CollectionId",
                principalTable: "Collections",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Items_Collections_CollectionId",
                table: "Items",
                column: "CollectionId",
                principalTable: "Collections",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Artwork_Collections_CollectionId",
                table: "Artwork");

            migrationBuilder.DropForeignKey(
                name: "FK_Items_Collections_CollectionId",
                table: "Items");

            migrationBuilder.DropTable(
                name: "Collections");

            migrationBuilder.DropIndex(
                name: "IX_Items_CollectionId",
                table: "Items");

            migrationBuilder.DropIndex(
                name: "IX_Artwork_CollectionId",
                table: "Artwork");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Artwork_Owner",
                table: "Artwork");

            migrationBuilder.DropColumn(
                name: "CollectionId",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "CollectionId",
                table: "Artwork");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Artwork_Owner",
                table: "Artwork",
                sql: "(\"ItemId\" IS NOT NULL) + (\"PersonId\" IS NOT NULL) + (\"ChannelId\" IS NOT NULL) + (\"RadioStationId\" IS NOT NULL) = 1");
        }
    }
}
