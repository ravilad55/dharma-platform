using System.Data;
using System.Security.Cryptography;
using System.Text;
using Dharma.Infrastructure.Persistence;
using Dharma.Infrastructure.Persistence.Migrations;
using Dharma.Order.Domain;
using Dharma.PoojaSamagri.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using MySqlConnector;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Phase 6 stage B, step B1: the proofs R1 to R18 of 28-stage-b-reservation-design.md §12 for the migration <c>AddInventoryReservations</c>,
/// on the isolated MySQL test server (port 3307). Every test creates and drops its own dharma_it_* database. MySQL itself accepts or
/// refuses every statement; nothing is simulated.
/// </summary>
public sealed class ReservationMigrationMySqlTests(ITestOutputHelper output)
{
    private const string OrderActionMigration = "20261218195916_AddOrderActions";
    private const string ReservationMigration = "20261219050736_AddInventoryReservations";
    private const string UpRefusal = "Refused_unexplained_reserved_stock";
    private const string DownRefusal = "Refused_order_stock_history_exists";
    private const string PhaseIndex = "IX_inventory_movements_OrderId_ProductId_OrderStockPhase";
    private const string MovementKey = "FK_inventory_movements_inventory_reservations_Order";
    private const string LineKey = "FK_inventory_reservations_order_items_Line";

    /// <summary>The tables whose existing values Up must not change.</summary>
    private static readonly string[] Existing = ["orders", "order_items", "order_status_history", "order_action_requests", "inventory_items", "inventory_movements"];

    // ---------------------------------------------------------------- R1: schema

    private static readonly string[][] NewColumns =
    [
        ["inventory_movements", "OrderId", "char(36)", "YES", "ascii_general_ci", ""],
        ["inventory_movements", "OrderQuantity", "int", "YES", ShopMigrationKit.Null, ""],
        ["inventory_movements", "OrderStockPhase", "tinyint", "YES", ShopMigrationKit.Null, "STORED GENERATED"],
        ["inventory_reservations", "OrderItemId", "char(36)", "NO", "ascii_general_ci", ""],
        ["inventory_reservations", "OrderId", "char(36)", "NO", "ascii_general_ci", ""],
        ["inventory_reservations", "ProductId", "char(36)", "NO", "ascii_general_ci", ""],
        ["inventory_reservations", "Quantity", "int", "NO", ShopMigrationKit.Null, ""],
        ["inventory_reservations", "CreatedAtUtc", "datetime(6)", "NO", ShopMigrationKit.Null, ""],
        ["orders", "ReservationExpiresAtUtc", "datetime(6)", "YES", ShopMigrationKit.Null, ""]
    ];

    private static readonly string[][] NewIndexes =
    [
        ["inventory_movements", "IX_inventory_movements_OrderId_ProductId_OrderQuantity", "OrderId,ProductId,OrderQuantity", "1"],
        ["inventory_movements", PhaseIndex, "OrderId,ProductId,OrderStockPhase", "0"],
        ["inventory_reservations", "AK_inventory_reservations_OrderId_ProductId_Quantity", "OrderId,ProductId,Quantity", "0"],
        ["inventory_reservations", "IX_inventory_reservations_Line", "OrderItemId,OrderId,ProductId,Quantity", "0"],
        ["inventory_reservations", "IX_inventory_reservations_OrderId_ProductId", "OrderId,ProductId", "0"],
        ["inventory_reservations", "IX_inventory_reservations_ProductId", "ProductId", "1"],
        ["inventory_reservations", "PRIMARY", "OrderItemId", "0"],
        ["order_items", "AK_order_items_Id_OrderId_ProductId_Quantity", "Id,OrderId,ProductId,Quantity", "0"],
        ["orders", "IX_orders_ReservationExpiresAtUtc", "ReservationExpiresAtUtc", "1"]
    ];

    private static readonly string[][] NewForeignKeys =
    [
        ["inventory_movements", MovementKey, "OrderId,ProductId,OrderQuantity", "inventory_reservations", "OrderId,ProductId,Quantity", "RESTRICT", "NO ACTION"],
        ["inventory_reservations", "FK_inventory_reservations_inventory_items_ProductId", "ProductId", "inventory_items", "ProductId", "RESTRICT", "NO ACTION"],
        ["inventory_reservations", LineKey, "OrderItemId,OrderId,ProductId,Quantity", "order_items", "Id,OrderId,ProductId,Quantity", "RESTRICT", "NO ACTION"],
        ["inventory_reservations", "FK_inventory_reservations_orders_OrderId", "OrderId", "orders", "Id", "RESTRICT", "NO ACTION"],
        ["order_status_history", "FK_order_status_history_orders_OrderId", "OrderId", "orders", "Id", "RESTRICT", "NO ACTION"]
    ];

    private static readonly string[] NewChecks =
    [
        InventoryRules.MovementOrderStockConstraint, InventoryRules.ReservationQuantityConstraint,
        OrderPersistenceRules.ActionOperationConstraint, OrderPersistenceRules.ReservationDeadlineConstraint
    ];

    [Fact]
    public async Task R01_MigrationModelAndSnapshotAgree_AndTheSchemaIsTheApprovedOne()
    {
        var proof = new SqlProof("R1", output);
        await using var database = MigrationDatabase.CreateNew("resv");
        await database.MigrateToAsync(null);
        await using var connection = await database.OpenAsync();
        await proof.DatabaseAsync(connection);

        await using (var db = database.CreateContext())
        {
            var all = db.Database.GetMigrations().ToList();
            Assert.Equal(ReservationMigration, all[all.IndexOf(OrderActionMigration) + 1]);
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.False(db.Database.HasPendingModelChanges());
            proof.Note($"{all.Count} migrations applied to an empty database; no pending model changes");
        }

        async Task SameAsync(string what, string[][] expected, string sql)
        {
            var actual = await ShopMigrationKit.RowsAsync(connection, sql);
            foreach (var row in actual) proof.Note($"{what}: {string.Join(" | ", row)}");
            Assert.Equal(expected, actual);
        }
        static string Names(IEnumerable<string[]> rows, int index) => string.Join(", ", rows.Select(row => $"'{row[index]}'").Distinct());

        await SameAsync("column", NewColumns,
            "SELECT `TABLE_NAME`, `COLUMN_NAME`, `COLUMN_TYPE`, `IS_NULLABLE`, `COLLATION_NAME`, `EXTRA` FROM information_schema.COLUMNS WHERE `TABLE_SCHEMA` = DATABASE() " +
            "AND (`TABLE_NAME` = 'inventory_reservations' OR (`TABLE_NAME` = 'inventory_movements' AND `COLUMN_NAME` LIKE 'Order%') OR (`TABLE_NAME` = 'orders' AND `COLUMN_NAME` = 'ReservationExpiresAtUtc')) " +
            "ORDER BY `TABLE_NAME`, `ORDINAL_POSITION`");
        await SameAsync("index", NewIndexes,
            "SELECT `TABLE_NAME`, `INDEX_NAME`, GROUP_CONCAT(`COLUMN_NAME` ORDER BY `SEQ_IN_INDEX`), MAX(`NON_UNIQUE`) FROM information_schema.STATISTICS " +
            $"WHERE `TABLE_SCHEMA` = DATABASE() AND (`TABLE_NAME` = 'inventory_reservations' OR `INDEX_NAME` IN ({Names(NewIndexes.Where(row => row[1] != "PRIMARY"), 1)})) " +
            "GROUP BY `TABLE_NAME`, `INDEX_NAME` ORDER BY `TABLE_NAME`, `INDEX_NAME`");
        await SameAsync("foreign key", NewForeignKeys,
            "SELECT rc.`TABLE_NAME`, rc.`CONSTRAINT_NAME`, GROUP_CONCAT(k.`COLUMN_NAME` ORDER BY k.`ORDINAL_POSITION`), rc.`REFERENCED_TABLE_NAME`, " +
            "GROUP_CONCAT(k.`REFERENCED_COLUMN_NAME` ORDER BY k.`ORDINAL_POSITION`), rc.`DELETE_RULE`, rc.`UPDATE_RULE` " +
            "FROM information_schema.REFERENTIAL_CONSTRAINTS rc JOIN information_schema.KEY_COLUMN_USAGE k " +
            "ON k.`CONSTRAINT_SCHEMA` = rc.`CONSTRAINT_SCHEMA` AND k.`CONSTRAINT_NAME` = rc.`CONSTRAINT_NAME` AND k.`TABLE_NAME` = rc.`TABLE_NAME` " +
            $"WHERE rc.`CONSTRAINT_SCHEMA` = DATABASE() AND (rc.`TABLE_NAME` IN ('inventory_reservations', 'order_status_history') OR rc.`CONSTRAINT_NAME` = '{MovementKey}') " +
            "GROUP BY rc.`TABLE_NAME`, rc.`CONSTRAINT_NAME`, rc.`REFERENCED_TABLE_NAME`, rc.`DELETE_RULE`, rc.`UPDATE_RULE` ORDER BY rc.`TABLE_NAME`, rc.`CONSTRAINT_NAME`");
        var checks = await ShopMigrationKit.RowsAsync(connection,
            "SELECT tc.`CONSTRAINT_NAME`, tc.`ENFORCED`, cc.`CHECK_CLAUSE` FROM information_schema.TABLE_CONSTRAINTS tc JOIN information_schema.CHECK_CONSTRAINTS cc " +
            "ON cc.`CONSTRAINT_SCHEMA` = tc.`CONSTRAINT_SCHEMA` AND cc.`CONSTRAINT_NAME` = tc.`CONSTRAINT_NAME` " +
            $"WHERE tc.`TABLE_SCHEMA` = DATABASE() AND tc.`CONSTRAINT_NAME` IN ({string.Join(", ", NewChecks.Select(name => $"'{name}'"))}) ORDER BY tc.`CONSTRAINT_NAME`");
        foreach (var row in checks) proof.Note($"check: {string.Join(" | ", row)}");
        Assert.Equal(NewChecks.Order(StringComparer.Ordinal), checks.Select(row => row[0]).Order(StringComparer.Ordinal));
        Assert.All(checks, row => Assert.Equal("YES", row[1]));

        foreach (var table in new[] { "inventory_reservations", "inventory_movements", "orders", "order_items", "order_status_history", "order_action_requests" })
            proof.Note((await ShopMigrationKit.RowsAsync(connection, $"SHOW CREATE TABLE `{table}`"))[0][1]);
    }

    // ---------------------------------------------------------------- R2 to R9: what the database refuses

    [Fact]
    public async Task R02_AReservation_MustMatchItsOrderLine()
    {
        var proof = new SqlProof("R2", output);
        await using var database = MigrationDatabase.CreateNew("resv");
        var world = await ReservationWorld.CreateAsync(database);
        await using var connection = await database.OpenAsync();

        // Every order and product exists and has inventory, so only the combination is wrong.
        await proof.RefusedAsync(connection, ReservationWorld.Reservation(world.L2, world.O1, world.P2, 1), MySqlErrors.NoReferencedRow, LineKey);
        await proof.RefusedAsync(connection, ReservationWorld.Reservation(world.L2, world.O2, world.P1, 1), MySqlErrors.NoReferencedRow, LineKey);
        await proof.RefusedAsync(connection, ReservationWorld.Reservation(world.L2, world.O2, world.P2, 2), MySqlErrors.NoReferencedRow, LineKey);
        await proof.RefusedAsync(connection, ReservationWorld.Reservation(world.L2, world.O2, world.P2, 0), MySqlErrors.Check, InventoryRules.ReservationQuantityConstraint);
        await proof.AcceptedAsync(connection, ReservationWorld.Reservation(world.L2, world.O2, world.P2, 1));
        await proof.RefusedAsync(connection, ReservationWorld.Reservation(world.L2, world.O2, world.P2, 1), MySqlErrors.Duplicate);

        // One reservation per product of an order, also when the order has two lines of it.
        var (order, first, second) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await world.AddOrderAsync(connection, order, (first, world.P1, 1), (second, world.P1, 2));
        await proof.AcceptedAsync(connection, ReservationWorld.Reservation(first, order, world.P1, 1));
        await proof.RefusedAsync(connection, ReservationWorld.Reservation(second, order, world.P1, 2), MySqlErrors.Duplicate, "IX_inventory_reservations_OrderId_ProductId");

        // A product without inventory cannot be reserved.
        var (other, line) = (Guid.NewGuid(), Guid.NewGuid());
        await world.AddOrderAsync(connection, other, (line, world.Unconfigured, 1));
        await proof.RefusedAsync(connection, ReservationWorld.Reservation(line, other, world.Unconfigured, 1), MySqlErrors.NoReferencedRow, "FK_inventory_reservations_inventory_items_ProductId");

        // The reserved line can neither change nor disappear.
        await proof.RefusedAsync(connection, $"UPDATE `order_items` SET `Quantity` = 2 WHERE `Id` = '{world.L2}'", MySqlErrors.RowIsReferenced, LineKey);
        await proof.RefusedAsync(connection, $"DELETE FROM `order_items` WHERE `Id` = '{world.L2}'", MySqlErrors.RowIsReferenced, LineKey);
    }

    [Fact]
    public async Task R03_AMovement_MustMatchItsReservation_QuantityIncluded()
    {
        var proof = new SqlProof("R3", output);
        await using var database = MigrationDatabase.CreateNew("resv");
        var world = await ReservationWorld.CreateAsync(database);
        await using var connection = await database.OpenAsync();
        await proof.AcceptedAsync(connection, ReservationWorld.Reservation(world.L1, world.O1, world.P1, 3));

        await proof.RefusedAsync(connection, world.Reserved(world.O1, world.P2, 3), MySqlErrors.NoReferencedRow, MovementKey);
        await proof.RefusedAsync(connection, world.Reserved(world.O2, world.P1, 3), MySqlErrors.NoReferencedRow, MovementKey);
        await proof.RefusedAsync(connection, world.Reserved(world.O1, world.P1, 2), MySqlErrors.NoReferencedRow, MovementKey);
        await proof.RefusedAsync(connection, world.Released(world.O1, world.P1, 2), MySqlErrors.NoReferencedRow, MovementKey);
        await proof.RefusedAsync(connection, world.Dispatched(world.O1, world.P1, 4), MySqlErrors.NoReferencedRow, MovementKey);
        await proof.AcceptedAsync(connection, world.Reserved(world.O1, world.P1, 3));

        // The reservation stays as long as its movement.
        await proof.RefusedAsync(connection, $"DELETE FROM `inventory_reservations` WHERE `OrderItemId` = '{world.L1}'", MySqlErrors.RowIsReferenced, MovementKey);
    }

    [Fact]
    public async Task R04_AReservation_EndsOnce_AndInOneWay_WhateverTheRequestKeys()
    {
        var proof = new SqlProof("R4", output);
        await using var database = MigrationDatabase.CreateNew("resv");
        var world = await ReservationWorld.CreateAsync(database);
        await using var connection = await database.OpenAsync();
        await proof.AcceptedAsync(connection, ReservationWorld.Reservation(world.L1, world.O1, world.P1, 3));

        // Each movement of the kit has its own request key and number, so no other index can be the one that refuses.
        var reserved = () => world.Reserved(world.O1, world.P1, 3);
        var released = () => world.Released(world.O1, world.P1, 3);
        var dispatched = () => world.Dispatched(world.O1, world.P1, 3);
        foreach (var (name, first, second) in new[]
                 {
                     ("released, then dispatched", released, dispatched), ("dispatched, then released", dispatched, released),
                     ("released twice", released, released), ("dispatched twice", dispatched, dispatched), ("reserved twice", reserved, reserved)
                 })
        {
            proof.Note($"--- {name}");
            await using var transaction = await connection.BeginTransactionAsync();
            await ExecuteAsync(connection, transaction, first());
            var sql = second();
            var error = await Assert.ThrowsAsync<MySqlException>(() => ExecuteAsync(connection, transaction, sql));
            proof.Refused(sql, error, MySqlErrors.Duplicate, PhaseIndex);
            await transaction.RollbackAsync();
        }

        // The normal course: reserved, then one outcome.
        await proof.AcceptedAsync(connection, reserved());
        await proof.AcceptedAsync(connection, dispatched());
        await proof.RefusedAsync(connection, released(), MySqlErrors.Duplicate, PhaseIndex);
    }

    /// <summary>
    /// Release and dispatch at the same time, on two connections, without the order lock that the application takes. The order has two
    /// lines, so the loser has already changed a balance, the order and the ledger when it meets the winner.
    /// </summary>
    [Theory]
    [InlineData("Released", "Dispatched", true)]
    [InlineData("Dispatched", "Released", true)]
    [InlineData("Released", "Dispatched", false)]
    [InlineData("Dispatched", "Released", false)]
    public async Task R05_SimultaneousOutcomes_WithoutTheOrderLock_LeaveExactlyOne(string winner, string loser, bool winnerCommits)
    {
        var proof = new SqlProof("R5", output);
        await using var database = MigrationDatabase.CreateNew("resv");
        var world = await ReservationWorld.CreateAsync(database);
        await using var a = await database.OpenAsync();
        await using var b = await database.OpenAsync();
        await using var watcher = await database.OpenAsync();
        await proof.DatabaseAsync(watcher);
        var order = Guid.NewGuid();
        var (line1, line2) = (Guid.NewGuid(), Guid.NewGuid());
        await world.AddOrderAsync(watcher, order, (line1, world.P1, 3), (line2, world.P2, 2));
        await proof.AcceptedAsync(watcher, ReservationWorld.Reservation(line1, order, world.P1, 3));
        await proof.AcceptedAsync(watcher, ReservationWorld.Reservation(line2, order, world.P2, 2));
        await proof.AcceptedAsync(watcher, $"UPDATE `inventory_items` SET `ReservedQuantity` = 2 WHERE `ProductId` = '{world.P2}'");
        string Outcome(string type, Guid product, int quantity) => type == "Released" ? world.Released(order, product, quantity) : world.Dispatched(order, product, quantity);

        await using var first = await a.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await using var second = await b.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        var winning = Outcome(winner, world.P1, 3);
        await ExecuteAsync(a, first, winning);
        proof.Note($"A (not committed): {winning}");

        // B settles the other line, its balance and the order, and only then reaches the line that A has settled.
        await ExecuteAsync(b, second, $"UPDATE `orders` SET `Status` = 7, `Version` = `Version` + 1 WHERE `Id` = '{order}'");
        await ExecuteAsync(b, second, $"UPDATE `inventory_items` SET `ReservedQuantity` = 0 WHERE `ProductId` = '{world.P2}'");
        await ExecuteAsync(b, second, Outcome(loser, world.P2, 2));
        var losing = Outcome(loser, world.P1, 3);
        var waiting = ExecuteAsync(b, second, losing);
        var lockedOn = await WaitForLockAsync(watcher, b.ServerThread, waiting);
        proof.Note($"B waits for {lockedOn}: {losing}");
        Assert.Contains(PhaseIndex, lockedOn, StringComparison.Ordinal);

        const string outcomes = "SELECT `ProductId`, `Type` FROM `inventory_movements` WHERE `OrderId` = @order AND `OrderStockPhase` = 2";
        if (winnerCommits)
        {
            await first.CommitAsync();
            proof.Note("A commits");
            proof.Refused(losing, await Assert.ThrowsAsync<MySqlException>(() => waiting), MySqlErrors.Duplicate, PhaseIndex);
            await second.RollbackAsync();
            Assert.Equal([[world.P1.ToString(), winner]], await ShopMigrationKit.RowsAsync(watcher, outcomes.Replace("@order", $"'{order}'", StringComparison.Ordinal)));
            // Nothing of the loser remains: neither the other line, nor its balance, nor the order's status and version.
            Assert.Equal("2", await ShopMigrationKit.ScalarAsync(watcher, $"SELECT `ReservedQuantity` FROM `inventory_items` WHERE `ProductId` = '{world.P2}'"));
            Assert.Equal([["1", "1"]], await ShopMigrationKit.RowsAsync(watcher, $"SELECT `Status`, `Version` FROM `orders` WHERE `Id` = '{order}'"));
            proof.Note("B rolled back: its movement, balance, order status and version are gone; one outcome remains");
        }
        else
        {
            await first.RollbackAsync();
            proof.Note("A rolls back");
            await waiting;
            await second.CommitAsync();
            var rows = await ShopMigrationKit.RowsAsync(watcher, outcomes.Replace("@order", $"'{order}'", StringComparison.Ordinal));
            Assert.Equal(new[] { world.P1.ToString(), world.P2.ToString() }.Order(StringComparer.Ordinal), rows.Select(row => row[0]).Order(StringComparer.Ordinal));
            Assert.All(rows, row => Assert.Equal(loser, row[1]));
            proof.Note("B continues and commits both lines; nothing of A remains");
        }
    }

    [Fact]
    public async Task R06_ThePhase_IsCalculatedByMySql_AndCannotBeWritten()
    {
        var proof = new SqlProof("R6", output);
        await using var database = MigrationDatabase.CreateNew("resv");
        var world = await ReservationWorld.CreateAsync(database);
        await using var connection = await database.OpenAsync();
        await ReservationWorld.RunAsync(connection, ReservationWorld.Reservation(world.L1, world.O1, world.P1, 3));
        await ReservationWorld.RunAsync(connection, ReservationWorld.Reservation(world.L2, world.O2, world.P2, 1));
        foreach (var type in new[] { "OpeningStock", "Receipt" }) await proof.AcceptedAsync(connection, world.Movement(type, world.P1, 1, 0, null, null));
        foreach (var type in new[] { "Adjustment", "Damage", "Wastage" }) await proof.AcceptedAsync(connection, world.Movement(type, world.P1, -1, 0, null, null));
        await proof.AcceptedAsync(connection, world.Reserved(world.O1, world.P1, 3));
        await proof.AcceptedAsync(connection, world.Released(world.O1, world.P1, 3));
        await proof.AcceptedAsync(connection, world.Dispatched(world.O2, world.P2, 1));

        const string sql = "SELECT `Type`, `OrderStockPhase` FROM `inventory_movements` ORDER BY `MovementNumber`";
        var phases = await ShopMigrationKit.RowsAsync(connection, sql);
        foreach (var row in phases) proof.Note($"{row[0]} -> {row[1]}");
        Assert.Equal(
        [
            ["OpeningStock", ShopMigrationKit.Null], ["Receipt", ShopMigrationKit.Null], ["Adjustment", ShopMigrationKit.Null], ["Damage", ShopMigrationKit.Null],
            ["Wastage", ShopMigrationKit.Null], ["Reserved", "1"], ["Released", "2"], ["Dispatched", "2"]
        ], phases);
        Assert.Equal(Enum.GetNames<InventoryMovementType>(), phases.Select(row => row[0]));

        var written = world.Movement("Receipt", world.P1, 1, 0, null, null)
            .Replace("`OrderQuantity`)", "`OrderQuantity`, `OrderStockPhase`)", StringComparison.Ordinal).Replace("NULL, NULL)", "NULL, NULL, 1)", StringComparison.Ordinal);
        await proof.RefusedAsync(connection, written, MySqlErrors.GeneratedColumn, "OrderStockPhase");
        await proof.RefusedAsync(connection, "UPDATE `inventory_movements` SET `OrderStockPhase` = 1 WHERE `Type` = 'Dispatched'", MySqlErrors.GeneratedColumn, "OrderStockPhase");
    }

    [Fact]
    public async Task R07_EveryWrongOrderMovement_IsRefusedByTheCheck_NullsIncluded()
    {
        var proof = new SqlProof("R7", output);
        await using var database = MigrationDatabase.CreateNew("resv");
        var world = await ReservationWorld.CreateAsync(database);
        await using var connection = await database.OpenAsync();
        await ReservationWorld.RunAsync(connection, ReservationWorld.Reservation(world.L1, world.O1, world.P1, 3));
        var (order, product) = (world.O1, world.P1);

        // (type, on-hand change, reserved change, order, quantity). A null must not make the check "unknown", which MySQL accepts.
        (string Type, int OnHand, int Reserved, Guid? Order, int? Quantity)[] wrong =
        [
            ("Reserved", 0, 3, null, 3), ("Reserved", 0, 3, order, null), ("Reserved", 0, 3, null, null), ("Reserved", 0, -3, order, 3), ("Reserved", 0, 2, order, 3),
            ("Reserved", 1, 3, order, 3), ("Reserved", -3, 3, order, 3), ("Reserved", 0, -3, order, -3),
            ("Released", 0, -3, null, 3), ("Released", 0, -3, order, null), ("Released", 0, -3, null, null), ("Released", 0, 3, order, 3), ("Released", 0, -2, order, 3),
            ("Released", -3, -3, order, 3), ("Released", 0, 3, order, -3),
            ("Dispatched", -3, -3, null, 3), ("Dispatched", -3, -3, order, null), ("Dispatched", -3, -3, null, null), ("Dispatched", 0, -3, order, 3), ("Dispatched", -3, 0, order, 3),
            ("Dispatched", -2, -3, order, 3), ("Dispatched", -3, -2, order, 3), ("Dispatched", 3, 3, order, 3), ("Dispatched", 3, 3, order, -3),
            ("Receipt", 1, 0, order, null), ("Receipt", 1, 0, null, 3), ("Receipt", 1, 0, order, 3), ("OpeningStock", 1, 1, null, null), ("Receipt", 1, 1, null, null),
            ("Adjustment", 1, 1, null, null), ("Damage", -1, -1, null, null), ("Wastage", -1, -1, null, null),
            // Types are compared exactly: another spelling is no order movement.
            ("reserved", 0, 3, order, 3), ("DISPATCHED", -3, -3, order, 3)
        ];
        foreach (var (type, onHand, reserved, orderId, quantity) in wrong)
            await proof.RefusedAsync(connection, world.Movement(type, product, onHand, reserved, orderId, quantity), MySqlErrors.Check, InventoryRules.MovementOrderStockConstraint);
        Assert.Equal("0", await ShopMigrationKit.ScalarAsync(connection, "SELECT COUNT(*) FROM `inventory_movements`"));
        proof.Note($"{wrong.Length} wrong combinations refused");
    }

    [Fact]
    public async Task R08_OnlyAPendingOrder_HasADeadline()
    {
        var proof = new SqlProof("R8", output);
        await using var database = MigrationDatabase.CreateNew("resv");
        var world = await ReservationWorld.CreateAsync(database);
        await using var connection = await database.OpenAsync();
        await proof.AcceptedAsync(connection, $"UPDATE `orders` SET `ReservationExpiresAtUtc` = UTC_TIMESTAMP(6) WHERE `Id` = '{world.O1}'");
        foreach (var status in Enumerable.Range(2, 6))
            await proof.RefusedAsync(connection, $"UPDATE `orders` SET `Status` = {status} WHERE `Id` = '{world.O1}'", MySqlErrors.Check, OrderPersistenceRules.ReservationDeadlineConstraint);
        await proof.AcceptedAsync(connection, $"UPDATE `orders` SET `Status` = 2, `ReservationExpiresAtUtc` = NULL WHERE `Id` = '{world.O1}'");
        await proof.RefusedAsync(connection, $"UPDATE `orders` SET `ReservationExpiresAtUtc` = UTC_TIMESTAMP(6) WHERE `Id` = '{world.O1}'", MySqlErrors.Check, OrderPersistenceRules.ReservationDeadlineConstraint);
        Assert.Equal(1, (int)OrderStatus.Pending);
    }

    [Fact]
    public async Task R09_OnlyTheSystem_Expires()
    {
        var proof = new SqlProof("R9", output);
        await using var database = MigrationDatabase.CreateNew("resv");
        var world = await ReservationWorld.CreateAsync(database);
        await using var connection = await database.OpenAsync();
        foreach (var actor in new[] { "Admin", "Partner", "Customer" })
            await proof.RefusedAsync(connection, ReservationWorld.Action(world.O1, "expire", actor, "k1"), MySqlErrors.Check, OrderPersistenceRules.ActionOperationConstraint);
        foreach (var operation in new[] { "Expire", "EXPIRE", "Dispatch", "release" })
            await proof.RefusedAsync(connection, ReservationWorld.Action(world.O1, operation, "System", "k1"), MySqlErrors.Check, OrderPersistenceRules.ActionOperationConstraint);
        await proof.AcceptedAsync(connection, ReservationWorld.Action(world.O1, "expire", "System", "system:expire"));
        await proof.AcceptedAsync(connection, ReservationWorld.Action(world.O1, "dispatch", "Admin", "client:1"));
        await proof.RefusedAsync(connection, ReservationWorld.Action(world.O1, "expire", "System", "system:expire"), MySqlErrors.Duplicate, "IX_order_action_requests_OrderId_RequestKey");
        foreach (var operation in new[] { "confirm", "start_processing", "ready", "cancel" })
            await proof.AcceptedAsync(connection, ReservationWorld.Action(world.O1, operation, "Partner", $"client:{operation}"));
    }

    // ---------------------------------------------------------------- R10, R11: the runtime account

    [Fact]
    public async Task R10_DeletingAnOrder_DeletedItsHistoryBefore_AndIsRefusedNow()
    {
        var proof = new SqlProof("R10", output);
        await using var database = MigrationDatabase.CreateNew("resv");
        var world = await ReservationWorld.CreateAsync(database, OrderActionMigration);
        await using var root = await GrantsScript.OpenRootAsync(new MySqlConnectionStringBuilder(database.ConnectionString) { Pooling = false }.ConnectionString);
        await proof.DatabaseAsync(root);
        await using var runtime = await RuntimeUser.CreateAsync(root, database);
        await GrantsScript.InstallAsync(root);
        await runtime.GrantAsync();
        string HistoryOf(Guid order) => $"SELECT COUNT(*) FROM `order_status_history` WHERE `OrderId` = '{order}'";

        proof.Note("--- old schema, runtime account without DELETE on the history");
        await using (var app = await runtime.OpenAsync())
        {
            Assert.Equal("1", await ShopMigrationKit.ScalarAsync(app, HistoryOf(world.O2)));
            await proof.RefusedAsync(app, $"DELETE FROM `order_status_history` WHERE `OrderId` = '{world.O2}'", MySqlErrors.NoPrivilege, "DELETE command denied");
            await proof.AcceptedAsync(app, $"DELETE FROM `orders` WHERE `Id` = '{world.O2}'");
            Assert.Equal("0", await ShopMigrationKit.ScalarAsync(app, HistoryOf(world.O2)));
            proof.Note("the cascade deleted the history although the account may not: finding F1 is confirmed");
        }

        await database.MigrateToAsync(null);
        await runtime.GrantAsync();
        proof.Note("--- after AddInventoryReservations");
        await using (var app = await runtime.OpenAsync())
        {
            await proof.RefusedAsync(app, $"DELETE FROM `orders` WHERE `Id` = '{world.O1}'", MySqlErrors.RowIsReferenced, "FK_order_status_history_orders_OrderId");
            Assert.Equal("1", await ShopMigrationKit.ScalarAsync(app, HistoryOf(world.O1)));
        }
        await proof.RefusedAsync(root, $"DELETE FROM `orders` WHERE `Id` = '{world.O1}'", MySqlErrors.RowIsReferenced, "FK_order_status_history_orders_OrderId");
        Assert.Equal("1", await ShopMigrationKit.ScalarAsync(root, $"SELECT COUNT(*) FROM `order_items` WHERE `OrderId` = '{world.O1}'"));

        // No foreign key of an append-only table cascades, on delete or on update.
        Assert.Empty(await ShopMigrationKit.RowsAsync(root,
            "SELECT `TABLE_NAME`, `CONSTRAINT_NAME`, `DELETE_RULE`, `UPDATE_RULE` FROM information_schema.REFERENTIAL_CONSTRAINTS WHERE `CONSTRAINT_SCHEMA` = DATABASE() " +
            "AND `TABLE_NAME` IN ('admin_audit_events', 'auth_audit_events', 'inventory_movements', 'inventory_stock_counts', 'inventory_reservations', 'order_action_requests', 'order_status_history', 'order_idempotency_records', " +
            "'food_order_items', 'food_order_item_addons', 'food_order_contacts', 'food_order_events', 'food_payment_events', 'food_payment_notifications', 'pandit_verifications', 'pandit_verification_checks', 'pandit_creation_requests', 'pooja_events', 'pandit_schedule_events', 'pooja_booking_charges', 'pooja_booking_samagri', 'pooja_booking_events') " +
            "AND (`DELETE_RULE` NOT IN ('RESTRICT', 'NO ACTION') OR `UPDATE_RULE` NOT IN ('RESTRICT', 'NO ACTION'))"));
    }

    [Fact]
    public async Task R11_TheRuntimeAccount_CanOnlyAdd_ToTheThreeTables()
    {
        var proof = new SqlProof("R11", output);
        await using var database = MigrationDatabase.CreateNew("resv");
        var world = await ReservationWorld.CreateAsync(database);
        await using var root = await GrantsScript.OpenRootAsync(new MySqlConnectionStringBuilder(database.ConnectionString) { Pooling = false }.ConnectionString);
        await GrantsScript.InstallAsync(root);
        string[] tables = ["inventory_reservations", "order_action_requests", "order_status_history"];

        await using var runtime = await RuntimeUser.CreateAsync(root, database);
        // What the previous version of the script left behind: full access to tables it did not know.
        foreach (var table in tables) await ReservationWorld.RunAsync(root, $"GRANT INSERT, UPDATE, DELETE ON `{database.Name}`.`{table}` TO {runtime.Grantee}");
        await runtime.GrantAsync();
        var grants = (await ShopMigrationKit.RowsAsync(root, $"SHOW GRANTS FOR {runtime.Grantee}")).Select(row => row[0]).ToArray();
        foreach (var grant in grants.Where(grant => tables.Any(table => grant.Contains($"`{table}`", StringComparison.Ordinal)))) proof.Note(grant);
        foreach (var table in tables) Assert.Contains($"GRANT INSERT ON `{database.Name}`.`{table}` TO `{runtime.Name}`@`%`", grants);
        foreach (var table in new[] { "orders", "inventory_items" }) Assert.Contains($"GRANT INSERT, UPDATE, DELETE ON `{database.Name}`.`{table}` TO `{runtime.Name}`@`%`", grants);

        await using var app = await runtime.OpenAsync();
        await proof.AcceptedAsync(app, ReservationWorld.Reservation(world.L1, world.O1, world.P1, 3));
        await proof.AcceptedAsync(app, world.Reserved(world.O1, world.P1, 3));
        await proof.AcceptedAsync(app, ReservationWorld.Action(world.O1, "dispatch", "Admin", "client:1"));
        await proof.AcceptedAsync(app, ReservationWorld.History(world.O1, Guid.NewGuid(), "1", 2));
        foreach (var table in tables)
        {
            var column = table == "inventory_reservations" ? "CreatedAtUtc" : table == "order_action_requests" ? "Note" : "Reason";
            await proof.RefusedAsync(app, $"UPDATE `{table}` SET `{column}` = NULL", MySqlErrors.NoPrivilege, "UPDATE command denied");
            await proof.RefusedAsync(app, $"DELETE FROM `{table}`", MySqlErrors.NoPrivilege, "DELETE command denied");
            await proof.RefusedAsync(app, $"TRUNCATE TABLE `{table}`", MySqlErrors.NoPrivilege, "DROP command denied");
        }

        // The locks of the order actions and of the expiry worker.
        await using var transaction = await app.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        foreach (var sql in new[]
                 {
                     $"SELECT `IsActive` FROM `pooja_shops` WHERE `Id` = '{world.ShopId}' FOR SHARE", $"SELECT `Status` FROM `orders` WHERE `Id` = '{world.O1}' FOR UPDATE",
                     $"SELECT `Status` FROM `orders` WHERE `Id` = '{world.O2}' FOR UPDATE SKIP LOCKED", $"SELECT `OnHandQuantity` FROM `inventory_items` WHERE `ProductId` = '{world.P1}' FOR UPDATE"
                 })
        {
            await using var command = new MySqlCommand(sql, app, transaction);
            Assert.NotNull(await command.ExecuteScalarAsync());
            proof.Note($"allowed: {sql}");
        }
        await transaction.RollbackAsync();
    }

    // ---------------------------------------------------------------- R12 to R15: the migration and existing data

    [Fact]
    public async Task R12_R15_UpDownUp_OnExistingData_KeepsEveryExistingValue_AndGivesTheSameSchema()
    {
        var proof = new SqlProof("R12", output);
        await using var database = MigrationDatabase.CreateNew("resv");
        var world = await ReservationWorld.CreateAsync(database, OrderActionMigration);
        await using var connection = await database.OpenAsync();
        await proof.DatabaseAsync(connection);
        await SeedOldRowsAsync(connection, world);
        var stateBefore = await DatabaseState.CaptureAsync(connection);
        var columns = new Dictionary<string, string[]>();
        foreach (var table in Existing) columns[table] = await CanonicalTable.ColumnsAsync(connection, table);
        var before = await ReadAsync();

        await database.MigrateToAsync(ReservationMigration);
        Compare(before, await ReadAsync(), "after Up");
        // The new columns are empty in every existing row, and the new table has none.
        Assert.Equal("0", await ShopMigrationKit.ScalarAsync(connection, "SELECT COUNT(*) FROM `orders` WHERE `ReservationExpiresAtUtc` IS NOT NULL"));
        Assert.Equal("0", await ShopMigrationKit.ScalarAsync(connection, "SELECT COUNT(*) FROM `inventory_movements` WHERE `OrderId` IS NOT NULL OR `OrderQuantity` IS NOT NULL OR `OrderStockPhase` IS NOT NULL"));
        Assert.Equal("0", await ShopMigrationKit.ScalarAsync(connection, "SELECT COUNT(*) FROM `inventory_reservations`"));
        Assert.Empty(await ShopMigrationKit.OrphansAsync(connection));
        var stateUp = await DatabaseState.CaptureAsync(connection);
        // All other tables: the same definition and the same rows.
        string[] changed = [.. Existing, "__EFMigrationsHistory", "inventory_reservations"];
        AssertSameState(Without(stateBefore, changed), Without(stateUp, changed), "after Up");
        Assert.Equal(stateBefore.Tables["inventory_items"], stateUp.Tables["inventory_items"]);

        await database.MigrateToAsync(OrderActionMigration);
        Compare(before, await ReadAsync(), "after Down");
        AssertSameState(stateBefore, await DatabaseState.CaptureAsync(connection), "after Down");

        await database.MigrateToAsync(ReservationMigration);
        Compare(before, await ReadAsync(), "after Up again");
        AssertSameState(stateUp, await DatabaseState.CaptureAsync(connection), "after Up again");
        new SqlProof("R15", output).Note($"existing data: Down restored all {stateBefore.Tables.Count} tables; the second Up gave the schema and rows of the first");

        // The comparison itself notices the smallest change: one value, and NULL instead of an empty text.
        var history = await ShopMigrationKit.ScalarAsync(connection, "SELECT `Id` FROM `order_status_history` WHERE `Reason` = '' LIMIT 1");
        await ReservationWorld.RunAsync(connection, "START TRANSACTION");
        await proof.AcceptedAsync(connection, $"UPDATE `order_status_history` SET `Reason` = NULL WHERE `Id` = '{history}'");
        var altered = await CanonicalTable.ReadAsync(connection, "order_status_history", columns["order_status_history"]);
        await ReservationWorld.RunAsync(connection, "ROLLBACK");
        Assert.NotEqual(before["order_status_history"].Sha256, altered.Sha256);
        Assert.NotEqual(CanonicalTable.Field(null), CanonicalTable.Field([]));
        Assert.NotEqual([.. CanonicalTable.Field("ab"u8.ToArray()), .. CanonicalTable.Field("c"u8.ToArray())], (byte[])[.. CanonicalTable.Field("a"u8.ToArray()), .. CanonicalTable.Field("bc"u8.ToArray())]);
        proof.Note("control: changing one empty text to NULL changes the SHA-256");

        async Task<Dictionary<string, CanonicalTable>> ReadAsync()
        {
            var tables = new Dictionary<string, CanonicalTable>();
            foreach (var table in Existing) tables[table] = await CanonicalTable.ReadAsync(connection, table, columns[table]);
            return tables;
        }
        void Compare(Dictionary<string, CanonicalTable> expected, Dictionary<string, CanonicalTable> actual, string moment)
        {
            foreach (var table in Existing)
            {
                Assert.NotEmpty(expected[table].Rows);
                CanonicalTable.AssertSame(expected[table], actual[table], moment);
                proof.Note($"{moment}: {table}, {actual[table].Rows.Length} rows, {columns[table].Length} columns, before {expected[table].Sha256} | now {actual[table].Sha256}");
            }
        }
    }

    [Fact]
    public async Task R15_UpDownUp_OnAnEmptyDatabase_GivesTheSameSchema()
    {
        var proof = new SqlProof("R15", output);
        await using var database = MigrationDatabase.CreateNew("resv");
        await database.MigrateToAsync(OrderActionMigration);
        await using var connection = await database.OpenAsync();
        await proof.DatabaseAsync(connection);
        var before = await DatabaseState.CaptureAsync(connection);
        await database.MigrateToAsync(ReservationMigration);
        var up = await DatabaseState.CaptureAsync(connection);
        Assert.Equal(before.Tables.Keys.Append("inventory_reservations").Order(StringComparer.Ordinal), up.Tables.Keys);
        await database.MigrateToAsync(OrderActionMigration);
        AssertSameState(before, await DatabaseState.CaptureAsync(connection), "after Down");
        await database.MigrateToAsync(ReservationMigration);
        AssertSameState(up, await DatabaseState.CaptureAsync(connection), "after Up again");
        proof.Note($"empty database: Up, Down, Up; {before.Tables.Count} tables before, {up.Tables.Count} after");
    }

    [Theory]
    [InlineData("balance")]
    [InlineData("ledger")]
    public async Task R13_Up_RefusesUnexplainedReservedStock_AndChangesNothing(string where)
    {
        var proof = new SqlProof("R13", output);
        await using var database = MigrationDatabase.CreateNew("resv");
        var world = await ReservationWorld.CreateAsync(database, OrderActionMigration);
        await using var connection = await database.OpenAsync();
        if (where == "balance") await proof.AcceptedAsync(connection, $"UPDATE `inventory_items` SET `ReservedQuantity` = 1 WHERE `ProductId` = '{world.P1}'");
        else await proof.AcceptedAsync(connection, OldMovement(world, 2, "Receipt", 20, 1, reservedAfter: 1));
        var before = await DatabaseState.CaptureAsync(connection);

        var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateToAsync(ReservationMigration)));
        proof.Refused($"Up with reserved units in the {where}", error, MySqlErrors.Check, UpRefusal);
        DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after the refused Up");
        await using var db = database.CreateContext();
        Assert.Equal(OrderActionMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
        proof.Note($"all {before.Tables.Count} tables unchanged, migration not recorded");
    }

    [Theory]
    [InlineData("reservation")]
    [InlineData("movement")]
    [InlineData("deadline")]
    [InlineData("dispatch")]
    [InlineData("expire")]
    public async Task R14_Down_RefusesWhenThereIsHistory_AndChangesNothing(string history)
    {
        var proof = new SqlProof("R14", output);
        await using var database = MigrationDatabase.CreateNew("resv");
        // This migration itself, without later ones: going down past them would already change the schema.
        var world = await ReservationWorld.CreateAsync(database, ReservationMigration);
        await using var connection = await database.OpenAsync();
        switch (history)
        {
            case "reservation":
                await proof.AcceptedAsync(connection, ReservationWorld.Reservation(world.L1, world.O1, world.P1, 3));
                break;
            case "movement":
                // Without its reservation, which normally cannot happen, so that this condition alone is tested.
                await ReservationWorld.RunAsync(connection, "SET SESSION foreign_key_checks = 0");
                await proof.AcceptedAsync(connection, world.Dispatched(world.O1, world.P1, 3));
                await ReservationWorld.RunAsync(connection, "SET SESSION foreign_key_checks = 1");
                break;
            case "deadline":
                await proof.AcceptedAsync(connection, $"UPDATE `orders` SET `ReservationExpiresAtUtc` = UTC_TIMESTAMP(6) WHERE `Id` = '{world.O1}'");
                break;
            default:
                await proof.AcceptedAsync(connection, ReservationWorld.Action(world.O1, history, history == "expire" ? "System" : "Admin", "k"));
                break;
        }
        var before = await DatabaseState.CaptureAsync(connection);

        var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateToAsync(OrderActionMigration)));
        proof.Refused($"Down with one {history}", error, MySqlErrors.Check, DownRefusal);
        DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after the refused Down");
        await using var db = database.CreateContext();
        Assert.Equal(ReservationMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
        proof.Note($"all {before.Tables.Count} tables unchanged, migration still recorded");
    }

    // ---------------------------------------------------------------- R16 to R18

    [Fact]
    public async Task R16_EntityFramework_WritesEverythingInOneSave_InAValidOrder()
    {
        var proof = new SqlProof("R16", output);
        await using var database = MigrationDatabase.CreateNew("resv");
        var world = await ReservationWorld.CreateAsync(database);
        var now = new DateTimeOffset(2026, 12, 19, 10, 20, 30, TimeSpan.Zero).AddTicks(1234560);
        var (order, line1, line2) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        InventoryMovementRecord Movement(InventoryMovementType type, Guid product, int quantity, int number, int onHand, int onHandDelta, int reservedDelta, int reservedAfter) => new()
        {
            Id = Guid.NewGuid(), ProductId = product, ShopId = world.ShopId, MovementNumber = number, Type = type, OnHandBefore = onHand, OnHandDelta = onHandDelta, OnHandAfter = onHand + onHandDelta,
            ReservedDelta = reservedDelta, ReservedAfter = reservedAfter, ActorType = InventoryActorType.System, RequestKey = $"order:{order:N}:{(type == InventoryMovementType.Reserved ? "reserve" : "settle")}",
            RequestLine = 1, RequestFingerprint = "f", CorrelationId = "c", OccurredAtUtc = now, OrderId = order, OrderQuantity = quantity
        };
        OrderItemRecord Item(Guid id, Guid product, int quantity) => new()
        {
            Id = id, OrderId = order, ProductId = product, ProductNameSnapshot = "Diya", SkuSnapshot = "DIYA", Quantity = quantity, UnitPrice = 10, LineTotal = 10 * quantity
        };

        await using (var db = database.CreateContext())
        {
            // Dependents first on purpose: EF has to find the order itself.
            db.InventoryMovements.AddRange(Movement(InventoryMovementType.Reserved, world.P1, 3, 2, 20, 0, 3, 3), Movement(InventoryMovementType.Reserved, world.P2, 2, 2, 20, 0, 2, 2));
            db.InventoryReservations.AddRange(
                new InventoryReservationRecord { OrderItemId = line1, OrderId = order, ProductId = world.P1, Quantity = 3, CreatedAtUtc = now },
                new InventoryReservationRecord { OrderItemId = line2, OrderId = order, ProductId = world.P2, Quantity = 2, CreatedAtUtc = now });
            db.OrderItems.AddRange(Item(line1, world.P1, 3), Item(line2, world.P2, 2));
            db.OrderStatusHistory.Add(new OrderStatusHistoryRecord { Id = Guid.NewGuid(), OrderId = order, ToStatus = OrderStatus.Pending, Actor = "customer", CreatedAtUtc = now });
            db.Orders.Add(new OrderRecord { Id = order, OrderNumber = "DH-EF-1", CustomerId = world.CustomerId, ShopId = world.ShopId, Status = OrderStatus.Pending, CreatedAtUtc = now, UpdatedAtUtc = now, ReservationExpiresAtUtc = now.AddHours(24) });
            await BalanceAsync(db, world.P1, 0, 3);
            await BalanceAsync(db, world.P2, 0, 2);
            await db.SaveChangesAsync();
            Assert.All(db.ChangeTracker.Entries<InventoryMovementRecord>(), entry => Assert.Equal(1, entry.Entity.OrderStockPhase));
            proof.Note("one SaveChanges: order, two lines, history, two reservations, two balances, two Reserved movements");
        }
        await using (var db = database.CreateContext())
        {
            var history = Guid.NewGuid();
            db.OrderActionRequests.Add(new OrderActionRequestRecord
            {
                Id = Guid.NewGuid(), OrderId = order, Operation = "expire", RequestKey = "system:expire", RequestFingerprint = "f", ActorType = "System", FromStatus = OrderStatus.Pending,
                ToStatus = OrderStatus.Cancelled, ResultVersion = 2, StatusHistoryId = history, ReasonCode = "reservation_expired", CorrelationId = "c", OccurredAtUtc = now
            });
            db.OrderStatusHistory.Add(new OrderStatusHistoryRecord { Id = history, OrderId = order, FromStatus = OrderStatus.Pending, ToStatus = OrderStatus.Cancelled, Actor = "system", CreatedAtUtc = now });
            db.InventoryMovements.AddRange(Movement(InventoryMovementType.Released, world.P1, 3, 3, 20, 0, -3, 0), Movement(InventoryMovementType.Released, world.P2, 2, 3, 20, 0, -2, 0));
            await BalanceAsync(db, world.P1, 0, -3);
            await BalanceAsync(db, world.P2, 0, -2);
            var saved = await db.Orders.SingleAsync(row => row.Id == order);
            Assert.Equal(now.AddHours(24), saved.ReservationExpiresAtUtc);
            (saved.Status, saved.Version, saved.ReservationExpiresAtUtc) = (OrderStatus.Cancelled, 2, null);
            await db.SaveChangesAsync();
            Assert.All(db.ChangeTracker.Entries<InventoryMovementRecord>(), entry => Assert.Equal(2, entry.Entity.OrderStockPhase));
            proof.Note("one SaveChanges: status, version, deadline, history, action, two balances, two Released movements");
        }
        await using (var db = database.CreateContext())
        {
            // A dispatch that comes too late fails as a whole, the balance and the order included.
            db.InventoryMovements.Add(Movement(InventoryMovementType.Dispatched, world.P1, 3, 4, 20, -3, -3, 0));
            db.InventoryMovements.Local.Single().RequestKey = "another-key";
            await BalanceAsync(db, world.P1, -3, 0);
            (await db.Orders.SingleAsync(row => row.Id == order)).Version = 3;
            var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync()));
            proof.Refused("SaveChanges with Dispatched after Released", error, MySqlErrors.Duplicate, PhaseIndex);
        }
        await using (var db = database.CreateContext())
        {
            Assert.Equal(2, (await db.Orders.AsNoTracking().SingleAsync(row => row.Id == order)).Version);
            Assert.All(await db.InventoryItems.AsNoTracking().ToListAsync(), item => Assert.Equal((20, 0), (item.OnHandQuantity, item.ReservedQuantity)));
            var types = await db.InventoryMovements.AsNoTracking().Where(row => row.OrderId == order).GroupBy(row => row.Type).Select(group => new { group.Key, Count = group.Count() }).ToListAsync();
            Assert.Equal([(InventoryMovementType.Reserved, 2), (InventoryMovementType.Released, 2)], types.OrderBy(row => row.Key).Select(row => (row.Key, row.Count)));
        }

        async Task BalanceAsync(DharmaDbContext db, Guid product, int onHand, int reserved)
        {
            var item = await db.InventoryItems.SingleAsync(row => row.ProductId == product);
            (item.OnHandQuantity, item.ReservedQuantity, item.LastMovementNumber) = (item.OnHandQuantity + onHand, item.ReservedQuantity + reserved, item.LastMovementNumber + 1);
        }
    }

    [Fact]
    public async Task R17_SkipLocked_DoesNotWait()
    {
        var proof = new SqlProof("R17", output);
        await using var database = MigrationDatabase.CreateNew("resv");
        var world = await ReservationWorld.CreateAsync(database);
        await using var a = await database.OpenAsync();
        await using var b = await database.OpenAsync();
        await using var holder = await a.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        var sql = $"SELECT `Id` FROM `orders` WHERE `Id` = '{world.O1}' FOR UPDATE";
        Assert.NotNull(await ScalarAsync(a, holder, sql));

        await using (var skipper = await b.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            // Returns while A holds the lock: A ends its transaction only after this line.
            Assert.Null(await ScalarAsync(b, skipper, sql + " SKIP LOCKED"));
            proof.Note($"A holds the row; B: {sql} SKIP LOCKED -> no row, without waiting");
            // NOWAIT confirms that the row really was locked at that moment.
            await using var command = new MySqlCommand(sql + " NOWAIT", b, skipper);
            proof.Refused(sql + " NOWAIT", await Assert.ThrowsAsync<MySqlException>(() => command.ExecuteScalarAsync()), MySqlErrors.LockNotAvailable, null);
            // Other rows are not affected.
            Assert.NotNull(await ScalarAsync(b, skipper, $"SELECT `Id` FROM `orders` WHERE `Id` = '{world.O2}' FOR UPDATE SKIP LOCKED"));
            await skipper.RollbackAsync();
        }
        await holder.RollbackAsync();
        await using var free = await b.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        Assert.NotNull(await ScalarAsync(b, free, sql + " SKIP LOCKED"));
        proof.Note("after A has ended, B gets the row");
    }

    [Fact]
    public async Task R18_TheGuard_CommitsNothing_AndLeavesNothingBehind()
    {
        var proof = new SqlProof("R18", output);
        await using var database = MigrationDatabase.CreateNew("resv");
        var world = await ReservationWorld.CreateAsync(database, OrderActionMigration);
        static string[] Guard(string count)
        {
            var builder = new MigrationBuilder("Pomelo.EntityFrameworkCore.MySql");
            MigrationGuard.RefuseIfAny(builder, "stage_b_guard", UpRefusal, count);
            return builder.Operations.Cast<SqlOperation>().Select(operation => operation.Sql).ToArray();
        }

        await using (var connection = await database.OpenAsync())
        {
            var order = Guid.NewGuid();
            await using (var transaction = await connection.BeginTransactionAsync())
            {
                await ExecuteAsync(connection, transaction, world.Order(order, 1));
                foreach (var sql in Guard("0"))
                {
                    await ExecuteAsync(connection, transaction, sql);
                    proof.Note(sql);
                }
                await transaction.RollbackAsync();
            }
            Assert.Equal("0", await ShopMigrationKit.ScalarAsync(connection, $"SELECT COUNT(*) FROM `orders` WHERE `Id` = '{order}'"));
            proof.Note("a row inserted before the guard is gone after ROLLBACK: the guard did not commit");

            // Refused, refused again and accepted on the same connection, also while another session holds a guard of the same name.
            await using var other = await database.OpenAsync();
            foreach (var sql in Guard("0")[..2]) await ReservationWorld.RunAsync(other, sql);
            foreach (var count in new[] { "1", "2" })
            {
                var statements = Guard(count);
                foreach (var sql in statements[..2]) await ReservationWorld.RunAsync(connection, sql);
                await proof.RefusedAsync(connection, statements[2], MySqlErrors.Check, UpRefusal);
            }
            foreach (var sql in Guard("0")) await ReservationWorld.RunAsync(connection, sql);
            Assert.Empty(await ShopMigrationKit.RowsAsync(connection, "SHOW TABLES LIKE '%guard%'"));
        }

        // The same with the real migration: refused, corrected, applied, all on one connection.
        await using var db = database.CreateContext();
        await db.Database.OpenConnectionAsync();
        var session = await db.Database.SqlQueryRaw<ulong>("SELECT CONNECTION_ID() AS `Value`").SingleAsync();
        await db.Database.ExecuteSqlRawAsync("UPDATE `inventory_items` SET `ReservedQuantity` = 1");
        var migrator = db.GetService<IMigrator>();
        proof.Refused("Up", ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => migrator.MigrateAsync(ReservationMigration))), MySqlErrors.Check, UpRefusal);
        await db.Database.ExecuteSqlRawAsync("UPDATE `inventory_items` SET `ReservedQuantity` = 0");
        await migrator.MigrateAsync(ReservationMigration);
        await db.Database.ExecuteSqlRawAsync("UPDATE `orders` SET `ReservationExpiresAtUtc` = UTC_TIMESTAMP(6) WHERE `Status` = 1");
        proof.Refused("Down", ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => migrator.MigrateAsync(OrderActionMigration))), MySqlErrors.Check, DownRefusal);
        await db.Database.ExecuteSqlRawAsync("UPDATE `orders` SET `ReservationExpiresAtUtc` = NULL");
        await migrator.MigrateAsync(OrderActionMigration);
        Assert.Equal(OrderActionMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
        Assert.Equal(session, await db.Database.SqlQueryRaw<ulong>("SELECT CONNECTION_ID() AS `Value`").SingleAsync());
        proof.Note("Up refused, Up, Down refused, Down: all on the same connection");
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Orders in every status, every staff movement, recorded actions, nulls, empty and non-ASCII texts, as stage A left them.</summary>
    private static async Task SeedOldRowsAsync(MySqlConnection connection, ReservationWorld world)
    {
        foreach (var status in Enumerable.Range(1, 7))
        {
            var (order, history) = (Guid.NewGuid(), Guid.NewGuid());
            await ReservationWorld.RunAsync(connection, world.Order(order, status));
            await ReservationWorld.RunAsync(connection, ReservationWorld.Line(Guid.NewGuid(), order, world.P1, status));
            await ReservationWorld.RunAsync(connection, ReservationWorld.History(order, history, "1", status, status % 2 == 0 ? "''" : "'पूजा; N; V1:x; ünï'"));
            await ReservationWorld.RunAsync(connection, ReservationWorld.Action(order, "cancel", "Partner", $"client:{status}"));
        }
        await ReservationWorld.RunAsync(connection, "UPDATE `order_action_requests` SET `Note` = 'line 1\\nline 2', `ReasonCode` = 'other' WHERE `RequestKey` = 'client:3'");
        await ReservationWorld.RunAsync(connection, "UPDATE `orders` SET `Version` = 5, `TotalAmount` = 1234567.89 WHERE `Status` = 4");
        var onHand = 0;
        foreach (var (type, delta, number) in new[] { ("OpeningStock", 20, 1), ("Receipt", 7, 2), ("Adjustment", -2, 3), ("Damage", -1, 4), ("Wastage", -4, 5) })
        {
            await ReservationWorld.RunAsync(connection, OldMovement(world, number, type, onHand, delta));
            onHand += delta;
        }
        await ReservationWorld.RunAsync(connection, $"UPDATE `inventory_items` SET `LowStockThreshold` = 4 WHERE `ProductId` = '{world.P2}'");
    }

    /// <summary>A staff movement with the columns from before stage B.</summary>
    private static string OldMovement(ReservationWorld world, int number, string type, int before, int delta, int reservedAfter = 0) =>
        "INSERT INTO `inventory_movements` (`Id`, `ProductId`, `MovementNumber`, `ShopId`, `Type`, `OnHandBefore`, `OnHandDelta`, `OnHandAfter`, `ReservedDelta`, `ReservedAfter`, `ActorType`, `RequestKey`, `RequestLine`, `RequestFingerprint`, `CorrelationId`, `OccurredAtUtc`) " +
        $"VALUES ('{Guid.NewGuid()}', '{world.P1}', {number}, '{world.ShopId}', '{type}', {before}, {delta}, {before + delta}, 0, {reservedAfter}, 'System', 'old:{number}', 1, 'f', 'c', UTC_TIMESTAMP(6))";

    private static async Task ExecuteAsync(MySqlConnection connection, MySqlTransaction transaction, string sql)
    {
        await using var command = new MySqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<object?> ScalarAsync(MySqlConnection connection, MySqlTransaction transaction, string sql)
    {
        await using var command = new MySqlCommand(sql, connection, transaction);
        return await command.ExecuteScalarAsync();
    }

    /// <summary>Returns when MySQL reports that the session waits for a row lock, with the index; fails if the statement ends first.</summary>
    private static async Task<string> WaitForLockAsync(MySqlConnection watcher, int session, Task statement)
    {
        for (var attempt = 0; attempt < 400; attempt++)
        {
            Assert.False(statement.IsCompleted, "The second outcome did not wait for the first.");
            var rows = await ShopMigrationKit.RowsAsync(watcher,
                "SELECT l.`OBJECT_NAME`, l.`INDEX_NAME`, l.`LOCK_MODE` FROM performance_schema.data_lock_waits w JOIN performance_schema.data_locks l ON l.`ENGINE_LOCK_ID` = w.`REQUESTING_ENGINE_LOCK_ID` " +
                $"JOIN performance_schema.threads t ON t.`THREAD_ID` = w.`REQUESTING_THREAD_ID` WHERE t.`PROCESSLIST_ID` = {session}");
            if (rows.Count > 0) return string.Join(" ", rows[0]);
            await Task.Delay(25);
        }
        throw new TimeoutException("MySQL never reported a lock wait.");
    }

    /// <summary>
    /// Compares definitions and rows. MySQL lists keys and checks in the order they were added, which carries no meaning, so those lines
    /// are sorted. The order of the columns is compared.
    /// </summary>
    internal static void AssertSameState(DatabaseState expected, DatabaseState actual, string moment) =>
        DatabaseState.AssertSame(Sorted(expected), Sorted(actual), moment);

    private static DatabaseState Sorted(DatabaseState state) =>
        state with { Tables = new SortedDictionary<string, TableState>(state.Tables.ToDictionary(table => table.Key, table => table.Value with { Definition = Sorted(table.Value.Definition) }), StringComparer.Ordinal) };

    private static string Sorted(string definition)
    {
        var lines = definition.Split('\n').Select(line => line.TrimEnd(',')).ToArray();
        var body = lines[1..^1];
        return string.Join('\n', [lines[0], .. body.Where(IsColumn), .. body.Where(line => !IsColumn(line)).Order(StringComparer.Ordinal), lines[^1]]);
        static bool IsColumn(string line) => line.StartsWith("  `", StringComparison.Ordinal);
    }

    private static DatabaseState Without(DatabaseState state, string[] tables) =>
        state with { Tables = new SortedDictionary<string, TableState>(state.Tables.Where(table => !tables.Contains(table.Key)).ToDictionary(), StringComparer.Ordinal) };

    /// <summary>A throwaway runtime account. Dropped over a connection of its own, also when the test has failed.</summary>
    internal sealed class RuntimeUser : IAsyncDisposable
    {
        private readonly MySqlConnection root;
        private readonly MigrationDatabase database;
        // Test-only credential for a throwaway user on the isolated server; it is never logged.
        private readonly string password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

        private RuntimeUser(MySqlConnection root, MigrationDatabase database) => (this.root, this.database) = (root, database);

        public string Name { get; } = $"dharma_rt_{Guid.NewGuid():N}"[..30];
        public string Grantee => $"'{Name}'@'%'";
        /// <summary>Contains the password: never written to the test output.</summary>
        public string ConnectionString => new MySqlConnectionStringBuilder(database.ConnectionString) { UserID = Name, Password = password }.ConnectionString;

        public static async Task<RuntimeUser> CreateAsync(MySqlConnection root, MigrationDatabase database)
        {
            var user = new RuntimeUser(root, database);
            await ReservationWorld.RunAsync(root, $"CREATE USER {user.Grantee} IDENTIFIED BY '{user.password}'");
            return user;
        }

        public Task GrantAsync() => ReservationWorld.RunAsync(root, $"CALL dharma_grant_runtime_privileges('{database.Name}', '{Name}', '%')");

        public async Task<MySqlConnection> OpenAsync()
        {
            var connection = new MySqlConnection(new MySqlConnectionStringBuilder(database.ConnectionString) { UserID = Name, Password = password, Pooling = false, GuidFormat = MySqlGuidFormat.None }.ConnectionString);
            await connection.OpenAsync();
            return connection;
        }

        public async ValueTask DisposeAsync()
        {
            await using var own = await GrantsScript.OpenRootAsync(new MySqlConnectionStringBuilder(database.ConnectionString) { Pooling = false }.ConnectionString);
            await ReservationWorld.RunAsync(own, $"DROP USER IF EXISTS {Grantee}");
        }
    }
}
