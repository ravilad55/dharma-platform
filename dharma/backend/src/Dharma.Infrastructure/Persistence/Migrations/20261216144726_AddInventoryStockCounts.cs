using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dharma.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Inventory step 2: one append-only row per successful stock count, with the request key that protects it against
    /// duplicates. A count without a difference writes no movement, so the ledger cannot keep that key.
    /// <list type="bullet">
    /// <item>One new, empty table, and one additional unique key on <c>inventory_movements</c>. The new table refers to that
    /// key, so that a count can only be linked to a movement of its own product and shop. The key starts with the primary key
    /// <c>Id</c>, so no existing row can violate it. No row, column or existing key changes.</item>
    /// <item>Load the updated <c>scripts/db/runtime-user-grants.sql</c> afterwards and call its procedure. A procedure
    /// installed from an older version of that file would let the runtime user change the counts.</item>
    /// <item>Down drops the table and that key. Once counts have been recorded, that would delete them and their request keys,
    /// and a repeated request would be applied again: correct forwards instead.</item>
    /// </list>
    /// </summary>
    public partial class AddInventoryStockCounts : Migration
    {
        private static readonly string[] MovementKeyColumns = ["Id", "ProductId", "ShopId"];
        private static readonly string[] MovementReferenceColumns = ["MovementId", "ProductId", "ShopId"];
        private static readonly string[] ProductIdRequestKeyColumns = ["ProductId", "RequestKey"];
        private static readonly string[] ShopIdOccurredAtUtcColumns = ["ShopId", "OccurredAtUtc"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "AK_inventory_movements_Id_ProductId_ShopId",
                table: "inventory_movements",
                columns: MovementKeyColumns);

            migrationBuilder.CreateTable(
                name: "inventory_stock_counts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ProductId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ShopId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    MovementId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    ExpectedQuantity = table.Column<int>(type: "int", nullable: false),
                    CountedQuantity = table.Column<int>(type: "int", nullable: false),
                    ReservedQuantity = table.Column<int>(type: "int", nullable: false),
                    ResultVersionUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    Note = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActorType = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActorUserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    RequestKey = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: false, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RequestFingerprint = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CorrelationId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    OccurredAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_inventory_stock_counts", x => x.Id);
                    table.CheckConstraint("CK_inventory_stock_counts_MovementOnlyForDifference", "(`MovementId` IS NULL) = (`CountedQuantity` = `ExpectedQuantity`)");
                    table.CheckConstraint("CK_inventory_stock_counts_Quantities", "`ExpectedQuantity` >= 0 AND `CountedQuantity` >= 0 AND `ReservedQuantity` >= 0 AND `ReservedQuantity` <= `ExpectedQuantity` AND `ReservedQuantity` <= `CountedQuantity`");
                    table.ForeignKey(
                        name: "FK_inventory_stock_counts_inventory_items_ProductId",
                        column: x => x.ProductId,
                        principalTable: "inventory_items",
                        principalColumn: "ProductId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_inventory_stock_counts_inventory_movements_Movement",
                        columns: x => new { x.MovementId, x.ProductId, x.ShopId },
                        principalTable: "inventory_movements",
                        principalColumns: MovementKeyColumns,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_inventory_stock_counts_pooja_shops_ShopId",
                        column: x => x.ShopId,
                        principalTable: "pooja_shops",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_inventory_stock_counts_MovementId",
                table: "inventory_stock_counts",
                column: "MovementId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_inventory_stock_counts_MovementId_ProductId_ShopId",
                table: "inventory_stock_counts",
                columns: MovementReferenceColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_inventory_stock_counts_ProductId_RequestKey",
                table: "inventory_stock_counts",
                columns: ProductIdRequestKeyColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_inventory_stock_counts_ShopId_OccurredAtUtc",
                table: "inventory_stock_counts",
                columns: ShopIdOccurredAtUtcColumns);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "inventory_stock_counts");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_inventory_movements_Id_ProductId_ShopId",
                table: "inventory_movements");
        }
    }
}
