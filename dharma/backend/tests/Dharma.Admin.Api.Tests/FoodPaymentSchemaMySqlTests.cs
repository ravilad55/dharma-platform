using Dharma.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit.Abstractions;
using RowsOf = Dharma.Admin.Api.Tests.FoodPartnerSchemaMySqlTests.RowsOf;

namespace Dharma.Admin.Api.Tests;

/// <summary>The migration <c>AddFoodPayments</c> (doc 35 §2) on the isolated MySQL test server.</summary>
public sealed class FoodPaymentSchemaMySqlTests(ITestOutputHelper output)
{
    private const string PreviousMigration = "20261228142113_AddFoodOrders";
    private const string PaymentsMigration = "20261228170816_AddFoodPayments";
    private static readonly string[] NewTables = ["food_payment_attempts", "food_payment_events", "food_payment_notifications"];
    private static readonly string[] Changed = ["food_orders", "food_order_events", "food_outlets", .. NewTables];
    private static readonly (string, string)[] Online = [("PaymentMethod", "'Online'"), ("PaymentDueAtUtc", "'2026-12-28 00:10'"), ("NextPaymentCheckAtUtc", "'2026-12-28 00:10'")];

    private static string Insert(string table, Dictionary<string, string> values, (string Column, string Value)[] changes)
    {
        foreach (var (column, value) in changes) values[column] = value;
        return $"INSERT INTO `{table}` ({string.Join(", ", values.Keys.Select(column => $"`{column}`"))}) VALUES ({string.Join(", ", values.Values)})";
    }

    internal static string Attempt(Guid id, Guid order, params (string Column, string Value)[] changes) => Insert("food_payment_attempts", new()
    {
        ["Id"] = $"'{id}'", ["OrderId"] = $"'{order}'", ["Number"] = "1", ["Provider"] = "'test'", ["Status"] = "'Initiated'", ["AmountMinor"] = "100", ["Currency"] = "'INR'", ["GatewayOrderId"] = $"'order_{id}'",
        ["CreatedAtUtc"] = "'2026-12-28'", ["UpdatedAtUtc"] = "'2026-12-28'"
    }, changes);

    internal static string Event(Guid attempt, params (string Column, string Value)[] changes) => Insert("food_payment_events", new()
    {
        ["AttemptId"] = $"'{attempt}'", ["Sequence"] = "1", ["ToStatus"] = "'Pending'", ["Source"] = "'Customer'", ["CorrelationId"] = "'c'", ["CreatedAtUtc"] = "'2026-12-28'"
    }, changes);

    internal static string Notification(Guid attempt, params (string Column, string Value)[] changes) => Insert("food_payment_notifications", new()
    {
        ["Id"] = "UUID()", ["Provider"] = "'test'", ["EventId"] = "'evt_1'", ["Kind"] = "'payment.captured'", ["AttemptId"] = $"'{attempt}'", ["PayloadHash"] = "REPEAT('A', 64)", ["ReceivedAtUtc"] = "'2026-12-28'"
    }, changes);

    private static string Order(Guid id, params (string, string)[] changes) => FoodOrderSchemaMySqlTests.Order(id, RowsOf.OwnerUser, RowsOf.A, RowsOf.OutletOfA, changes);

    [Fact]
    public async Task UpDownUp_KeepsEveryRow_AndChangesNoOtherTable()
    {
        await using var database = MigrationDatabase.CreateNew("foodpaymig");
        await ReservationWorld.CreateAsync(database, PreviousMigration);
        await using var connection = await database.OpenAsync();
        await new SqlProof("Payments", output).DatabaseAsync(connection);
        await RowsOf.SeedAsync(connection);
        // Orders of phase 4C, one for cash and one that waits for a payment.
        await RowsOf.ExecuteAsync(connection, Order(Guid.NewGuid()));
        await RowsOf.ExecuteAsync(connection, Order(Guid.NewGuid(), ("PaymentMethod", "'Online'"), ("Status", "'PendingPayment'")));
        var columns = (await ShopMigrationKit.RowsAsync(connection, "SELECT `COLUMN_NAME` FROM information_schema.COLUMNS WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = 'food_orders' ORDER BY `ORDINAL_POSITION`")).Select(row => $"`{row[0]}`");
        var oldOrders = $"SELECT {string.Join(", ", columns)} FROM `food_orders` ORDER BY `Id`";
        var (before, orders) = (await DatabaseState.CaptureAsync(connection), await ShopMigrationKit.RowsAsync(connection, oldOrders));
        Assert.Equal(2, orders.Count);

        await database.MigrateToAsync(PaymentsMigration);
        var up = await DatabaseState.CaptureAsync(connection);
        Assert.Equal(NewTables, up.Tables.Keys.Except(before.Tables.Keys));
        static DatabaseState Others(DatabaseState state) => state with { Tables = new SortedDictionary<string, TableState>(state.Tables.Where(table => !Changed.Contains(table.Key)).ToDictionary(), StringComparer.Ordinal) };
        DatabaseState.AssertSame(Others(before), Others(up), "after Up", ["__EFMigrationsHistory"]);
        Assert.Equal(orders, await ShopMigrationKit.RowsAsync(connection, oldOrders));
        // The one that waits gets the window that it would have had. Cash has none.
        Assert.Equal([["Cod", "1", "1", "0"], ["Online", "1", "1", "0"]], await ShopMigrationKit.RowsAsync(connection, "SELECT `PaymentMethod`, IF(`PaymentMethod` = 'Cod', `PaymentDueAtUtc` IS NULL, `PaymentDueAtUtc` = DATE_ADD(`CreatedAtUtc`, INTERVAL 10 MINUTE)), " +
            "`NextPaymentCheckAtUtc` <=> `PaymentDueAtUtc`, `PaymentNeedsReview` FROM `food_orders` ORDER BY `PaymentMethod`"));
        // No outlet takes cash until it says so.
        Assert.All(await ShopMigrationKit.RowsAsync(connection, "SELECT `CashEnabled`, `CashMaximumMinor` IS NULL FROM `food_outlets`"), row => Assert.Equal(["0", "1"], row));
        Assert.Empty(await ShopMigrationKit.OrphansAsync(connection));
        await using (var db = database.CreateContext())
        {
            Assert.Equal([PreviousMigration, PaymentsMigration], db.Database.GetMigrations().SkipWhile(migration => migration != PreviousMigration).Take(2));
            Assert.Equal(PaymentsMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
            Assert.False(db.Database.HasPendingModelChanges());
        }

        await database.MigrateToAsync(PreviousMigration);
        ReservationMigrationMySqlTests.AssertSameState(before, await DatabaseState.CaptureAsync(connection), "after Down");
        await database.MigrateToAsync(PaymentsMigration);
        ReservationMigrationMySqlTests.AssertSameState(up, await DatabaseState.CaptureAsync(connection), "after Up again");
    }

    [Fact]
    public async Task Down_IsRefusedIfItWouldLoseSomething_AndChangesNothing()
    {
        await using var database = MigrationDatabase.CreateNew("foodpaymig");
        await database.MigrateToAsync(PaymentsMigration);
        await using var connection = await database.OpenAsync();
        await RowsOf.SeedAsync(connection);
        var (order, attempt) = (Guid.NewGuid(), Guid.NewGuid());
        await RowsOf.ExecuteAsync(connection, Order(order, [.. Online, ("Status", "'PendingPayment'")]));
        foreach (var (make, undo) in new[]
                 {
                     (Attempt(attempt, order), "DELETE FROM `food_payment_attempts`"), (Notification(attempt, ("AttemptId", "NULL")), "DELETE FROM `food_payment_notifications`"),
                     ("UPDATE `food_orders` SET `Status` = 'Expired', `PaymentStatus` = 'Cancelled'", "UPDATE `food_orders` SET `Status` = 'PendingPayment', `PaymentStatus` = 'Pending'"),
                     ("UPDATE `food_orders` SET `PaymentStatus` = 'Failed'", "UPDATE `food_orders` SET `PaymentStatus` = 'Pending'"),
                     ("UPDATE `food_outlets` SET `CashEnabled` = 1", "UPDATE `food_outlets` SET `CashEnabled` = 0"), ("UPDATE `food_outlets` SET `CashMaximumMinor` = 1", "UPDATE `food_outlets` SET `CashMaximumMinor` = NULL")
                 })
        {
            await RowsOf.ExecuteAsync(connection, make);
            var before = await DatabaseState.CaptureAsync(connection);
            var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateToAsync(PreviousMigration)));
            new SqlProof("Payments", output).Refused("Down", error, MySqlErrors.Check, "Refused_food_payments_exist");
            DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after the refused Down");
            await RowsOf.ExecuteAsync(connection, undo);
        }
        await database.MigrateToAsync(PreviousMigration);
    }

    [Fact]
    public async Task TheDatabase_KeepsTheRulesOfPayments()
    {
        await using var database = MigrationDatabase.CreateNew("foodpaymig");
        await database.MigrateToAsync(PaymentsMigration);
        await using var connection = await database.OpenAsync();
        await RowsOf.SeedAsync(connection);
        var proof = new SqlProof("Payments", output);
        Task Refused(string sql, string constraint, int code = MySqlErrors.Check) => proof.RefusedAsync(connection, sql, code, constraint);

        // Every pair of the two states of an online order: only these are possible. Cash is placed and unpaid, and nothing else.
        string[] statuses = ["PendingPayment", "Placed", "Expired", "Cancelled"], payments = ["Pending", "Initiated", "Succeeded", "Failed", "Cancelled", "RefundPending", "Refunded"];
        string[] possible = ["PendingPayment+Pending", "PendingPayment+Initiated", "PendingPayment+Failed", "Placed+Succeeded", "Placed+RefundPending", "Placed+Refunded", "Cancelled+Succeeded", "Cancelled+RefundPending", "Cancelled+Refunded",
            "Expired+Cancelled", "Expired+Succeeded", "Expired+RefundPending", "Expired+Refunded"];
        foreach (var status in statuses)
        {
            foreach (var payment in payments)
            {
                var online = Order(Guid.NewGuid(), [.. Online, ("Status", $"'{status}'"), ("PaymentStatus", $"'{payment}'")]);
                if (possible.Contains($"{status}+{payment}")) await proof.AcceptedAsync(connection, online);
                else await Refused(online, "CK_food_orders_payment");
                if ((status, payment) != ("Placed", "Pending")) await Refused(Order(Guid.NewGuid(), ("Status", $"'{status}'"), ("PaymentStatus", $"'{payment}'")), "CK_food_orders_payment");
            }
        }
        await Refused(Order(Guid.NewGuid(), [.. Online, ("Status", "'PendingPayment'"), ("PaymentStatus", "'Paid'")]), "CK_food_orders_payment");
        await Refused(Order(Guid.NewGuid(), [.. Online, ("Status", "'PendingPayment'"), ("PaymentDueAtUtc", "NULL")]), "CK_food_orders_payment_time");
        // An order that waits is never forgotten by the worker.
        await Refused(Order(Guid.NewGuid(), [.. Online, ("Status", "'PendingPayment'"), ("NextPaymentCheckAtUtc", "NULL")]), "CK_food_orders_payment_time");
        foreach (var wrong in new (string, string)[] { ("PaymentDueAtUtc", "'2026-12-28'"), ("NextPaymentCheckAtUtc", "'2026-12-28'"), ("PaymentNeedsReview", "1") }) await Refused(Order(Guid.NewGuid(), wrong), "CK_food_orders_payment_time");

        var (order, other, attempt) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        foreach (var id in new[] { order, other }) await proof.AcceptedAsync(connection, Order(id, [.. Online, ("Status", "'PendingPayment'")]));
        (string, string)[] paid = [("Status", "'Succeeded'"), ("GatewayPaymentId", "'pay_1'"), ("PaidAmountMinor", "100"), ("PaidCurrency", "'INR'"), ("PaidAtUtc", "'2026-12-28'")];
        string New(params (string, string)[] changes) => Attempt(Guid.NewGuid(), order, changes);
        foreach (var wrong in new (string, string)[] { ("Status", "'paid'"), ("Provider", "''") }) await Refused(New(wrong), "CK_food_payment_attempts_codes");
        foreach (var wrong in new (string, string)[] { ("Number", "0"), ("Number", "6"), ("AmountMinor", "0"), ("Currency", "'USD'") }) await Refused(New(wrong), "CK_food_payment_attempts_request");
        await Refused(New(("GatewayOrderId", "NULL")), "CK_food_payment_attempts_open");
        // "Paid" needs all of it, and nothing of it is possible without "paid".
        await Refused(New(("Status", "'Succeeded'")), "CK_food_payment_attempts_paid");
        foreach (var missing in new[] { "GatewayPaymentId", "PaidAmountMinor", "PaidCurrency", "PaidAtUtc", "GatewayOrderId" }) await Refused(New([.. paid, (missing, "NULL")]), "CK_food_payment_attempts_paid");
        await Refused(New([.. paid, ("PaidAmountMinor", "0")]), "CK_food_payment_attempts_paid");
        await Refused(New([.. paid, ("Status", "'Failed'")]), "CK_food_payment_attempts_paid");
        await Refused(New(("ReviewReason", "'paid_late'"), ("ReviewSinceUtc", "'2026-12-28'")), "CK_food_payment_attempts_review");
        await Refused(New([.. paid, ("ReviewReason", "'paid_late'")]), "CK_food_payment_attempts_review");
        await Refused(New([.. paid, ("ReviewReason", "'other'"), ("ReviewSinceUtc", "'2026-12-28'")]), "CK_food_payment_attempts_review");

        await proof.AcceptedAsync(connection, Attempt(attempt, order, [.. paid, ("GatewayOrderId", "'order_1'"), ("ReviewReason", "'paid_late'"), ("ReviewSinceUtc", "'2026-12-28'")]));
        await Refused(New(), "IX_food_payment_attempts_OrderId_Number", MySqlErrors.Duplicate);
        await Refused(Attempt(Guid.NewGuid(), other, ("GatewayOrderId", "'order_1'")), "IX_food_payment_attempts_Provider_GatewayOrderId", MySqlErrors.Duplicate);
        await Refused(Attempt(Guid.NewGuid(), other, paid), "IX_food_payment_attempts_Provider_GatewayPaymentId", MySqlErrors.Duplicate);
        // Two attempts whose creation was not answered do not disturb each other.
        await proof.AcceptedAsync(connection, New(("Number", "2"), ("Status", "'Failed'"), ("GatewayOrderId", "NULL")));
        await proof.AcceptedAsync(connection, New(("Number", "3"), ("Status", "'Pending'"), ("GatewayOrderId", "NULL")));
        await Refused(Attempt(Guid.NewGuid(), Guid.NewGuid()), "FK_food_payment_attempts_food_orders_OrderId", MySqlErrors.NoReferencedRow);

        foreach (var (change, constraint) in new[] { (("Sequence", "0"), "sequence"), (("Sequence", "2"), "sequence"), (("FromStatus", "'Pending'"), "sequence"), (("ToStatus", "'Paid'"), "codes"), (("Source", "'App'"), "codes") })
            await Refused(Event(attempt, change), "CK_food_payment_events_" + constraint);
        await proof.AcceptedAsync(connection, Event(attempt));
        foreach (var wrong in new (string, string)[] { ("Provider", "''"), ("EventId", "''"), ("PayloadHash", "'abc'") }) await Refused(Notification(attempt, wrong), "CK_food_payment_notifications_values");
        await proof.AcceptedAsync(connection, Notification(attempt));
        await Refused(Notification(attempt), "IX_food_payment_notifications_Provider_EventId", MySqlErrors.Duplicate);
        await proof.AcceptedAsync(connection, Notification(attempt, ("EventId", "'EVT_1'"), ("AttemptId", "NULL")));

        var history = FoodOrderSchemaMySqlTests.Event(order, RowsOf.OwnerUser, ("ToStatus", "'PendingPayment'"));
        await proof.AcceptedAsync(connection, history);
        (string, string)[] next = [("Sequence", "2"), ("FromStatus", "'PendingPayment'"), ("ToStatus", "'Expired'"), ("ActorType", "'System'"), ("ActorUserId", "NULL")];
        await Refused(FoodOrderSchemaMySqlTests.Event(order, RowsOf.OwnerUser, [.. next, ("ActorUserId", $"'{RowsOf.OwnerUser}'")]), "CK_food_order_events_codes");
        await Refused(FoodOrderSchemaMySqlTests.Event(order, RowsOf.OwnerUser, [.. next, ("ActorType", "'Customer'")]), "CK_food_order_events_codes");
        await Refused(FoodOrderSchemaMySqlTests.Event(order, RowsOf.OwnerUser, [.. next, ("ActorType", "'Partner'")]), "CK_food_order_events_codes");
        await proof.AcceptedAsync(connection, FoodOrderSchemaMySqlTests.Event(order, RowsOf.OwnerUser, next));

        foreach (var wrong in new[] { "0", "-1", "5000001" }) await Refused($"UPDATE `food_outlets` SET `CashMaximumMinor` = {wrong}", "CK_food_outlets_cash");
        await proof.AcceptedAsync(connection, $"UPDATE `food_outlets` SET `CashEnabled` = 1, `CashMaximumMinor` = 5000000 WHERE `Id` = '{RowsOf.OutletOfA}'");
        // Neither an order nor an attempt with money can disappear.
        foreach (var sql in new[] { $"DELETE FROM `food_orders` WHERE `Id` = '{order}'", $"DELETE FROM `food_payment_attempts` WHERE `Id` = '{attempt}'" }) await proof.RefusedAsync(connection, sql, MySqlErrors.RowIsReferenced);
    }
}
