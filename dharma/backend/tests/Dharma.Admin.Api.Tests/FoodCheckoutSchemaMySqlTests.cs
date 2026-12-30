using Microsoft.EntityFrameworkCore;
using Xunit.Abstractions;
using RowsOf = Dharma.Admin.Api.Tests.FoodPartnerSchemaMySqlTests.RowsOf;

namespace Dharma.Admin.Api.Tests;

/// <summary>The migration <c>AddFoodCheckout</c> (doc 33 §3) on the isolated MySQL test server: three columns of the outlets that mean "none", and one new table.</summary>
public sealed class FoodCheckoutSchemaMySqlTests(ITestOutputHelper output)
{
    private const string PreviousMigration = "20261228071250_AddFoodCarts";
    private const string CheckoutMigration = "20261228093727_AddFoodCheckout";

    internal static string Quote(Guid customer, Guid outlet, string fulfilment = "Takeaway", Guid? address = null, long items = 100, long fee = 0, long tax = 0, long? total = null, int minutes = 10) =>
        "INSERT INTO `food_quotes` (`CustomerId`, `QuoteId`, `OutletId`, `CartVersion`, `Fulfilment`, `AddressId`, `ItemsMinor`, `DeliveryFeeMinor`, `AddedTaxMinor`, `TotalMinor`, `NeedsConfirmation`, `Fingerprint`, " +
        $"`CreatedAtUtc`, `ExpiresAtUtc`) VALUES ('{customer}', UUID(), '{outlet}', 1, '{fulfilment}', {(address is null ? "NULL" : $"'{address}'")}, {items}, {fee}, {tax}, {total ?? items + fee + tax}, 0, " +
        $"REPEAT('A', 64), '2026-12-28 07:00', DATE_ADD('2026-12-28 07:00', INTERVAL {minutes} MINUTE))";

    [Fact]
    public async Task UpDownUp_AddsOneTableAndThreeColumns_AndChangesNoOtherTable()
    {
        await using var database = MigrationDatabase.CreateNew("foodcheckmig");
        await ReservationWorld.CreateAsync(database, PreviousMigration);
        await using var connection = await database.OpenAsync();
        await new SqlProof("Checkout", output).DatabaseAsync(connection);
        await RowsOf.SeedAsync(connection);
        const string oldColumns = "SELECT `Id`, `OrganizationId`, `Status`, `Name`, `PostalCode`, `Version`, `UpdatedAtUtc` FROM `food_outlets` ORDER BY `Id`";
        var (before, outlets) = (await DatabaseState.CaptureAsync(connection), await ShopMigrationKit.RowsAsync(connection, oldColumns));
        Assert.NotEmpty(outlets);

        await database.MigrateToAsync(CheckoutMigration);
        var up = await DatabaseState.CaptureAsync(connection);
        Assert.Equal(["food_quotes"], up.Tables.Keys.Except(before.Tables.Keys));
        static DatabaseState Others(DatabaseState state) =>
            state with { Tables = new SortedDictionary<string, TableState>(state.Tables.Where(table => table.Key is not ("food_quotes" or "food_outlets")).ToDictionary(), StringComparer.Ordinal) };
        DatabaseState.AssertSame(Others(before), Others(up), "after Up", ["__EFMigrationsHistory"]);
        Assert.Equal(0, up.Tables["food_quotes"].Rows);
        Assert.Equal(outlets, await ShopMigrationKit.RowsAsync(connection, oldColumns));
        Assert.All(await ShopMigrationKit.RowsAsync(connection, "SELECT `MinimumOrderMinor`, `DeliveryFeeMinor`, `CollectionInstructions` IS NULL FROM `food_outlets`"), row => Assert.Equal(["0", "0", "1"], row));
        Assert.Empty(await ShopMigrationKit.OrphansAsync(connection));
        await using (var db = database.CreateContext())
        {
            var all = db.Database.GetMigrations().ToList();
            Assert.Equal(PreviousMigration, all[all.IndexOf(CheckoutMigration) - 1]);
            Assert.Equal(CheckoutMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
        }

        await database.MigrateToAsync(PreviousMigration);
        ReservationMigrationMySqlTests.AssertSameState(before, await DatabaseState.CaptureAsync(connection), "after Down");
        await database.MigrateToAsync(CheckoutMigration);
        ReservationMigrationMySqlTests.AssertSameState(up, await DatabaseState.CaptureAsync(connection), "after Up again");
    }

    [Fact]
    public async Task Down_IsRefusedAsSoonAsAQuoteOrTermsExist_AndChangesNothing()
    {
        await using var database = MigrationDatabase.CreateNew("foodcheckmig");
        await database.MigrateToAsync(CheckoutMigration);
        await using var connection = await database.OpenAsync();
        await RowsOf.SeedAsync(connection);
        foreach (var (add, undo) in new[]
                 {
                     (Quote(RowsOf.OwnerUser, RowsOf.OutletOfA), "DELETE FROM `food_quotes`"),
                     ("UPDATE `food_outlets` SET `MinimumOrderMinor` = 1", "UPDATE `food_outlets` SET `MinimumOrderMinor` = 0"),
                     ("UPDATE `food_outlets` SET `DeliveryFeeMinor` = 1", "UPDATE `food_outlets` SET `DeliveryFeeMinor` = 0"),
                     ("UPDATE `food_outlets` SET `CollectionInstructions` = 'x'", "UPDATE `food_outlets` SET `CollectionInstructions` = NULL")
                 })
        {
            await RowsOf.ExecuteAsync(connection, add);
            var before = await DatabaseState.CaptureAsync(connection);
            var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateToAsync(PreviousMigration)));
            new SqlProof("Checkout", output).Refused("Down after: " + add[..45], error, MySqlErrors.Check, "Refused_food_checkout_data_exists");
            DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after the refused Down");
            await RowsOf.ExecuteAsync(connection, undo);
        }
        await database.MigrateToAsync(PreviousMigration);
    }

    [Fact]
    public async Task TheDatabase_KeepsTheRulesOfQuotesAndTerms()
    {
        await using var database = MigrationDatabase.CreateNew("foodcheckmig");
        await database.MigrateToAsync(CheckoutMigration);
        await using var connection = await database.OpenAsync();
        await RowsOf.SeedAsync(connection);
        var keys = await ShopMigrationKit.RowsAsync(connection, "SELECT CONCAT(`REFERENCED_TABLE_NAME`, ' ', `DELETE_RULE`) FROM information_schema.REFERENTIAL_CONSTRAINTS WHERE `CONSTRAINT_SCHEMA` = DATABASE() AND `TABLE_NAME` = 'food_quotes'");
        Assert.Equal(["food_outlets RESTRICT", "users RESTRICT"], keys.Select(row => row[0]).Order(StringComparer.Ordinal));

        var proof = new SqlProof("Checkout", output);
        var (customer, outlet) = (RowsOf.OwnerUser, RowsOf.OutletOfA);
        const string amounts = "CK_food_quotes_amounts", way = "CK_food_quotes_fulfilment";
        await proof.RefusedAsync(connection, Quote(customer, outlet, items: 0), MySqlErrors.Check, amounts);
        await proof.RefusedAsync(connection, Quote(customer, outlet, fee: -1), MySqlErrors.Check, amounts);
        await proof.RefusedAsync(connection, Quote(customer, outlet, tax: -1), MySqlErrors.Check, amounts);
        await proof.RefusedAsync(connection, Quote(customer, outlet, total: 99), MySqlErrors.Check, amounts);
        await proof.RefusedAsync(connection, Quote(customer, outlet, "Delivery"), MySqlErrors.Check, way);
        await proof.RefusedAsync(connection, Quote(customer, outlet, "Takeaway", Guid.NewGuid()), MySqlErrors.Check, way);
        await proof.RefusedAsync(connection, Quote(customer, outlet, "DineIn"), MySqlErrors.Check, way);
        await proof.RefusedAsync(connection, Quote(customer, outlet, "takeaway"), MySqlErrors.Check, way);
        await proof.RefusedAsync(connection, Quote(customer, outlet, minutes: 0), MySqlErrors.Check, "CK_food_quotes_times");
        await proof.RefusedAsync(connection, Quote(Guid.NewGuid(), outlet), MySqlErrors.NoReferencedRow, "FK_food_quotes_users_CustomerId");
        await proof.RefusedAsync(connection, Quote(customer, Guid.NewGuid()), MySqlErrors.NoReferencedRow, "FK_food_quotes_food_outlets_OutletId");
        // The address has no foreign key, because customers may delete it.
        await proof.AcceptedAsync(connection, Quote(customer, outlet, "Delivery", Guid.NewGuid(), fee: 30, tax: 5));
        await proof.RefusedAsync(connection, Quote(customer, outlet), MySqlErrors.Duplicate);
        foreach (var wrong in new[] { "`MinimumOrderMinor` = -1", "`MinimumOrderMinor` = 1000001", "`DeliveryFeeMinor` = -1", "`DeliveryFeeMinor` = 100001" })
            await proof.RefusedAsync(connection, $"UPDATE `food_outlets` SET {wrong}", MySqlErrors.Check, "CK_food_outlets_order_terms");
        await proof.AcceptedAsync(connection, $"UPDATE `food_outlets` SET `MinimumOrderMinor` = 1000000, `DeliveryFeeMinor` = 100000 WHERE `Id` = '{outlet}'");
    }
}
