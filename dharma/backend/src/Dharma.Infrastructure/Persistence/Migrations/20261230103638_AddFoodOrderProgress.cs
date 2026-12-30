using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dharma.Infrastructure.Persistence.Migrations
{
    /// <summary>The way of a food order after it has reached its outlet, and what the outbox needs to hand over notices (doc 38).</summary>
    public partial class AddFoodOrderProgress : Migration
    {
        private static readonly string[] OutletIdStatusReceivedAtUtcColumns = ["OutletId", "Status", "ReceivedAtUtc"];
        private static readonly string[] StatusAcceptBeforeUtcColumns = ["Status", "AcceptBeforeUtc"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The keys of the outbox become unique. Nothing has used the table until now.
            MigrationGuard.RefuseIfAny(migrationBuilder, "outbox_keys_guard", "Refused_outbox_keys_are_repeated", "COUNT(*) - COUNT(DISTINCT `IdempotencyKey`) FROM `outbox_messages` WHERE `IdempotencyKey` IS NOT NULL");

            migrationBuilder.DropCheckConstraint(
                name: "CK_food_orders_codes",
                table: "food_orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_food_orders_payment",
                table: "food_orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_food_order_events_codes",
                table: "food_order_events");

            migrationBuilder.AddColumn<int>(
                name: "Attempts",
                table: "outbox_messages",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "LastError",
                table: "outbox_messages",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NextAttemptAtUtc",
                table: "outbox_messages",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "AcceptBeforeUtc",
                table: "food_orders",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EndReason",
                table: "food_orders",
                type: "varchar(60)",
                maxLength: 60,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "EndedAtUtc",
                table: "food_orders",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ReceivedAtUtc",
                table: "food_orders",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Note",
                table: "food_order_events",
                type: "varchar(300)",
                maxLength: 300,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            // Orders from before phase 5 have no time to accept. They get the one that they would have had, so the worker ends those that nobody has answered.
            migrationBuilder.Sql("UPDATE `food_orders` o LEFT JOIN `food_order_events` e ON e.`OrderId` = o.`Id` AND e.`ToStatus` = 'Placed' SET o.`ReceivedAtUtc` = COALESCE(e.`CreatedAtUtc`, o.`CreatedAtUtc`), " +
                "o.`AcceptBeforeUtc` = DATE_ADD(COALESCE(e.`CreatedAtUtc`, o.`CreatedAtUtc`), INTERVAL 10 MINUTE) WHERE o.`Status` = 'Placed' OR e.`OrderId` IS NOT NULL;");
            migrationBuilder.Sql("UPDATE `food_orders` o LEFT JOIN `food_order_events` e ON e.`OrderId` = o.`Id` AND e.`ToStatus` = o.`Status` SET o.`EndedAtUtc` = COALESCE(e.`CreatedAtUtc`, o.`UpdatedAtUtc`), " +
                "o.`EndReason` = LEFT(COALESCE(e.`Reason`, 'other'), 60) WHERE o.`Status` IN ('Expired', 'Cancelled');");

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_IdempotencyKey",
                table: "outbox_messages",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_NextAttemptAtUtc",
                table: "outbox_messages",
                column: "NextAttemptAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_food_orders_OutletId_Status_ReceivedAtUtc",
                table: "food_orders",
                columns: OutletIdStatusReceivedAtUtcColumns);

            migrationBuilder.CreateIndex(
                name: "IX_food_orders_Status_AcceptBeforeUtc",
                table: "food_orders",
                columns: StatusAcceptBeforeUtcColumns);

            migrationBuilder.AddCheckConstraint(
                name: "CK_food_orders_codes",
                table: "food_orders",
                sql: "CAST(`OutletKind` AS BINARY) IN ('Restaurant', 'CloudKitchen') AND CAST(`Fulfilment` AS BINARY) IN ('Takeaway', 'Delivery') AND CAST(`Status` AS BINARY) IN ('PendingPayment', 'Placed', 'Expired', 'Cancelled', 'Accepted', 'Rejected', 'Preparing', 'ReadyForPickup', 'ReadyForDispatch', 'Dispatched', 'Completed') AND CAST(`PaymentMethod` AS BINARY) IN ('Cod', 'Online')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_food_orders_end",
                table: "food_orders",
                sql: "(`EndedAtUtc` IS NOT NULL) = (CAST(`Status` AS BINARY) IN ('Rejected', 'Expired', 'Cancelled', 'Completed')) AND (`EndReason` IS NOT NULL) = (CAST(`Status` AS BINARY) IN ('Rejected', 'Expired', 'Cancelled'))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_food_orders_payment",
                table: "food_orders",
                sql: "(CAST(`PaymentMethod` AS BINARY) = 'Cod' AND CAST(`Status` AS BINARY) <> 'PendingPayment' AND CAST(`PaymentStatus` AS BINARY) = 'Pending') OR (CAST(`PaymentMethod` AS BINARY) = 'Online' AND ((CAST(`Status` AS BINARY) = 'PendingPayment' AND CAST(`PaymentStatus` AS BINARY) IN ('Pending', 'Initiated', 'Failed')) OR (CAST(`Status` AS BINARY) <> 'PendingPayment' AND CAST(`PaymentStatus` AS BINARY) IN ('Succeeded', 'RefundPending', 'Refunded')) OR (CAST(`Status` AS BINARY) = 'Expired' AND `ReceivedAtUtc` IS NULL AND CAST(`PaymentStatus` AS BINARY) = 'Cancelled')))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_food_orders_received",
                table: "food_orders",
                sql: "(`ReceivedAtUtc` IS NULL) = (`AcceptBeforeUtc` IS NULL) AND (`ReceivedAtUtc` IS NULL OR `ReceivedAtUtc` < `AcceptBeforeUtc`) AND ((`ReceivedAtUtc` IS NULL AND CAST(`PaymentMethod` AS BINARY) = 'Online' AND CAST(`Status` AS BINARY) IN ('PendingPayment', 'Expired', 'Cancelled')) OR (`ReceivedAtUtc` IS NOT NULL AND CAST(`Status` AS BINARY) <> 'PendingPayment'))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_food_orders_way",
                table: "food_orders",
                sql: "(CAST(`Fulfilment` AS BINARY) = 'Takeaway' OR CAST(`Status` AS BINARY) <> 'ReadyForPickup') AND (CAST(`Fulfilment` AS BINARY) = 'Delivery' OR CAST(`Status` AS BINARY) NOT IN ('ReadyForDispatch', 'Dispatched'))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_food_order_events_codes",
                table: "food_order_events",
                sql: "(`FromStatus` IS NULL OR CAST(`FromStatus` AS BINARY) IN ('PendingPayment', 'Placed', 'Expired', 'Cancelled', 'Accepted', 'Rejected', 'Preparing', 'ReadyForPickup', 'ReadyForDispatch', 'Dispatched', 'Completed')) AND CAST(`ToStatus` AS BINARY) IN ('PendingPayment', 'Placed', 'Expired', 'Cancelled', 'Accepted', 'Rejected', 'Preparing', 'ReadyForPickup', 'ReadyForDispatch', 'Dispatched', 'Completed') AND CAST(`ActorType` AS BINARY) IN ('Customer', 'Partner', 'System') AND (CAST(`ActorType` AS BINARY) <> 'System') = (`ActorUserId` IS NOT NULL) AND (`Note` IS NULL OR CAST(`ActorType` AS BINARY) = 'Partner')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Going back would destroy what outlets have done with orders, and notices: correct such a database with a new migration. Stop both APIs first.
            MigrationGuard.RefuseIfAny(migrationBuilder, "food_progress_guard", "Refused_food_order_progress_exists", "(SELECT COUNT(*) FROM `food_order_events` WHERE `ActorType` = 'Partner' OR `Reason` = 'not_accepted_in_time') " +
                "+ (SELECT COUNT(*) FROM `outbox_messages` WHERE `EventType` LIKE 'food.order.%')");

            migrationBuilder.DropIndex(
                name: "IX_outbox_messages_IdempotencyKey",
                table: "outbox_messages");

            migrationBuilder.DropIndex(
                name: "IX_outbox_messages_NextAttemptAtUtc",
                table: "outbox_messages");

            migrationBuilder.DropIndex(
                name: "IX_food_orders_OutletId_Status_ReceivedAtUtc",
                table: "food_orders");

            migrationBuilder.DropIndex(
                name: "IX_food_orders_Status_AcceptBeforeUtc",
                table: "food_orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_food_orders_codes",
                table: "food_orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_food_orders_end",
                table: "food_orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_food_orders_payment",
                table: "food_orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_food_orders_received",
                table: "food_orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_food_orders_way",
                table: "food_orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_food_order_events_codes",
                table: "food_order_events");

            migrationBuilder.DropColumn(
                name: "Attempts",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "LastError",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "NextAttemptAtUtc",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "AcceptBeforeUtc",
                table: "food_orders");

            migrationBuilder.DropColumn(
                name: "EndReason",
                table: "food_orders");

            migrationBuilder.DropColumn(
                name: "EndedAtUtc",
                table: "food_orders");

            migrationBuilder.DropColumn(
                name: "ReceivedAtUtc",
                table: "food_orders");

            migrationBuilder.DropColumn(
                name: "Note",
                table: "food_order_events");

            migrationBuilder.AddCheckConstraint(
                name: "CK_food_orders_codes",
                table: "food_orders",
                sql: "CAST(`OutletKind` AS BINARY) IN ('Restaurant', 'CloudKitchen') AND CAST(`Fulfilment` AS BINARY) IN ('Takeaway', 'Delivery') AND CAST(`Status` AS BINARY) IN ('PendingPayment', 'Placed', 'Expired', 'Cancelled') AND CAST(`PaymentMethod` AS BINARY) IN ('Cod', 'Online')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_food_orders_payment",
                table: "food_orders",
                sql: "(CAST(`PaymentMethod` AS BINARY) = 'Cod' AND CAST(`Status` AS BINARY) = 'Placed' AND CAST(`PaymentStatus` AS BINARY) = 'Pending') OR (CAST(`PaymentMethod` AS BINARY) = 'Online' AND ((CAST(`Status` AS BINARY) = 'PendingPayment' AND CAST(`PaymentStatus` AS BINARY) IN ('Pending', 'Initiated', 'Failed')) OR (CAST(`Status` AS BINARY) IN ('Placed', 'Cancelled') AND CAST(`PaymentStatus` AS BINARY) IN ('Succeeded', 'RefundPending', 'Refunded')) OR (CAST(`Status` AS BINARY) = 'Expired' AND CAST(`PaymentStatus` AS BINARY) IN ('Cancelled', 'Succeeded', 'RefundPending', 'Refunded'))))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_food_order_events_codes",
                table: "food_order_events",
                sql: "(`FromStatus` IS NULL OR CAST(`FromStatus` AS BINARY) IN ('PendingPayment', 'Placed', 'Expired', 'Cancelled')) AND CAST(`ToStatus` AS BINARY) IN ('PendingPayment', 'Placed', 'Expired', 'Cancelled') AND CAST(`ActorType` AS BINARY) IN ('Customer', 'System') AND (CAST(`ActorType` AS BINARY) = 'Customer') = (`ActorUserId` IS NOT NULL)");
        }
    }
}
