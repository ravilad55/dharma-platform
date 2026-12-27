using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dharma.Infrastructure.Persistence.Migrations
{
    /// <summary>Menus of food outlets (doc 30): six new tables. No existing table is changed.</summary>
    public partial class AddFoodMenus : Migration
    {
        private static readonly string[] IdOutletIdColumns = ["Id", "OutletId"];
        private static readonly string[] ItemIdSortOrderColumns = ["ItemId", "SortOrder"];
        private static readonly string[] GroupIdSortOrderColumns = ["GroupId", "SortOrder"];
        private static readonly string[] OutletIdNameKeyColumns = ["OutletId", "NameKey"];
        private static readonly string[] CategoryIdNameKeyColumns = ["CategoryId", "NameKey"];
        private static readonly string[] CategoryIdOutletIdColumns = ["CategoryId", "OutletId"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "food_menus",
                columns: table => new
                {
                    OutletId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Status = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Version = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_menus", x => x.OutletId);
                    table.CheckConstraint("CK_food_menus_status", "CAST(`Status` AS BINARY) IN ('Draft', 'Published')");
                    table.CheckConstraint("CK_food_menus_version", "`Version` >= 1");
                    table.ForeignKey(
                        name: "FK_food_menus_food_outlets_OutletId",
                        column: x => x.OutletId,
                        principalTable: "food_outlets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "food_menu_categories",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    OutletId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Description = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    IsActive = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    DeletedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    NameKey = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true, computedColumnSql: "IF(`DeletedAtUtc` IS NULL, `Name`, NULL)", stored: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Version = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_menu_categories", x => x.Id);
                    table.UniqueConstraint("AK_food_menu_categories_Id_OutletId", x => new { x.Id, x.OutletId });
                    table.CheckConstraint("CK_food_menu_categories_name", "TRIM(`Name`) <> ''");
                    table.CheckConstraint("CK_food_menu_categories_order", "`SortOrder` >= 0");
                    table.CheckConstraint("CK_food_menu_categories_version", "`Version` >= 1");
                    table.ForeignKey(
                        name: "FK_food_menu_categories_food_menus_OutletId",
                        column: x => x.OutletId,
                        principalTable: "food_menus",
                        principalColumn: "OutletId",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "food_menu_items",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    OutletId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CategoryId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Name = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Description = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DietaryMark = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DietaryConfirmedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    DietaryConfirmedByUserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ImageKey = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    IsActive = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    SoldOutAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    DeletedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    NameKey = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: true, computedColumnSql: "IF(`DeletedAtUtc` IS NULL, `Name`, NULL)", stored: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Version = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    AvailabilityVersion = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_menu_items", x => x.Id);
                    table.CheckConstraint("CK_food_menu_items_dietary", "CAST(`DietaryMark` AS BINARY) = 'vegetarian'");
                    table.CheckConstraint("CK_food_menu_items_name", "TRIM(`Name`) <> ''");
                    table.CheckConstraint("CK_food_menu_items_order", "`SortOrder` >= 0");
                    table.CheckConstraint("CK_food_menu_items_versions", "`Version` >= 1 AND `AvailabilityVersion` >= 1");
                    table.ForeignKey(
                        name: "FK_food_menu_items_food_menu_categories_Category",
                        columns: x => new { x.CategoryId, x.OutletId },
                        principalTable: "food_menu_categories",
                        principalColumns: IdOutletIdColumns,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_food_menu_items_users_DietaryConfirmedByUserId",
                        column: x => x.DietaryConfirmedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "food_addon_groups",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ItemId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    MinChoices = table.Column<int>(type: "int", nullable: false),
                    MaxChoices = table.Column<int>(type: "int", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    DeletedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_addon_groups", x => x.Id);
                    table.CheckConstraint("CK_food_addon_groups_choices", "`MinChoices` >= 0 AND `MinChoices` <= `MaxChoices` AND `MaxChoices` BETWEEN 1 AND 30");
                    table.CheckConstraint("CK_food_addon_groups_name", "TRIM(`Name`) <> ''");
                    table.CheckConstraint("CK_food_addon_groups_order", "`SortOrder` >= 0");
                    table.ForeignKey(
                        name: "FK_food_addon_groups_food_menu_items_ItemId",
                        column: x => x.ItemId,
                        principalTable: "food_menu_items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "food_item_variants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ItemId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Name = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PriceMinor = table.Column<long>(type: "bigint", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    SoldOutAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    DeletedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    SinglePriceKey = table.Column<Guid>(type: "char(36)", nullable: true, computedColumnSql: "IF(`Name` IS NULL AND `DeletedAtUtc` IS NULL, `ItemId`, NULL)", stored: true, collation: "ascii_general_ci"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_item_variants", x => x.Id);
                    table.CheckConstraint("CK_food_item_variants_name", "`Name` IS NULL OR TRIM(`Name`) <> ''");
                    table.CheckConstraint("CK_food_item_variants_order", "`SortOrder` >= 0");
                    table.CheckConstraint("CK_food_item_variants_price", "`PriceMinor` BETWEEN 1 AND 10000000");
                    table.ForeignKey(
                        name: "FK_food_item_variants_food_menu_items_ItemId",
                        column: x => x.ItemId,
                        principalTable: "food_menu_items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "food_addons",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    GroupId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DietaryMark = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PriceMinor = table.Column<long>(type: "bigint", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    SoldOutAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    DeletedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_addons", x => x.Id);
                    table.CheckConstraint("CK_food_addons_dietary", "CAST(`DietaryMark` AS BINARY) = 'vegetarian'");
                    table.CheckConstraint("CK_food_addons_name", "TRIM(`Name`) <> ''");
                    table.CheckConstraint("CK_food_addons_order", "`SortOrder` >= 0");
                    table.CheckConstraint("CK_food_addons_price", "`PriceMinor` BETWEEN 0 AND 10000000");
                    table.ForeignKey(
                        name: "FK_food_addons_food_addon_groups_GroupId",
                        column: x => x.GroupId,
                        principalTable: "food_addon_groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_food_addon_groups_ItemId_SortOrder",
                table: "food_addon_groups",
                columns: ItemIdSortOrderColumns);

            migrationBuilder.CreateIndex(
                name: "IX_food_addons_GroupId_SortOrder",
                table: "food_addons",
                columns: GroupIdSortOrderColumns);

            migrationBuilder.CreateIndex(
                name: "IX_food_item_variants_ItemId_SortOrder",
                table: "food_item_variants",
                columns: ItemIdSortOrderColumns);

            migrationBuilder.CreateIndex(
                name: "IX_food_item_variants_SinglePriceKey",
                table: "food_item_variants",
                column: "SinglePriceKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_food_menu_categories_OutletId_NameKey",
                table: "food_menu_categories",
                columns: OutletIdNameKeyColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_food_menu_items_CategoryId_NameKey",
                table: "food_menu_items",
                columns: CategoryIdNameKeyColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_food_menu_items_CategoryId_OutletId",
                table: "food_menu_items",
                columns: CategoryIdOutletIdColumns);

            migrationBuilder.CreateIndex(
                name: "IX_food_menu_items_DietaryConfirmedByUserId",
                table: "food_menu_items",
                column: "DietaryConfirmedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_food_menu_items_OutletId",
                table: "food_menu_items",
                column: "OutletId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Menus are never deleted by going back: correct such a database with a new migration. Every other record needs a menu, so counting
            // menus is enough. Stop both APIs first, because the guard sees only the moment it runs.
            MigrationGuard.RefuseIfAny(migrationBuilder, "food_menu_guard", "Refused_food_menu_data_exists", "(SELECT COUNT(*) FROM `food_menus`)");

            migrationBuilder.DropTable(
                name: "food_addons");

            migrationBuilder.DropTable(
                name: "food_item_variants");

            migrationBuilder.DropTable(
                name: "food_addon_groups");

            migrationBuilder.DropTable(
                name: "food_menu_items");

            migrationBuilder.DropTable(
                name: "food_menu_categories");

            migrationBuilder.DropTable(
                name: "food_menus");
        }
    }
}
