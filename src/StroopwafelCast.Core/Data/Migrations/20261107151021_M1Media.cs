using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StroopwafelCast.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class M1Media : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsOffline",
                table: "LibraryFolders",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastSeenAt",
                table: "LibraryFolders",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastScanStatus",
                table: "Libraries",
                type: "TEXT",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastScanSummary",
                table: "Libraries",
                type: "TEXT",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Items",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    LibraryId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ParentId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SeriesId = table.Column<Guid>(type: "TEXT", nullable: true),
                    LibraryFolderId = table.Column<Guid>(type: "TEXT", nullable: true),
                    RelativePath = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    Title = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    OriginalTitle = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    SortTitle = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    SearchTitle = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    Overview = table.Column<string>(type: "TEXT", nullable: true),
                    Tagline = table.Column<string>(type: "TEXT", nullable: true),
                    Year = table.Column<int>(type: "INTEGER", nullable: true),
                    AltYear = table.Column<int>(type: "INTEGER", nullable: true),
                    PremiereDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    EndDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    Status = table.Column<string>(type: "TEXT", nullable: true),
                    RuntimeTicks = table.Column<long>(type: "INTEGER", nullable: true),
                    CommunityRating = table.Column<double>(type: "REAL", nullable: true),
                    OfficialRating = table.Column<string>(type: "TEXT", nullable: true),
                    Genres = table.Column<string>(type: "TEXT", nullable: false),
                    Studios = table.Column<string>(type: "TEXT", nullable: false),
                    SeasonNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    EpisodeNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    EpisodeNumberEnd = table.Column<int>(type: "INTEGER", nullable: true),
                    ExtraType = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    TmdbId = table.Column<int>(type: "INTEGER", nullable: true),
                    ImdbId = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                    TvdbId = table.Column<int>(type: "INTEGER", nullable: true),
                    MetadataSource = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    MatchState = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    MetadataLocked = table.Column<bool>(type: "INTEGER", nullable: false),
                    ResolvedBy = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    PrimaryImageId = table.Column<Guid>(type: "TEXT", nullable: true),
                    PrimaryImageHash = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                    BackdropImageId = table.Column<Guid>(type: "TEXT", nullable: true),
                    BackdropImageHash = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                    DateAdded = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Items", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Items_Items_ParentId",
                        column: x => x.ParentId,
                        principalTable: "Items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Items_Items_SeriesId",
                        column: x => x.SeriesId,
                        principalTable: "Items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Items_Libraries_LibraryId",
                        column: x => x.LibraryId,
                        principalTable: "Libraries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Items_LibraryFolders_LibraryFolderId",
                        column: x => x.LibraryFolderId,
                        principalTable: "LibraryFolders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Artwork",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    LibraryFolderId = table.Column<Guid>(type: "TEXT", nullable: true),
                    RelativePath = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    Size = table.Column<long>(type: "INTEGER", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Hash = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Width = table.Column<int>(type: "INTEGER", nullable: true),
                    Height = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Artwork", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Artwork_Items_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Artwork_LibraryFolders_LibraryFolderId",
                        column: x => x.LibraryFolderId,
                        principalTable: "LibraryFolders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    LibraryFolderId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RelativePath = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    Size = table.Column<long>(type: "INTEGER", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Container = table.Column<string>(type: "TEXT", nullable: true),
                    DurationTicks = table.Column<long>(type: "INTEGER", nullable: true),
                    Bitrate = table.Column<long>(type: "INTEGER", nullable: true),
                    VideoCodec = table.Column<string>(type: "TEXT", nullable: true),
                    VideoProfile = table.Column<string>(type: "TEXT", nullable: true),
                    Width = table.Column<int>(type: "INTEGER", nullable: true),
                    Height = table.Column<int>(type: "INTEGER", nullable: true),
                    BitDepth = table.Column<int>(type: "INTEGER", nullable: true),
                    Hdr = table.Column<string>(type: "TEXT", nullable: true),
                    AudioCodecs = table.Column<string>(type: "TEXT", nullable: false),
                    DefaultAudioCodec = table.Column<string>(type: "TEXT", nullable: true),
                    AudioChannels = table.Column<int>(type: "INTEGER", nullable: true),
                    StreamsJson = table.Column<string>(type: "TEXT", nullable: true),
                    Playability = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    ProbeError = table.Column<string>(type: "TEXT", nullable: true),
                    LastProbedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    MissingSince = table.Column<DateTime>(type: "TEXT", nullable: true),
                    MissingScans = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaFiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MediaFiles_Items_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_MediaFiles_LibraryFolders_LibraryFolderId",
                        column: x => x.LibraryFolderId,
                        principalTable: "LibraryFolders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ScanIssues",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    LibraryId = table.Column<Guid>(type: "TEXT", nullable: false),
                    LibraryFolderId = table.Column<Guid>(type: "TEXT", nullable: false),
                    TopLevelPath = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    RelativePath = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Message = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScanIssues", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ScanIssues_Items_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ScanIssues_Libraries_LibraryId",
                        column: x => x.LibraryId,
                        principalTable: "Libraries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ScanIssues_LibraryFolders_LibraryFolderId",
                        column: x => x.LibraryFolderId,
                        principalTable: "LibraryFolders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Artwork_ItemId_Kind",
                table: "Artwork",
                columns: new[] { "ItemId", "Kind" });

            migrationBuilder.CreateIndex(
                name: "IX_Artwork_LibraryFolderId",
                table: "Artwork",
                column: "LibraryFolderId");

            migrationBuilder.CreateIndex(
                name: "IX_Items_DateAdded",
                table: "Items",
                column: "DateAdded");

            migrationBuilder.CreateIndex(
                name: "IX_Items_ImdbId",
                table: "Items",
                column: "ImdbId");

            migrationBuilder.CreateIndex(
                name: "IX_Items_LibraryFolderId_RelativePath",
                table: "Items",
                columns: new[] { "LibraryFolderId", "RelativePath" });

            migrationBuilder.CreateIndex(
                name: "IX_Items_LibraryId_Kind_SortTitle",
                table: "Items",
                columns: new[] { "LibraryId", "Kind", "SortTitle" });

            migrationBuilder.CreateIndex(
                name: "IX_Items_ParentId",
                table: "Items",
                column: "ParentId");

            migrationBuilder.CreateIndex(
                name: "IX_Items_SeriesId_SeasonNumber",
                table: "Items",
                columns: new[] { "SeriesId", "SeasonNumber" },
                unique: true,
                filter: "\"Kind\" = 'Season'");

            migrationBuilder.CreateIndex(
                name: "IX_Items_SeriesId_SeasonNumber_EpisodeNumber",
                table: "Items",
                columns: new[] { "SeriesId", "SeasonNumber", "EpisodeNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_Items_TmdbId",
                table: "Items",
                column: "TmdbId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaFiles_ItemId",
                table: "MediaFiles",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaFiles_LibraryFolderId_RelativePath",
                table: "MediaFiles",
                columns: new[] { "LibraryFolderId", "RelativePath" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScanIssues_ItemId",
                table: "ScanIssues",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_ScanIssues_LibraryFolderId",
                table: "ScanIssues",
                column: "LibraryFolderId");

            migrationBuilder.CreateIndex(
                name: "IX_ScanIssues_LibraryId_LibraryFolderId_TopLevelPath",
                table: "ScanIssues",
                columns: new[] { "LibraryId", "LibraryFolderId", "TopLevelPath" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Artwork");

            migrationBuilder.DropTable(
                name: "MediaFiles");

            migrationBuilder.DropTable(
                name: "ScanIssues");

            migrationBuilder.DropTable(
                name: "Items");

            migrationBuilder.DropColumn(
                name: "IsOffline",
                table: "LibraryFolders");

            migrationBuilder.DropColumn(
                name: "LastSeenAt",
                table: "LibraryFolders");

            migrationBuilder.DropColumn(
                name: "LastScanStatus",
                table: "Libraries");

            migrationBuilder.DropColumn(
                name: "LastScanSummary",
                table: "Libraries");
        }
    }
}
