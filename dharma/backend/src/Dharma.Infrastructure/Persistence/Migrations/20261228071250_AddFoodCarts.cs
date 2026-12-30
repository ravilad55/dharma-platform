using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dharma.Infrastructure.Persistence.Migrations
{
    /// <summary>The food cart of customers (doc 32): three new tables. No existing table is changed, and the cart of Pooja Samagri is not touched.</summary>
    public partial class AddFoodCarts : Migration
    {
        private static readonly string[] CartIdChoiceKeyColumns = ["CartId", "ChoiceKey"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "food_carts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CustomerId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    OutletId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    Version = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    LastActivityAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_carts", x => x.Id);
                    table.CheckConstraint("CK_food_carts_version", "`Version` >= 1");
                    table.ForeignKey(
                        name: "FK_food_carts_food_outlets_OutletId",
                        column: x => x.OutletId,
                        principalTable: "food_outlets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_food_carts_users_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "food_cart_items",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CartId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ItemId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    VariantId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ChoiceKey = table.Column<string>(type: "char(64)", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    AddedUnitPriceMinor = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_cart_items", x => x.Id);
                    table.CheckConstraint("CK_food_cart_items_price", "`AddedUnitPriceMinor` >= 1");
                    table.CheckConstraint("CK_food_cart_items_quantity", "`Quantity` BETWEEN 1 AND 99");
                    table.ForeignKey(
                        name: "FK_food_cart_items_food_carts_CartId",
                        column: x => x.CartId,
                        principalTable: "food_carts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_food_cart_items_food_item_variants_VariantId",
                        column: x => x.VariantId,
                        principalTable: "food_item_variants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_food_cart_items_food_menu_items_ItemId",
                        column: x => x.ItemId,
                        principalTable: "food_menu_items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "food_cart_item_addons",
                columns: table => new
                {
                    CartItemId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    AddOnId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_cart_item_addons", x => new { x.CartItemId, x.AddOnId });
                    table.ForeignKey(
                        name: "FK_food_cart_item_addons_food_addons_AddOnId",
                        column: x => x.AddOnId,
                        principalTable: "food_addons",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_food_cart_item_addons_food_cart_items_CartItemId",
                        column: x => x.CartItemId,
                        principalTable: "food_cart_items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_food_cart_item_addons_AddOnId",
                table: "food_cart_item_addons",
                column: "AddOnId");

            migrationBuilder.CreateIndex(
                name: "IX_food_cart_items_CartId_ChoiceKey",
                table: "food_cart_items",
                columns: CartIdChoiceKeyColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_food_cart_items_ItemId",
                table: "food_cart_items",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_food_cart_items_VariantId",
                table: "food_cart_items",
                column: "VariantId");

            migrationBuilder.CreateIndex(
                name: "IX_food_carts_CustomerId",
                table: "food_carts",
                column: "CustomerId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_food_carts_OutletId",
                table: "food_carts",
                column: "OutletId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Carts of customers are never deleted by going back: correct such a database with a new migration. Stop both APIs first, because the guard sees
            // only the moment it runs.
            MigrationGuard.RefuseIfAny(migrationBuilder, "food_cart_guard", "Refused_food_cart_data_exists", "(SELECT COUNT(*) FROM `food_carts`)");

            migrationBuilder.DropTable(
                name: "food_cart_item_addons");

            migrationBuilder.DropTable(
                name: "food_cart_items");

            migrationBuilder.DropTable(
                name: "food_carts");
        }
    }
}
