using MySqlConnector;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>What a runtime account can do with the food partner and menu tables after scripts/db/runtime-user-grants.sql, and what it cannot.</summary>
[Collection(RuntimeGrantsTestGroup.Name)]
public sealed class FoodPartnerGrantsMySqlTests(RuntimeGrantsFixture fixture, ITestOutputHelper output) : IClassFixture<RuntimeGrantsFixture>, IAsyncLifetime
{
    private static readonly string[] Kept = ["food_order_items", "food_order_item_addons", "food_order_contacts", "food_order_events", "food_payment_events", "food_payment_notifications"];
    private static readonly string[] Tables = ["partner_organizations", "food_businesses", "partner_memberships", "food_outlets", "food_outlet_staff", "food_outlet_hours", "food_outlet_closures", "food_outlet_service_areas",
        "food_menus", "food_menu_categories", "food_menu_items", "food_item_variants", "food_addon_groups", "food_addons",
        "food_carts", "food_cart_items", "food_cart_item_addons", "food_quotes",
        "food_orders", "food_payment_attempts", .. Kept];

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
        var (order, ordered, attempt) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (category, item, group, cart, line) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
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
                     FoodMenuSchemaMySqlTests.Group(group, item), FoodMenuSchemaMySqlTests.AddOn(group),
                     FoodCartSchemaMySqlTests.Cart(cart, fixture.Seeded.PartnerOwnerId, outlet), FoodCartSchemaMySqlTests.LineOfOnlyDish(line, cart, "A"), FoodCartSchemaMySqlTests.OnlyAddOn(line),
                     FoodCheckoutSchemaMySqlTests.Quote(fixture.Seeded.PartnerOwnerId, outlet),
                     FoodOrderSchemaMySqlTests.Order(order, fixture.Seeded.PartnerOwnerId, id, outlet, ("ReceivedAtUtc", "'2026-12-28'"), ("AcceptBeforeUtc", "'2026-12-29'")), FoodOrderSchemaMySqlTests.Contact(order), FoodOrderSchemaMySqlTests.Item(ordered, order),
                     FoodOrderSchemaMySqlTests.AddOn(ordered), FoodOrderSchemaMySqlTests.Event(order, fixture.Seeded.PartnerOwnerId),
                     FoodPaymentSchemaMySqlTests.Attempt(attempt, order), FoodPaymentSchemaMySqlTests.Event(attempt), FoodPaymentSchemaMySqlTests.Notification(attempt),
                     "INSERT INTO `outbox_messages` (`Id`, `EventType`, `Payload`, `OccurredAt`, `IdempotencyKey`) VALUES (UUID(), 'food.order.received', '{}', '2026-12-28', 'grants')"
                 })
            await proof.AcceptedAsync(app, sql, sql == "START TRANSACTION" ? 0 : 1);
        foreach (var table in Tables)
            foreach (var strength in Kept.Contains(table) ? new[] { "" } : ["FOR SHARE", "FOR UPDATE"])
                Assert.Single(await ShopMigrationKit.RowsAsync(app, $"SELECT 1 FROM `{table}` {strength}"));
        await proof.AcceptedAsync(app, "UPDATE `food_outlets` SET `PauseVersion` = 2");
        await proof.AcceptedAsync(app, "UPDATE `partner_memberships` SET `Role` = 'Owner'");
        await proof.AcceptedAsync(app, "UPDATE `food_menu_items` SET `SoldOutAtUtc` = UTC_TIMESTAMP(6)");
        await proof.AcceptedAsync(app, "UPDATE `food_carts` SET `Version` = 2");
        await proof.AcceptedAsync(app, "UPDATE `food_quotes` SET `ConsumedAtUtc` = UTC_TIMESTAMP(6)");
        // Where an order stands can change, and the copies in it never.
        await proof.AcceptedAsync(app, "UPDATE `food_orders` SET `Version` = 2");
        await proof.AcceptedAsync(app, "UPDATE `outbox_messages` SET `Attempts` = 1 WHERE `IdempotencyKey` = 'grants'");
        await proof.AcceptedAsync(app, "UPDATE `food_payment_attempts` SET `FailureCode` = 'x'");
        foreach (var (table, column) in new[] { ("food_order_items", "ItemName"), ("food_order_item_addons", "AddOnName"), ("food_order_contacts", "ContactPhone"), ("food_order_events", "Reason"), ("food_payment_events", "Reason"), ("food_payment_notifications", "Kind") })
        {
            await DeniedAsync(app, $"UPDATE `{table}` SET `{column}` = 'x'");
            await DeniedAsync(app, $"DELETE FROM `{table}`");
        }
        // The only rows that the application deletes. The choices of a line go with it.
        await proof.AcceptedAsync(app, "DELETE FROM `food_cart_items`");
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
