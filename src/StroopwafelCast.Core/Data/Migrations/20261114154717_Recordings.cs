using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StroopwafelCast.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class Recordings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RecordingRules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    TitleKey = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    AnyChannel = table.Column<bool>(type: "INTEGER", nullable: false),
                    ChannelId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ChannelName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    KeepLast = table.Column<int>(type: "INTEGER", nullable: true),
                    PaddingBeforeMinutes = table.Column<int>(type: "INTEGER", nullable: true),
                    PaddingAfterMinutes = table.Column<int>(type: "INTEGER", nullable: true),
                    SkipRepeats = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecordingRules", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RecordingRules_Channels_ChannelId",
                        column: x => x.ChannelId,
                        principalTable: "Channels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_RecordingRules_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "Recordings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    RuleId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ChannelId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ChannelName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    TitleKey = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    SubTitle = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    Description = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    CategoriesJson = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    Season = table.Column<int>(type: "INTEGER", nullable: true),
                    Episode = table.Column<int>(type: "INTEGER", nullable: true),
                    Year = table.Column<int>(type: "INTEGER", nullable: true),
                    ImageUrl = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    EpisodeKey = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    ProgrammeStartUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ProgrammeEndUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    PaddingBeforeMinutes = table.Column<int>(type: "INTEGER", nullable: true),
                    PaddingAfterMinutes = table.Column<int>(type: "INTEGER", nullable: true),
                    Format = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Complete = table.Column<bool>(type: "INTEGER", nullable: false),
                    Problem = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    StartedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    EndedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Bytes = table.Column<long>(type: "INTEGER", nullable: false),
                    LibraryFolderId = table.Column<Guid>(type: "TEXT", nullable: true),
                    RelativePath = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: true),
                    DeletedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CreatedByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Recordings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Recordings_Channels_ChannelId",
                        column: x => x.ChannelId,
                        principalTable: "Channels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Recordings_Items_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Recordings_LibraryFolders_LibraryFolderId",
                        column: x => x.LibraryFolderId,
                        principalTable: "LibraryFolders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Recordings_RecordingRules_RuleId",
                        column: x => x.RuleId,
                        principalTable: "RecordingRules",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Recordings_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RecordingRules_ChannelId",
                table: "RecordingRules",
                column: "ChannelId");

            migrationBuilder.CreateIndex(
                name: "IX_RecordingRules_CreatedByUserId",
                table: "RecordingRules",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_RecordingRules_TitleKey",
                table: "RecordingRules",
                column: "TitleKey");

            migrationBuilder.CreateIndex(
                name: "IX_Recordings_ChannelId_ProgrammeStartUtc",
                table: "Recordings",
                columns: new[] { "ChannelId", "ProgrammeStartUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Recordings_CreatedByUserId",
                table: "Recordings",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Recordings_ItemId",
                table: "Recordings",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_Recordings_LibraryFolderId",
                table: "Recordings",
                column: "LibraryFolderId");

            migrationBuilder.CreateIndex(
                name: "IX_Recordings_RuleId",
                table: "Recordings",
                column: "RuleId");

            migrationBuilder.CreateIndex(
                name: "IX_Recordings_Status_ProgrammeStartUtc",
                table: "Recordings",
                columns: new[] { "Status", "ProgrammeStartUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Recordings_TitleKey",
                table: "Recordings",
                column: "TitleKey");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Recordings");

            migrationBuilder.DropTable(
                name: "RecordingRules");
        }
    }
}
