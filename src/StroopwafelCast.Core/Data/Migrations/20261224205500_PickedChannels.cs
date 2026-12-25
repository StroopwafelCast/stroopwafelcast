using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StroopwafelCast.Core.Data.Migrations
{
    /// <summary>
    /// Deleting works per kind of source now. What was deleted of a stick goes for good, with the recordings and series
    /// planned on it (a scan lists it again). A tvheadend server's channels all show, so its deleted ones come back.
    /// </summary>
    public partial class PickedChannels : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE Channels SET Hidden = 0
                WHERE Hidden = 1 AND M3uSourceId IN (SELECT Id FROM M3uSources WHERE Kind = 'Tvheadend');

                DELETE FROM Recordings
                WHERE Status = 'Scheduled' AND ChannelId IN (SELECT Id FROM Channels WHERE Hidden = 1 AND TunerSourceId IS NOT NULL);
                DELETE FROM RecordingRules
                WHERE AnyChannel = 0 AND ChannelId IN (SELECT Id FROM Channels WHERE Hidden = 1 AND TunerSourceId IS NOT NULL);
                DELETE FROM Channels WHERE Hidden = 1 AND TunerSourceId IS NOT NULL;
                UPDATE TunerSources SET ChannelCount = (SELECT COUNT(*) FROM Channels WHERE TunerSourceId = TunerSources.Id);

                DELETE FROM RadioStations WHERE Hidden = 1 AND RadioTunerSourceId IS NOT NULL;
                UPDATE RadioTunerSources SET StationCount = (SELECT COUNT(*) FROM RadioStations WHERE RadioTunerSourceId = RadioTunerSources.Id);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
