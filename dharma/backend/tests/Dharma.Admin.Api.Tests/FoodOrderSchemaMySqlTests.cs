using Dharma.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit.Abstractions;
using RowsOf = Dharma.Admin.Api.Tests.FoodPartnerSchemaMySqlTests.RowsOf;

namespace Dharma.Admin.Api.Tests;

/// <summary>The migration <c>AddFoodOrders</c> (doc 34 §2) on the isolated MySQL test server: five new tables and one new column of the quotes.</summary>
public sealed class FoodOrderSchemaMySqlTests(ITestOutputHelper output)
{
    private const string PreviousMigration = "20261228093727_AddFoodCheckout";
    private const string OrdersMigration = "20261228142113_AddFoodOrders";
    private static readonly string[] NewTables = ["food_order_contacts", "food_order_events", "food_order_item_addons", "food_order_items", "food_orders"];

    private static string Insert(string table, Dictionary<string, string> values, params (string Column, string Value)[] changes)
    {
        foreach (var (column, value) in changes) values[column] = value;
        return $"INSERT INTO `{table}` ({string.Join(", ", values.Keys.Select(column => $"`{column}`"))}) VALUES ({string.Join(", ", values.Values)})";
    }

    /// <summary>A takeaway order for cash. The changes are SQL expressions.</summary>
    internal static string Order(Guid id, Guid customer, Guid business, Guid outlet, params (string Column, string Value)[] changes) => Insert("food_orders", new()
    {
        ["Id"] = $"'{id}'", ["Reference"] = $"'{id.ToString("N")[..16]}'", ["CustomerId"] = $"'{customer}'", ["BusinessId"] = $"'{business}'", ["OutletId"] = $"'{outlet}'", ["OutletName"] = "'Kothrud'", ["OutletKind"] = "'Restaurant'",
        ["QuoteId"] = "UUID()", ["CartVersion"] = "1", ["Fulfilment"] = "'Takeaway'", ["Status"] = "'Placed'", ["PaymentMethod"] = "'Cod'", ["PaymentStatus"] = "'Pending'", ["Currency"] = "'INR'", ["ItemsMinor"] = "100",
        ["AddOnsMinor"] = "20", ["DeliveryFeeMinor"] = "0", ["TaxMode"] = "'included_in_prices'", ["AddedTaxMinor"] = "0", ["TotalMinor"] = "100", ["CollectionLine1"] = "'1 Temple Road'", ["CollectionPostalCode"] = "'411038'",
        ["IdempotencyKey"] = "UUID()", ["CreatedAtUtc"] = "'2026-12-28'", ["UpdatedAtUtc"] = "'2026-12-28'"
    }, changes);

    internal static string Contact(Guid order, params (string Column, string Value)[] changes) =>
        Insert("food_order_contacts", new() { ["OrderId"] = $"'{order}'", ["ContactPhone"] = "'+919100000001'" }, changes);

    internal static string Item(Guid id, Guid order, params (string Column, string Value)[] changes) => Insert("food_order_items", new()
    {
        ["Id"] = $"'{id}'", ["OrderId"] = $"'{order}'", ["Position"] = "1", ["ItemId"] = "UUID()", ["ItemName"] = "'Samosa'", ["VariantId"] = "UUID()", ["Quantity"] = "2", ["BasePriceMinor"] = "40", ["AddOnsMinor"] = "10",
        ["UnitPriceMinor"] = "50", ["LineTotalMinor"] = "100"
    }, changes);

    internal static string AddOn(Guid item, params (string Column, string Value)[] changes) => Insert("food_order_item_addons", new()
    {
        ["OrderItemId"] = $"'{item}'", ["AddOnId"] = "UUID()", ["AddOnName"] = "'Naan'", ["GroupId"] = "UUID()", ["GroupName"] = "'Bread'", ["Quantity"] = "2", ["PriceMinor"] = "10", ["TotalMinor"] = "20"
    }, changes);

    internal static string Event(Guid order, Guid customer, params (string Column, string Value)[] changes) => Insert("food_order_events", new()
    {
        ["OrderId"] = $"'{order}'", ["Sequence"] = "1", ["ToStatus"] = "'Placed'", ["ActorType"] = "'Customer'", ["ActorUserId"] = $"'{customer}'", ["CorrelationId"] = "'c'", ["CreatedAtUtc"] = "'2026-12-28'"
    }, changes);

    [Fact]
    public async Task UpDownUp_AddsFiveTablesAndOneColumn_AndChangesNoOtherTable()
    {
        await using var database = MigrationDatabase.CreateNew("foodordermig");
        await ReservationWorld.CreateAsync(database, PreviousMigration);
        await using var connection = await database.OpenAsync();
        await new SqlProof("Orders", output).DatabaseAsync(connection);
        await RowsOf.SeedAsync(connection);
        await RowsOf.ExecuteAsync(connection, FoodCheckoutSchemaMySqlTests.Quote(RowsOf.OwnerUser, RowsOf.OutletOfA));
        const string oldColumns = "SELECT `CustomerId`, `QuoteId`, `CartVersion`, `TotalMinor`, `Fingerprint`, `CreatedAtUtc`, `ExpiresAtUtc` FROM `food_quotes`";
        var (before, quotes) = (await DatabaseState.CaptureAsync(connection), await ShopMigrationKit.RowsAsync(connection, oldColumns));
        Assert.Single(quotes);

        await database.MigrateToAsync(OrdersMigration);
        var up = await DatabaseState.CaptureAsync(connection);
        Assert.Equal(NewTables, up.Tables.Keys.Except(before.Tables.Keys));
        static DatabaseState Others(DatabaseState state) =>
            state with { Tables = new SortedDictionary<string, TableState>(state.Tables.Where(table => table.Key != "food_quotes" && !NewTables.Contains(table.Key)).ToDictionary(), StringComparer.Ordinal) };
        DatabaseState.AssertSame(Others(before), Others(up), "after Up", ["__EFMigrationsHistory"]);
        Assert.All(NewTables, table => Assert.Equal(0, up.Tables[table].Rows));
        // The quotes keep their rows, and none of them is used.
        Assert.Equal(quotes, await ShopMigrationKit.RowsAsync(connection, oldColumns));
        Assert.Equal(["1"], (await ShopMigrationKit.RowsAsync(connection, "SELECT `ConsumedAtUtc` IS NULL FROM `food_quotes`")).Single());
        Assert.Empty(await ShopMigrationKit.OrphansAsync(connection));
        await using (var db = database.CreateContext())
        {
            var all = db.Database.GetMigrations().ToList();
            Assert.Equal(PreviousMigration, all[all.IndexOf(OrdersMigration) - 1]);
            Assert.Equal(OrdersMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
        }

        await database.MigrateToAsync(PreviousMigration);
        ReservationMigrationMySqlTests.AssertSameState(before, await DatabaseState.CaptureAsync(connection), "after Down");
        await database.MigrateToAsync(OrdersMigration);
        ReservationMigrationMySqlTests.AssertSameState(up, await DatabaseState.CaptureAsync(connection), "after Up again");
    }

    [Fact]
    public async Task Down_IsRefusedAsSoonAsAnOrderExists_AndChangesNothing()
    {
        await using var database = MigrationDatabase.CreateNew("foodordermig");
        await database.MigrateToAsync(OrdersMigration);
        await using var connection = await database.OpenAsync();
        await RowsOf.SeedAsync(connection);
        await RowsOf.ExecuteAsync(connection, Order(Guid.NewGuid(), RowsOf.OwnerUser, RowsOf.A, RowsOf.OutletOfA));
        var before = await DatabaseState.CaptureAsync(connection);
        var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateToAsync(PreviousMigration)));
        new SqlProof("Orders", output).Refused("Down with an order", error, MySqlErrors.Check, "Refused_food_orders_exist");
        DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after the refused Down");
    }

    [Fact]
    public async Task TheDatabase_KeepsTheRulesOfOrders()
    {
        await using var database = MigrationDatabase.CreateNew("foodordermig");
        await database.MigrateToAsync(OrdersMigration);
        await using var connection = await database.OpenAsync();
        await RowsOf.SeedAsync(connection);
        var keys = await ShopMigrationKit.RowsAsync(connection, "SELECT CONCAT(`TABLE_NAME`, ' ', `REFERENCED_TABLE_NAME`, ' ', `DELETE_RULE`) FROM information_schema.REFERENTIAL_CONSTRAINTS " +
            "WHERE `CONSTRAINT_SCHEMA` = DATABASE() AND (`TABLE_NAME` LIKE 'food\\_order%' OR `REFERENCED_TABLE_NAME` LIKE 'food\\_order%')");
        // Nothing of the menu, of the addresses, or of Pooja Samagri.
        Assert.Equal(["food_order_contacts food_orders RESTRICT", "food_order_events food_orders RESTRICT", "food_order_events users RESTRICT", "food_order_item_addons food_order_items RESTRICT",
            "food_order_items food_orders RESTRICT", "food_orders food_outlets RESTRICT", "food_orders users RESTRICT"], keys.Select(row => row[0]).Order(StringComparer.Ordinal));

        var proof = new SqlProof("Orders", output);
        string New(params (string, string)[] changes) => Order(Guid.NewGuid(), RowsOf.OwnerUser, RowsOf.A, RowsOf.OutletOfA, changes);
        async Task Refused(string constraint, params (string, string)[][] all)
        {
            foreach (var changes in all) await proof.RefusedAsync(connection, New(changes), MySqlErrors.Check, constraint);
        }
        (string, string) delivery = ("Fulfilment", "'Delivery'"), noStreet = ("CollectionLine1", "NULL"), noPin = ("CollectionPostalCode", "NULL"), online = ("PaymentMethod", "'Online'");
        await Refused("CK_food_orders_amounts", [("ItemsMinor", "0"), ("TotalMinor", "0"), ("AddOnsMinor", "0")], [("AddOnsMinor", "-1")], [("AddOnsMinor", "100")], [("TotalMinor", "99")], [("AddedTaxMinor", "-1"), ("TotalMinor", "99")],
            [("DeliveryFeeMinor", "5"), ("TotalMinor", "105")], [delivery, noStreet, noPin, ("DeliveryFeeMinor", "-5"), ("TotalMinor", "95")], [("Currency", "'USD'")]);
        await Refused("CK_food_orders_codes", [("OutletKind", "'Shop'"), noStreet, noPin], [("Status", "'placed'")], [("PaymentStatus", "'Paid'")], [("PaymentMethod", "'Card'")]);
        // Nobody can write that an online order is ready before its payment, or that cash is awaited in advance.
        await Refused("CK_food_orders_payment", [online], [("Status", "'PendingPayment'")]);
        await Refused("CK_food_orders_collection", [("OutletKind", "'CloudKitchen'")], [delivery], [delivery, noStreet, noPin, ("CollectionInstructions", "'x'")], [noStreet], [noPin], [noStreet, noPin, ("CollectionLine2", "'x'")]);
        await Refused("CK_food_orders_version", [("Version", "0")]);

        var (order, item) = (Guid.NewGuid(), Guid.NewGuid());
        await proof.AcceptedAsync(connection, Order(order, RowsOf.OwnerUser, RowsOf.A, RowsOf.OutletOfA, ("QuoteId", $"'{order}'"), ("IdempotencyKey", "'Key'")));
        await proof.RefusedAsync(connection, New(("QuoteId", $"'{order}'")), MySqlErrors.Duplicate, "IX_food_orders_QuoteId");
        await proof.RefusedAsync(connection, New(("IdempotencyKey", "'Key'")), MySqlErrors.Duplicate, "IX_food_orders_CustomerId_IdempotencyKey");
        await proof.RefusedAsync(connection, New(("Reference", $"'{order.ToString("N")[..16]}'")), MySqlErrors.Duplicate, "IX_food_orders_Reference");
        await proof.AcceptedAsync(connection, New(("IdempotencyKey", "'key'")));
        await proof.AcceptedAsync(connection, New(("IdempotencyKey", "'Key'"), ("CustomerId", $"'{RowsOf.ManagerUser}'")));
        await proof.AcceptedAsync(connection, New(online, ("Status", "'PendingPayment'")));
        await proof.AcceptedAsync(connection, New(("OutletKind", "'CloudKitchen'"), noStreet, noPin, ("CollectionInstructions", "'Ring'")));
        await proof.AcceptedAsync(connection, New(delivery, noStreet, noPin, ("DeliveryFeeMinor", "30"), ("AddedTaxMinor", "5"), ("TotalMinor", "135")));
        await proof.RefusedAsync(connection, New(("CustomerId", "UUID()")), MySqlErrors.NoReferencedRow, "FK_food_orders_users_CustomerId");
        // The outlet must belong to the business.
        await proof.RefusedAsync(connection, New(("BusinessId", $"'{RowsOf.B}'")), MySqlErrors.NoReferencedRow, "FK_food_orders_food_outlets");

        await proof.RefusedAsync(connection, Contact(order, ("AddressLine1", "'2 Test Lane'")), MySqlErrors.Check, "CK_food_order_contacts_address");
        await proof.RefusedAsync(connection, Contact(Guid.NewGuid()), MySqlErrors.NoReferencedRow);
        await proof.AcceptedAsync(connection, Contact(order));
        foreach (var wrong in new (string, string)[] { ("Quantity", "0"), ("Quantity", "100"), ("Position", "0") })
            await proof.RefusedAsync(connection, Item(item, order, wrong), MySqlErrors.Check, "CK_food_order_items_");
        foreach (var wrong in new (string, string)[] { ("BasePriceMinor", "39"), ("AddOnsMinor", "-1"), ("UnitPriceMinor", "49"), ("LineTotalMinor", "101") })
            await proof.RefusedAsync(connection, Item(item, order, wrong), MySqlErrors.Check, "CK_food_order_items_amounts");
        await proof.AcceptedAsync(connection, Item(item, order));
        await proof.RefusedAsync(connection, Item(Guid.NewGuid(), order), MySqlErrors.Duplicate, "IX_food_order_items_OrderId_Position");
        foreach (var wrong in new (string, string)[] { ("PriceMinor", "-10"), ("TotalMinor", "19"), ("Quantity", "0") })
            await proof.RefusedAsync(connection, AddOn(item, wrong), MySqlErrors.Check, "CK_food_order_item_addons_amounts");
        await proof.AcceptedAsync(connection, AddOn(item));
        foreach (var (change, constraint) in new[] { (("Sequence", "0"), "sequence"), (("Sequence", "2"), "sequence"), (("FromStatus", "'Placed'"), "sequence"), (("ToStatus", "'Paid'"), "codes"), (("ActorType", "'Partner'"), "codes"), (("ActorUserId", "NULL"), "codes") })
            await proof.RefusedAsync(connection, Event(order, RowsOf.OwnerUser, change), MySqlErrors.Check, "CK_food_order_events_" + constraint);
        await proof.AcceptedAsync(connection, Event(order, RowsOf.OwnerUser));
        // An order cannot disappear, nor who placed and who sells it.
        foreach (var sql in new[] { $"DELETE FROM `food_orders` WHERE `Id` = '{order}'", $"DELETE FROM `food_order_items` WHERE `Id` = '{item}'", $"DELETE FROM `users` WHERE `Id` = '{RowsOf.OwnerUser}'" })
            await proof.RefusedAsync(connection, sql, MySqlErrors.RowIsReferenced);
    }
}
