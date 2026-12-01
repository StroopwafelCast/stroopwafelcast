using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StroopwafelCast.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class M8Radio : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Artwork_Owner",
                table: "Artwork");

            migrationBuilder.AddColumn<string>(
                name: "Purpose",
                table: "M3uSources",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "Tv");

            migrationBuilder.AddColumn<Guid>(
                name: "RadioStationId",
                table: "Artwork",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RadioTunerSources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    DeviceKey = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    DeviceName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    ScanFm = table.Column<bool>(type: "INTEGER", nullable: false),
                    ScanDab = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastScanAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    StationCount = table.Column<int>(type: "INTEGER", nullable: false),
                    ScanSummaryJson = table.Column<string>(type: "TEXT", maxLength: 65536, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RadioTunerSources", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RadioStations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    M3uSourceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    RadioTunerSourceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    NameLocked = table.Column<bool>(type: "INTEGER", nullable: false),
                    Group = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    Hidden = table.Column<bool>(type: "INTEGER", nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false),
                    StreamUrl = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: false),
                    TvgId = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    UserAgent = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    Referrer = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    LogoUrl = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    LogoImageId = table.Column<Guid>(type: "TEXT", nullable: true),
                    LogoImageHash = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                    ServiceId = table.Column<int>(type: "INTEGER", nullable: true),
                    PreferFm = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastSeenAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RadioStations", x => x.Id);
                    table.CheckConstraint("CK_RadioStation_Source", "(\"M3uSourceId\" IS NULL) <> (\"RadioTunerSourceId\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_RadioStations_M3uSources_M3uSourceId",
                        column: x => x.M3uSourceId,
                        principalTable: "M3uSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_RadioStations_RadioTunerSources_RadioTunerSourceId",
                        column: x => x.RadioTunerSourceId,
                        principalTable: "RadioTunerSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RadioReceptions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    StationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Band = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    FrequencyHz = table.Column<long>(type: "INTEGER", nullable: false),
                    Label = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    EnsembleId = table.Column<int>(type: "INTEGER", nullable: true),
                    EnsembleLabel = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    SignalDb = table.Column<double>(type: "REAL", nullable: true),
                    Quality = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    LastSeenAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RadioReceptions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RadioReceptions_RadioStations_StationId",
                        column: x => x.StationId,
                        principalTable: "RadioStations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Artwork_RadioStationId",
                table: "Artwork",
                column: "RadioStationId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Artwork_Owner",
                table: "Artwork",
                sql: "(\"ItemId\" IS NOT NULL) + (\"PersonId\" IS NOT NULL) + (\"ChannelId\" IS NOT NULL) + (\"RadioStationId\" IS NOT NULL) = 1");

            migrationBuilder.CreateIndex(
                name: "IX_RadioReceptions_StationId",
                table: "RadioReceptions",
                column: "StationId");

            migrationBuilder.CreateIndex(
                name: "IX_RadioStations_M3uSourceId_Position",
                table: "RadioStations",
                columns: new[] { "M3uSourceId", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_RadioStations_RadioTunerSourceId",
                table: "RadioStations",
                column: "RadioTunerSourceId");

            migrationBuilder.CreateIndex(
                name: "IX_RadioTunerSources_DeviceKey",
                table: "RadioTunerSources",
                column: "DeviceKey",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Artwork_RadioStations_RadioStationId",
                table: "Artwork",
                column: "RadioStationId",
                principalTable: "RadioStations",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Artwork_RadioStations_RadioStationId",
                table: "Artwork");

            migrationBuilder.DropTable(
                name: "RadioReceptions");

            migrationBuilder.DropTable(
                name: "RadioStations");

            migrationBuilder.DropTable(
                name: "RadioTunerSources");

            migrationBuilder.DropIndex(
                name: "IX_Artwork_RadioStationId",
                table: "Artwork");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Artwork_Owner",
                table: "Artwork");

            migrationBuilder.DropColumn(
                name: "Purpose",
                table: "M3uSources");

            migrationBuilder.DropColumn(
                name: "RadioStationId",
                table: "Artwork");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Artwork_Owner",
                table: "Artwork",
                sql: "(\"ItemId\" IS NOT NULL) + (\"PersonId\" IS NOT NULL) + (\"ChannelId\" IS NOT NULL) = 1");
        }
    }
}
