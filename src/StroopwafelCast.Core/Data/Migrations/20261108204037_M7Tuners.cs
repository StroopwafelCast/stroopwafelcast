using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StroopwafelCast.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class M7Tuners : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "EpgSources",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "Xmltv"); // every guide before M7 is XMLTV

            migrationBuilder.AddColumn<Guid>(
                name: "TunerSourceId",
                table: "EpgSources",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "M3uSourceId",
                table: "Channels",
                type: "TEXT",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "TEXT");

            migrationBuilder.AddColumn<int>(
                name: "ServiceId",
                table: "Channels",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TunerMuxId",
                table: "Channels",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TunerSourceId",
                table: "Channels",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "TunerSources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    DeviceKey = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    DeviceName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    Signal = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastScanAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    ChannelCount = table.Column<int>(type: "INTEGER", nullable: false),
                    ScanSummaryJson = table.Column<string>(type: "TEXT", maxLength: 16384, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TunerSources", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TunerMuxes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    TunerSourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    System = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    FrequencyHz = table.Column<long>(type: "INTEGER", nullable: false),
                    BandwidthHz = table.Column<int>(type: "INTEGER", nullable: false),
                    PlpId = table.Column<int>(type: "INTEGER", nullable: true),
                    TransportStreamId = table.Column<int>(type: "INTEGER", nullable: false),
                    OriginalNetworkId = table.Column<int>(type: "INTEGER", nullable: false),
                    NetworkName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    SignalDbm = table.Column<double>(type: "REAL", nullable: true),
                    CnrDb = table.Column<double>(type: "REAL", nullable: true),
                    LastSeenAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TunerMuxes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TunerMuxes_TunerSources_TunerSourceId",
                        column: x => x.TunerSourceId,
                        principalTable: "TunerSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EpgSources_TunerSourceId",
                table: "EpgSources",
                column: "TunerSourceId");

            migrationBuilder.CreateIndex(
                name: "IX_Channels_TunerMuxId",
                table: "Channels",
                column: "TunerMuxId");

            migrationBuilder.CreateIndex(
                name: "IX_Channels_TunerSourceId",
                table: "Channels",
                column: "TunerSourceId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Channel_Source",
                table: "Channels",
                sql: "(\"M3uSourceId\" IS NULL) <> (\"TunerSourceId\" IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_TunerMuxes_TunerSourceId",
                table: "TunerMuxes",
                column: "TunerSourceId");

            migrationBuilder.CreateIndex(
                name: "IX_TunerSources_DeviceKey",
                table: "TunerSources",
                column: "DeviceKey",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Channels_TunerMuxes_TunerMuxId",
                table: "Channels",
                column: "TunerMuxId",
                principalTable: "TunerMuxes",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_Channels_TunerSources_TunerSourceId",
                table: "Channels",
                column: "TunerSourceId",
                principalTable: "TunerSources",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_EpgSources_TunerSources_TunerSourceId",
                table: "EpgSources",
                column: "TunerSourceId",
                principalTable: "TunerSources",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Channels_TunerMuxes_TunerMuxId",
                table: "Channels");

            migrationBuilder.DropForeignKey(
                name: "FK_Channels_TunerSources_TunerSourceId",
                table: "Channels");

            migrationBuilder.DropForeignKey(
                name: "FK_EpgSources_TunerSources_TunerSourceId",
                table: "EpgSources");

            migrationBuilder.DropTable(
                name: "TunerMuxes");

            migrationBuilder.DropTable(
                name: "TunerSources");

            migrationBuilder.DropIndex(
                name: "IX_EpgSources_TunerSourceId",
                table: "EpgSources");

            migrationBuilder.DropIndex(
                name: "IX_Channels_TunerMuxId",
                table: "Channels");

            migrationBuilder.DropIndex(
                name: "IX_Channels_TunerSourceId",
                table: "Channels");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Channel_Source",
                table: "Channels");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "EpgSources");

            migrationBuilder.DropColumn(
                name: "TunerSourceId",
                table: "EpgSources");

            migrationBuilder.DropColumn(
                name: "ServiceId",
                table: "Channels");

            migrationBuilder.DropColumn(
                name: "TunerMuxId",
                table: "Channels");

            migrationBuilder.DropColumn(
                name: "TunerSourceId",
                table: "Channels");

            migrationBuilder.AlterColumn<Guid>(
                name: "M3uSourceId",
                table: "Channels",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "TEXT",
                oldNullable: true);
        }
    }
}
