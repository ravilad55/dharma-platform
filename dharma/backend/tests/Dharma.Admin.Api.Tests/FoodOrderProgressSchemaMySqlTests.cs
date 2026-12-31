using Dharma.Infrastructure.Persistence;
using Dharma.Restaurant.Domain;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit.Abstractions;
using RowsOf = Dharma.Admin.Api.Tests.FoodPartnerSchemaMySqlTests.RowsOf;

namespace Dharma.Admin.Api.Tests;

/// <summary>The migration <c>AddFoodOrderProgress</c> (doc 38 §5) on the isolated MySQL test server.</summary>
public sealed class FoodOrderProgressSchemaMySqlTests(ITestOutputHelper output)
{
    private const string PreviousMigration = "20261228170816_AddFoodPayments";
    private const string ProgressMigration = "20261230103638_AddFoodOrderProgress";
    private static readonly string[] Changed = ["food_orders", "food_order_events", "outbox_messages"];
    private static readonly (string, string)[] Online = [("PaymentMethod", "'Online'"), ("PaymentDueAtUtc", "'2026-12-28 00:10'"), ("NextPaymentCheckAtUtc", "'2026-12-28 00:10'")];
    /// <summary>The outlet has the order.</summary>
    private static readonly (string, string)[] Received = [("ReceivedAtUtc", "'2026-12-28 00:05'"), ("AcceptBeforeUtc", "'2026-12-28 00:15'")];

    private static readonly bool[] Both = [true, false];

    private static string Order(Guid id, params (string, string)[] changes) => FoodOrderSchemaMySqlTests.Order(id, RowsOf.OwnerUser, RowsOf.A, RowsOf.OutletOfA, changes);
    private static string Event(Guid order, params (string, string)[] changes) => FoodOrderSchemaMySqlTests.Event(order, RowsOf.OwnerUser, changes);
    private static string Notice(string key, string type = "food.order.received") =>
        $"INSERT INTO `outbox_messages` (`Id`, `EventType`, `Payload`, `OccurredAt`, `IdempotencyKey`) VALUES (UUID(), '{type}', '{{}}', '2026-12-28', {key})";

    [Fact]
    public async Task UpDownUp_GivesOldOrdersTheirTimes_AndChangesNoOtherTable()
    {
        await using var database = MigrationDatabase.CreateNew("foodprogmig");
        await ReservationWorld.CreateAsync(database, PreviousMigration);
        await using var connection = await database.OpenAsync();
        await new SqlProof("Progress", output).DatabaseAsync(connection);
        await RowsOf.SeedAsync(connection);
        var (cash, paid, waiting, unpaid, late, silent) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        // Every kind of order that phase 4 can leave behind.
        foreach (var sql in new[]
                 {
                     Order(cash), Event(cash),
                     Order(paid, [.. Online, ("NextPaymentCheckAtUtc", "NULL"), ("PaymentStatus", "'Succeeded'")]), Event(paid, ("ToStatus", "'PendingPayment'")), Step(paid, "Placed", "NULL", "'2026-12-28 00:04'"),
                     Order(waiting, [.. Online, ("Status", "'PendingPayment'")]), Event(waiting, ("ToStatus", "'PendingPayment'")),
                     Order(unpaid, [.. Online, ("NextPaymentCheckAtUtc", "NULL"), ("Status", "'Expired'"), ("PaymentStatus", "'Cancelled'")]), Event(unpaid, ("ToStatus", "'PendingPayment'")), Step(unpaid, "Expired", "'not_paid_in_time'", "'2026-12-28 00:10'"),
                     Order(late, [.. Online, ("NextPaymentCheckAtUtc", "NULL"), ("Status", "'Cancelled'"), ("PaymentStatus", "'Succeeded'")]), Event(late, ("ToStatus", "'PendingPayment'")), Step(late, "Cancelled", "'outlet_unavailable'", "'2026-12-28 00:07'"),
                     // Without an event, which no code leaves behind: it still gets a time.
                     Order(silent), Notice("NULL", "older.event"), Notice("NULL", "older.event")
                 })
            await RowsOf.ExecuteAsync(connection, sql);
        var columns = (await ShopMigrationKit.RowsAsync(connection, "SELECT `COLUMN_NAME` FROM information_schema.COLUMNS WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = 'food_orders' ORDER BY `ORDINAL_POSITION`")).Select(row => $"`{row[0]}`");
        var oldOrders = $"SELECT {string.Join(", ", columns)} FROM `food_orders` ORDER BY `Id`";
        var (before, orders) = (await DatabaseState.CaptureAsync(connection), await ShopMigrationKit.RowsAsync(connection, oldOrders));

        await database.MigrateToAsync(ProgressMigration);
        var up = await DatabaseState.CaptureAsync(connection);
        Assert.Equal(before.Tables.Keys, up.Tables.Keys);
        static DatabaseState Others(DatabaseState state) => state with { Tables = new SortedDictionary<string, TableState>(state.Tables.Where(table => !Changed.Contains(table.Key)).ToDictionary(), StringComparer.Ordinal) };
        DatabaseState.AssertSame(Others(before), Others(up), "after Up", ["__EFMigrationsHistory"]);
        Assert.Equal(orders, await ShopMigrationKit.RowsAsync(connection, oldOrders));
        async Task<string> TimesAsync(Guid order) => string.Join('|', (await ShopMigrationKit.RowsAsync(connection,
            "SELECT IFNULL(TIME_FORMAT(`ReceivedAtUtc`, '%H:%i'), '-'), IFNULL(TIME_FORMAT(`AcceptBeforeUtc`, '%H:%i'), '-'), IFNULL(TIME_FORMAT(`EndedAtUtc`, '%H:%i'), '-'), IFNULL(`EndReason`, '-') " +
            $"FROM `food_orders` WHERE `Id` = '{order}'")).Single());
        Assert.Equal(("00:00|00:10|-|-", "00:04|00:14|-|-", "-|-|-|-", "00:00|00:10|-|-"), (await TimesAsync(cash), await TimesAsync(paid), await TimesAsync(waiting), await TimesAsync(silent)));
        Assert.Equal(("-|-|00:10|not_paid_in_time", "-|-|00:07|outlet_unavailable"), (await TimesAsync(unpaid), await TimesAsync(late)));
        // Nobody is told about orders from before.
        Assert.All(await ShopMigrationKit.RowsAsync(connection, "SELECT `Attempts`, `NextAttemptAtUtc` IS NULL, `LastError` IS NULL FROM `outbox_messages`"), row => Assert.Equal(["0", "1", "1"], row));
        Assert.Empty(await ShopMigrationKit.OrphansAsync(connection));
        await using (var db = database.CreateContext())
        {
            Assert.Equal([PreviousMigration, ProgressMigration], db.Database.GetMigrations().SkipWhile(migration => migration != PreviousMigration).Take(2));
            Assert.Equal(ProgressMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
            Assert.False(db.Database.HasPendingModelChanges());
        }

        await database.MigrateToAsync(PreviousMigration);
        ReservationMigrationMySqlTests.AssertSameState(before, await DatabaseState.CaptureAsync(connection), "after Down");
        await database.MigrateToAsync(ProgressMigration);
        ReservationMigrationMySqlTests.AssertSameState(up, await DatabaseState.CaptureAsync(connection), "after Up again");
    }

    private static string Step(Guid order, string to, string reason, string at) =>
        Event(order, ("Sequence", "2"), ("FromStatus", "'PendingPayment'"), ("ToStatus", $"'{to}'"), ("ActorType", "'System'"), ("ActorUserId", "NULL"), ("Reason", reason), ("CreatedAtUtc", at));

    [Fact]
    public async Task Up_IsRefusedWhileKeysOfTheOutboxAreRepeated_AndDownAsSoonAsAnOutletHasActed()
    {
        await using var database = MigrationDatabase.CreateNew("foodprogmig");
        await database.MigrateToAsync(PreviousMigration);
        await using var connection = await database.OpenAsync();
        await RowsOf.SeedAsync(connection);
        async Task Refused(string migration, string constraint)
        {
            var before = await DatabaseState.CaptureAsync(connection);
            var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateToAsync(migration)));
            new SqlProof("Progress", output).Refused(migration, error, MySqlErrors.Check, constraint);
            DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after the refusal");
        }
        await RowsOf.ExecuteAsync(connection, Notice("'twice'", "older.event"));
        await RowsOf.ExecuteAsync(connection, Notice("'twice'", "older.event"));
        await Refused(ProgressMigration, "Refused_outbox_keys_are_repeated");
        await RowsOf.ExecuteAsync(connection, "DELETE FROM `outbox_messages`");
        await database.MigrateToAsync(ProgressMigration);

        var order = Guid.NewGuid();
        await RowsOf.ExecuteAsync(connection, Order(order, [.. Received, ("Status", "'Accepted'"), ("Version", "2")]));
        await RowsOf.ExecuteAsync(connection, Event(order));
        foreach (var (make, undo) in new[]
                 {
                     (Event(order, ("Sequence", "2"), ("FromStatus", "'Placed'"), ("ToStatus", "'Accepted'"), ("ActorType", "'Partner'")), "DELETE FROM `food_order_events` WHERE `Sequence` = 2"),
                     (Event(order, ("Sequence", "2"), ("FromStatus", "'Placed'"), ("ToStatus", "'Expired'"), ("ActorType", "'System'"), ("ActorUserId", "NULL"), ("Reason", "'not_accepted_in_time'")), "DELETE FROM `food_order_events` WHERE `Sequence` = 2"),
                     (Notice("'k'"), "DELETE FROM `outbox_messages`")
                 })
        {
            await RowsOf.ExecuteAsync(connection, make);
            await Refused(PreviousMigration, "Refused_food_order_progress_exists");
            await RowsOf.ExecuteAsync(connection, undo);
        }
    }

    [Fact]
    public async Task TheDatabase_KeepsTheRulesOfTheWay()
    {
        await using var database = MigrationDatabase.CreateNew("foodprogmig");
        await database.MigrateToAsync(ProgressMigration);
        await using var connection = await database.OpenAsync();
        await RowsOf.SeedAsync(connection);
        var proof = new SqlProof("Progress", output);
        Task Refused(string sql, string constraint, int code = MySqlErrors.Check) => proof.RefusedAsync(connection, sql, code, constraint);

        // Every state with every state of the money, for cash and online, for both ways. The rules here are written down once more, on purpose.
        string[] ended = ["Rejected", "Expired", "Cancelled", "Completed"], withMoney = ["Succeeded", "RefundPending", "Refunded"], withoutMoney = ["Pending", "Initiated", "Failed"];
        var accepted = 0;
        foreach (var status in Enum.GetNames<FoodOrderStatus>())
            foreach (var payment in Enum.GetNames<FoodPaymentStatus>())
                foreach (var (cash, delivery, received) in from cash in Both from delivery in Both from received in Both select (cash, delivery, received))
                {
                    var money = cash ? payment == "Pending" && status != "PendingPayment"
                        : status == "PendingPayment" ? withoutMoney.Contains(payment) : withMoney.Contains(payment) || (status == "Expired" && payment == "Cancelled" && !received);
                    var reached = received ? status != "PendingPayment" : !cash && status is ("PendingPayment" or "Expired" or "Cancelled");
                    var way = delivery ? status != "ReadyForPickup" : status is not ("ReadyForDispatch" or "Dispatched");
                    List<(string, string)> row = [("Status", $"'{status}'"), ("PaymentStatus", $"'{payment}'")];
                    if (!cash) row.AddRange(Online);
                    if (received) row.AddRange(Received);
                    if (delivery) row.AddRange([("Fulfilment", "'Delivery'"), ("CollectionLine1", "NULL"), ("CollectionPostalCode", "NULL")]);
                    if (ended.Contains(status)) row.Add(("EndedAtUtc", "'2026-12-28 01:00'"));
                    if (ended.Contains(status) && status != "Completed") row.Add(("EndReason", "'other'"));
                    var sql = Order(Guid.NewGuid(), [.. row]);
                    if (money && reached && way)
                    {
                        await proof.AcceptedAsync(connection, sql);
                        accepted++;
                    }
                    else await Refused(sql, "CK_food_orders_");
                }
        // Cash: 9 states for delivery and 8 for takeaway. Online: the same with three states of the money, and what can happen before an outlet has the order (3 + 3 + 3 + 1) twice.
        Assert.Equal((9 + 8) + (3 * (9 + 8)) + (2 * 10), accepted);

        string New(params (string, string)[] changes) => Order(Guid.NewGuid(), [.. Received, .. changes]);
        await Refused(New(("Status", "'accepted'")), "CK_food_orders_codes");
        await Refused(New(("AcceptBeforeUtc", "NULL")), "CK_food_orders_received");
        await Refused(New(("AcceptBeforeUtc", "`ReceivedAtUtc`")), "CK_food_orders_received");
        // An end has a time, and a reason unless the customer has got the food. Nothing else has them.
        await Refused(New(("Status", "'Completed'")), "CK_food_orders_end");
        await Refused(New(("Status", "'Completed'"), ("EndedAtUtc", "'2026-12-28'"), ("EndReason", "'other'")), "CK_food_orders_end");
        await Refused(New(("Status", "'Rejected'"), ("EndedAtUtc", "'2026-12-28'")), "CK_food_orders_end");
        await Refused(New(("Status", "'Accepted'"), ("EndedAtUtc", "'2026-12-28'")), "CK_food_orders_end");
        await Refused(New(("EndReason", "'other'")), "CK_food_orders_end");

        var order = Guid.NewGuid();
        await proof.AcceptedAsync(connection, Order(order, Received));
        await proof.AcceptedAsync(connection, Event(order));
        (string, string)[] second = [("Sequence", "2"), ("FromStatus", "'Placed'"), ("ToStatus", "'Rejected'"), ("ActorType", "'Partner'"), ("Reason", "'other'"), ("Note", "'The cook is ill'")];
        await Refused(Event(order, [.. second, ("ActorUserId", "NULL")]), "CK_food_order_events_codes");
        await Refused(Event(order, [.. second, ("ActorType", "'System'"), ("ActorUserId", "NULL")]), "CK_food_order_events_codes");
        await Refused(Event(order, [.. second, ("ActorType", "'Admin'")]), "CK_food_order_events_codes");
        await Refused(Event(order, [.. second, ("ToStatus", "'Delivered'")]), "CK_food_order_events_codes");
        await proof.AcceptedAsync(connection, Event(order, second));
        await Refused(Event(order, second), "PRIMARY", MySqlErrors.Duplicate);
        await proof.AcceptedAsync(connection, Notice("'k'"));
        await Refused(Notice("'k'"), "IX_outbox_messages_IdempotencyKey", MySqlErrors.Duplicate);

        // The list of an outlet and the worker find their rows through an index.
        foreach (var (sql, index) in new[]
                 {
                     ($"SELECT `Id` FROM `food_orders` WHERE `OutletId` = '{RowsOf.OutletOfA}' AND `Status` = 'Placed' ORDER BY `ReceivedAtUtc`", "IX_food_orders_OutletId_Status_ReceivedAtUtc"),
                     ("SELECT `Id` FROM `food_orders` WHERE `Status` = 'Placed' AND `AcceptBeforeUtc` <= '2026-12-01'", "IX_food_orders_Status_AcceptBeforeUtc"),
                     ("SELECT `Id` FROM `outbox_messages` WHERE `NextAttemptAtUtc` <= '2026-12-01'", "IX_outbox_messages_NextAttemptAtUtc")
                 })
        {
            await using var command = new MySqlCommand("EXPLAIN FORMAT=JSON " + sql, connection);
            Assert.Contains(index, (string)(await command.ExecuteScalarAsync())!, StringComparison.Ordinal);
        }
    }
}
