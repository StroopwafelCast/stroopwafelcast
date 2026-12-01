using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StroopwafelCast.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class CollectionMembers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Existing libraries add films to their TMDB collections, as before.
            migrationBuilder.AddColumn<bool>(
                name: "AutoCollections",
                table: "Libraries",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "TmdbCollectionId",
                table: "Items",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "NameLocked",
                table: "Collections",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "CollectionItems",
                columns: table => new
                {
                    CollectionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Removed = table.Column<bool>(type: "INTEGER", nullable: false),
                    AddedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CollectionItems", x => new { x.CollectionId, x.ItemId });
                    table.ForeignKey(
                        name: "FK_CollectionItems_Collections_CollectionId",
                        column: x => x.CollectionId,
                        principalTable: "Collections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CollectionItems_Items_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Items_TmdbCollectionId",
                table: "Items",
                column: "TmdbCollectionId");

            migrationBuilder.CreateIndex(
                name: "IX_CollectionItems_ItemId",
                table: "CollectionItems",
                column: "ItemId");

            // A film's one collection becomes its automatic membership, and the TMDB collection it says it's in.
            // (Items.CollectionId goes in the next migration: dropping it rebuilds the table.)
            migrationBuilder.Sql("""
                INSERT INTO "CollectionItems" ("CollectionId", "ItemId", "Source", "Removed", "AddedAt")
                SELECT "CollectionId", "Id", 'Auto', 0, strftime('%Y-%m-%d %H:%M:%f', 'now') FROM "Items" WHERE "CollectionId" IS NOT NULL;
                UPDATE "Items" SET "TmdbCollectionId" = (SELECT c."TmdbId" FROM "Collections" c WHERE c."Id" = "Items"."CollectionId")
                WHERE "CollectionId" IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CollectionItems");

            migrationBuilder.DropIndex(
                name: "IX_Items_TmdbCollectionId",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "AutoCollections",
                table: "Libraries");

            migrationBuilder.DropColumn(
                name: "TmdbCollectionId",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "NameLocked",
                table: "Collections");
        }
    }
}
