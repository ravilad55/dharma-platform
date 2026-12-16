using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dharma.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Phase 1.5 shop management: Dharma-operated vs partner-operated shops, optional shop profile,
    /// and a database rule that Dharma shops have no owner and partner shops have one.
    /// <list type="bullet">
    /// <item>Existing shops become <c>Partner</c> and keep their owner (they all have one today).</item>
    /// <item>The development seed shop ("Dharma Samagri Store") becomes <c>Dharma</c> with no owner
    /// (approved decision D1). Its former owner account is left untouched.</item>
    /// <item>Products, carts and orders are not touched: they reference the shop id, which never changes.</item>
    /// <item><c>UpdatedAtUtc</c> becoming the EF concurrency token needs no DDL.</item>
    /// </list>
    /// </summary>
    public partial class AddShopOperatingModel : Migration
    {
        private const string SeedShopId = "0f2eff0a-93e9-42a9-ae8b-2e702e4c57bb";
        private const string SeedShopFormerOwnerId = "b6b72062-259f-4dd3-a50f-4d265f1c51e1";
        private static readonly string[] OperatedByIsActiveNameColumns = ["OperatedBy", "IsActive", "Name"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 1. New columns. Every existing shop has an owner, so 'Partner' keeps them valid.
            migrationBuilder.AddColumn<string>(
                name: "OperatedBy",
                table: "pooja_shops",
                type: "varchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Partner")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "Description",
                table: "pooja_shops",
                type: "varchar(500)",
                maxLength: 500,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ContactPhone",
                table: "pooja_shops",
                type: "varchar(32)",
                maxLength: 32,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ContactEmail",
                table: "pooja_shops",
                type: "varchar(254)",
                maxLength: 254,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "City",
                table: "pooja_shops",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            // 2. Dharma-operated shops have no owner. The foreign key to users (RESTRICT) is kept.
            migrationBuilder.AlterColumn<Guid>(
                name: "OwnerUserId",
                table: "pooja_shops",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci",
                oldClrType: typeof(Guid),
                oldType: "char(36)")
                .OldAnnotation("Relational:Collation", "ascii_general_ci");

            // 3. D1: the development seed shop is Dharma-operated. A no-op where it does not exist.
            migrationBuilder.Sql(
                $"UPDATE `pooja_shops` SET `OperatedBy` = 'Dharma', `OwnerUserId` = NULL WHERE `Id` = '{SeedShopId}';");

            // 4. The ownership rule, added after the data is consistent with it. CAST ... AS BINARY compares byte for
            //    byte: the column's collation (utf8mb4_0900_ai_ci) would also accept 'dharma' or 'Dhârma', which the
            //    application may not be able to read. utf8mb4_bin would still accept trailing spaces (PAD SPACE).
            migrationBuilder.AddCheckConstraint(
                name: "CK_pooja_shops_OperatedBy_Owner",
                table: "pooja_shops",
                sql: "(CAST(`OperatedBy` AS BINARY) = 'Dharma' AND `OwnerUserId` IS NULL) OR (CAST(`OperatedBy` AS BINARY) = 'Partner' AND `OwnerUserId` IS NOT NULL)");

            // 5. Admin list: filter by operating model and status, ordered by name.
            migrationBuilder.CreateIndex(
                name: "IX_pooja_shops_OperatedBy_IsActive_Name",
                table: "pooja_shops",
                columns: OperatedByIsActiveNameColumns);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 1. Give the seed shop back to its former owner (as a partner shop, which satisfies the
            //    check constraint), but only if that account still exists and no other shop is without
            //    an owner. MySQL commits this UPDATE as soon as step 2 starts (DDL commits implicitly),
            //    so it must run only when step 2 will succeed: otherwise a refused rollback would still
            //    change the seed shop. The COUNT makes MySQL materialise the derived table (no error 1093).
            migrationBuilder.Sql(
                $"UPDATE `pooja_shops` SET `OperatedBy` = 'Partner', `OwnerUserId` = '{SeedShopFormerOwnerId}' " +
                $"WHERE `Id` = '{SeedShopId}' AND `OwnerUserId` IS NULL " +
                $"AND EXISTS (SELECT 1 FROM `users` WHERE `Id` = '{SeedShopFormerOwnerId}') " +
                $"AND (SELECT `others`.`n` FROM (SELECT COUNT(*) AS `n` FROM `pooja_shops` " +
                $"WHERE `OwnerUserId` IS NULL AND `Id` <> '{SeedShopId}') AS `others`) = 0;");

            // 2. Restoring NOT NULL fails (MySQL error 1138) while any other Dharma-operated shop has no
            //    owner. That is deliberate: rolling back must not invent owners. Assign an owner (or
            //    restore from backup) first. Nothing below runs if this fails, and because of the guard
            //    in step 1 nothing above has changed either.
            migrationBuilder.AlterColumn<Guid>(
                name: "OwnerUserId",
                table: "pooja_shops",
                type: "char(36)",
                nullable: false,
                collation: "ascii_general_ci",
                oldClrType: typeof(Guid),
                oldType: "char(36)",
                oldNullable: true)
                .OldAnnotation("Relational:Collation", "ascii_general_ci");

            migrationBuilder.DropIndex(
                name: "IX_pooja_shops_OperatedBy_IsActive_Name",
                table: "pooja_shops");

            migrationBuilder.DropCheckConstraint(
                name: "CK_pooja_shops_OperatedBy_Owner",
                table: "pooja_shops");

            migrationBuilder.DropColumn(
                name: "City",
                table: "pooja_shops");

            migrationBuilder.DropColumn(
                name: "ContactEmail",
                table: "pooja_shops");

            migrationBuilder.DropColumn(
                name: "ContactPhone",
                table: "pooja_shops");

            migrationBuilder.DropColumn(
                name: "Description",
                table: "pooja_shops");

            migrationBuilder.DropColumn(
                name: "OperatedBy",
                table: "pooja_shops");
        }
    }
}
