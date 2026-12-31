using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dharma.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPanditProviders : Migration
    {
        private static readonly string[] VerificationStatusCreatedAtUtcColumns = ["VerificationStatus", "CreatedAtUtc"];
        private static readonly string[] PanditIdNumberColumns = ["PanditId", "Number"];
        private static readonly string[] StatusCreatedAtUtcColumns = ["Status", "CreatedAtUtc"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "OrganizationId",
                table: "pandits",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<int>(
                name: "VerificationNumber",
                table: "pandits",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "VerificationStatus",
                table: "pandits",
                type: "varchar(20)",
                maxLength: 20,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "VerifiedAtUtc",
                table: "pandits",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "VerifiedByUserId",
                table: "pandits",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<long>(
                name: "Version",
                table: "pandits",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.CreateTable(
                name: "pandit_verifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PanditId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Number = table.Column<int>(type: "int", nullable: false),
                    FromStatus = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ToStatus = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ReasonCode = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Note = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DecidedByUserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pandit_verifications", x => x.Id);
                    table.CheckConstraint("CK_pandit_verifications_note", "(`Note` IS NULL OR TRIM(`Note`) <> '') AND (`ReasonCode` IS NULL OR `ReasonCode` <> 'other' OR `Note` IS NOT NULL)");
                    table.CheckConstraint("CK_pandit_verifications_number", "`Number` >= 1 AND (`Number` = 1) = (`FromStatus` IS NULL)");
                    table.CheckConstraint("CK_pandit_verifications_reason", "(CAST(`ToStatus` AS BINARY) IN ('Rejected', 'Revoked')) = (`ReasonCode` IS NOT NULL)");
                    table.CheckConstraint("CK_pandit_verifications_step", "(`FromStatus` IS NULL AND CAST(`ToStatus` AS BINARY) = 'Pending') OR (`FromStatus` IS NOT NULL AND ((CAST(`FromStatus` AS BINARY) = 'Pending' AND CAST(`ToStatus` AS BINARY) IN ('Verified', 'Rejected')) OR (CAST(`FromStatus` AS BINARY) = 'Verified' AND CAST(`ToStatus` AS BINARY) = 'Revoked') OR (CAST(`FromStatus` AS BINARY) IN ('Rejected', 'Revoked') AND CAST(`ToStatus` AS BINARY) = 'Pending')))");
                    table.ForeignKey(
                        name: "FK_pandit_verifications_pandits_PanditId",
                        column: x => x.PanditId,
                        principalTable: "pandits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pandit_verifications_users_DecidedByUserId",
                        column: x => x.DecidedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "service_providers",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Kind = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Status = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DeactivatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    DeactivatedByUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    DeactivationReasonCode = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DeactivationNote = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedByUserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Version = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_service_providers", x => x.OrganizationId);
                    table.CheckConstraint("CK_service_providers_active", "CAST(`Status` AS BINARY) <> 'Active' OR `DeactivatedAtUtc` IS NULL");
                    table.CheckConstraint("CK_service_providers_deactivation", "(`DeactivatedAtUtc` IS NULL) = (`DeactivatedByUserId` IS NULL) AND (`DeactivatedAtUtc` IS NULL) = (`DeactivationReasonCode` IS NULL)");
                    table.CheckConstraint("CK_service_providers_deactivation_note", "(`DeactivationNote` IS NULL OR (`DeactivationReasonCode` IS NOT NULL AND TRIM(`DeactivationNote`) <> '')) AND (`DeactivationReasonCode` IS NULL OR `DeactivationReasonCode` <> 'other' OR `DeactivationNote` IS NOT NULL)");
                    table.CheckConstraint("CK_service_providers_kind", "CAST(`Kind` AS BINARY) = 'Individual'");
                    table.CheckConstraint("CK_service_providers_status", "CAST(`Status` AS BINARY) IN ('Inactive', 'Active')");
                    table.CheckConstraint("CK_service_providers_version", "`Version` >= 1");
                    table.ForeignKey(
                        name: "FK_service_providers_partner_organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "partner_organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_service_providers_users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_service_providers_users_DeactivatedByUserId",
                        column: x => x.DeactivatedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pandit_verification_checks",
                columns: table => new
                {
                    VerificationId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CheckCode = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Passed = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pandit_verification_checks", x => new { x.VerificationId, x.CheckCode });
                    table.CheckConstraint("CK_pandit_verification_checks_code", "CAST(`CheckCode` AS BINARY) IN ('identity_seen', 'phone_confirmed', 'conversation_held', 'reference_contacted')");
                    table.ForeignKey(
                        name: "FK_pandit_verification_checks_pandit_verifications_Verification~",
                        column: x => x.VerificationId,
                        principalTable: "pandit_verifications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_pandits_OrganizationId",
                table: "pandits",
                column: "OrganizationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_pandits_VerificationStatus_CreatedAtUtc",
                table: "pandits",
                columns: VerificationStatusCreatedAtUtcColumns);

            migrationBuilder.CreateIndex(
                name: "IX_pandits_VerifiedByUserId",
                table: "pandits",
                column: "VerifiedByUserId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_pandits_not_public",
                table: "pandits",
                sql: "`OrganizationId` IS NULL OR `IsActive` = 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_pandits_provider",
                table: "pandits",
                sql: "(`OrganizationId` IS NULL) = (`VerificationStatus` IS NULL) AND (`OrganizationId` IS NULL) = (`VerificationNumber` = 0) AND `VerificationNumber` >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_pandits_verification_status",
                table: "pandits",
                sql: "`VerificationStatus` IS NULL OR CAST(`VerificationStatus` AS BINARY) IN ('Pending', 'Verified', 'Rejected', 'Revoked')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_pandits_verified",
                table: "pandits",
                sql: "(`VerificationStatus` IS NOT NULL AND CAST(`VerificationStatus` AS BINARY) = 'Verified') = (`VerifiedAtUtc` IS NOT NULL) AND (`VerifiedAtUtc` IS NULL) = (`VerifiedByUserId` IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_pandits_version",
                table: "pandits",
                sql: "`Version` >= 1");

            migrationBuilder.CreateIndex(
                name: "IX_pandit_verifications_DecidedByUserId",
                table: "pandit_verifications",
                column: "DecidedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_pandit_verifications_PanditId_Number",
                table: "pandit_verifications",
                columns: PanditIdNumberColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_service_providers_CreatedByUserId",
                table: "service_providers",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_service_providers_DeactivatedByUserId",
                table: "service_providers",
                column: "DeactivatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_service_providers_Status_CreatedAtUtc",
                table: "service_providers",
                columns: StatusCreatedAtUtcColumns);

            migrationBuilder.AddForeignKey(
                name: "FK_pandits_service_providers_OrganizationId",
                table: "pandits",
                column: "OrganizationId",
                principalTable: "service_providers",
                principalColumn: "OrganizationId",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_pandits_users_VerifiedByUserId",
                table: "pandits",
                column: "VerifiedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Providers and the history of their verification cannot be entered again. Rows of the old catalogue stand in nobody's way.
            MigrationGuard.RefuseIfAny(migrationBuilder, "pandit_provider_guard", "Refused_pandit_provider_data_exists",
                "(SELECT COUNT(*) FROM `service_providers`) + (SELECT COUNT(*) FROM `pandit_verifications`)");

            migrationBuilder.DropForeignKey(
                name: "FK_pandits_service_providers_OrganizationId",
                table: "pandits");

            migrationBuilder.DropForeignKey(
                name: "FK_pandits_users_VerifiedByUserId",
                table: "pandits");

            migrationBuilder.DropTable(
                name: "pandit_verification_checks");

            migrationBuilder.DropTable(
                name: "service_providers");

            migrationBuilder.DropTable(
                name: "pandit_verifications");

            migrationBuilder.DropIndex(
                name: "IX_pandits_OrganizationId",
                table: "pandits");

            migrationBuilder.DropIndex(
                name: "IX_pandits_VerificationStatus_CreatedAtUtc",
                table: "pandits");

            migrationBuilder.DropIndex(
                name: "IX_pandits_VerifiedByUserId",
                table: "pandits");

            migrationBuilder.DropCheckConstraint(
                name: "CK_pandits_not_public",
                table: "pandits");

            migrationBuilder.DropCheckConstraint(
                name: "CK_pandits_provider",
                table: "pandits");

            migrationBuilder.DropCheckConstraint(
                name: "CK_pandits_verification_status",
                table: "pandits");

            migrationBuilder.DropCheckConstraint(
                name: "CK_pandits_verified",
                table: "pandits");

            migrationBuilder.DropCheckConstraint(
                name: "CK_pandits_version",
                table: "pandits");

            migrationBuilder.DropColumn(
                name: "OrganizationId",
                table: "pandits");

            migrationBuilder.DropColumn(
                name: "VerificationNumber",
                table: "pandits");

            migrationBuilder.DropColumn(
                name: "VerificationStatus",
                table: "pandits");

            migrationBuilder.DropColumn(
                name: "VerifiedAtUtc",
                table: "pandits");

            migrationBuilder.DropColumn(
                name: "VerifiedByUserId",
                table: "pandits");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "pandits");
        }
    }
}
