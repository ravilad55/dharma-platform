using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MySqlConnector;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Inventory step 1: the migration that adds <c>inventory_items</c> and <c>inventory_movements</c>, on the isolated MySQL
/// test server (port 3307). Every test creates and drops its own dharma_it_* database.
/// </summary>
public sealed class InventoryMigrationMySqlTests(ITestOutputHelper output)
{
    private const string InventoryMigration = "20261216070847_AddInventoryItemsAndMovements";
    // The last schema in which staff movements could change reserved units: from AddInventoryReservations on, only movements of an order may
    // (28-stage-b-reservation-design.md §6.2, proved in ReservationMigrationMySqlTests).
    private const string BeforeReservations = "20261218195916_AddOrderActions";
    private const int DuplicateEntry = 1062;
    private static readonly string[] NewTables = ["inventory_items", "inventory_movements"];

    private static readonly string[][] ExpectedColumns =
    [
        ["inventory_items", "ProductId", "char(36)", "NO"],
        ["inventory_items", "OnHandQuantity", "int", "NO"],
        ["inventory_items", "ReservedQuantity", "int", "NO"],
        ["inventory_items", "Unit", "varchar(10)", "NO"],
        ["inventory_items", "LowStockThreshold", "int", "YES"],
        ["inventory_items", "LastMovementNumber", "int", "NO"],
        ["inventory_items", "CreatedAtUtc", "datetime(6)", "NO"],
        ["inventory_items", "UpdatedAtUtc", "datetime(6)", "NO"],
        ["inventory_movements", "Id", "char(36)", "NO"],
        ["inventory_movements", "ProductId", "char(36)", "NO"],
        ["inventory_movements", "MovementNumber", "int", "NO"],
        ["inventory_movements", "ShopId", "char(36)", "NO"],
        ["inventory_movements", "Type", "varchar(30)", "NO"],
        ["inventory_movements", "ReasonCode", "varchar(50)", "YES"],
        ["inventory_movements", "OnHandBefore", "int", "NO"],
        ["inventory_movements", "OnHandDelta", "int", "NO"],
        ["inventory_movements", "OnHandAfter", "int", "NO"],
        ["inventory_movements", "ReservedDelta", "int", "NO"],
        ["inventory_movements", "ReservedAfter", "int", "NO"],
        ["inventory_movements", "ReferenceNumber", "varchar(100)", "YES"],
        ["inventory_movements", "Note", "varchar(500)", "YES"],
        ["inventory_movements", "ActorType", "varchar(20)", "NO"],
        ["inventory_movements", "ActorUserId", "char(36)", "YES"],
        ["inventory_movements", "RequestKey", "varchar(120)", "NO"],
        ["inventory_movements", "RequestLine", "int", "NO"],
        ["inventory_movements", "RequestFingerprint", "varchar(64)", "NO"],
        ["inventory_movements", "CorrelationId", "varchar(128)", "NO"],
        ["inventory_movements", "OccurredAtUtc", "datetime(6)", "NO"]
    ];

    private static readonly string[][] ExpectedIndexes =
    [
        ["inventory_items", "PRIMARY", "ProductId", "0"],
        ["inventory_movements", "IX_inventory_movements_ProductId_MovementNumber", "ProductId,MovementNumber", "0"],
        ["inventory_movements", "IX_inventory_movements_ProductId_RequestKey_RequestLine", "ProductId,RequestKey,RequestLine", "0"],
        ["inventory_movements", "IX_inventory_movements_ShopId_OccurredAtUtc", "ShopId,OccurredAtUtc", "1"],
        ["inventory_movements", "PRIMARY", "Id", "0"]
    ];

    private static readonly string[][] ExpectedForeignKeys =
    [
        ["inventory_items", "ProductId", "products", "Id", "RESTRICT"],
        ["inventory_movements", "ProductId", "inventory_items", "ProductId", "RESTRICT"],
        ["inventory_movements", "ShopId", "pooja_shops", "Id", "RESTRICT"]
    ];

    private static readonly string[][] ExpectedChecks =
    [
        ["inventory_items", InventoryRules.ItemThresholdConstraint, "YES"],
        ["inventory_items", InventoryRules.ItemQuantitiesConstraint, "YES"],
        ["inventory_items", InventoryRules.ItemUnitConstraint, "YES"],
        ["inventory_movements", InventoryRules.MovementNotEmptyConstraint, "YES"],
        ["inventory_movements", InventoryRules.MovementArithmeticConstraint, "YES"],
        ["inventory_movements", InventoryRules.MovementQuantitiesConstraint, "YES"]
    ];

    [Fact]
    public async Task UpDownUp_OnExistingData_AddsTwoEmptyTables_AndChangesNothingElse()
    {
        await using var database = MigrationDatabase.CreateNew();
        // Shops, products, carts and orders from before the shop migration, brought to the state before this one.
        await database.MigrateToAsync(ShopMigrationKit.PreviousMigration);
        await PreMigrationData.SeedAsync(database, withSeedShop: true);
        await database.MigrateToAsync(ShopMigrationKit.ShopMigration);

        await using var connection = await database.OpenAsync();
        var before = await DatabaseState.CaptureAsync(connection);

        await database.MigrateToAsync(InventoryMigration);
        var up = await DatabaseState.CaptureAsync(connection);
        Assert.Equal(before.Tables.Keys.Concat(NewTables).Order(StringComparer.Ordinal), up.Tables.Keys);
        Assert.All(NewTables, name => Assert.Equal(0, up.Tables[name].Rows));
        Assert.Equal(before.Tables["__EFMigrationsHistory"].Rows + 1, up.Tables["__EFMigrationsHistory"].Rows);
        DatabaseState.AssertSame(before, Without(up, NewTables), "after Up", ["__EFMigrationsHistory"]);
        Assert.Empty(await ShopMigrationKit.OrphansAsync(connection));
        await AssertSchemaAsync(connection);

        await database.MigrateToAsync(ShopMigrationKit.ShopMigration);
        DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after Down");

        await database.MigrateToAsync(InventoryMigration);
        DatabaseState.AssertSame(up, await DatabaseState.CaptureAsync(connection), "after Up again");

        foreach (var name in NewTables) output.WriteLine(up.Tables[name].Definition);
        output.WriteLine($"{before.Tables.Count} existing tables, {before.Tables.Values.Sum(table => table.Rows)} rows: unchanged by Up, Down and Up");
    }

    [Fact]
    public async Task TheBalance_ReliesOnLocks_NotOnAConcurrencyToken()
    {
        await using var database = MigrationDatabase.CreateNew();
        await database.MigrateToAsync(null);
        await using var db = database.CreateContext();

        // That the model matches the latest migration is tested with that migration (InventoryStockCountMySqlTests).
        Assert.Contains(InventoryMigration, await db.Database.GetAppliedMigrationsAsync());
        // Decision T4: inventory operations lock the row; they do not compare a version when saving.
        Assert.DoesNotContain(db.Model.FindEntityType(typeof(InventoryItemRecord))!.GetProperties(), property => property.IsConcurrencyToken);
    }

    [Fact]
    public async Task TheDatabase_RefusesInvalidBalancesAndMovements_AndProtectsTheHistory()
    {
        await using var database = MigrationDatabase.CreateNew();
        await database.MigrateToAsync(ShopMigrationKit.PreviousMigration);
        var seeded = await PreMigrationData.SeedAsync(database, withSeedShop: true);
        await database.MigrateToAsync(BeforeReservations);
        await using var connection = await database.OpenAsync();
        var product = seeded.PartnerProductId;
        var shop = seeded.PartnerShopId;

        string Item(string onHand = "5", string reserved = "0", string unit = "'Piece'", string threshold = "NULL", Guid? productId = null) =>
            "INSERT INTO `inventory_items` (`ProductId`, `OnHandQuantity`, `ReservedQuantity`, `Unit`, `LowStockThreshold`, `LastMovementNumber`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
            $"VALUES ('{productId ?? product}', {onHand}, {reserved}, {unit}, {threshold}, 1, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6))";
        string Movement(int number, int before, int delta, int after, int reservedDelta = 0, int reservedAfter = 0, string? key = null, int line = 1, Guid? productId = null, Guid? shopId = null) =>
            "INSERT INTO `inventory_movements` (`Id`, `ProductId`, `MovementNumber`, `ShopId`, `Type`, `OnHandBefore`, `OnHandDelta`, `OnHandAfter`, `ReservedDelta`, `ReservedAfter`, `ActorType`, `RequestKey`, `RequestLine`, `RequestFingerprint`, `CorrelationId`, `OccurredAtUtc`) " +
            $"VALUES ('{Guid.NewGuid()}', '{productId ?? product}', {number}, '{shopId ?? shop}', 'Receipt', {before}, {delta}, {after}, {reservedDelta}, {reservedAfter}, 'System', '{key ?? $"k{number}"}', {line}, 'f', 'c', UTC_TIMESTAMP(6))";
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
        const int Check = ShopMigrationKit.CheckConstraintViolated;

        // Balance.
        await RefusedAsync(Item(onHand: "-1"), Check, InventoryRules.ItemQuantitiesConstraint);
        await RefusedAsync(Item(reserved: "-1"), Check, InventoryRules.ItemQuantitiesConstraint);
        await RefusedAsync(Item(onHand: "5", reserved: "6"), Check, InventoryRules.ItemQuantitiesConstraint);
        await RefusedAsync(Item(threshold: "-1"), Check, InventoryRules.ItemThresholdConstraint);
        foreach (var unit in new[] { "piece", "PACK", "Päck", "Pack ", "", "0", "Kg" })
            await RefusedAsync(Item(unit: $"'{unit}'"), Check, InventoryRules.ItemUnitConstraint);
        await RefusedAsync(Item(unit: "NULL"), ShopMigrationKit.ColumnCannotBeNull);
        await RefusedAsync(Item(productId: Guid.NewGuid()), ShopMigrationKit.NoReferencedRow);
        // A movement needs a configured product.
        await RefusedAsync(Movement(1, 0, 5, 5), ShopMigrationKit.NoReferencedRow);

        await AcceptedAsync(Item(onHand: "5", reserved: "5", unit: "'Pack'", threshold: "0"));
        await RefusedAsync(Item(), DuplicateEntry);

        // Movements. Only number 1 may change nothing.
        await AcceptedAsync(Movement(1, 0, 0, 0, key: "client:a1"));
        await RefusedAsync(Movement(2, 0, 0, 0), Check, InventoryRules.MovementNotEmptyConstraint);
        await RefusedAsync(Movement(2, 0, 5, 6), Check, InventoryRules.MovementArithmeticConstraint);
        await RefusedAsync(Movement(2, 0, -1, -1), Check, InventoryRules.MovementQuantitiesConstraint);
        await RefusedAsync(Movement(2, -1, 5, 4), Check, InventoryRules.MovementQuantitiesConstraint);
        await RefusedAsync(Movement(2, 0, 5, 5, -1, -1), Check, InventoryRules.MovementQuantitiesConstraint);
        await RefusedAsync(Movement(2, 0, 5, 5, 6, 6), Check, InventoryRules.MovementQuantitiesConstraint);
        await RefusedAsync(Movement(2, 0, 5, 5, shopId: Guid.NewGuid()), ShopMigrationKit.NoReferencedRow);
        await AcceptedAsync(Movement(2, 0, 5, 5));
        await AcceptedAsync(Movement(3, 5, 0, 5, 2, 2));
        // The same number, and the same request line, only once. Keys differing in case are different keys.
        await RefusedAsync(Movement(3, 5, 1, 6, key: "other"), DuplicateEntry, "IX_inventory_movements_ProductId_MovementNumber");
        await RefusedAsync(Movement(4, 5, 1, 6, key: "client:a1"), DuplicateEntry, "IX_inventory_movements_ProductId_RequestKey_RequestLine");
        await AcceptedAsync(Movement(4, 5, 1, 6, 0, 2, key: "client:a1", line: 2));
        await AcceptedAsync(Movement(5, 6, 1, 7, 0, 2, key: "client:A1"));

        // RESTRICT: neither the balance nor the product nor the shop can be deleted from under the history.
        await RefusedAsync($"DELETE FROM `inventory_items` WHERE `ProductId` = '{product}'", ShopMigrationKit.RowIsReferenced);
        await RefusedAsync($"DELETE FROM `products` WHERE `Id` = '{product}'", ShopMigrationKit.RowIsReferenced);
        await RefusedAsync($"DELETE FROM `pooja_shops` WHERE `Id` = '{shop}'", ShopMigrationKit.RowIsReferenced);
        Assert.Equal("5", await ShopMigrationKit.ScalarAsync(connection, "SELECT COUNT(*) FROM `inventory_movements`"));
    }

    [Fact]
    public async Task TheApplication_WritesAndReadsBothTables_ButCannotChangeOrDeleteAMovement()
    {
        await using var database = MigrationDatabase.CreateNew();
        await database.MigrateToAsync(ShopMigrationKit.PreviousMigration);
        var seeded = await PreMigrationData.SeedAsync(database, withSeedShop: true);
        await database.MigrateToAsync(null);
        var now = DateTimeOffset.UtcNow;

        await using (var db = database.CreateContext())
        {
            // A unit that nobody chose is refused by the database instead of becoming a piece.
            db.InventoryItems.Add(new InventoryItemRecord { ProductId = seeded.PartnerProductId, CreatedAtUtc = now, UpdatedAtUtc = now });
            var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync()));
            Assert.Equal(ShopMigrationKit.CheckConstraintViolated, error.Number);
        }
        await using (var db = database.CreateContext())
        {
            db.InventoryItems.Add(new InventoryItemRecord { ProductId = seeded.PartnerProductId, Unit = InventoryUnit.Pack, OnHandQuantity = 12, LastMovementNumber = 1, CreatedAtUtc = now, UpdatedAtUtc = now });
            db.InventoryMovements.Add(new InventoryMovementRecord
            {
                Id = Guid.NewGuid(), ProductId = seeded.PartnerProductId, ShopId = seeded.PartnerShopId, MovementNumber = 1, Type = InventoryMovementType.OpeningStock,
                OnHandDelta = 12, OnHandAfter = 12, ActorType = InventoryActorType.Partner, ActorUserId = seeded.PartnerOwnerId,
                RequestKey = "client:1", RequestLine = 1, RequestFingerprint = "f", CorrelationId = "c", OccurredAtUtc = now
            });
            await db.SaveChangesAsync();
        }
        await using (var db = database.CreateContext())
        {
            (await db.InventoryMovements.SingleAsync()).Note = "changed";
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
        await using (var db = database.CreateContext())
        {
            db.InventoryMovements.Remove(await db.InventoryMovements.SingleAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
        await using (var db = database.CreateContext())
        {
            Assert.Equal((InventoryUnit.Pack, 12), await db.InventoryItems.Select(item => new ValueTuple<InventoryUnit, int>(item.Unit, item.OnHandQuantity)).SingleAsync());
            var movement = await db.InventoryMovements.AsNoTracking().SingleAsync();
            Assert.Equal((InventoryMovementType.OpeningStock, InventoryActorType.Partner, null), (movement.Type, movement.ActorType, movement.Note));
        }
    }

    /// <summary>
    /// Executes scripts/db/runtime-user-grants.sql on the isolated server for a throwaway user: the user can add
    /// movements and change balances, but never change or delete a movement.
    /// </summary>
    [Fact]
    public async Task RuntimeDatabaseUser_CanAppendMovements_ButNeverUpdateOrDeleteThem()
    {
        await using var database = MigrationDatabase.CreateNew();
        await database.MigrateToAsync(ShopMigrationKit.PreviousMigration);
        var seeded = await PreMigrationData.SeedAsync(database, withSeedShop: true);
        await database.MigrateToAsync(null);
        var user = $"dharma_rt_{Guid.NewGuid():N}"[..30];
        // Test-only credential for a throwaway user on the isolated server; it is never logged.
        var password = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

        await using var root = await GrantsScript.OpenRootAsync(database.ConnectionString);
        try
        {
            await GrantsScript.InstallAsync(root);
            await ExecuteAsync(root, $"CREATE USER '{user}'@'%' IDENTIFIED BY '{password}'");
            // Grants as an older version of the procedure would have left them; the new version must remove them.
            await ExecuteAsync(root, $"GRANT UPDATE, DELETE ON `{database.Name}`.`inventory_movements` TO '{user}'@'%'");
            await ExecuteAsync(root, $"CALL dharma_grant_runtime_privileges('{database.Name}', '{user}', '%')");

            await using var app = new MySqlConnection(new MySqlConnectionStringBuilder(database.ConnectionString) { UserID = user, Password = password }.ConnectionString);
            await app.OpenAsync();
            await ExecuteAsync(app, "INSERT INTO `inventory_items` (`ProductId`, `OnHandQuantity`, `ReservedQuantity`, `Unit`, `LastMovementNumber`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
                $"VALUES ('{seeded.PartnerProductId}', 5, 0, 'Piece', 1, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6))");
            await ExecuteAsync(app, "INSERT INTO `inventory_movements` (`Id`, `ProductId`, `MovementNumber`, `ShopId`, `Type`, `OnHandBefore`, `OnHandDelta`, `OnHandAfter`, `ReservedDelta`, `ReservedAfter`, `ActorType`, `RequestKey`, `RequestLine`, `RequestFingerprint`, `CorrelationId`, `OccurredAtUtc`) " +
                $"VALUES ('{Guid.NewGuid()}', '{seeded.PartnerProductId}', 1, '{seeded.PartnerShopId}', 'OpeningStock', 0, 5, 5, 0, 0, 'System', 'k', 1, 'f', 'c', UTC_TIMESTAMP(6))");
            await ExecuteAsync(app, "UPDATE `inventory_items` SET `LowStockThreshold` = 2");
            Assert.Equal("1", await ShopMigrationKit.ScalarAsync(app, "SELECT COUNT(*) FROM `inventory_movements`"));

            foreach (var sql in new[] { "UPDATE `inventory_movements` SET `Note` = 'x'", "DELETE FROM `inventory_movements`", "TRUNCATE TABLE `inventory_movements`" })
                Assert.Equal(MySqlErrorCode.TableAccessDenied, (await Assert.ThrowsAsync<MySqlException>(() => ExecuteAsync(app, sql))).ErrorCode);
        }
        finally
        {
            await ExecuteAsync(root, $"DROP USER IF EXISTS '{user}'@'%'");
        }
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static DatabaseState Without(DatabaseState state, string[] tables) =>
        state with { Tables = new SortedDictionary<string, TableState>(state.Tables.Where(table => !tables.Contains(table.Key)).ToDictionary(), StringComparer.Ordinal) };

    private static async Task AssertSchemaAsync(MySqlConnection connection)
    {
        const string ours = "`TABLE_NAME` IN ('inventory_items', 'inventory_movements')";
        var columns = await ShopMigrationKit.RowsAsync(connection,
            "SELECT `TABLE_NAME`, `COLUMN_NAME`, `COLUMN_TYPE`, `IS_NULLABLE`, `COLUMN_DEFAULT`, `COLLATION_NAME` FROM information_schema.COLUMNS " +
            $"WHERE `TABLE_SCHEMA` = DATABASE() AND {ours} ORDER BY `TABLE_NAME`, `ORDINAL_POSITION`");
        Assert.Equal(ExpectedColumns, columns.Select(column => column[..4]));
        // No column has a default, so nothing is ever guessed.
        Assert.All(columns, column => Assert.Equal(ShopMigrationKit.Null, column[4]));
        Assert.Equal("utf8mb4_0900_bin", columns.Single(column => column[1] == "RequestKey")[5]);
        Assert.Equal(ExpectedIndexes, await ShopMigrationKit.RowsAsync(connection,
            "SELECT `TABLE_NAME`, `INDEX_NAME`, GROUP_CONCAT(`COLUMN_NAME` ORDER BY `SEQ_IN_INDEX`), MAX(`NON_UNIQUE`) FROM information_schema.STATISTICS " +
            $"WHERE `TABLE_SCHEMA` = DATABASE() AND {ours} GROUP BY `TABLE_NAME`, `INDEX_NAME` ORDER BY `TABLE_NAME`, `INDEX_NAME`"));
        Assert.Equal(ExpectedForeignKeys, await ShopMigrationKit.RowsAsync(connection,
            "SELECT rc.`TABLE_NAME`, k.`COLUMN_NAME`, rc.`REFERENCED_TABLE_NAME`, k.`REFERENCED_COLUMN_NAME`, rc.`DELETE_RULE` " +
            "FROM information_schema.REFERENTIAL_CONSTRAINTS rc JOIN information_schema.KEY_COLUMN_USAGE k " +
            "ON k.`CONSTRAINT_SCHEMA` = rc.`CONSTRAINT_SCHEMA` AND k.`CONSTRAINT_NAME` = rc.`CONSTRAINT_NAME` AND k.`TABLE_NAME` = rc.`TABLE_NAME` " +
            "WHERE rc.`CONSTRAINT_SCHEMA` = DATABASE() AND rc.`TABLE_NAME` IN ('inventory_items', 'inventory_movements') ORDER BY rc.`TABLE_NAME`, k.`COLUMN_NAME`"));
        var checks = await ShopMigrationKit.RowsAsync(connection,
            $"SELECT `TABLE_NAME`, `CONSTRAINT_NAME`, `ENFORCED` FROM information_schema.TABLE_CONSTRAINTS WHERE `TABLE_SCHEMA` = DATABASE() AND `CONSTRAINT_TYPE` = 'CHECK' AND {ours}");
        Assert.Equal(ExpectedChecks.Select(row => string.Join('|', row)).Order(StringComparer.Ordinal), checks.Select(row => string.Join('|', row)).Order(StringComparer.Ordinal));
    }
}
