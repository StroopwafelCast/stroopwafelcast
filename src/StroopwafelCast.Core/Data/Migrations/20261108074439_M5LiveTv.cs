using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StroopwafelCast.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class M5LiveTv : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Artwork_Owner",
                table: "Artwork");

            migrationBuilder.AddColumn<Guid>(
                name: "ChannelId",
                table: "Artwork",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RemoteUrl",
                table: "Artwork",
                type: "TEXT",
                maxLength: 2048,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "EpgSources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    Location = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    RefreshHours = table.Column<int>(type: "INTEGER", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastAttemptAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastRefreshAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    ChannelCount = table.Column<int>(type: "INTEGER", nullable: false),
                    ProgrammeCount = table.Column<int>(type: "INTEGER", nullable: false),
                    CoverageStartUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CoverageEndUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EpgSources", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "M3uSources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    Location = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    UserAgent = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    Referrer = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    AlwaysProxy = table.Column<bool>(type: "INTEGER", nullable: false),
                    RefreshHours = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastAttemptAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastRefreshAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    ChannelCount = table.Column<int>(type: "INTEGER", nullable: false),
                    GuideUrlsJson = table.Column<string>(type: "TEXT", maxLength: 8192, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_M3uSources", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EpgChannels",
                columns: table => new
                {
                    EpgSourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    XmltvId = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    IconUrl = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EpgChannels", x => new { x.EpgSourceId, x.XmltvId });
                    table.ForeignKey(
                        name: "FK_EpgChannels_EpgSources_EpgSourceId",
                        column: x => x.EpgSourceId,
                        principalTable: "EpgSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Programmes",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    EpgSourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    XmltvId = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    StartUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    EndUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    SubTitle = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    Description = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    CategoriesJson = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    IconUrl = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    Season = table.Column<int>(type: "INTEGER", nullable: true),
                    Episode = table.Column<int>(type: "INTEGER", nullable: true),
                    Year = table.Column<int>(type: "INTEGER", nullable: true),
                    IsLive = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsNew = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsRepeat = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Programmes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Programmes_EpgSources_EpgSourceId",
                        column: x => x.EpgSourceId,
                        principalTable: "EpgSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Channels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    M3uSourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false),
                    TvgId = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    TvgName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    Number = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                    SortNumber = table.Column<double>(type: "REAL", nullable: false),
                    Group = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    LogoUrl = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    LogoImageId = table.Column<Guid>(type: "TEXT", nullable: true),
                    LogoImageHash = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                    StreamUrl = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: false),
                    UserAgent = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    Referrer = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    Hidden = table.Column<bool>(type: "INTEGER", nullable: false),
                    GuideOverride = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    OverrideEpgSourceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    OverrideXmltvId = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    EpgSourceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    XmltvId = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    GuideMatch = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    ProxyNeededAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ProxyReason = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Channels", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Channels_EpgSources_EpgSourceId",
                        column: x => x.EpgSourceId,
                        principalTable: "EpgSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Channels_EpgSources_OverrideEpgSourceId",
                        column: x => x.OverrideEpgSourceId,
                        principalTable: "EpgSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Channels_M3uSources_M3uSourceId",
                        column: x => x.M3uSourceId,
                        principalTable: "M3uSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Artwork_ChannelId",
                table: "Artwork",
                column: "ChannelId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Artwork_Owner",
                table: "Artwork",
                sql: "(\"ItemId\" IS NOT NULL) + (\"PersonId\" IS NOT NULL) + (\"ChannelId\" IS NOT NULL) = 1");

            migrationBuilder.CreateIndex(
                name: "IX_Channels_EpgSourceId",
                table: "Channels",
                column: "EpgSourceId");

            migrationBuilder.CreateIndex(
                name: "IX_Channels_M3uSourceId_Position",
                table: "Channels",
                columns: new[] { "M3uSourceId", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_Channels_OverrideEpgSourceId",
                table: "Channels",
                column: "OverrideEpgSourceId");

            migrationBuilder.CreateIndex(
                name: "IX_Programmes_EpgSourceId_XmltvId_StartUtc",
                table: "Programmes",
                columns: new[] { "EpgSourceId", "XmltvId", "StartUtc" });

            migrationBuilder.AddForeignKey(
                name: "FK_Artwork_Channels_ChannelId",
                table: "Artwork",
                column: "ChannelId",
                principalTable: "Channels",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Artwork_Channels_ChannelId",
                table: "Artwork");

            migrationBuilder.DropTable(
                name: "Channels");

            migrationBuilder.DropTable(
                name: "EpgChannels");

            migrationBuilder.DropTable(
                name: "Programmes");

            migrationBuilder.DropTable(
                name: "M3uSources");

            migrationBuilder.DropTable(
                name: "EpgSources");

            migrationBuilder.DropIndex(
                name: "IX_Artwork_ChannelId",
                table: "Artwork");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Artwork_Owner",
                table: "Artwork");

            migrationBuilder.DropColumn(
                name: "ChannelId",
                table: "Artwork");

            migrationBuilder.DropColumn(
                name: "RemoteUrl",
                table: "Artwork");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Artwork_Owner",
                table: "Artwork",
                sql: "(\"ItemId\" IS NULL) <> (\"PersonId\" IS NULL)");
        }
    }
}
