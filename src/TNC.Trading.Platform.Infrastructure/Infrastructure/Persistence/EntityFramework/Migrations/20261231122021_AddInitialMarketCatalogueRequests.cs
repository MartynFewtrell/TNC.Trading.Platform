using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TNC.Trading.Platform.Infrastructure.Infrastructure.Persistence.EntityFramework.Migrations
{
    /// <inheritdoc />
    public partial class AddInitialMarketCatalogueRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InitialMarketCatalogueRequests",
                columns: table => new
                {
                    RequestId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    BrokerEnvironmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    State = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    RequestedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    NextWindowOpeningUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Failure = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    LeaseFence = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LeaseExpiresAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InitialMarketCatalogueRequests", x => x.RequestId);
                    table.CheckConstraint("CK_InitialMarketCatalogueRequests_Lease", "([LeaseFence] IS NULL AND [LeaseExpiresAtUtc] IS NULL) OR ([LeaseFence] IS NOT NULL AND [LeaseExpiresAtUtc] IS NOT NULL)");
                    table.CheckConstraint("CK_InitialMarketCatalogueRequests_State", "[State] IN (N'Queued', N'WaitingForWindow', N'WaitingForAllowance', N'WaitingForSetup', N'Running') OR [State] IN (N'Completed', N'Failed')");
                    table.ForeignKey(
                        name: "FK_InitialMarketCatalogueRequests_BrokerEnvironments_BrokerEnvironmentId",
                        column: x => x.BrokerEnvironmentId,
                        principalTable: "BrokerEnvironments",
                        principalColumn: "BrokerEnvironmentId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InitialMarketCatalogueRequests_BrokerEnvironmentId",
                table: "InitialMarketCatalogueRequests",
                column: "BrokerEnvironmentId",
                unique: true,
                filter: "[State] IN (N'Queued', N'WaitingForWindow', N'WaitingForAllowance', N'WaitingForSetup', N'Running')");

            migrationBuilder.CreateIndex(
                name: "IX_InitialMarketCatalogueRequests_BrokerEnvironmentId_RequestId",
                table: "InitialMarketCatalogueRequests",
                columns: new[] { "BrokerEnvironmentId", "RequestId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InitialMarketCatalogueRequests");
        }
    }
}
