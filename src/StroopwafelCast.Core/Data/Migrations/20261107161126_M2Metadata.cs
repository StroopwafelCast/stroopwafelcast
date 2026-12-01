using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StroopwafelCast.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class M2Metadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LocalIdsKey",
                table: "Items",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LocalTitle",
                table: "Items",
                type: "TEXT",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LogoImageHash",
                table: "Items",
                type: "TEXT",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "LogoImageId",
                table: "Items",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "MatchAttemptedAt",
                table: "Items",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "MetadataRefreshedAt",
                table: "Items",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "ItemId",
                table: "Artwork",
                type: "TEXT",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "TEXT");

            migrationBuilder.AddColumn<string>(
                name: "Language",
                table: "Artwork",
                type: "TEXT",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PersonId",
                table: "Artwork",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RemotePath",
                table: "Artwork",
                type: "TEXT",
                maxLength: 256,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "People",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    TmdbId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    ImageId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ImageHash = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                    Biography = table.Column<string>(type: "TEXT", nullable: true),
                    Birthday = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    Deathday = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    Birthplace = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    DetailsRefreshedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_People", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Credits",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PersonId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Role = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    Order = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Credits", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Credits_Items_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Credits_People_PersonId",
                        column: x => x.PersonId,
                        principalTable: "People",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Artwork_PersonId",
                table: "Artwork",
                column: "PersonId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Artwork_Owner",
                table: "Artwork",
                sql: "(\"ItemId\" IS NULL) <> (\"PersonId\" IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_Credits_ItemId_Kind_Order",
                table: "Credits",
                columns: new[] { "ItemId", "Kind", "Order" });

            migrationBuilder.CreateIndex(
                name: "IX_Credits_PersonId",
                table: "Credits",
                column: "PersonId");

            migrationBuilder.CreateIndex(
                name: "IX_People_TmdbId",
                table: "People",
                column: "TmdbId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Artwork_People_PersonId",
                table: "Artwork",
                column: "PersonId",
                principalTable: "People",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Artwork_People_PersonId",
                table: "Artwork");

            migrationBuilder.DropTable(
                name: "Credits");

            migrationBuilder.DropTable(
                name: "People");

            migrationBuilder.DropIndex(
                name: "IX_Artwork_PersonId",
                table: "Artwork");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Artwork_Owner",
                table: "Artwork");

            migrationBuilder.DropColumn(
                name: "LocalIdsKey",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "LocalTitle",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "LogoImageHash",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "LogoImageId",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "MatchAttemptedAt",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "MetadataRefreshedAt",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "Language",
                table: "Artwork");

            migrationBuilder.DropColumn(
                name: "PersonId",
                table: "Artwork");

            migrationBuilder.DropColumn(
                name: "RemotePath",
                table: "Artwork");

            migrationBuilder.AlterColumn<Guid>(
                name: "ItemId",
                table: "Artwork",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "TEXT",
                oldNullable: true);
        }
    }
}
