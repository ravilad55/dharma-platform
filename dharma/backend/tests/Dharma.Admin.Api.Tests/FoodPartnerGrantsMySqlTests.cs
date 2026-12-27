using MySqlConnector;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>What a runtime account can do with the food partner and menu tables after scripts/db/runtime-user-grants.sql, and what it cannot.</summary>
[Collection(RuntimeGrantsTestGroup.Name)]
public sealed class FoodPartnerGrantsMySqlTests(RuntimeGrantsFixture fixture, ITestOutputHelper output) : IClassFixture<RuntimeGrantsFixture>, IAsyncLifetime
{
    private static readonly string[] Tables = ["partner_organizations", "food_businesses", "partner_memberships", "food_outlets", "food_outlet_staff", "food_outlet_hours", "food_outlet_closures", "food_outlet_service_areas",
        "food_menus", "food_menu_categories", "food_menu_items", "food_item_variants", "food_addon_groups", "food_addons"];

    public async Task InitializeAsync() => fixture.Root = await fixture.OpenRootAsync();

    public async Task DisposeAsync() => await fixture.Root.DisposeAsync();

    [Fact]
    public async Task TheRuntimeAccount_ReadsWritesAndLocksTheTables_ButNeverChangesTheirStructure()
    {
        await using var account = await fixture.CreateAccountAsync();
        await fixture.CallAsync(account);
        await using var app = await account.OpenAsync();
        var proof = new SqlProof("Food grants", output);
        var (id, outlet, member) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (category, item, group) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        const string times = "UTC_TIMESTAMP(6), UTC_TIMESTAMP(6)";
        foreach (var sql in new[]
                 {
                     "START TRANSACTION",
                     $"INSERT INTO `partner_organizations` (`Id`, `LegalName`, `DisplayName`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{id}', 'A', 'A', {times})",
                     $"INSERT INTO `food_businesses` (`OrganizationId`, `Status`, `ContactPhone`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{id}', 'PendingApproval', '+912012345678', {times})",
                     $"INSERT INTO `partner_memberships` (`Id`, `OrganizationId`, `UserId`, `Role`, `Status`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{member}', '{id}', '{fixture.Seeded.PartnerOwnerId}', 'Manager', 'Active', {times})",
                     "INSERT INTO `food_outlets` (`Id`, `OrganizationId`, `Kind`, `Status`, `Name`, `ContactPhone`, `AddressLine1`, `City`, `State`, `PostalCode`, `Country`, `TimeZoneId`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
                         $"VALUES ('{outlet}', '{id}', 'Restaurant', 'Draft', 'A', '+912012345678', 'A', 'Pune', 'MH', '411038', 'IN', 'Asia/Kolkata', {times})",
                     $"INSERT INTO `food_outlet_staff` (`MembershipId`, `OutletId`, `OrganizationId`, `AssignedAtUtc`) VALUES ('{member}', '{outlet}', '{id}', UTC_TIMESTAMP(6))",
                     $"INSERT INTO `food_outlet_hours` (`Id`, `OutletId`, `DayOfWeek`, `OpensAt`, `ClosesAt`) VALUES (UUID(), '{outlet}', 1, '10:00', '22:00')",
                     $"INSERT INTO `food_outlet_closures` (`Id`, `OutletId`, `StartsAtUtc`, `EndsAtUtc`, `CreatedAtUtc`) VALUES (UUID(), '{outlet}', '2026-12-24', '2026-12-26', UTC_TIMESTAMP(6))",
                     $"INSERT INTO `food_outlet_service_areas` (`OutletId`, `PostalCode`, `CreatedAtUtc`, `CreatedByUserId`) VALUES ('{outlet}', '411038', UTC_TIMESTAMP(6), '{fixture.Seeded.PartnerOwnerId}')",
                     FoodMenuSchemaMySqlTests.Menu(outlet), FoodMenuSchemaMySqlTests.Category(category, outlet, "Starters"),
                     FoodMenuSchemaMySqlTests.Item(item, outlet, category, "Samosa", fixture.Seeded.PartnerOwnerId), FoodMenuSchemaMySqlTests.Variant(item, null),
                     FoodMenuSchemaMySqlTests.Group(group, item), FoodMenuSchemaMySqlTests.AddOn(group)
                 })
            await proof.AcceptedAsync(app, sql, sql == "START TRANSACTION" ? 0 : 1);
        foreach (var table in Tables)
            foreach (var strength in new[] { "FOR SHARE", "FOR UPDATE" })
                Assert.Single(await ShopMigrationKit.RowsAsync(app, $"SELECT 1 FROM `{table}` {strength}"));
        await proof.AcceptedAsync(app, "UPDATE `food_outlets` SET `PauseVersion` = 2");
        await proof.AcceptedAsync(app, "UPDATE `partner_memberships` SET `Role` = 'Owner'");
        await proof.AcceptedAsync(app, "UPDATE `food_menu_items` SET `SoldOutAtUtc` = UTC_TIMESTAMP(6)");
        // The only rows that the application deletes.
        await proof.AcceptedAsync(app, "DELETE FROM `food_outlet_staff`");
        await proof.AcceptedAsync(app, "DELETE FROM `food_outlet_hours`");
        await proof.AcceptedAsync(app, "DELETE FROM `food_outlet_service_areas`");
        await proof.AcceptedAsync(app, "ROLLBACK", 0);

        foreach (var table in Tables)
        {
            await DeniedAsync(app, $"ALTER TABLE `{table}` ADD COLUMN `x` int");
            await DeniedAsync(app, $"DROP TABLE `{table}`");
            await DeniedAsync(app, $"TRUNCATE TABLE `{table}`");
            await DeniedAsync(app, $"CREATE INDEX `x` ON `{table}` ((1))");
        }
        // The protection of what is only added to is the same as before.
        await DeniedAsync(app, "DELETE FROM `admin_audit_events`");
        await DeniedAsync(app, "UPDATE `inventory_movements` SET `Note` = 'x'");
        await DeniedAsync(app, "DELETE FROM `__EFMigrationsHistory`");
    }

    private async Task DeniedAsync(MySqlConnection app, string sql) => await new SqlProof("Food grants", output).RefusedAsync(app, sql, MySqlErrors.NoPrivilege);
}
