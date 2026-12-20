using MySqlConnector;
using Xunit.Abstractions;
using static Dharma.Admin.Api.Tests.TwoHosts;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The release check must be able to fail. Real orders are damaged on purpose, one way per check, in a transaction that is rolled back. The database
/// itself refuses most of this damage, so its rules are switched off here first.
/// </summary>
public sealed class InventoryReconciliationScriptTests(TwoHosts hosts, ITestOutputHelper output) : IClassFixture<TwoHosts>
{
    [Fact]
    public async Task EveryCheck_FindsItsOwnKindOfDamage_AndNothingInSoundData()
    {
        var shop = await hosts.NewShopAsync();
        var otherShop = await hosts.NewShopAsync();
        var (one, two) = (await hosts.NewProductAsync(shop, 10), await hosts.NewProductAsync(shop, 10));
        AssertOk(await hosts.StockAsync(shop, one, "stock-count", new { countedQuantity = 10 }));
        AssertOk(await hosts.StockAsync(shop, two, "stock-count", new { countedQuantity = 9, note = "One is missing" }));
        var order = await hosts.PlaceOrderAsync(await hosts.NewCustomerAsync(), (one, 2), (two, 1));
        await hosts.AdvanceAsync(shop, order, "confirm");
        await InventoryReconciliationScript.AssertCleanAsync(hosts.Database, output);

        await using var connection = await hosts.Database.OpenAsync();
        foreach (var rule in await ShopMigrationKit.RowsAsync(connection,
            "SELECT `TABLE_NAME`, `CONSTRAINT_NAME` FROM information_schema.TABLE_CONSTRAINTS WHERE `CONSTRAINT_SCHEMA` = DATABASE() AND `CONSTRAINT_TYPE` = 'CHECK'"))
            await RunAsync(connection, null, $"ALTER TABLE `{rule[0]}` ALTER CHECK `{rule[1]}` NOT ENFORCED");
        await RunAsync(connection, null, "SET SESSION foreign_key_checks = 0");

        var damage = new (string Check, string Sql)[]
        {
            ("01", $"UPDATE `inventory_items` SET `ReservedQuantity` = `OnHandQuantity` + 1 WHERE `ProductId` = '{one}'"),
            ("02", $"UPDATE `inventory_items` SET `OnHandQuantity` = `OnHandQuantity` + 1 WHERE `ProductId` = '{one}'"),
            ("03", $"UPDATE `inventory_movements` SET `OnHandBefore` = `OnHandBefore` + 1, `OnHandAfter` = `OnHandAfter` + 1 WHERE `OrderId` = '{order}' AND `ProductId` = '{one}'"),
            ("04", $"UPDATE `inventory_items` SET `ReservedQuantity` = `ReservedQuantity` - 1 WHERE `ProductId` = '{one}'"),
            ("05", $"UPDATE `order_items` SET `Quantity` = `Quantity` + 1 WHERE `OrderId` = '{order}' AND `ProductId` = '{one}'"),
            ("05", $"DELETE FROM `orders` WHERE `Id` = '{order}'"),
            ("06", $"DELETE FROM `inventory_movements` WHERE `OrderId` = '{order}' AND `ProductId` = '{one}'"),
            ("07", $"DELETE FROM `inventory_reservations` WHERE `OrderId` = '{order}' AND `ProductId` = '{one}'"),
            ("08", $"UPDATE `orders` SET `Status` = 7 WHERE `Id` = '{order}'"),
            ("09", $"UPDATE `inventory_movements` SET `ShopId` = '{otherShop.Id}' WHERE `ProductId` = '{one}'"),
            ("10", $"UPDATE `inventory_stock_counts` SET `CountedQuantity` = `CountedQuantity` + 1 WHERE `ProductId` = '{one}'"),
            ("10", $"UPDATE `inventory_stock_counts` SET `MovementId` = NULL WHERE `ProductId` = '{two}'"),
            ("11", $"DELETE FROM `order_status_history` WHERE `OrderId` = '{order}' AND `ToStatus` = 2"),
            ("12", $"DELETE FROM `order_idempotency_records` WHERE `OrderId` = '{order}'"),
            ("13", "DELETE FROM `admin_audit_events`")
        };
        Assert.Equal(InventoryReconciliationScript.Checks, damage.Select(item => item.Check).Distinct().Count());
        foreach (var (check, sql) in damage)
        {
            await using var transaction = await connection.BeginTransactionAsync();
            Assert.NotEqual(0, await RunAsync(connection, transaction, sql));
            var found = await InventoryReconciliationScript.FindAsync(connection, transaction);
            await transaction.RollbackAsync();
            output.WriteLine($"{sql}\n    found by: {string.Join(", ", found.Select(row => row[..2]).Distinct())}");
            Assert.Contains(found, row => row.StartsWith(check, StringComparison.Ordinal));
        }
        await InventoryReconciliationScript.AssertCleanAsync(hosts.Database, output);
    }

    private static async Task<int> RunAsync(MySqlConnection connection, MySqlTransaction? transaction, string sql)
    {
        await using var command = new MySqlCommand(sql, connection, transaction);
        return await command.ExecuteNonQueryAsync();
    }
}
