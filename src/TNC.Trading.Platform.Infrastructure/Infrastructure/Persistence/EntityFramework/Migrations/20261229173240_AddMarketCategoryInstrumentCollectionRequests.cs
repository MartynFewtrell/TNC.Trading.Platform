using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TNC.Trading.Platform.Infrastructure.Infrastructure.Persistence.EntityFramework.Migrations
{
    /// <inheritdoc />
    public partial class AddMarketCategoryInstrumentCollectionRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_MarketCategoryInstrumentCollectionRuns_BrokerEnvironmentId_CategoryCode_TradingDay_ScheduledSlot",
                table: "MarketCategoryInstrumentCollectionRuns");

            migrationBuilder.AddColumn<long>(
                name: "CollectionRequestId",
                table: "MarketCategoryInstrumentCollectionRuns",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TriggerSource",
                table: "MarketCategoryInstrumentCollectionRuns",
                type: "nvarchar(24)",
                maxLength: 24,
                nullable: false,
                defaultValue: "Scheduled");

            migrationBuilder.CreateTable(
                name: "MarketCategoryInstrumentCollectionRequests",
                columns: table => new
                {
                    RequestId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    BrokerEnvironmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CategoryCode = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Source = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    RequestedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RequestedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    State = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    EligibleAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LeaseOwner = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LeaseFence = table.Column<long>(type: "bigint", nullable: false),
                    LeaseExpiresAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    AttemptCount = table.Column<int>(type: "int", nullable: false),
                    SafeReason = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    DiscoveredPageCount = table.Column<int>(type: "int", nullable: true),
                    ResultCollectionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CatalogueRemovedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketCategoryInstrumentCollectionRequests", x => x.RequestId);
                    table.UniqueConstraint("AK_MarketCategoryInstrumentCollectionRequests_BrokerEnvironmentId_CategoryCode_RequestId", x => new { x.BrokerEnvironmentId, x.CategoryCode, x.RequestId });
                    table.CheckConstraint("CK_MCInstrumentRequests_Counts", "[LeaseFence] >= 0 AND [AttemptCount] >= 0 AND ([DiscoveredPageCount] IS NULL OR [DiscoveredPageCount] > 0)");
                    table.CheckConstraint("CK_MCInstrumentRequests_Lease", "([State] = N'Running' AND [LeaseOwner] IS NOT NULL AND [LeaseExpiresAtUtc] IS NOT NULL) OR ([State] <> N'Running' AND [LeaseOwner] IS NULL AND [LeaseExpiresAtUtc] IS NULL)");
                    table.CheckConstraint("CK_MCInstrumentRequests_Removal", "[CatalogueRemovedAtUtc] IS NULL OR [State] IN (N'Removed', N'Failed', N'Succeeded')");
                    table.CheckConstraint("CK_MCInstrumentRequests_Result", "([State] = N'Succeeded' AND [ResultCollectionId] IS NOT NULL) OR ([State] <> N'Succeeded' AND [ResultCollectionId] IS NULL)");
                    table.CheckConstraint("CK_MCInstrumentRequests_Source", "[Source] IN (N'Interest', N'Preview', N'Reconciliation', N'Retry')");
                    table.CheckConstraint("CK_MCInstrumentRequests_State", "[State] IN (N'Queued', N'Running', N'WaitingForWindow', N'WaitingForAllowance', N'Failed', N'Succeeded', N'Removed')");
                    table.ForeignKey(
                        name: "FK_MarketCategoryInstrumentCollectionRequests_BrokerEnvironments_BrokerEnvironmentId",
                        column: x => x.BrokerEnvironmentId,
                        principalTable: "BrokerEnvironments",
                        principalColumn: "BrokerEnvironmentId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MarketCategoryInstrumentCollectionRuns_BrokerEnvironmentId_CategoryCode_CollectionRequestId",
                table: "MarketCategoryInstrumentCollectionRuns",
                columns: new[] { "BrokerEnvironmentId", "CategoryCode", "CollectionRequestId" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketCategoryInstrumentCollectionRuns_BrokerEnvironmentId_CategoryCode_TradingDay_ScheduledSlot",
                table: "MarketCategoryInstrumentCollectionRuns",
                columns: new[] { "BrokerEnvironmentId", "CategoryCode", "TradingDay", "ScheduledSlot" },
                unique: true,
                filter: "[IsComplete] = 1 AND [TriggerSource] = N'Scheduled'");

            migrationBuilder.CreateIndex(
                name: "IX_MarketCategoryInstrumentCollectionRuns_CollectionRequestId",
                table: "MarketCategoryInstrumentCollectionRuns",
                column: "CollectionRequestId",
                unique: true,
                filter: "[IsComplete] = 1 AND [CollectionRequestId] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_MarketCategoryInstrumentCollectionRuns_Trigger",
                table: "MarketCategoryInstrumentCollectionRuns",
                sql: "([TriggerSource] = N'Scheduled' AND [CollectionRequestId] IS NULL) OR ([TriggerSource] = N'OnDemand' AND [CollectionRequestId] IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_MarketCategoryInstrumentCollectionRequests_BrokerEnvironmentId_CategoryCode",
                table: "MarketCategoryInstrumentCollectionRequests",
                columns: new[] { "BrokerEnvironmentId", "CategoryCode" },
                unique: true,
                filter: "[State] IN (N'Queued', N'Running', N'WaitingForWindow', N'WaitingForAllowance')");

            migrationBuilder.AddForeignKey(
                name: "FK_MarketCategoryInstrumentCollectionRuns_MarketCategoryInstrumentCollectionRequests_BrokerEnvironmentId_CategoryCode_Collectio~",
                table: "MarketCategoryInstrumentCollectionRuns",
                columns: new[] { "BrokerEnvironmentId", "CategoryCode", "CollectionRequestId" },
                principalTable: "MarketCategoryInstrumentCollectionRequests",
                principalColumns: new[] { "BrokerEnvironmentId", "CategoryCode", "RequestId" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MarketCategoryInstrumentCollectionRuns_MarketCategoryInstrumentCollectionRequests_BrokerEnvironmentId_CategoryCode_Collectio~",
                table: "MarketCategoryInstrumentCollectionRuns");

            migrationBuilder.DropTable(
                name: "MarketCategoryInstrumentCollectionRequests");

            migrationBuilder.DropIndex(
                name: "IX_MarketCategoryInstrumentCollectionRuns_BrokerEnvironmentId_CategoryCode_CollectionRequestId",
                table: "MarketCategoryInstrumentCollectionRuns");

            migrationBuilder.DropIndex(
                name: "IX_MarketCategoryInstrumentCollectionRuns_BrokerEnvironmentId_CategoryCode_TradingDay_ScheduledSlot",
                table: "MarketCategoryInstrumentCollectionRuns");

            migrationBuilder.DropIndex(
                name: "IX_MarketCategoryInstrumentCollectionRuns_CollectionRequestId",
                table: "MarketCategoryInstrumentCollectionRuns");

            migrationBuilder.DropCheckConstraint(
                name: "CK_MarketCategoryInstrumentCollectionRuns_Trigger",
                table: "MarketCategoryInstrumentCollectionRuns");

            migrationBuilder.DropColumn(
                name: "CollectionRequestId",
                table: "MarketCategoryInstrumentCollectionRuns");

            migrationBuilder.DropColumn(
                name: "TriggerSource",
                table: "MarketCategoryInstrumentCollectionRuns");

            migrationBuilder.CreateIndex(
                name: "IX_MarketCategoryInstrumentCollectionRuns_BrokerEnvironmentId_CategoryCode_TradingDay_ScheduledSlot",
                table: "MarketCategoryInstrumentCollectionRuns",
                columns: new[] { "BrokerEnvironmentId", "CategoryCode", "TradingDay", "ScheduledSlot" },
                unique: true,
                filter: "[IsComplete] = 1");
        }
    }
}
