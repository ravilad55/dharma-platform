using Dharma.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MySqlConnector;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Phase 6 stage A (doc 28 §20.2): the migration that adds <c>orders.Version</c> and <c>order_action_requests</c>, rehearsed Up, Down and
/// Up on the isolated MySQL test server (port 3307). Every test creates and drops its own dharma_it_* database.
/// </summary>
public sealed class OrderActionMigrationMySqlTests(ITestOutputHelper output)
{
    private const string StockCountMigration = "20261216144726_AddInventoryStockCounts";
    private const string OrderActionMigration = "20261218195916_AddOrderActions";
    private const string DownRefusal = "Refused_recorded_order_actions_exist";
    private const string Table = "order_action_requests";
    private const int DuplicateEntry = 1062;
    private const int Check = ShopMigrationKit.CheckConstraintViolated;

    private static readonly string[] Changed = ["orders", Table];

    private static readonly string[][] ExpectedColumns =
    [
        ["Id", "char(36)", "NO"],
        ["OrderId", "char(36)", "NO"],
        ["Operation", "varchar(20)", "NO"],
        ["RequestKey", "varchar(120)", "NO"],
        ["RequestFingerprint", "varchar(64)", "NO"],
        ["ActorType", "varchar(10)", "NO"],
        ["ActorUserId", "char(36)", "YES"],
        ["FromStatus", "int", "NO"],
        ["ToStatus", "int", "NO"],
        ["ResultVersion", "bigint", "NO"],
        ["StatusHistoryId", "char(36)", "YES"],
        ["ReasonCode", "varchar(30)", "YES"],
        ["Note", "varchar(500)", "YES"],
        ["CorrelationId", "varchar(128)", "NO"],
        ["OccurredAtUtc", "datetime(6)", "NO"]
    ];

    private static readonly string[][] ExpectedIndexes =
    [
        ["IX_order_action_requests_OrderId_OccurredAtUtc", "OrderId,OccurredAtUtc", "1"],
        ["IX_order_action_requests_OrderId_RequestKey", "OrderId,RequestKey", "0"],
        ["IX_order_action_requests_StatusHistoryId", "StatusHistoryId", "1"],
        ["PRIMARY", "Id", "0"]
    ];

    private static readonly string[][] ExpectedForeignKeys =
    [
        ["OrderId", "orders", "Id", "RESTRICT"],
        ["StatusHistoryId", "order_status_history", "Id", "RESTRICT"]
    ];

    private static readonly string[] ExpectedChecks =
    [
        OrderPersistenceRules.ActionActorConstraint,
        OrderPersistenceRules.ActionHistoryConstraint,
        OrderPersistenceRules.ActionOperationConstraint,
        OrderPersistenceRules.ActionVersionConstraint
    ];

    [Fact]
    public async Task UpDownUp_OnExistingData_GivesEveryOrderVersion1_AddsAnEmptyTable_AndChangesNothingElse()
    {
        await using var database = MigrationDatabase.CreateNew("orderact");
        await database.MigrateToAsync(ShopMigrationKit.PreviousMigration);
        await PreMigrationData.SeedAsync(database, withSeedShop: true);
        await database.MigrateToAsync(StockCountMigration);

        await using var connection = await database.OpenAsync();
        var before = await DatabaseState.CaptureAsync(connection);
        var orderColumns = string.Join(", ", (await ShopMigrationKit.RowsAsync(connection,
            "SELECT `COLUMN_NAME` FROM information_schema.COLUMNS WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = 'orders' ORDER BY `ORDINAL_POSITION`"))
            .Select(row => $"`{row[0]}`"));
        var ordersSql = $"SELECT {orderColumns} FROM `orders` ORDER BY `Id`";
        var ordersBefore = await ShopMigrationKit.RowsAsync(connection, ordersSql);
        Assert.Equal(2, ordersBefore.Count);

        await database.MigrateToAsync(OrderActionMigration);
        var up = await DatabaseState.CaptureAsync(connection);
        Assert.Equal(before.Tables.Keys.Append(Table).Order(StringComparer.Ordinal), up.Tables.Keys);
        Assert.Equal(0, up.Tables[Table].Rows);
        Assert.Equal(before.Tables["__EFMigrationsHistory"].Rows + 1, up.Tables["__EFMigrationsHistory"].Rows);
        // Every other table is exactly as it was; orders keep every value and only gain Version = 1 (no fabricated timestamps).
        DatabaseState.AssertSame(Without(before, ["orders"]), Without(up, Changed), "after Up", ["__EFMigrationsHistory"]);
        Assert.Equal(ordersBefore, await ShopMigrationKit.RowsAsync(connection, ordersSql));
        Assert.Equal([["1", "2"]], await ShopMigrationKit.RowsAsync(connection, "SELECT `Version`, COUNT(*) FROM `orders` GROUP BY `Version`"));
        Assert.Empty(await ShopMigrationKit.OrphansAsync(connection));
        await AssertSchemaAsync(connection);

        await database.MigrateToAsync(StockCountMigration);
        DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after Down");

        await database.MigrateToAsync(OrderActionMigration);
        DatabaseState.AssertSame(up, await DatabaseState.CaptureAsync(connection), "after Up again");

        output.WriteLine(up.Tables["orders"].Definition);
        output.WriteLine(up.Tables[Table].Definition);
        output.WriteLine($"{before.Tables.Count} existing tables, {before.Tables.Values.Sum(table => table.Rows)} rows: unchanged by Up, Down and Up apart from orders.Version");
    }

    [Fact]
    public async Task TheModel_MatchesTheLatestMigration_AndVersionIsTheOrderConcurrencyToken()
    {
        await using var database = MigrationDatabase.CreateNew("orderact");
        await database.MigrateToAsync(null);
        await using var db = database.CreateContext();

        // AddOrderActions directly follows the stock counts; later migrations (AddInventoryReservations) come after it.
        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        var stockCounts = applied.IndexOf(StockCountMigration);
        Assert.True(stockCounts >= 0, "The stock-count migration was not applied.");
        Assert.Equal([StockCountMigration, OrderActionMigration], applied.Skip(stockCounts).Take(2));
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.False(db.Database.HasPendingModelChanges());
        var version = db.Model.FindEntityType(typeof(OrderRecord))!.FindProperty(nameof(OrderRecord.Version))!;
        Assert.True(version.IsConcurrencyToken);
        Assert.Equal(1L, version.GetDefaultValue());
    }

    [Fact]
    public async Task TheDatabase_RefusesInvalidActions_AndProtectsOrdersAndHistory()
    {
        await using var database = MigrationDatabase.CreateNew("orderact");
        await database.MigrateToAsync(ShopMigrationKit.PreviousMigration);
        var seeded = await PreMigrationData.SeedAsync(database, withSeedShop: true);
        await database.MigrateToAsync(null);
        await using var connection = await database.OpenAsync();
        var order = seeded.PartnerOrderId;
        var history = Guid.Parse(await ShopMigrationKit.ScalarAsync(connection, $"SELECT `Id` FROM `order_status_history` WHERE `OrderId` = '{order}'"));
        var actor = Guid.NewGuid();

        string Action(string key = "client:k1", string operation = "'confirm'", string actorType = "'Admin'", string actorUser = "ACTOR",
            int from = 0, int to = 1, string historyId = "HISTORY", string version = "2", Guid? orderId = null) =>
            "INSERT INTO `order_action_requests` (`Id`, `OrderId`, `Operation`, `RequestKey`, `RequestFingerprint`, `ActorType`, `ActorUserId`, `FromStatus`, `ToStatus`, `ResultVersion`, `StatusHistoryId`, `CorrelationId`, `OccurredAtUtc`) " +
            $"VALUES ('{Guid.NewGuid()}', '{orderId ?? order}', {operation}, '{key}', 'f', {actorType}, {actorUser.Replace("ACTOR", $"'{actor}'", StringComparison.Ordinal)}, {from}, {to}, {version}, " +
            $"{historyId.Replace("HISTORY", $"'{history}'", StringComparison.Ordinal)}, 'c', UTC_TIMESTAMP(6))";
        async Task AcceptedAsync(string sql)
        {
            await using var command = new MySqlCommand(sql, connection);
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }
        async Task RefusedAsync(string sql, int number, string? constraint = null)
        {
            await using var command = new MySqlCommand(sql, connection);
            var error = await Assert.ThrowsAsync<MySqlException>(() => command.ExecuteNonQueryAsync());
            Assert.True(error.Number == number, $"{sql}: {error.Number} {error.Message}");
            if (constraint is not null) Assert.Contains(constraint, error.Message, StringComparison.Ordinal);
        }

        // The order version starts at 1 and never goes below it.
        await RefusedAsync($"UPDATE `orders` SET `Version` = 0 WHERE `Id` = '{order}'", Check, OrderPersistenceRules.OrderVersionConstraint);
        await RefusedAsync($"UPDATE `orders` SET `Version` = -1 WHERE `Id` = '{order}'", Check, OrderPersistenceRules.OrderVersionConstraint);

        // Operations and actor types are exact, case included.
        foreach (var operation in new[] { "'Confirm'", "'delivered'", "''", "'confirm '" })
            await RefusedAsync(Action(operation: operation), Check, OrderPersistenceRules.ActionOperationConstraint);
        await RefusedAsync(Action(operation: "NULL"), ShopMigrationKit.ColumnCannotBeNull);
        foreach (var type in new[] { "'admin'", "'Staff'", "''" })
            await RefusedAsync(Action(actorType: type), Check, OrderPersistenceRules.ActionActorConstraint);
        // A user for every actor but the system, and none for the system.
        await RefusedAsync(Action(actorUser: "NULL"), Check, OrderPersistenceRules.ActionActorConstraint);
        await RefusedAsync(Action(actorType: "'System'"), Check, OrderPersistenceRules.ActionActorConstraint);
        // A status change has a history row; a no-op has none.
        await RefusedAsync(Action(historyId: "NULL"), Check, OrderPersistenceRules.ActionHistoryConstraint);
        await RefusedAsync(Action(from: 1, to: 1), Check, OrderPersistenceRules.ActionHistoryConstraint);
        await RefusedAsync(Action(version: "0"), Check, OrderPersistenceRules.ActionVersionConstraint);
        // Both references must exist.
        await RefusedAsync(Action(orderId: Guid.NewGuid()), ShopMigrationKit.NoReferencedRow);
        await RefusedAsync(Action(historyId: $"'{Guid.NewGuid()}'"), ShopMigrationKit.NoReferencedRow);

        await AcceptedAsync(Action());
        await AcceptedAsync(Action(key: "system:expire", operation: "'cancel'", actorType: "'System'", actorUser: "NULL", from: 1, to: 1, historyId: "NULL"));
        // One key per order; keys differing only in case are different keys; the same key on another order is another request.
        await RefusedAsync(Action(), DuplicateEntry, "IX_order_action_requests_OrderId_RequestKey");
        await AcceptedAsync(Action(key: "client:K1", from: 1, to: 1, historyId: "NULL"));
        var otherOrder = Guid.Parse(await ShopMigrationKit.ScalarAsync(connection, $"SELECT `Id` FROM `orders` WHERE `Id` <> '{order}'"));
        var otherHistory = await ShopMigrationKit.ScalarAsync(connection, $"SELECT `Id` FROM `order_status_history` WHERE `OrderId` = '{otherOrder}'");
        await AcceptedAsync(Action(orderId: otherOrder, historyId: $"'{otherHistory}'"));

        // RESTRICT: neither the order nor its history can be deleted from under the recorded actions.
        await RefusedAsync($"DELETE FROM `order_status_history` WHERE `Id` = '{history}'", ShopMigrationKit.RowIsReferenced);
        await RefusedAsync($"DELETE FROM `orders` WHERE `Id` = '{order}'", ShopMigrationKit.RowIsReferenced);
        Assert.Equal("4", await ShopMigrationKit.ScalarAsync(connection, "SELECT COUNT(*) FROM `order_action_requests`"));
    }

    /// <summary>Down never deletes recorded actions: it is refused before anything changes, and works again without them.</summary>
    [Fact]
    public async Task Down_IsRefusedWhileAnActionIsRecorded_AndChangesNothing()
    {
        var proof = new SqlProof("Stage A guard", output);
        await using var database = MigrationDatabase.CreateNew("orderact");
        var world = await ReservationWorld.CreateAsync(database, OrderActionMigration);
        await using var connection = await database.OpenAsync();
        await proof.DatabaseAsync(connection);
        await proof.AcceptedAsync(connection, ReservationWorld.Action(world.O1, "cancel", "Partner", "client:1"));
        var before = await DatabaseState.CaptureAsync(connection);
        Assert.Equal(1, before.Tables[Table].Rows);

        var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateToAsync(StockCountMigration)));
        proof.Refused("Down with one recorded action", error, Check, DownRefusal);
        DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after the refused Down");
        await using (var db = database.CreateContext())
            Assert.Equal(OrderActionMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());

        // With an empty table, Down works. Only this test can empty it: the application has no way to.
        await proof.AcceptedAsync(connection, "DELETE FROM `order_action_requests`");
        await database.MigrateToAsync(StockCountMigration);
        Assert.DoesNotContain(Table, (await DatabaseState.CaptureAsync(connection)).Tables.Keys);
        proof.Note("Down with an empty table: table and orders.Version removed");
    }

    /// <summary>A rollback past both migrations: without stage B history the newer one goes down, and the recorded actions stop the older one.</summary>
    [Fact]
    public async Task Down_PastBothMigrations_StopsAtTheRecordedActions()
    {
        var proof = new SqlProof("Stage A guard", output);
        await using var database = MigrationDatabase.CreateNew("orderact");
        var world = await ReservationWorld.CreateAsync(database);
        await using var connection = await database.OpenAsync();
        await proof.AcceptedAsync(connection, ReservationWorld.Action(world.O1, "confirm", "Admin", "client:1"));

        var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateToAsync(StockCountMigration)));
        proof.Refused("Down past AddInventoryReservations and AddOrderActions", error, Check, DownRefusal);
        await using var db = database.CreateContext();
        Assert.Equal(OrderActionMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
        Assert.Equal("1", await ShopMigrationKit.ScalarAsync(connection, "SELECT COUNT(*) FROM `order_action_requests`"));
        await AssertSchemaAsync(connection);
    }

    private static DatabaseState Without(DatabaseState state, string[] tables) =>
        state with { Tables = new SortedDictionary<string, TableState>(state.Tables.Where(table => !tables.Contains(table.Key)).ToDictionary(), StringComparer.Ordinal) };

    private static async Task AssertSchemaAsync(MySqlConnection connection)
    {
        var columns = await ShopMigrationKit.RowsAsync(connection,
            "SELECT `COLUMN_NAME`, `COLUMN_TYPE`, `IS_NULLABLE`, `COLUMN_DEFAULT`, `COLLATION_NAME` FROM information_schema.COLUMNS " +
            $"WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = '{Table}' ORDER BY `ORDINAL_POSITION`");
        Assert.Equal(ExpectedColumns, columns.Select(column => column[..3]));
        Assert.All(columns, column => Assert.Equal(ShopMigrationKit.Null, column[3]));
        Assert.Equal("utf8mb4_0900_bin", columns.Single(column => column[0] == "RequestKey")[4]);
        // The only default in the migration: existing and new orders start at version 1.
        Assert.Equal([["bigint", "NO", "1"]], await ShopMigrationKit.RowsAsync(connection,
            "SELECT `COLUMN_TYPE`, `IS_NULLABLE`, `COLUMN_DEFAULT` FROM information_schema.COLUMNS WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = 'orders' AND `COLUMN_NAME` = 'Version'"));
        Assert.Equal(ExpectedIndexes, await ShopMigrationKit.RowsAsync(connection,
            "SELECT `INDEX_NAME`, GROUP_CONCAT(`COLUMN_NAME` ORDER BY `SEQ_IN_INDEX`), MAX(`NON_UNIQUE`) FROM information_schema.STATISTICS " +
            $"WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = '{Table}' GROUP BY `INDEX_NAME` ORDER BY `INDEX_NAME`"));
        Assert.Equal(ExpectedForeignKeys, await ShopMigrationKit.RowsAsync(connection,
            "SELECT k.`COLUMN_NAME`, rc.`REFERENCED_TABLE_NAME`, k.`REFERENCED_COLUMN_NAME`, rc.`DELETE_RULE` " +
            "FROM information_schema.REFERENTIAL_CONSTRAINTS rc JOIN information_schema.KEY_COLUMN_USAGE k " +
            "ON k.`CONSTRAINT_SCHEMA` = rc.`CONSTRAINT_SCHEMA` AND k.`CONSTRAINT_NAME` = rc.`CONSTRAINT_NAME` AND k.`TABLE_NAME` = rc.`TABLE_NAME` " +
            $"WHERE rc.`CONSTRAINT_SCHEMA` = DATABASE() AND rc.`TABLE_NAME` = '{Table}' ORDER BY k.`COLUMN_NAME`"));
        Assert.Equal(ExpectedChecks, (await ShopMigrationKit.RowsAsync(connection,
            $"SELECT `CONSTRAINT_NAME` FROM information_schema.TABLE_CONSTRAINTS WHERE `TABLE_SCHEMA` = DATABASE() AND `CONSTRAINT_TYPE` = 'CHECK' AND `TABLE_NAME` = '{Table}' AND `ENFORCED` = 'YES' ORDER BY `CONSTRAINT_NAME`"))
            .Select(row => row[0]));
        Assert.Equal("1", await ShopMigrationKit.ScalarAsync(connection,
            $"SELECT COUNT(*) FROM information_schema.TABLE_CONSTRAINTS WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = 'orders' AND `CONSTRAINT_NAME` = '{OrderPersistenceRules.OrderVersionConstraint}' AND `ENFORCED` = 'YES'"));
    }
}
