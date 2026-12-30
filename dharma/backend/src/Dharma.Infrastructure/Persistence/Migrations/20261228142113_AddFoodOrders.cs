using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dharma.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Orders for food (doc 34): five new tables, and the time at which a quote was used. The order and payment tables of Pooja Samagri are not touched.
    /// </summary>
    public partial class AddFoodOrders : Migration
    {
        private static readonly string[] OutletAndBusiness = ["Id", "OrganizationId"];
        private static readonly string[] OrderIdPositionColumns = ["OrderId", "Position"];
        private static readonly string[] CustomerIdIdempotencyKeyColumns = ["CustomerId", "IdempotencyKey"];
        private static readonly string[] OutletIdBusinessIdColumns = ["OutletId", "BusinessId"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ConsumedAtUtc",
                table: "food_quotes",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "food_orders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Reference = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CustomerId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    BusinessId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    OutletId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    OutletName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    OutletKind = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    QuoteId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CartVersion = table.Column<long>(type: "bigint", nullable: false),
                    Fulfilment = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Status = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PaymentMethod = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PaymentStatus = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Currency = table.Column<string>(type: "char(3)", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ItemsMinor = table.Column<long>(type: "bigint", nullable: false),
                    AddOnsMinor = table.Column<long>(type: "bigint", nullable: false),
                    DeliveryFeeMinor = table.Column<long>(type: "bigint", nullable: false),
                    TaxMode = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AddedTaxMinor = table.Column<long>(type: "bigint", nullable: false),
                    TaxComponents = table.Column<string>(type: "json", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TotalMinor = table.Column<long>(type: "bigint", nullable: false),
                    CollectionLine1 = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CollectionLine2 = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CollectionPostalCode = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CollectionInstructions = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    IdempotencyKey = table.Column<string>(type: "varchar(250)", maxLength: 250, nullable: false, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Version = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_orders", x => x.Id);
                    table.CheckConstraint("CK_food_orders_amounts", "`ItemsMinor` >= 1 AND `AddOnsMinor` >= 0 AND `AddOnsMinor` < `ItemsMinor` AND `DeliveryFeeMinor` >= 0 AND `AddedTaxMinor` >= 0 AND `TotalMinor` = `ItemsMinor` + `DeliveryFeeMinor` + `AddedTaxMinor` AND (CAST(`Fulfilment` AS BINARY) = 'Delivery' OR `DeliveryFeeMinor` = 0) AND CAST(`Currency` AS BINARY) = 'INR'");
                    table.CheckConstraint("CK_food_orders_codes", "CAST(`OutletKind` AS BINARY) IN ('Restaurant', 'CloudKitchen') AND CAST(`Fulfilment` AS BINARY) IN ('Takeaway', 'Delivery') AND CAST(`Status` AS BINARY) IN ('PendingPayment', 'Placed') AND CAST(`PaymentMethod` AS BINARY) IN ('Cod', 'Online') AND CAST(`PaymentStatus` AS BINARY) = 'Pending'");
                    table.CheckConstraint("CK_food_orders_collection", "(CAST(`Fulfilment` AS BINARY) = 'Takeaway' OR (`CollectionLine1` IS NULL AND `CollectionInstructions` IS NULL)) AND (CAST(`OutletKind` AS BINARY) = 'Restaurant' OR `CollectionLine1` IS NULL) AND (`CollectionLine1` IS NULL) = (`CollectionPostalCode` IS NULL) AND (`CollectionLine1` IS NOT NULL OR `CollectionLine2` IS NULL)");
                    table.CheckConstraint("CK_food_orders_payment", "(CAST(`Status` AS BINARY) = 'PendingPayment') = (CAST(`PaymentMethod` AS BINARY) = 'Online' AND CAST(`PaymentStatus` AS BINARY) = 'Pending')");
                    table.CheckConstraint("CK_food_orders_version", "`Version` >= 1");
                    table.ForeignKey(
                        name: "FK_food_orders_food_outlets_OutletId_BusinessId",
                        columns: x => new { x.OutletId, x.BusinessId },
                        principalTable: "food_outlets",
                        principalColumns: OutletAndBusiness,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_food_orders_users_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "food_order_contacts",
                columns: table => new
                {
                    OrderId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ContactName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ContactPhone = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AddressLine1 = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AddressLine2 = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    City = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    State = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PostalCode = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Country = table.Column<string>(type: "varchar(2)", maxLength: 2, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_order_contacts", x => x.OrderId);
                    table.CheckConstraint("CK_food_order_contacts_address", "(`AddressLine1` IS NULL AND `AddressLine2` IS NULL AND `City` IS NULL AND `State` IS NULL AND `PostalCode` IS NULL AND `Country` IS NULL) OR (`ContactName` IS NOT NULL AND `AddressLine1` IS NOT NULL AND `City` IS NOT NULL AND `State` IS NOT NULL AND `PostalCode` IS NOT NULL AND `Country` IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_food_order_contacts_food_orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "food_orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "food_order_events",
                columns: table => new
                {
                    OrderId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    FromStatus = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ToStatus = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActorType = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActorUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    Reason = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CorrelationId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_order_events", x => new { x.OrderId, x.Sequence });
                    table.CheckConstraint("CK_food_order_events_codes", "(`FromStatus` IS NULL OR CAST(`FromStatus` AS BINARY) IN ('PendingPayment', 'Placed')) AND CAST(`ToStatus` AS BINARY) IN ('PendingPayment', 'Placed') AND CAST(`ActorType` AS BINARY) = 'Customer' AND `ActorUserId` IS NOT NULL");
                    table.CheckConstraint("CK_food_order_events_sequence", "`Sequence` >= 1 AND (`Sequence` = 1) = (`FromStatus` IS NULL)");
                    table.ForeignKey(
                        name: "FK_food_order_events_food_orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "food_orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_food_order_events_users_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "food_order_items",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    OrderId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Position = table.Column<int>(type: "int", nullable: false),
                    ItemId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ItemName = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    VariantId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    SizeName = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    BasePriceMinor = table.Column<long>(type: "bigint", nullable: false),
                    AddOnsMinor = table.Column<long>(type: "bigint", nullable: false),
                    UnitPriceMinor = table.Column<long>(type: "bigint", nullable: false),
                    LineTotalMinor = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_order_items", x => x.Id);
                    table.CheckConstraint("CK_food_order_items_amounts", "`BasePriceMinor` >= 1 AND `AddOnsMinor` >= 0 AND `UnitPriceMinor` = `BasePriceMinor` + `AddOnsMinor` AND `LineTotalMinor` = `UnitPriceMinor` * `Quantity`");
                    table.CheckConstraint("CK_food_order_items_quantity", "`Quantity` BETWEEN 1 AND 99 AND `Position` >= 1");
                    table.ForeignKey(
                        name: "FK_food_order_items_food_orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "food_orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "food_order_item_addons",
                columns: table => new
                {
                    OrderItemId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    AddOnId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    AddOnName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    GroupId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    GroupName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    PriceMinor = table.Column<long>(type: "bigint", nullable: false),
                    TotalMinor = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_order_item_addons", x => new { x.OrderItemId, x.AddOnId });
                    table.CheckConstraint("CK_food_order_item_addons_amounts", "`Quantity` BETWEEN 1 AND 99 AND `PriceMinor` >= 0 AND `TotalMinor` = `PriceMinor` * `Quantity`");
                    table.ForeignKey(
                        name: "FK_food_order_item_addons_food_order_items_OrderItemId",
                        column: x => x.OrderItemId,
                        principalTable: "food_order_items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_food_order_events_ActorUserId",
                table: "food_order_events",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_food_order_items_OrderId_Position",
                table: "food_order_items",
                columns: OrderIdPositionColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_food_orders_CustomerId_IdempotencyKey",
                table: "food_orders",
                columns: CustomerIdIdempotencyKeyColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_food_orders_OutletId_BusinessId",
                table: "food_orders",
                columns: OutletIdBusinessIdColumns);

            migrationBuilder.CreateIndex(
                name: "IX_food_orders_QuoteId",
                table: "food_orders",
                column: "QuoteId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_food_orders_Reference",
                table: "food_orders",
                column: "Reference",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Going back would destroy orders: correct such a database with a new migration. Stop both APIs first, because the guard sees only the moment it runs.
            MigrationGuard.RefuseIfAny(migrationBuilder, "food_orders_guard", "Refused_food_orders_exist", "(SELECT COUNT(*) FROM `food_orders`)");

            migrationBuilder.DropTable(
                name: "food_order_contacts");

            migrationBuilder.DropTable(
                name: "food_order_events");

            migrationBuilder.DropTable(
                name: "food_order_item_addons");

            migrationBuilder.DropTable(
                name: "food_order_items");

            migrationBuilder.DropTable(
                name: "food_orders");

            migrationBuilder.DropColumn(
                name: "ConsumedAtUtc",
                table: "food_quotes");
        }
    }
}
