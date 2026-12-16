using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dharma.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Inventory step 1 (M1): the current balance per product and its append-only ledger.
    /// <list type="bullet">
    /// <item>Two new, empty tables. No existing table, row, column or index changes, and no stock is created:
    /// a product without a row in <c>inventory_items</c> is "not configured".</item>
    /// <item>Run the updated <c>scripts/db/runtime-user-grants.sql</c> afterwards. A procedure installed from an
    /// older version of that file would let the runtime user change the ledger.</item>
    /// <item>Down drops both tables. Once opening stock has been entered, that would delete the stock history:
    /// correct forwards instead.</item>
    /// </list>
    /// </summary>
    public partial class AddInventoryItemsAndMovements : Migration
    {
        private static readonly string[] ProductIdMovementNumberColumns = ["ProductId", "MovementNumber"];
        private static readonly string[] ProductIdRequestKeyRequestLineColumns = ["ProductId", "RequestKey", "RequestLine"];
        private static readonly string[] ShopIdOccurredAtUtcColumns = ["ShopId", "OccurredAtUtc"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "inventory_items",
                columns: table => new
                {
                    ProductId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    OnHandQuantity = table.Column<int>(type: "int", nullable: false),
                    ReservedQuantity = table.Column<int>(type: "int", nullable: false),
                    Unit = table.Column<string>(type: "varchar(10)", maxLength: 10, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    LowStockThreshold = table.Column<int>(type: "int", nullable: true),
                    LastMovementNumber = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_inventory_items", x => x.ProductId);
                    table.CheckConstraint("CK_inventory_items_LowStockThreshold", "`LowStockThreshold` IS NULL OR `LowStockThreshold` >= 0");
                    table.CheckConstraint("CK_inventory_items_Quantities", "`OnHandQuantity` >= 0 AND `ReservedQuantity` >= 0 AND `ReservedQuantity` <= `OnHandQuantity`");
                    table.CheckConstraint("CK_inventory_items_Unit", "CAST(`Unit` AS BINARY) = 'Piece' OR CAST(`Unit` AS BINARY) = 'Pack'");
                    table.ForeignKey(
                        name: "FK_inventory_items_products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "inventory_movements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ProductId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    MovementNumber = table.Column<int>(type: "int", nullable: false),
                    ShopId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Type = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ReasonCode = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    OnHandBefore = table.Column<int>(type: "int", nullable: false),
                    OnHandDelta = table.Column<int>(type: "int", nullable: false),
                    OnHandAfter = table.Column<int>(type: "int", nullable: false),
                    ReservedDelta = table.Column<int>(type: "int", nullable: false),
                    ReservedAfter = table.Column<int>(type: "int", nullable: false),
                    ReferenceNumber = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Note = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActorType = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActorUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    RequestKey = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: false, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RequestLine = table.Column<int>(type: "int", nullable: false),
                    RequestFingerprint = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CorrelationId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    OccurredAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_inventory_movements", x => x.Id);
                    table.CheckConstraint("CK_inventory_movements_NotEmpty", "`OnHandDelta` <> 0 OR `ReservedDelta` <> 0 OR `MovementNumber` = 1");
                    table.CheckConstraint("CK_inventory_movements_OnHandArithmetic", "`OnHandBefore` + `OnHandDelta` = `OnHandAfter`");
                    table.CheckConstraint("CK_inventory_movements_Quantities", "`OnHandBefore` >= 0 AND `OnHandAfter` >= 0 AND `ReservedAfter` >= 0 AND `ReservedAfter` <= `OnHandAfter`");
                    table.ForeignKey(
                        name: "FK_inventory_movements_inventory_items_ProductId",
                        column: x => x.ProductId,
                        principalTable: "inventory_items",
                        principalColumn: "ProductId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_inventory_movements_pooja_shops_ShopId",
                        column: x => x.ShopId,
                        principalTable: "pooja_shops",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_inventory_movements_ProductId_MovementNumber",
                table: "inventory_movements",
                columns: ProductIdMovementNumberColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_inventory_movements_ProductId_RequestKey_RequestLine",
                table: "inventory_movements",
                columns: ProductIdRequestKeyRequestLineColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_inventory_movements_ShopId_OccurredAtUtc",
                table: "inventory_movements",
                columns: ShopIdOccurredAtUtcColumns);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "inventory_movements");

            migrationBuilder.DropTable(
                name: "inventory_items");
        }
    }
}
