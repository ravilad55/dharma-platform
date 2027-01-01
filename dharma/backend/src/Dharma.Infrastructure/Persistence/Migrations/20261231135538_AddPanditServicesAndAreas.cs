using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dharma.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPanditServicesAndAreas : Migration
    {
        private static readonly string[] PoojaIdIsActivePanditIdColumns = ["PoojaId", "IsActive", "PanditId"];
        private static readonly string[] PostalCodePanditIdColumns = ["PostalCode", "PanditId"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_pandit_schedule_events_action",
                table: "pandit_schedule_events");

            migrationBuilder.DropCheckConstraint(
                name: "CK_pandit_schedule_events_settings",
                table: "pandit_schedule_events");

            migrationBuilder.CreateTable(
                name: "pandit_poojas",
                columns: table => new
                {
                    PanditId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PoojaId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    IsActive = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pandit_poojas", x => new { x.PanditId, x.PoojaId });
                    table.ForeignKey(
                        name: "FK_pandit_poojas_pandit_schedules_PanditId",
                        column: x => x.PanditId,
                        principalTable: "pandit_schedules",
                        principalColumn: "PanditId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pandit_poojas_poojas_PoojaId",
                        column: x => x.PoojaId,
                        principalTable: "poojas",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pandit_poojas_users_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pandit_service_areas",
                columns: table => new
                {
                    PanditId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PostalCode = table.Column<string>(type: "varchar(6)", maxLength: 6, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedByUserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pandit_service_areas", x => new { x.PanditId, x.PostalCode });
                    table.CheckConstraint("CK_pandit_service_areas_postal_code", "REGEXP_LIKE(`PostalCode`, '^[1-9][0-9]{5}$')");
                    table.ForeignKey(
                        name: "FK_pandit_service_areas_pandit_schedules_PanditId",
                        column: x => x.PanditId,
                        principalTable: "pandit_schedules",
                        principalColumn: "PanditId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pandit_service_areas_users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddCheckConstraint(
                name: "CK_pandit_schedule_events_action",
                table: "pandit_schedule_events",
                sql: "CAST(`Action` AS BINARY) IN ('SettingsChanged', 'HoursChanged', 'EntryAdded', 'EntryCancelled', 'ServiceAreaChanged', 'PoojasChanged')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_pandit_schedule_events_settings",
                table: "pandit_schedule_events",
                sql: "CAST(`Action` AS BINARY) NOT IN ('SettingsChanged', 'ServiceAreaChanged', 'PoojasChanged') OR CAST(`ActorKind` AS BINARY) = 'Administrator'");

            migrationBuilder.CreateIndex(
                name: "IX_pandit_poojas_PoojaId_IsActive_PanditId",
                table: "pandit_poojas",
                columns: PoojaIdIsActivePanditIdColumns);

            migrationBuilder.CreateIndex(
                name: "IX_pandit_poojas_UpdatedByUserId",
                table: "pandit_poojas",
                column: "UpdatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_pandit_service_areas_CreatedByUserId",
                table: "pandit_service_areas",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_pandit_service_areas_PostalCode_PanditId",
                table: "pandit_service_areas",
                columns: PostalCodePanditIdColumns);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The history of a schedule cannot be changed, so its new kinds of entries would contradict the old constraints for ever.
            MigrationGuard.RefuseIfAny(migrationBuilder, "pandit_services_guard", "Refused_pandit_service_data_exists",
                "(SELECT COUNT(*) FROM `pandit_poojas`) + (SELECT COUNT(*) FROM `pandit_service_areas`) + " +
                "(SELECT COUNT(*) FROM `pandit_schedule_events` WHERE CAST(`Action` AS BINARY) IN ('ServiceAreaChanged', 'PoojasChanged'))");

            migrationBuilder.DropTable(
                name: "pandit_poojas");

            migrationBuilder.DropTable(
                name: "pandit_service_areas");

            migrationBuilder.DropCheckConstraint(
                name: "CK_pandit_schedule_events_action",
                table: "pandit_schedule_events");

            migrationBuilder.DropCheckConstraint(
                name: "CK_pandit_schedule_events_settings",
                table: "pandit_schedule_events");

            migrationBuilder.AddCheckConstraint(
                name: "CK_pandit_schedule_events_action",
                table: "pandit_schedule_events",
                sql: "CAST(`Action` AS BINARY) IN ('SettingsChanged', 'HoursChanged', 'EntryAdded', 'EntryCancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_pandit_schedule_events_settings",
                table: "pandit_schedule_events",
                sql: "CAST(`Action` AS BINARY) <> 'SettingsChanged' OR CAST(`ActorKind` AS BINARY) = 'Administrator'");
        }
    }
}
