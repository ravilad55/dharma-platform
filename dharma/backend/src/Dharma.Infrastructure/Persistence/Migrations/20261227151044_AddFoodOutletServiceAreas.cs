using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dharma.Infrastructure.Persistence.Migrations
{
    /// <summary>The PIN codes to which food outlets deliver (doc 31): one new table. No existing table is changed.</summary>
    public partial class AddFoodOutletServiceAreas : Migration
    {
        private static readonly string[] PostalCodeOutletIdColumns = ["PostalCode", "OutletId"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "food_outlet_service_areas",
                columns: table => new
                {
                    OutletId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PostalCode = table.Column<string>(type: "varchar(6)", maxLength: 6, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_outlet_service_areas", x => new { x.OutletId, x.PostalCode });
                    table.CheckConstraint("CK_food_outlet_service_areas_postal_code", "REGEXP_LIKE(`PostalCode`, '^[1-9][0-9]{5}$')");
                    table.ForeignKey(
                        name: "FK_food_outlet_service_areas_food_outlets_OutletId",
                        column: x => x.OutletId,
                        principalTable: "food_outlets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_food_outlet_service_areas_users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_food_outlet_service_areas_CreatedByUserId",
                table: "food_outlet_service_areas",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_food_outlet_service_areas_PostalCode_OutletId",
                table: "food_outlet_service_areas",
                columns: PostalCodeOutletIdColumns);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Delivery areas are never deleted by going back: correct such a database with a new migration. Stop both APIs first, because the guard sees
            // only the moment it runs.
            MigrationGuard.RefuseIfAny(migrationBuilder, "food_service_area_guard", "Refused_food_service_area_data_exists", "(SELECT COUNT(*) FROM `food_outlet_service_areas`)");

            migrationBuilder.DropTable(
                name: "food_outlet_service_areas");
        }
    }
}
