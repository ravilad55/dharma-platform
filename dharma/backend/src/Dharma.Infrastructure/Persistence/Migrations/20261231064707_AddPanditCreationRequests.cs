using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dharma.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPanditCreationRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "pandit_creation_requests",
                columns: table => new
                {
                    RequestKey = table.Column<string>(type: "varchar(80)", maxLength: 80, nullable: false, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RequestFingerprint = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PanditId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CreatedByUserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pandit_creation_requests", x => x.RequestKey);
                    table.ForeignKey(
                        name: "FK_pandit_creation_requests_pandits_PanditId",
                        column: x => x.PanditId,
                        principalTable: "pandits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pandit_creation_requests_users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_pandit_creation_requests_CreatedByUserId",
                table: "pandit_creation_requests",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_pandit_creation_requests_PanditId",
                table: "pandit_creation_requests",
                column: "PanditId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Without the keys a late repetition would create the same Pandit again.
            MigrationGuard.RefuseIfAny(migrationBuilder, "pandit_creation_guard", "Refused_pandit_creation_requests_exist", "(SELECT COUNT(*) FROM `pandit_creation_requests`)");

            migrationBuilder.DropTable(
                name: "pandit_creation_requests");
        }
    }
}
