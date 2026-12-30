using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dharma.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Online payments of food orders and cash of outlets (doc 35): three new tables, two columns of the outlets and three of the food orders. Three check constraints are replaced by
    /// wider ones, because an order now knows more states. No row is lost, and nothing of Pooja Samagri is touched.
    /// </summary>
    public partial class AddFoodPayments : Migration
    {
        private static readonly string[] OrderIdNumberColumns = ["OrderId", "Number"];
        private static readonly string[] ProviderGatewayOrderIdColumns = ["Provider", "GatewayOrderId"];
        private static readonly string[] ProviderGatewayPaymentIdColumns = ["Provider", "GatewayPaymentId"];
        private static readonly string[] ProviderEventIdColumns = ["Provider", "EventId"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_food_orders_codes",
                table: "food_orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_food_orders_payment",
                table: "food_orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_food_order_events_codes",
                table: "food_order_events");

            migrationBuilder.AddColumn<bool>(
                name: "CashEnabled",
                table: "food_outlets",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "CashMaximumMinor",
                table: "food_outlets",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NextPaymentCheckAtUtc",
                table: "food_orders",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PaymentDueAtUtc",
                table: "food_orders",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "PaymentNeedsReview",
                table: "food_orders",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            // Online orders of phase 4C could never be paid. They get the window that they would have had, so the worker ends them.
            migrationBuilder.Sql("UPDATE `food_orders` SET `PaymentDueAtUtc` = DATE_ADD(`CreatedAtUtc`, INTERVAL 10 MINUTE), `NextPaymentCheckAtUtc` = DATE_ADD(`CreatedAtUtc`, INTERVAL 10 MINUTE) WHERE `PaymentMethod` = 'Online';");

            migrationBuilder.CreateTable(
                name: "food_payment_attempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    OrderId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Number = table.Column<int>(type: "int", nullable: false),
                    Provider = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Status = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AmountMinor = table.Column<long>(type: "bigint", nullable: false),
                    Currency = table.Column<string>(type: "char(3)", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    GatewayOrderId = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    GatewayPaymentId = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    FailureCode = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PaidAmountMinor = table.Column<long>(type: "bigint", nullable: true),
                    PaidCurrency = table.Column<string>(type: "char(3)", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PaidAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    ReviewReason = table.Column<string>(type: "varchar(40)", maxLength: 40, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ReviewSinceUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    CheckedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_payment_attempts", x => x.Id);
                    table.CheckConstraint("CK_food_payment_attempts_codes", "CAST(`Status` AS BINARY) IN ('Pending', 'Initiated', 'Succeeded', 'Failed', 'Cancelled', 'RefundPending', 'Refunded') AND `Provider` <> ''");
                    table.CheckConstraint("CK_food_payment_attempts_open", "CAST(`Status` AS BINARY) <> 'Initiated' OR `GatewayOrderId` IS NOT NULL");
                    table.CheckConstraint("CK_food_payment_attempts_paid", "(CAST(`Status` AS BINARY) IN ('Succeeded', 'RefundPending', 'Refunded')) = (`PaidAtUtc` IS NOT NULL) AND (`PaidAtUtc` IS NULL) = (`PaidAmountMinor` IS NULL) AND (`PaidAtUtc` IS NULL) = (`PaidCurrency` IS NULL) AND (`PaidAtUtc` IS NULL) = (`GatewayPaymentId` IS NULL) AND (`PaidAtUtc` IS NULL OR (`GatewayOrderId` IS NOT NULL AND `PaidAmountMinor` >= 1))");
                    table.CheckConstraint("CK_food_payment_attempts_request", "`Number` BETWEEN 1 AND 5 AND `AmountMinor` >= 1 AND CAST(`Currency` AS BINARY) = 'INR'");
                    table.CheckConstraint("CK_food_payment_attempts_review", "(`ReviewReason` IS NULL) = (`ReviewSinceUtc` IS NULL) AND (`ReviewReason` IS NULL OR `PaidAtUtc` IS NOT NULL) AND (`ReviewReason` IS NULL OR CAST(`ReviewReason` AS BINARY) IN ('paid_late', 'paid_twice', 'wrong_amount', 'outlet_unavailable', 'account_inactive'))");
                    table.ForeignKey(
                        name: "FK_food_payment_attempts_food_orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "food_orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "food_payment_events",
                columns: table => new
                {
                    AttemptId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    FromStatus = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ToStatus = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Source = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Reason = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CorrelationId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_payment_events", x => new { x.AttemptId, x.Sequence });
                    table.CheckConstraint("CK_food_payment_events_codes", "(`FromStatus` IS NULL OR CAST(`FromStatus` AS BINARY) IN ('Pending', 'Initiated', 'Succeeded', 'Failed', 'Cancelled', 'RefundPending', 'Refunded')) AND CAST(`ToStatus` AS BINARY) IN ('Pending', 'Initiated', 'Succeeded', 'Failed', 'Cancelled', 'RefundPending', 'Refunded') AND CAST(`Source` AS BINARY) IN ('Customer', 'Provider', 'System')");
                    table.CheckConstraint("CK_food_payment_events_sequence", "`Sequence` >= 1 AND (`Sequence` = 1) = (`FromStatus` IS NULL)");
                    table.ForeignKey(
                        name: "FK_food_payment_events_food_payment_attempts_AttemptId",
                        column: x => x.AttemptId,
                        principalTable: "food_payment_attempts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "food_payment_notifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Provider = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    EventId = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Kind = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AttemptId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    PayloadHash = table.Column<string>(type: "char(64)", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    OccurredAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    ReceivedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_payment_notifications", x => x.Id);
                    table.CheckConstraint("CK_food_payment_notifications_values", "`Provider` <> '' AND `EventId` <> '' AND REGEXP_LIKE(`PayloadHash`, '^[0-9A-F]{64}$', 'c')");
                    table.ForeignKey(
                        name: "FK_food_payment_notifications_food_payment_attempts_AttemptId",
                        column: x => x.AttemptId,
                        principalTable: "food_payment_attempts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddCheckConstraint(
                name: "CK_food_outlets_cash",
                table: "food_outlets",
                sql: "`CashMaximumMinor` IS NULL OR `CashMaximumMinor` BETWEEN 1 AND 5000000");

            migrationBuilder.CreateIndex(
                name: "IX_food_orders_NextPaymentCheckAtUtc",
                table: "food_orders",
                column: "NextPaymentCheckAtUtc");

            migrationBuilder.AddCheckConstraint(
                name: "CK_food_orders_codes",
                table: "food_orders",
                sql: "CAST(`OutletKind` AS BINARY) IN ('Restaurant', 'CloudKitchen') AND CAST(`Fulfilment` AS BINARY) IN ('Takeaway', 'Delivery') AND CAST(`Status` AS BINARY) IN ('PendingPayment', 'Placed', 'Expired', 'Cancelled') AND CAST(`PaymentMethod` AS BINARY) IN ('Cod', 'Online')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_food_orders_payment",
                table: "food_orders",
                sql: "(CAST(`PaymentMethod` AS BINARY) = 'Cod' AND CAST(`Status` AS BINARY) = 'Placed' AND CAST(`PaymentStatus` AS BINARY) = 'Pending') OR (CAST(`PaymentMethod` AS BINARY) = 'Online' AND ((CAST(`Status` AS BINARY) = 'PendingPayment' AND CAST(`PaymentStatus` AS BINARY) IN ('Pending', 'Initiated', 'Failed')) OR (CAST(`Status` AS BINARY) IN ('Placed', 'Cancelled') AND CAST(`PaymentStatus` AS BINARY) IN ('Succeeded', 'RefundPending', 'Refunded')) OR (CAST(`Status` AS BINARY) = 'Expired' AND CAST(`PaymentStatus` AS BINARY) IN ('Cancelled', 'Succeeded', 'RefundPending', 'Refunded'))))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_food_orders_payment_time",
                table: "food_orders",
                sql: "(CAST(`PaymentMethod` AS BINARY) = 'Online') = (`PaymentDueAtUtc` IS NOT NULL) AND (CAST(`PaymentMethod` AS BINARY) = 'Online' OR (`NextPaymentCheckAtUtc` IS NULL AND NOT `PaymentNeedsReview`)) AND (CAST(`Status` AS BINARY) <> 'PendingPayment' OR `NextPaymentCheckAtUtc` IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_food_order_events_codes",
                table: "food_order_events",
                sql: "(`FromStatus` IS NULL OR CAST(`FromStatus` AS BINARY) IN ('PendingPayment', 'Placed', 'Expired', 'Cancelled')) AND CAST(`ToStatus` AS BINARY) IN ('PendingPayment', 'Placed', 'Expired', 'Cancelled') AND CAST(`ActorType` AS BINARY) IN ('Customer', 'System') AND (CAST(`ActorType` AS BINARY) = 'Customer') = (`ActorUserId` IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_food_payment_attempts_OrderId_Number",
                table: "food_payment_attempts",
                columns: OrderIdNumberColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_food_payment_attempts_Provider_GatewayOrderId",
                table: "food_payment_attempts",
                columns: ProviderGatewayOrderIdColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_food_payment_attempts_Provider_GatewayPaymentId",
                table: "food_payment_attempts",
                columns: ProviderGatewayPaymentIdColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_food_payment_attempts_ReviewSinceUtc",
                table: "food_payment_attempts",
                column: "ReviewSinceUtc");

            migrationBuilder.CreateIndex(
                name: "IX_food_payment_notifications_AttemptId",
                table: "food_payment_notifications",
                column: "AttemptId");

            migrationBuilder.CreateIndex(
                name: "IX_food_payment_notifications_Provider_EventId",
                table: "food_payment_notifications",
                columns: ProviderEventIdColumns,
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Going back would destroy payment records and what outlets have decided about cash: correct such a database with a new migration. Stop both APIs first.
            MigrationGuard.RefuseIfAny(migrationBuilder, "food_payments_guard", "Refused_food_payments_exist", "(SELECT COUNT(*) FROM `food_payment_attempts`) + (SELECT COUNT(*) FROM `food_payment_notifications`) " +
                "+ (SELECT COUNT(*) FROM `food_orders` WHERE `Status` NOT IN ('PendingPayment', 'Placed') OR `PaymentStatus` <> 'Pending') + (SELECT COUNT(*) FROM `food_outlets` WHERE `CashEnabled` OR `CashMaximumMinor` IS NOT NULL)");

            migrationBuilder.DropTable(
                name: "food_payment_events");

            migrationBuilder.DropTable(
                name: "food_payment_notifications");

            migrationBuilder.DropTable(
                name: "food_payment_attempts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_food_outlets_cash",
                table: "food_outlets");

            migrationBuilder.DropIndex(
                name: "IX_food_orders_NextPaymentCheckAtUtc",
                table: "food_orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_food_orders_codes",
                table: "food_orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_food_orders_payment",
                table: "food_orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_food_orders_payment_time",
                table: "food_orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_food_order_events_codes",
                table: "food_order_events");

            migrationBuilder.DropColumn(
                name: "CashEnabled",
                table: "food_outlets");

            migrationBuilder.DropColumn(
                name: "CashMaximumMinor",
                table: "food_outlets");

            migrationBuilder.DropColumn(
                name: "NextPaymentCheckAtUtc",
                table: "food_orders");

            migrationBuilder.DropColumn(
                name: "PaymentDueAtUtc",
                table: "food_orders");

            migrationBuilder.DropColumn(
                name: "PaymentNeedsReview",
                table: "food_orders");

            migrationBuilder.AddCheckConstraint(
                name: "CK_food_orders_codes",
                table: "food_orders",
                sql: "CAST(`OutletKind` AS BINARY) IN ('Restaurant', 'CloudKitchen') AND CAST(`Fulfilment` AS BINARY) IN ('Takeaway', 'Delivery') AND CAST(`Status` AS BINARY) IN ('PendingPayment', 'Placed') AND CAST(`PaymentMethod` AS BINARY) IN ('Cod', 'Online') AND CAST(`PaymentStatus` AS BINARY) = 'Pending'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_food_orders_payment",
                table: "food_orders",
                sql: "(CAST(`Status` AS BINARY) = 'PendingPayment') = (CAST(`PaymentMethod` AS BINARY) = 'Online' AND CAST(`PaymentStatus` AS BINARY) = 'Pending')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_food_order_events_codes",
                table: "food_order_events",
                sql: "(`FromStatus` IS NULL OR CAST(`FromStatus` AS BINARY) IN ('PendingPayment', 'Placed')) AND CAST(`ToStatus` AS BINARY) IN ('PendingPayment', 'Placed') AND CAST(`ActorType` AS BINARY) = 'Customer' AND `ActorUserId` IS NOT NULL");
        }
    }
}
