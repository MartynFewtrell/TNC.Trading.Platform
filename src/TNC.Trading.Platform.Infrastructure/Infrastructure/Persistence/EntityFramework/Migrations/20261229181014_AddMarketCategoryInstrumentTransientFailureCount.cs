using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TNC.Trading.Platform.Infrastructure.Infrastructure.Persistence.EntityFramework.Migrations
{
    /// <inheritdoc />
    public partial class AddMarketCategoryInstrumentTransientFailureCount : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_MCInstrumentRequests_Counts",
                table: "MarketCategoryInstrumentCollectionRequests");

            migrationBuilder.AddColumn<int>(
                name: "TransientFailureCount",
                table: "MarketCategoryInstrumentCollectionRequests",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddCheckConstraint(
                name: "CK_MCInstrumentRequests_Counts",
                table: "MarketCategoryInstrumentCollectionRequests",
                sql: "[LeaseFence] >= 0 AND [AttemptCount] >= 0 AND [TransientFailureCount] BETWEEN 0 AND [AttemptCount] AND ([DiscoveredPageCount] IS NULL OR [DiscoveredPageCount] > 0)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_MCInstrumentRequests_Counts",
                table: "MarketCategoryInstrumentCollectionRequests");

            migrationBuilder.DropColumn(
                name: "TransientFailureCount",
                table: "MarketCategoryInstrumentCollectionRequests");

            migrationBuilder.AddCheckConstraint(
                name: "CK_MCInstrumentRequests_Counts",
                table: "MarketCategoryInstrumentCollectionRequests",
                sql: "[LeaseFence] >= 0 AND [AttemptCount] >= 0 AND ([DiscoveredPageCount] IS NULL OR [DiscoveredPageCount] > 0)");
        }
    }
}
