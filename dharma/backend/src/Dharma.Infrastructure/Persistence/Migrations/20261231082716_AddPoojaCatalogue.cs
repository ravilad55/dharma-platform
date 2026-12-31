using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dharma.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPoojaCatalogue : Migration
    {
        private static readonly string[] IsActiveDisplayOrderColumns = ["IsActive", "DisplayOrder"];
        private static readonly string[] RevisionIdPositionColumns = ["RevisionId", "Position"];
        private static readonly string[] PoojaIdPoojaVersionColumns = ["PoojaId", "PoojaVersion"];
        private static readonly string[] CategoryIdDisplayOrderColumns = ["CategoryId", "DisplayOrder"];
        private static readonly string[] PoojaIdNumberColumns = ["PoojaId", "Number"];
        private static readonly string[] PublicationUpdatedAtUtcColumns = ["Publication", "UpdatedAtUtc"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "pooja_categories",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Name = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Description = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DisplayOrder = table.Column<int>(type: "int", nullable: false),
                    IsActive = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Version = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pooja_categories", x => x.Id);
                    table.CheckConstraint("CK_pooja_categories_name", "TRIM(`Name`) <> ''");
                    table.CheckConstraint("CK_pooja_categories_order", "`DisplayOrder` BETWEEN 0 AND 10000");
                    table.CheckConstraint("CK_pooja_categories_version", "`Version` >= 1");
                    table.ForeignKey(
                        name: "FK_pooja_categories_users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "poojas",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Publication = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    LiveRevisionNumber = table.Column<int>(type: "int", nullable: false),
                    LastRevisionNumber = table.Column<int>(type: "int", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_poojas", x => x.Id);
                    table.CheckConstraint("CK_poojas_live", "CAST(`Publication` AS BINARY) = 'Archived' OR (CAST(`Publication` AS BINARY) = 'NeverPublished') = (`LiveRevisionNumber` = 0)");
                    table.CheckConstraint("CK_poojas_publication", "CAST(`Publication` AS BINARY) IN ('NeverPublished', 'Published', 'Unpublished', 'Archived')");
                    table.CheckConstraint("CK_poojas_revisions", "`LiveRevisionNumber` >= 0 AND `LastRevisionNumber` >= 1 AND `LastRevisionNumber` - `LiveRevisionNumber` IN (0, 1)");
                    table.CheckConstraint("CK_poojas_version", "`Version` >= 1");
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pooja_events",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PoojaId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PoojaVersion = table.Column<long>(type: "bigint", nullable: false),
                    RevisionNumber = table.Column<int>(type: "int", nullable: false),
                    Step = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Note = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActorUserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pooja_events", x => x.Id);
                    table.CheckConstraint("CK_pooja_events_note", "(`Note` IS NULL OR TRIM(`Note`) <> '') AND (CAST(`Step` AS BINARY) <> 'Rejected' OR `Note` IS NOT NULL)");
                    table.CheckConstraint("CK_pooja_events_numbers", "`PoojaVersion` >= 1 AND `RevisionNumber` >= 1");
                    table.CheckConstraint("CK_pooja_events_step", "CAST(`Step` AS BINARY) IN ('Created', 'RevisionStarted', 'Submitted', 'Withdrawn', 'Approved', 'Rejected', 'Published', 'Unpublished', 'Archived')");
                    table.ForeignKey(
                        name: "FK_pooja_events_poojas_PoojaId",
                        column: x => x.PoojaId,
                        principalTable: "poojas",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pooja_events_users_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pooja_revisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PoojaId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Number = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CategoryId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Name = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ShortDescription = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Description = table.Column<string>(type: "varchar(4000)", maxLength: 4000, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Instructions = table.Column<string>(type: "varchar(4000)", maxLength: 4000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    LocationNotes = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DurationMinutes = table.Column<int>(type: "int", nullable: false),
                    RequiredPandits = table.Column<int>(type: "int", nullable: false),
                    Languages = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BasePriceMinor = table.Column<long>(type: "bigint", nullable: false),
                    Currency = table.Column<string>(type: "varchar(3)", maxLength: 3, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SamagriArrangement = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DisplayOrder = table.Column<int>(type: "int", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pooja_revisions", x => x.Id);
                    table.CheckConstraint("CK_pooja_revisions_currency", "CAST(`Currency` AS BINARY) = 'INR'");
                    table.CheckConstraint("CK_pooja_revisions_duration", "`DurationMinutes` BETWEEN 15 AND 1440");
                    table.CheckConstraint("CK_pooja_revisions_number", "`Number` >= 1");
                    table.CheckConstraint("CK_pooja_revisions_order", "`DisplayOrder` BETWEEN 0 AND 10000");
                    table.CheckConstraint("CK_pooja_revisions_pandits", "`RequiredPandits` BETWEEN 1 AND 100");
                    table.CheckConstraint("CK_pooja_revisions_price", "`BasePriceMinor` BETWEEN 1 AND 100000000");
                    table.CheckConstraint("CK_pooja_revisions_samagri", "CAST(`SamagriArrangement` AS BINARY) IN ('Customer', 'Dharma', 'Pandit')");
                    table.CheckConstraint("CK_pooja_revisions_status", "CAST(`Status` AS BINARY) IN ('Draft', 'PendingApproval', 'Rejected', 'Approved', 'Released')");
                    table.CheckConstraint("CK_pooja_revisions_text", "TRIM(`Name`) <> '' AND TRIM(`ShortDescription`) <> '' AND TRIM(`Description`) <> ''");
                    table.ForeignKey(
                        name: "FK_pooja_revisions_pooja_categories_CategoryId",
                        column: x => x.CategoryId,
                        principalTable: "pooja_categories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pooja_revisions_poojas_PoojaId",
                        column: x => x.PoojaId,
                        principalTable: "poojas",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pooja_revisions_users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pooja_charges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    RevisionId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Position = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Description = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AmountMinor = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pooja_charges", x => x.Id);
                    table.CheckConstraint("CK_pooja_charges_amount", "`AmountMinor` BETWEEN 1 AND 100000000");
                    table.CheckConstraint("CK_pooja_charges_position", "`Position` >= 1");
                    table.CheckConstraint("CK_pooja_charges_text", "TRIM(`Name`) <> '' AND TRIM(`Description`) <> ''");
                    table.ForeignKey(
                        name: "FK_pooja_charges_pooja_revisions_RevisionId",
                        column: x => x.RevisionId,
                        principalTable: "pooja_revisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pooja_samagri_items",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    RevisionId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Position = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Description = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Quantity = table.Column<decimal>(type: "decimal(10,3)", precision: 10, scale: 3, nullable: true),
                    Unit = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    IsMandatory = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    SuppliedBy = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ProductId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pooja_samagri_items", x => x.Id);
                    table.CheckConstraint("CK_pooja_samagri_items_name", "TRIM(`Name`) <> ''");
                    table.CheckConstraint("CK_pooja_samagri_items_position", "`Position` >= 1");
                    table.CheckConstraint("CK_pooja_samagri_items_quantity", "(`Quantity` IS NULL OR `Quantity` > 0) AND (`Unit` IS NULL OR (`Quantity` IS NOT NULL AND TRIM(`Unit`) <> ''))");
                    table.CheckConstraint("CK_pooja_samagri_items_supplier", "CAST(`SuppliedBy` AS BINARY) IN ('Customer', 'Dharma', 'Pandit')");
                    table.ForeignKey(
                        name: "FK_pooja_samagri_items_pooja_revisions_RevisionId",
                        column: x => x.RevisionId,
                        principalTable: "pooja_revisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pooja_samagri_items_products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_pooja_categories_CreatedByUserId",
                table: "pooja_categories",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_pooja_categories_IsActive_DisplayOrder",
                table: "pooja_categories",
                columns: IsActiveDisplayOrderColumns);

            migrationBuilder.CreateIndex(
                name: "IX_pooja_categories_Name",
                table: "pooja_categories",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_pooja_charges_RevisionId_Position",
                table: "pooja_charges",
                columns: RevisionIdPositionColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_pooja_events_ActorUserId",
                table: "pooja_events",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_pooja_events_PoojaId_PoojaVersion",
                table: "pooja_events",
                columns: PoojaIdPoojaVersionColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_pooja_revisions_CategoryId_DisplayOrder",
                table: "pooja_revisions",
                columns: CategoryIdDisplayOrderColumns);

            migrationBuilder.CreateIndex(
                name: "IX_pooja_revisions_CreatedByUserId",
                table: "pooja_revisions",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_pooja_revisions_PoojaId_Number",
                table: "pooja_revisions",
                columns: PoojaIdNumberColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_pooja_samagri_items_ProductId",
                table: "pooja_samagri_items",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_pooja_samagri_items_RevisionId_Position",
                table: "pooja_samagri_items",
                columns: RevisionIdPositionColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_poojas_Publication_UpdatedAtUtc",
                table: "poojas",
                columns: PublicationUpdatedAtUtcColumns);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Categories and Poojas are the work of administrators, and nothing else holds a copy of them.
            MigrationGuard.RefuseIfAny(migrationBuilder, "pooja_catalogue_guard", "Refused_pooja_catalogue_data_exists", "(SELECT COUNT(*) FROM `pooja_categories`) + (SELECT COUNT(*) FROM `poojas`)");

            migrationBuilder.DropTable(
                name: "pooja_charges");

            migrationBuilder.DropTable(
                name: "pooja_events");

            migrationBuilder.DropTable(
                name: "pooja_samagri_items");

            migrationBuilder.DropTable(
                name: "pooja_revisions");

            migrationBuilder.DropTable(
                name: "pooja_categories");

            migrationBuilder.DropTable(
                name: "poojas");
        }
    }
}
