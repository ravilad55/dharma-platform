using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dharma.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPanditSchedules : Migration
    {
        private static readonly string[] PanditIdLastDateColumns = ["PanditId", "LastDate"];
        private static readonly string[] PanditIdScheduleVersionColumns = ["PanditId", "ScheduleVersion"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "pandit_schedules",
                columns: table => new
                {
                    PanditId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    TimeZoneId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TravelBufferMinutes = table.Column<int>(type: "int", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pandit_schedules", x => x.PanditId);
                    table.CheckConstraint("CK_pandit_schedules_time_zone", "TRIM(`TimeZoneId`) <> ''");
                    table.CheckConstraint("CK_pandit_schedules_travel_buffer", "`TravelBufferMinutes` BETWEEN 0 AND 240 AND `TravelBufferMinutes` % 15 = 0");
                    table.CheckConstraint("CK_pandit_schedules_version", "`Version` >= 2");
                    table.ForeignKey(
                        name: "FK_pandit_schedules_pandits_PanditId",
                        column: x => x.PanditId,
                        principalTable: "pandits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pandit_calendar_entries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PanditId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Kind = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    FirstDate = table.Column<DateOnly>(type: "date", nullable: false),
                    LastDate = table.Column<DateOnly>(type: "date", nullable: false),
                    StartMinute = table.Column<int>(type: "int", nullable: true),
                    EndMinute = table.Column<int>(type: "int", nullable: true),
                    CreatedByUserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    CancelledByUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    CancelledAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pandit_calendar_entries", x => x.Id);
                    table.CheckConstraint("CK_pandit_calendar_entries_cancelled", "(`CancelledAtUtc` IS NULL) = (`CancelledByUserId` IS NULL)");
                    table.CheckConstraint("CK_pandit_calendar_entries_days", "`FirstDate` <= `LastDate`");
                    table.CheckConstraint("CK_pandit_calendar_entries_kind", "CAST(`Kind` AS BINARY) IN ('DayOff', 'Holiday', 'Unavailable', 'SpecialHours')");
                    table.CheckConstraint("CK_pandit_calendar_entries_times", "(CAST(`Kind` AS BINARY) IN ('DayOff', 'Holiday') AND `StartMinute` IS NULL AND `EndMinute` IS NULL) OR (CAST(`Kind` AS BINARY) IN ('Unavailable', 'SpecialHours') AND `FirstDate` = `LastDate` AND `StartMinute` IS NOT NULL AND `EndMinute` IS NOT NULL AND `StartMinute` >= 0 AND `EndMinute` <= 1440 AND `StartMinute` < `EndMinute` AND `StartMinute` % 15 = 0 AND `EndMinute` % 15 = 0)");
                    table.ForeignKey(
                        name: "FK_pandit_calendar_entries_pandit_schedules_PanditId",
                        column: x => x.PanditId,
                        principalTable: "pandit_schedules",
                        principalColumn: "PanditId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pandit_calendar_entries_users_CancelledByUserId",
                        column: x => x.CancelledByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pandit_calendar_entries_users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pandit_schedule_events",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PanditId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ScheduleVersion = table.Column<long>(type: "bigint", nullable: false),
                    Action = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActorKind = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActorUserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Summary = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pandit_schedule_events", x => x.Id);
                    table.CheckConstraint("CK_pandit_schedule_events_action", "CAST(`Action` AS BINARY) IN ('SettingsChanged', 'HoursChanged', 'EntryAdded', 'EntryCancelled')");
                    table.CheckConstraint("CK_pandit_schedule_events_actor", "CAST(`ActorKind` AS BINARY) IN ('Administrator', 'Pandit')");
                    table.CheckConstraint("CK_pandit_schedule_events_settings", "CAST(`Action` AS BINARY) <> 'SettingsChanged' OR CAST(`ActorKind` AS BINARY) = 'Administrator'");
                    table.CheckConstraint("CK_pandit_schedule_events_summary", "TRIM(`Summary`) <> ''");
                    table.CheckConstraint("CK_pandit_schedule_events_version", "`ScheduleVersion` >= 2");
                    table.ForeignKey(
                        name: "FK_pandit_schedule_events_pandit_schedules_PanditId",
                        column: x => x.PanditId,
                        principalTable: "pandit_schedules",
                        principalColumn: "PanditId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pandit_schedule_events_users_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pandit_weekly_hours",
                columns: table => new
                {
                    PanditId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Weekday = table.Column<string>(type: "varchar(10)", maxLength: 10, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    StartMinute = table.Column<int>(type: "int", nullable: false),
                    EndMinute = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pandit_weekly_hours", x => new { x.PanditId, x.Weekday, x.StartMinute });
                    table.CheckConstraint("CK_pandit_weekly_hours_period", "`StartMinute` >= 0 AND `EndMinute` <= 1440 AND `StartMinute` < `EndMinute` AND `StartMinute` % 15 = 0 AND `EndMinute` % 15 = 0");
                    table.CheckConstraint("CK_pandit_weekly_hours_weekday", "CAST(`Weekday` AS BINARY) IN ('Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday')");
                    table.ForeignKey(
                        name: "FK_pandit_weekly_hours_pandit_schedules_PanditId",
                        column: x => x.PanditId,
                        principalTable: "pandit_schedules",
                        principalColumn: "PanditId",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_pandit_calendar_entries_CancelledByUserId",
                table: "pandit_calendar_entries",
                column: "CancelledByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_pandit_calendar_entries_CreatedByUserId",
                table: "pandit_calendar_entries",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_pandit_calendar_entries_PanditId_LastDate",
                table: "pandit_calendar_entries",
                columns: PanditIdLastDateColumns);

            migrationBuilder.CreateIndex(
                name: "IX_pandit_schedule_events_ActorUserId",
                table: "pandit_schedule_events",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_pandit_schedule_events_PanditId_ScheduleVersion",
                table: "pandit_schedule_events",
                columns: PanditIdScheduleVersionColumns,
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Hours and exceptions are the work of Pandits and administrators, and nothing else holds a copy of them.
            MigrationGuard.RefuseIfAny(migrationBuilder, "pandit_schedules_guard", "Refused_pandit_schedule_data_exists", "(SELECT COUNT(*) FROM `pandit_schedules`)");

            migrationBuilder.DropTable(
                name: "pandit_calendar_entries");

            migrationBuilder.DropTable(
                name: "pandit_schedule_events");

            migrationBuilder.DropTable(
                name: "pandit_weekly_hours");

            migrationBuilder.DropTable(
                name: "pandit_schedules");
        }
    }
}
