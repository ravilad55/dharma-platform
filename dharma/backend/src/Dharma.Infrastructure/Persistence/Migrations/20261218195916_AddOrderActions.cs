using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dharma.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderActions : Migration
    {
        private static readonly string[] OrderOccurredColumns = ["OrderId", "OccurredAtUtc"];
        private static readonly string[] OrderRequestKeyColumns = ["OrderId", "RequestKey"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "Version",
                table: "orders",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.CreateTable(
                name: "order_action_requests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    OrderId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Operation = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RequestKey = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: false, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RequestFingerprint = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActorType = table.Column<string>(type: "varchar(10)", maxLength: 10, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActorUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    FromStatus = table.Column<int>(type: "int", nullable: false),
                    ToStatus = table.Column<int>(type: "int", nullable: false),
                    ResultVersion = table.Column<long>(type: "bigint", nullable: false),
                    StatusHistoryId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    ReasonCode = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Note = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CorrelationId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    OccurredAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_order_action_requests", x => x.Id);
                    table.CheckConstraint("CK_order_action_requests_actor", "CAST(`ActorType` AS BINARY) IN ('Admin', 'Partner', 'Customer', 'System') AND (`ActorUserId` IS NULL) = (CAST(`ActorType` AS BINARY) = 'System')");
                    table.CheckConstraint("CK_order_action_requests_history", "(`StatusHistoryId` IS NULL) = (`FromStatus` = `ToStatus`)");
                    table.CheckConstraint("CK_order_action_requests_operation", "CAST(`Operation` AS BINARY) IN ('confirm', 'start_processing', 'ready', 'cancel')");
                    table.CheckConstraint("CK_order_action_requests_version", "`ResultVersion` >= 1");
                    table.ForeignKey(
                        name: "FK_order_action_requests_order_status_history_StatusHistoryId",
                        column: x => x.StatusHistoryId,
                        principalTable: "order_status_history",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_order_action_requests_orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddCheckConstraint(
                name: "CK_orders_version_positive",
                table: "orders",
                sql: "`Version` >= 1");

            migrationBuilder.CreateIndex(
                name: "IX_order_action_requests_OrderId_OccurredAtUtc",
                table: "order_action_requests",
                columns: OrderOccurredColumns);

            migrationBuilder.CreateIndex(
                name: "IX_order_action_requests_OrderId_RequestKey",
                table: "order_action_requests",
                columns: OrderRequestKeyColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_order_action_requests_StatusHistoryId",
                table: "order_action_requests",
                column: "StatusHistoryId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Recorded order actions are history (who did what, and the keys of repeated requests). Down never deletes them: it is
            // refused while there is one, before anything has changed. Stop both APIs first.
            MigrationGuard.RefuseIfAny(migrationBuilder, "stage_a_guard", "Refused_recorded_order_actions_exist",
                "(SELECT COUNT(*) FROM `order_action_requests`)");

            migrationBuilder.DropTable(
                name: "order_action_requests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_orders_version_positive",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "orders");
        }
    }
}
