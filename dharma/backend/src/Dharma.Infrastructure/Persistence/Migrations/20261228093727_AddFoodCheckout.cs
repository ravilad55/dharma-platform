using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dharma.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// The checkout quote of the food cart (doc 33): three new columns of <c>food_outlets</c> that mean "none" for every outlet that exists, and one new table. The
    /// order and payment tables of Pooja Samagri are not touched.
    /// </summary>
    public partial class AddFoodCheckout : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CollectionInstructions",
                table: "food_outlets",
                type: "varchar(300)",
                maxLength: 300,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<long>(
                name: "DeliveryFeeMinor",
                table: "food_outlets",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "MinimumOrderMinor",
                table: "food_outlets",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateTable(
                name: "food_quotes",
                columns: table => new
                {
                    CustomerId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    QuoteId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    OutletId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CartVersion = table.Column<long>(type: "bigint", nullable: false),
                    Fulfilment = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AddressId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    ItemsMinor = table.Column<long>(type: "bigint", nullable: false),
                    DeliveryFeeMinor = table.Column<long>(type: "bigint", nullable: false),
                    AddedTaxMinor = table.Column<long>(type: "bigint", nullable: false),
                    TotalMinor = table.Column<long>(type: "bigint", nullable: false),
                    PreviousTotalMinor = table.Column<long>(type: "bigint", nullable: true),
                    NeedsConfirmation = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    ConfirmedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    Fingerprint = table.Column<string>(type: "char(64)", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    ExpiresAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_quotes", x => x.CustomerId);
                    table.CheckConstraint("CK_food_quotes_amounts", "`ItemsMinor` >= 1 AND `DeliveryFeeMinor` >= 0 AND `AddedTaxMinor` >= 0 AND `TotalMinor` = `ItemsMinor` + `DeliveryFeeMinor` + `AddedTaxMinor`");
                    table.CheckConstraint("CK_food_quotes_fulfilment", "CAST(`Fulfilment` AS BINARY) IN ('Takeaway', 'Delivery') AND (CAST(`Fulfilment` AS BINARY) = 'Delivery') = (`AddressId` IS NOT NULL)");
                    table.CheckConstraint("CK_food_quotes_times", "`ExpiresAtUtc` > `CreatedAtUtc`");
                    table.ForeignKey(
                        name: "FK_food_quotes_food_outlets_OutletId",
                        column: x => x.OutletId,
                        principalTable: "food_outlets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_food_quotes_users_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddCheckConstraint(
                name: "CK_food_outlets_order_terms",
                table: "food_outlets",
                sql: "`MinimumOrderMinor` BETWEEN 0 AND 1000000 AND `DeliveryFeeMinor` BETWEEN 0 AND 100000");

            migrationBuilder.CreateIndex(
                name: "IX_food_quotes_OutletId",
                table: "food_quotes",
                column: "OutletId");

            migrationBuilder.CreateIndex(
                name: "IX_food_quotes_QuoteId",
                table: "food_quotes",
                column: "QuoteId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Going back would lose what partners have set, and quotes that customers agreed to: correct such a database with a new migration. Stop both APIs first,
            // because the guard sees only the moment it runs.
            MigrationGuard.RefuseIfAny(migrationBuilder, "food_checkout_guard", "Refused_food_checkout_data_exists", "((SELECT COUNT(*) FROM `food_quotes`) + "
                + "(SELECT COUNT(*) FROM `food_outlets` WHERE `MinimumOrderMinor` <> 0 OR `DeliveryFeeMinor` <> 0 OR `CollectionInstructions` IS NOT NULL))");

            migrationBuilder.DropTable(
                name: "food_quotes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_food_outlets_order_terms",
                table: "food_outlets");

            migrationBuilder.DropColumn(
                name: "CollectionInstructions",
                table: "food_outlets");

            migrationBuilder.DropColumn(
                name: "DeliveryFeeMinor",
                table: "food_outlets");

            migrationBuilder.DropColumn(
                name: "MinimumOrderMinor",
                table: "food_outlets");
        }
    }
}
