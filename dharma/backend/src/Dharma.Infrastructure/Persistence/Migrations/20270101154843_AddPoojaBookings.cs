using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dharma.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPoojaBookings : Migration
    {
        private static readonly string[] ActiveBookingIdPanditIdColumns = ["ActiveBookingId", "PanditId"];
        private static readonly string[] BookingIdBookingVersionColumns = ["BookingId", "BookingVersion"];
        private static readonly string[] BookingIdNumberColumns = ["BookingId", "Number"];
        private static readonly string[] BookingIdRequestKeyColumns = ["BookingId", "RequestKey"];
        private static readonly string[] CustomerUserIdRequestKeyColumns = ["CustomerUserId", "RequestKey"];
        private static readonly string[] CustomerUserIdStartsAtUtcColumns = ["CustomerUserId", "StartsAtUtc"];
        private static readonly string[] PanditIdAskedAtUtcColumns = ["PanditId", "AskedAtUtc"];
        private static readonly string[] PanditIdStateEndsAtUtcColumns = ["PanditId", "State", "EndsAtUtc"];
        private static readonly string[] StateDeadlineUtcColumns = ["State", "DeadlineUtc"];
        private static readonly string[] StateStartsAtUtcColumns = ["State", "StartsAtUtc"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "pooja_bookings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CustomerUserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PoojaId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    RevisionId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PoojaName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DurationMinutes = table.Column<int>(type: "int", nullable: false),
                    RequiredPandits = table.Column<int>(type: "int", nullable: false),
                    BasePriceMinor = table.Column<long>(type: "bigint", nullable: false),
                    PriceMinor = table.Column<long>(type: "bigint", nullable: false),
                    StartsAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    EndsAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    TimeZoneId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PostalCode = table.Column<string>(type: "varchar(6)", maxLength: 6, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    City = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    State = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DeadlineUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    EndedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    EndReason = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Absence = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RequestKey = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pooja_bookings", x => x.Id);
                    table.CheckConstraint("CK_pooja_bookings_absence", "(CAST(`State` AS BINARY) = 'NotHeld') = (`Absence` IS NOT NULL) AND (`Absence` IS NULL OR CAST(`Absence` AS BINARY) IN ('None', 'Customer', 'Pandit', 'Both'))");
                    table.CheckConstraint("CK_pooja_bookings_amounts", "`RequiredPandits` BETWEEN 1 AND 100 AND `BasePriceMinor` >= 0 AND `PriceMinor` >= `BasePriceMinor`");
                    table.CheckConstraint("CK_pooja_bookings_cancelled", "(CAST(`State` AS BINARY) = 'Cancelled') = (`EndReason` IS NOT NULL)");
                    table.CheckConstraint("CK_pooja_bookings_deadline", "`CreatedAtUtc` < `DeadlineUtc` AND `DeadlineUtc` <= `StartsAtUtc`");
                    table.CheckConstraint("CK_pooja_bookings_ended", "(CAST(`State` AS BINARY) IN ('Requested', 'Confirmed')) = (`EndedAtUtc` IS NULL)");
                    table.CheckConstraint("CK_pooja_bookings_postal_code", "REGEXP_LIKE(`PostalCode`, '^[1-9][0-9]{5}$')");
                    table.CheckConstraint("CK_pooja_bookings_state", "CAST(`State` AS BINARY) IN ('Requested', 'Confirmed', 'Declined', 'Expired', 'Cancelled', 'Completed', 'NotHeld')");
                    table.CheckConstraint("CK_pooja_bookings_time", "MINUTE(`StartsAtUtc`) % 15 = 0 AND SECOND(`StartsAtUtc`) = 0 AND MICROSECOND(`StartsAtUtc`) = 0 AND `DurationMinutes` BETWEEN 15 AND 1440 AND `DurationMinutes` % 15 = 0 AND TIMESTAMPDIFF(MINUTE, `StartsAtUtc`, `EndsAtUtc`) = `DurationMinutes`");
                    table.CheckConstraint("CK_pooja_bookings_version", "`Version` >= 1");
                    table.ForeignKey(
                        name: "FK_pooja_bookings_pooja_revisions_RevisionId",
                        column: x => x.RevisionId,
                        principalTable: "pooja_revisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pooja_bookings_poojas_PoojaId",
                        column: x => x.PoojaId,
                        principalTable: "poojas",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pooja_bookings_users_CustomerUserId",
                        column: x => x.CustomerUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pooja_booking_assignments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    BookingId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PanditId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    IsLead = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    State = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    StartsAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    EndsAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    PauseMinutes = table.Column<int>(type: "int", nullable: false),
                    AskedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    AcceptedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    EndedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    UnavailableAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    Reason = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AgreementConfirmedByUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    AgreedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    ActiveBookingId = table.Column<Guid>(type: "char(36)", nullable: true, computedColumnSql: "CASE WHEN CAST(`State` AS BINARY) IN ('Asked', 'Accepted') THEN `BookingId` END", stored: false, collation: "ascii_general_ci"),
                    LedBookingId = table.Column<Guid>(type: "char(36)", nullable: true, computedColumnSql: "CASE WHEN `IsLead` AND CAST(`State` AS BINARY) IN ('Asked', 'Accepted') THEN `BookingId` END", stored: false, collation: "ascii_general_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pooja_booking_assignments", x => x.Id);
                    table.CheckConstraint("CK_pooja_booking_assignments_accepted", "CAST(`State` AS BINARY) <> 'Accepted' OR `AcceptedAtUtc` IS NOT NULL");
                    table.CheckConstraint("CK_pooja_booking_assignments_agreement", "(`AgreementConfirmedByUserId` IS NULL) = (`AgreedAtUtc` IS NULL)");
                    table.CheckConstraint("CK_pooja_booking_assignments_ended", "(CAST(`State` AS BINARY) IN ('Asked', 'Accepted')) = (`EndedAtUtc` IS NULL)");
                    table.CheckConstraint("CK_pooja_booking_assignments_pause", "`PauseMinutes` BETWEEN 0 AND 240 AND `PauseMinutes` % 15 = 0");
                    table.CheckConstraint("CK_pooja_booking_assignments_state", "CAST(`State` AS BINARY) IN ('Asked', 'Accepted', 'Declined', 'Replaced', 'Released')");
                    table.CheckConstraint("CK_pooja_booking_assignments_time", "MINUTE(`StartsAtUtc`) % 15 = 0 AND SECOND(`StartsAtUtc`) = 0 AND MICROSECOND(`StartsAtUtc`) = 0 AND MINUTE(`EndsAtUtc`) % 15 = 0 AND SECOND(`EndsAtUtc`) = 0 AND MICROSECOND(`EndsAtUtc`) = 0 AND TIMESTAMPDIFF(MINUTE, `StartsAtUtc`, `EndsAtUtc`) BETWEEN 15 AND 1440");
                    table.ForeignKey(
                        name: "FK_pooja_booking_assignments_pandits_PanditId",
                        column: x => x.PanditId,
                        principalTable: "pandits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pooja_booking_assignments_pooja_bookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "pooja_bookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pooja_booking_assignments_users_AgreementConfirmedByUserId",
                        column: x => x.AgreementConfirmedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pooja_booking_charges",
                columns: table => new
                {
                    BookingId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Position = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AmountMinor = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pooja_booking_charges", x => new { x.BookingId, x.Position });
                    table.CheckConstraint("CK_pooja_booking_charges_amount", "`AmountMinor` >= 0 AND `Position` >= 1");
                    table.ForeignKey(
                        name: "FK_pooja_booking_charges_pooja_bookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "pooja_bookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pooja_booking_contacts",
                columns: table => new
                {
                    BookingId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ContactName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ContactPhone = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AddressLine1 = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AddressLine2 = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    State = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Instructions = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RequestFingerprint = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pooja_booking_contacts", x => x.BookingId);
                    table.ForeignKey(
                        name: "FK_pooja_booking_contacts_pooja_bookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "pooja_bookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pooja_booking_events",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    BookingId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    BookingVersion = table.Column<long>(type: "bigint", nullable: false),
                    Kind = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    FromState = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ToState = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActorKind = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActorUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    PanditId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    OtherPanditId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pooja_booking_events", x => x.Id);
                    table.CheckConstraint("CK_pooja_booking_events_actor", "CAST(`ActorKind` AS BINARY) IN ('Customer', 'Pandit', 'Administrator', 'System') AND (CAST(`ActorKind` AS BINARY) = 'System') = (`ActorUserId` IS NULL)");
                    table.CheckConstraint("CK_pooja_booking_events_kind", "CAST(`Kind` AS BINARY) IN ('Requested', 'PanditAccepted', 'PanditDeclined', 'PanditReplaced', 'Confirmed', 'Declined', 'Expired', 'Cancelled', 'UnavailabilityReported', 'MoveRequested', 'MoveAnswered', 'Moved', 'MoveDeclined', 'MoveExpired', 'Completed', 'NotHeld')");
                    table.CheckConstraint("CK_pooja_booking_events_states", "CAST(`ToState` AS BINARY) IN ('Requested', 'Confirmed', 'Declined', 'Expired', 'Cancelled', 'Completed', 'NotHeld') AND (`FromState` IS NULL OR CAST(`FromState` AS BINARY) IN ('Requested', 'Confirmed', 'Declined', 'Expired', 'Cancelled', 'Completed', 'NotHeld')) AND (`BookingVersion` = 1) = (`FromState` IS NULL)");
                    table.CheckConstraint("CK_pooja_booking_events_version", "`BookingVersion` >= 1");
                    table.ForeignKey(
                        name: "FK_pooja_booking_events_pandits_OtherPanditId",
                        column: x => x.OtherPanditId,
                        principalTable: "pandits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pooja_booking_events_pandits_PanditId",
                        column: x => x.PanditId,
                        principalTable: "pandits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pooja_booking_events_pooja_bookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "pooja_bookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pooja_booking_events_users_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pooja_booking_moves",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    BookingId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Number = table.Column<int>(type: "int", nullable: false),
                    FromStartsAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    StartsAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    EndsAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    DeadlineUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    State = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RequestKey = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RequestFingerprint = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RequestedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    EndedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    OpenBookingId = table.Column<Guid>(type: "char(36)", nullable: true, computedColumnSql: "CASE WHEN CAST(`State` AS BINARY) = 'Waiting' THEN `BookingId` END", stored: false, collation: "ascii_general_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pooja_booking_moves", x => x.Id);
                    table.CheckConstraint("CK_pooja_booking_moves_deadline", "`RequestedAtUtc` < `DeadlineUtc` AND `DeadlineUtc` <= `FromStartsAtUtc`");
                    table.CheckConstraint("CK_pooja_booking_moves_ended", "(CAST(`State` AS BINARY) = 'Waiting') = (`EndedAtUtc` IS NULL)");
                    table.CheckConstraint("CK_pooja_booking_moves_number", "`Number` BETWEEN 1 AND 2");
                    table.CheckConstraint("CK_pooja_booking_moves_state", "CAST(`State` AS BINARY) IN ('Waiting', 'Accepted', 'Declined', 'Expired', 'Ended')");
                    table.CheckConstraint("CK_pooja_booking_moves_time", "MINUTE(`StartsAtUtc`) % 15 = 0 AND SECOND(`StartsAtUtc`) = 0 AND MICROSECOND(`StartsAtUtc`) = 0 AND TIMESTAMPDIFF(MINUTE, `StartsAtUtc`, `EndsAtUtc`) BETWEEN 15 AND 1440 AND `StartsAtUtc` <> `FromStartsAtUtc`");
                    table.ForeignKey(
                        name: "FK_pooja_booking_moves_pooja_bookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "pooja_bookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pooja_booking_quarters",
                columns: table => new
                {
                    PanditId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    StartsAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    BookingId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pooja_booking_quarters", x => new { x.PanditId, x.StartsAtUtc });
                    table.CheckConstraint("CK_pooja_booking_quarters_whole", "MINUTE(`StartsAtUtc`) % 15 = 0 AND SECOND(`StartsAtUtc`) = 0 AND MICROSECOND(`StartsAtUtc`) = 0");
                    table.ForeignKey(
                        name: "FK_pooja_booking_quarters_pandits_PanditId",
                        column: x => x.PanditId,
                        principalTable: "pandits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pooja_booking_quarters_pooja_bookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "pooja_bookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pooja_booking_samagri",
                columns: table => new
                {
                    BookingId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Position = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Description = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Quantity = table.Column<decimal>(type: "decimal(12,3)", precision: 12, scale: 3, nullable: true),
                    Unit = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    IsMandatory = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    SuppliedBy = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pooja_booking_samagri", x => new { x.BookingId, x.Position });
                    table.CheckConstraint("CK_pooja_booking_samagri_quantity", "`Position` >= 1 AND (`Quantity` IS NULL OR `Quantity` > 0)");
                    table.CheckConstraint("CK_pooja_booking_samagri_supplier", "CAST(`SuppliedBy` AS BINARY) IN ('customer', 'dharma', 'pandit')");
                    table.ForeignKey(
                        name: "FK_pooja_booking_samagri_pooja_bookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "pooja_bookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pooja_booking_move_answers",
                columns: table => new
                {
                    MoveId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PanditId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PauseMinutes = table.Column<int>(type: "int", nullable: false),
                    AcceptedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pooja_booking_move_answers", x => new { x.MoveId, x.PanditId });
                    table.CheckConstraint("CK_pooja_booking_move_answers_pause", "`PauseMinutes` BETWEEN 0 AND 240 AND `PauseMinutes` % 15 = 0");
                    table.ForeignKey(
                        name: "FK_pooja_booking_move_answers_pandits_PanditId",
                        column: x => x.PanditId,
                        principalTable: "pandits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pooja_booking_move_answers_pooja_booking_moves_MoveId",
                        column: x => x.MoveId,
                        principalTable: "pooja_booking_moves",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_pooja_booking_assignments_ActiveBookingId_PanditId",
                table: "pooja_booking_assignments",
                columns: ActiveBookingIdPanditIdColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_pooja_booking_assignments_AgreementConfirmedByUserId",
                table: "pooja_booking_assignments",
                column: "AgreementConfirmedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_pooja_booking_assignments_BookingId",
                table: "pooja_booking_assignments",
                column: "BookingId");

            migrationBuilder.CreateIndex(
                name: "IX_pooja_booking_assignments_LedBookingId",
                table: "pooja_booking_assignments",
                column: "LedBookingId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_pooja_booking_assignments_PanditId_AskedAtUtc",
                table: "pooja_booking_assignments",
                columns: PanditIdAskedAtUtcColumns);

            migrationBuilder.CreateIndex(
                name: "IX_pooja_booking_assignments_PanditId_State_EndsAtUtc",
                table: "pooja_booking_assignments",
                columns: PanditIdStateEndsAtUtcColumns);

            migrationBuilder.CreateIndex(
                name: "IX_pooja_booking_events_ActorUserId",
                table: "pooja_booking_events",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_pooja_booking_events_BookingId_BookingVersion",
                table: "pooja_booking_events",
                columns: BookingIdBookingVersionColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_pooja_booking_events_OtherPanditId",
                table: "pooja_booking_events",
                column: "OtherPanditId");

            migrationBuilder.CreateIndex(
                name: "IX_pooja_booking_events_PanditId",
                table: "pooja_booking_events",
                column: "PanditId");

            migrationBuilder.CreateIndex(
                name: "IX_pooja_booking_move_answers_PanditId",
                table: "pooja_booking_move_answers",
                column: "PanditId");

            migrationBuilder.CreateIndex(
                name: "IX_pooja_booking_moves_BookingId_Number",
                table: "pooja_booking_moves",
                columns: BookingIdNumberColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_pooja_booking_moves_BookingId_RequestKey",
                table: "pooja_booking_moves",
                columns: BookingIdRequestKeyColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_pooja_booking_moves_OpenBookingId",
                table: "pooja_booking_moves",
                column: "OpenBookingId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_pooja_booking_moves_State_DeadlineUtc",
                table: "pooja_booking_moves",
                columns: StateDeadlineUtcColumns);

            migrationBuilder.CreateIndex(
                name: "IX_pooja_booking_quarters_BookingId",
                table: "pooja_booking_quarters",
                column: "BookingId");

            migrationBuilder.CreateIndex(
                name: "IX_pooja_bookings_CustomerUserId_RequestKey",
                table: "pooja_bookings",
                columns: CustomerUserIdRequestKeyColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_pooja_bookings_CustomerUserId_StartsAtUtc",
                table: "pooja_bookings",
                columns: CustomerUserIdStartsAtUtcColumns);

            migrationBuilder.CreateIndex(
                name: "IX_pooja_bookings_PoojaId",
                table: "pooja_bookings",
                column: "PoojaId");

            migrationBuilder.CreateIndex(
                name: "IX_pooja_bookings_RevisionId",
                table: "pooja_bookings",
                column: "RevisionId");

            migrationBuilder.CreateIndex(
                name: "IX_pooja_bookings_State_DeadlineUtc",
                table: "pooja_bookings",
                columns: StateDeadlineUtcColumns);

            migrationBuilder.CreateIndex(
                name: "IX_pooja_bookings_State_StartsAtUtc",
                table: "pooja_bookings",
                columns: StateStartsAtUtcColumns);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Somebody may be waiting for a Pandit: a booking can only be ended, never dropped with its table.
            MigrationGuard.RefuseIfAny(migrationBuilder, "guard_pooja_bookings", "Refused_pooja_bookings_exist", "(SELECT COUNT(*) FROM `pooja_bookings`)");

            migrationBuilder.DropTable(
                name: "pooja_booking_assignments");

            migrationBuilder.DropTable(
                name: "pooja_booking_charges");

            migrationBuilder.DropTable(
                name: "pooja_booking_contacts");

            migrationBuilder.DropTable(
                name: "pooja_booking_events");

            migrationBuilder.DropTable(
                name: "pooja_booking_move_answers");

            migrationBuilder.DropTable(
                name: "pooja_booking_quarters");

            migrationBuilder.DropTable(
                name: "pooja_booking_samagri");

            migrationBuilder.DropTable(
                name: "pooja_booking_moves");

            migrationBuilder.DropTable(
                name: "pooja_bookings");
        }
    }
}
