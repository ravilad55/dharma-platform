using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit.Abstractions;
using RowsOf = Dharma.Admin.Api.Tests.FoodPartnerSchemaMySqlTests.RowsOf;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The migration <c>AddFoodCarts</c> (doc 32 §5) on the isolated MySQL test server: three new tables and nothing else. The rules of the database are shown with
/// plain SQL, so that the database alone decides.
/// </summary>
public sealed class FoodCartSchemaMySqlTests(ITestOutputHelper output)
{
    private const string PreviousMigration = "20261227151044_AddFoodOutletServiceAreas";
    private const string CartMigration = "20261228071250_AddFoodCarts";
    private static readonly string[] Tables = ["food_cart_item_addons", "food_cart_items", "food_carts"];

    internal static string Cart(Guid id, Guid customer, Guid? outlet) => "INSERT INTO `food_carts` (`Id`, `CustomerId`, `OutletId`, `LastActivityAtUtc`, `CreatedAtUtc`) " +
        $"VALUES ('{id}', '{customer}', {(outlet is null ? "NULL" : $"'{outlet}'")}, '2026-12-28', '2026-12-28')";

    /// <summary>A line with the only size of the only dish in the database.</summary>
    internal static string LineOfOnlyDish(Guid id, Guid cart, string key, int quantity = 1, long price = 100) =>
        "INSERT INTO `food_cart_items` (`Id`, `CartId`, `ItemId`, `VariantId`, `ChoiceKey`, `Quantity`, `AddedUnitPriceMinor`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
        $"SELECT '{id}', '{cart}', `ItemId`, `Id`, '{key}', {quantity}, {price}, '2026-12-28', '2026-12-28' FROM `food_item_variants`";

    internal static string OnlyAddOn(Guid line) => $"INSERT INTO `food_cart_item_addons` (`CartItemId`, `AddOnId`) SELECT '{line}', `Id` FROM `food_addons`";

    private static async Task SeedMenuAsync(MySqlConnection connection)
    {
        await RowsOf.SeedAsync(connection);
        var (category, item, group) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        foreach (var sql in new[] { FoodMenuSchemaMySqlTests.Menu(RowsOf.OutletOfA), FoodMenuSchemaMySqlTests.Category(category, RowsOf.OutletOfA, "Main"),
                     FoodMenuSchemaMySqlTests.Item(item, RowsOf.OutletOfA, category, "Samosa", RowsOf.OwnerUser), FoodMenuSchemaMySqlTests.Variant(item, null),
                     FoodMenuSchemaMySqlTests.Group(group, item), FoodMenuSchemaMySqlTests.AddOn(group) })
            await RowsOf.ExecuteAsync(connection, sql);
    }

    [Fact]
    public async Task UpDownUp_OnRetailPartnerAndMenuData_AddsThreeTables_AndChangesNoOther()
    {
        await using var database = MigrationDatabase.CreateNew("foodcartmig");
        await ReservationWorld.CreateAsync(database, PreviousMigration);
        await using var connection = await database.OpenAsync();
        await new SqlProof("Cart", output).DatabaseAsync(connection);
        await SeedMenuAsync(connection);
        var before = await DatabaseState.CaptureAsync(connection);

        await database.MigrateToAsync(CartMigration);
        var up = await DatabaseState.CaptureAsync(connection);
        Assert.Equal(Tables, up.Tables.Keys.Except(before.Tables.Keys).Order(StringComparer.Ordinal));
        var others = new SortedDictionary<string, TableState>(up.Tables.Where(table => !Tables.Contains(table.Key)).ToDictionary(), StringComparer.Ordinal);
        DatabaseState.AssertSame(before, up with { Tables = others }, "after Up", ["__EFMigrationsHistory"]);
        Assert.All(Tables, table => Assert.Equal(0, up.Tables[table].Rows));
        Assert.Empty(await ShopMigrationKit.OrphansAsync(connection));
        await using (var db = database.CreateContext())
        {
            var all = db.Database.GetMigrations().ToList();
            Assert.Equal(PreviousMigration, all[all.IndexOf(CartMigration) - 1]);
            Assert.Equal(CartMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
        }

        await database.MigrateToAsync(PreviousMigration);
        ReservationMigrationMySqlTests.AssertSameState(before, await DatabaseState.CaptureAsync(connection), "after Down");
        await database.MigrateToAsync(CartMigration);
        ReservationMigrationMySqlTests.AssertSameState(up, await DatabaseState.CaptureAsync(connection), "after Up again");
    }

    [Fact]
    public async Task Down_IsRefusedAsSoonAsACartExists_AndChangesNothing()
    {
        await using var database = MigrationDatabase.CreateNew("foodcartmig");
        await database.MigrateToAsync(CartMigration);
        await using var connection = await database.OpenAsync();
        await RowsOf.SeedAsync(connection);
        await RowsOf.ExecuteAsync(connection, Cart(Guid.NewGuid(), RowsOf.OwnerUser, null));
        var before = await DatabaseState.CaptureAsync(connection);
        var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateToAsync(PreviousMigration)));
        new SqlProof("Cart", output).Refused("Down with one cart", error, MySqlErrors.Check, "Refused_food_cart_data_exists");
        DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after the refused Down");
    }

    [Fact]
    public async Task TheTables_HaveExactlyTheAgreedKeysAndRules()
    {
        await using var database = MigrationDatabase.CreateNew("foodcartmig");
        await database.MigrateToAsync(CartMigration);
        await using var connection = await database.OpenAsync();
        await SeedMenuAsync(connection);
        const string ours = "`TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` LIKE 'food\\_cart%'";
        var indexes = await ShopMigrationKit.RowsAsync(connection, "SELECT CONCAT(`TABLE_NAME`, ' ', IF(MAX(`NON_UNIQUE`) = 0, 'unique ', ''), GROUP_CONCAT(`COLUMN_NAME` ORDER BY `SEQ_IN_INDEX`)) " +
            $"FROM information_schema.STATISTICS WHERE {ours} GROUP BY `TABLE_NAME`, `INDEX_NAME`");
        Assert.Equal(["food_cart_item_addons AddOnId", "food_cart_item_addons unique CartItemId,AddOnId", "food_cart_items ItemId", "food_cart_items VariantId", "food_cart_items unique CartId,ChoiceKey",
            "food_cart_items unique Id", "food_carts OutletId", "food_carts unique CustomerId", "food_carts unique Id"], indexes.Select(row => row[0]).Order(StringComparer.Ordinal));
        var keys = await ShopMigrationKit.RowsAsync(connection, "SELECT CONCAT(`TABLE_NAME`, ' ', `REFERENCED_TABLE_NAME`, ' ', `DELETE_RULE`) FROM information_schema.REFERENTIAL_CONSTRAINTS " +
            "WHERE `CONSTRAINT_SCHEMA` = DATABASE() AND `TABLE_NAME` LIKE 'food\\_cart%'");
        Assert.Equal(["food_cart_item_addons food_addons RESTRICT", "food_cart_item_addons food_cart_items CASCADE", "food_cart_items food_carts CASCADE", "food_cart_items food_item_variants RESTRICT",
            "food_cart_items food_menu_items RESTRICT", "food_carts food_outlets RESTRICT", "food_carts users RESTRICT"], keys.Select(row => row[0]).Order(StringComparer.Ordinal));

        var proof = new SqlProof("Cart", output);
        var (cart, line) = (Guid.NewGuid(), Guid.NewGuid());
        await proof.AcceptedAsync(connection, Cart(cart, RowsOf.OwnerUser, RowsOf.OutletOfA));
        await proof.RefusedAsync(connection, Cart(Guid.NewGuid(), RowsOf.OwnerUser, RowsOf.OutletOfB), MySqlErrors.Duplicate);
        await proof.RefusedAsync(connection, Cart(Guid.NewGuid(), Guid.NewGuid(), null), MySqlErrors.NoReferencedRow, "FK_food_carts_users_CustomerId");
        await proof.AcceptedAsync(connection, LineOfOnlyDish(line, cart, "A", 99));
        await proof.RefusedAsync(connection, LineOfOnlyDish(Guid.NewGuid(), cart, "A"), MySqlErrors.Duplicate);
        foreach (var quantity in new[] { 0, -1, 100 }) await proof.RefusedAsync(connection, LineOfOnlyDish(Guid.NewGuid(), cart, "B", quantity), MySqlErrors.Check, "CK_food_cart_items_quantity");
        await proof.RefusedAsync(connection, LineOfOnlyDish(Guid.NewGuid(), cart, "B", price: 0), MySqlErrors.Check, "CK_food_cart_items_price");
        await proof.RefusedAsync(connection, LineOfOnlyDish(Guid.NewGuid(), Guid.NewGuid(), "B"), MySqlErrors.NoReferencedRow, "FK_food_cart_items_food_carts_CartId");
        await proof.RefusedAsync(connection, "UPDATE `food_carts` SET `Version` = 0", MySqlErrors.Check, "CK_food_carts_version");
        await proof.AcceptedAsync(connection, OnlyAddOn(line));
        await proof.RefusedAsync(connection, OnlyAddOn(line), MySqlErrors.Duplicate);
        // A cart goes with everything in it, and takes nothing of the menu along.
        await proof.AcceptedAsync(connection, "DELETE FROM `food_carts`");
        Assert.Equal(["0", "0", "1", "1"], (await ShopMigrationKit.RowsAsync(connection, "SELECT (SELECT COUNT(*) FROM `food_cart_items`), (SELECT COUNT(*) FROM `food_cart_item_addons`), " +
            "(SELECT COUNT(*) FROM `food_menu_items`), (SELECT COUNT(*) FROM `food_addons`)")).Single());
    }
}
