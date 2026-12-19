using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MySqlConnector;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Inventory step 2: the migration that adds <c>inventory_stock_counts</c> and the ledger key it refers to, and what the table accepts, on the isolated MySQL
/// test server (port 3307). Every test creates and drops its own dharma_it_stockcount_* database. What the runtime user may do
/// with the table is tested in <see cref="RuntimeGrantsMySqlTests"/>.
/// </summary>
public sealed class InventoryStockCountMySqlTests(ITestOutputHelper output)
{
    private const string LedgerMigration = "20261216070847_AddInventoryItemsAndMovements";
    private const string StockCountMigration = "20261216144726_AddInventoryStockCounts";
    private const string Table = "inventory_stock_counts";
    private const string MovementForeignKey = "FK_inventory_stock_counts_inventory_movements_Movement";
    private const int DuplicateEntry = 1062;

    private static readonly string[][] ExpectedColumns =
    [
        ["Id", "char(36)", "NO"],
        ["ProductId", "char(36)", "NO"],
        ["ShopId", "char(36)", "NO"],
        ["MovementId", "char(36)", "YES"],
        ["ExpectedQuantity", "int", "NO"],
        ["CountedQuantity", "int", "NO"],
        ["ReservedQuantity", "int", "NO"],
        ["ResultVersionUtc", "datetime(6)", "NO"],
        ["Note", "varchar(500)", "YES"],
        ["ActorType", "varchar(20)", "NO"],
        ["ActorUserId", "char(36)", "NO"],
        ["RequestKey", "varchar(120)", "NO"],
        ["RequestFingerprint", "varchar(64)", "NO"],
        ["CorrelationId", "varchar(128)", "NO"],
        ["OccurredAtUtc", "datetime(6)", "NO"]
    ];

    private static readonly string[][] ExpectedIndexes =
    [
        ["IX_inventory_stock_counts_MovementId", "MovementId", "0"],
        ["IX_inventory_stock_counts_MovementId_ProductId_ShopId", "MovementId,ProductId,ShopId", "0"],
        ["IX_inventory_stock_counts_ProductId_RequestKey", "ProductId,RequestKey", "0"],
        ["IX_inventory_stock_counts_ShopId_OccurredAtUtc", "ShopId,OccurredAtUtc", "1"],
        ["PRIMARY", "Id", "0"]
    ];

    private static readonly string[][] ExpectedForeignKeys =
    [
        ["FK_inventory_stock_counts_inventory_items_ProductId", "ProductId", "inventory_items", "ProductId", "RESTRICT"],
        [MovementForeignKey, "MovementId,ProductId,ShopId", "inventory_movements", "Id,ProductId,ShopId", "RESTRICT"],
        ["FK_inventory_stock_counts_pooja_shops_ShopId", "ShopId", "pooja_shops", "Id", "RESTRICT"]
    ];

    [Fact]
    public async Task UpDownUp_OnExistingStock_AddsOneEmptyTableAndOneLedgerKey_AndChangesNothingElse()
    {
        await using var database = MigrationDatabase.CreateNew("stockcount");
        var stock = await SeedAsync(database, LedgerMigration);
        await using var connection = await database.OpenAsync();
        var before = await DatabaseState.CaptureAsync(connection);
        // Stock that exists already must survive in both directions.
        Assert.Equal((1, 2), (before.Tables["inventory_items"].Rows, before.Tables["inventory_movements"].Rows));

        await database.MigrateToAsync(StockCountMigration);
        var up = await DatabaseState.CaptureAsync(connection);
        Assert.Equal(before.Tables.Keys.Append(Table).Order(StringComparer.Ordinal), up.Tables.Keys);
        Assert.Equal(0, up.Tables[Table].Rows);
        Assert.Equal(before.Tables["__EFMigrationsHistory"].Rows + 1, up.Tables["__EFMigrationsHistory"].Rows);
        var withoutTheTable = up with { Tables = new SortedDictionary<string, TableState>(up.Tables.Where(table => table.Key != Table).ToDictionary(), StringComparer.Ordinal) };
        DatabaseState.AssertSame(before, withoutTheTable, "after Up", ["__EFMigrationsHistory", "inventory_movements"]);
        // The ledger gets exactly one more key. Its rows and the rest of its definition stay as they were.
        var (ledgerBefore, ledgerUp) = (before.Tables["inventory_movements"], up.Tables["inventory_movements"]);
        Assert.Equal((ledgerBefore.Rows, ledgerBefore.Digest), (ledgerUp.Rows, ledgerUp.Digest));
        const string key = "  UNIQUE KEY `AK_inventory_movements_Id_ProductId_ShopId` (`Id`,`ProductId`,`ShopId`),\n";
        Assert.Contains(key, ledgerUp.Definition, StringComparison.Ordinal);
        Assert.Equal(ledgerBefore.Definition, ledgerUp.Definition.Replace(key, string.Empty, StringComparison.Ordinal));
        Assert.Empty(await ShopMigrationKit.OrphansAsync(connection));
        await AssertSchemaAsync(connection);

        // Down also works when counts exist, and then loses only them.
        await ExecuteAsync(connection, Count(stock, 5, 5));
        await database.MigrateToAsync(LedgerMigration);
        DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after Down");

        await database.MigrateToAsync(StockCountMigration);
        DatabaseState.AssertSame(up, await DatabaseState.CaptureAsync(connection), "after Up again");

        await using var db = database.CreateContext();
        var migrator = db.GetService<IMigrator>();
        output.WriteLine($"database: {database.Name}");
        output.WriteLine($"--- Up{Environment.NewLine}{migrator.GenerateScript(LedgerMigration, StockCountMigration)}");
        output.WriteLine($"--- Down{Environment.NewLine}{migrator.GenerateScript(StockCountMigration, LedgerMigration)}");
        output.WriteLine($"{before.Tables.Count} existing tables, {before.Tables.Values.Sum(table => table.Rows)} rows: unchanged by Up, Down and Up, apart from the new ledger key");
    }

    [Fact]
    public async Task TheModel_MatchesTheLatestMigration()
    {
        await using var database = MigrationDatabase.CreateNew("stockcount");
        await database.MigrateToAsync(null);
        await using var db = database.CreateContext();

        // The two inventory migrations follow each other; later migrations (AddOrderActions, doc 28 §20.2) come after them.
        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        var ledger = applied.IndexOf(LedgerMigration);
        Assert.True(ledger >= 0, "The ledger migration was not applied.");
        Assert.Equal([LedgerMigration, StockCountMigration], applied.Skip(ledger).Take(2));
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public async Task TheDatabase_LinksAMovementExactlyWhenThereIsADifference_AndRefusesInvalidCounts()
    {
        await using var database = MigrationDatabase.CreateNew("stockcount");
        var stock = await SeedAsync(database, null);
        await using var connection = await database.OpenAsync();
        const int Check = ShopMigrationKit.CheckConstraintViolated;

        async Task RefusedAsync(string sql, int number, string? constraint = null)
        {
            var error = await Assert.ThrowsAsync<MySqlException>(() => ExecuteAsync(connection, sql));
            Assert.True(error.Number == number, $"{sql}: {error.Number} {error.Message}");
            if (constraint is not null) Assert.Contains(constraint, error.Message, StringComparison.Ordinal);
        }

        // No difference with a movement; a difference, up or down, without one.
        await RefusedAsync(Count(stock, 5, 5, movement: stock.AdjustmentId), Check, InventoryRules.StockCountMovementConstraint);
        await RefusedAsync(Count(stock, 5, 6), Check, InventoryRules.StockCountMovementConstraint);
        await RefusedAsync(Count(stock, 5, 4), Check, InventoryRules.StockCountMovementConstraint);
        await RefusedAsync(Count(stock, 5, 0), Check, InventoryRules.StockCountMovementConstraint);

        // Quantities. The movement fits, so only the quantities are wrong.
        await RefusedAsync(Count(stock, -1, 5, movement: stock.AdjustmentId), Check, InventoryRules.StockCountQuantitiesConstraint);
        await RefusedAsync(Count(stock, 5, -1, movement: stock.AdjustmentId), Check, InventoryRules.StockCountQuantitiesConstraint);
        await RefusedAsync(Count(stock, 5, 5, reserved: -1), Check, InventoryRules.StockCountQuantitiesConstraint);
        await RefusedAsync(Count(stock, 5, 3, reserved: 4, movement: stock.AdjustmentId), Check, InventoryRules.StockCountQuantitiesConstraint);
        await RefusedAsync(Count(stock, 3, 5, reserved: 4, movement: stock.AdjustmentId), Check, InventoryRules.StockCountQuantitiesConstraint);

        // References: the product must have inventory, and the shop and the movement must exist.
        await RefusedAsync(Count(stock with { ProductId = Guid.NewGuid() }, 5, 5), ShopMigrationKit.NoReferencedRow, "ProductId");
        await RefusedAsync(Count(stock with { ShopId = Guid.NewGuid() }, 5, 5), ShopMigrationKit.NoReferencedRow, "ShopId");
        await RefusedAsync(Count(stock, 5, 6, movement: Guid.NewGuid()), ShopMigrationKit.NoReferencedRow, MovementForeignKey);
        Assert.Equal("0", await ShopMigrationKit.ScalarAsync(connection, $"SELECT COUNT(*) FROM `{Table}`"));

        // Valid: no difference (also of an empty shelf, and of fully reserved stock), and a difference with its movement.
        await ExecuteAsync(connection, Count(stock, 5, 5, key: "client:a1"));
        await ExecuteAsync(connection, Count(stock, 0, 0));
        await ExecuteAsync(connection, Count(stock, 5, 5, reserved: 5));
        await ExecuteAsync(connection, Count(stock, 5, 3, reserved: 3, movement: stock.AdjustmentId));

        // One movement belongs to one count, and one request is recorded once. Keys differing in case are different keys.
        await RefusedAsync(Count(stock, 5, 3, movement: stock.AdjustmentId), DuplicateEntry, "IX_inventory_stock_counts_MovementId'");
        await RefusedAsync(Count(stock, 4, 4, key: "client:a1"), DuplicateEntry, "IX_inventory_stock_counts_ProductId_RequestKey");
        await ExecuteAsync(connection, Count(stock, 5, 5, key: "client:A1"));

        // The rule also holds when an account with more privileges than the application changes a row.
        await RefusedAsync($"UPDATE `{Table}` SET `MovementId` = NULL WHERE `MovementId` IS NOT NULL", Check, InventoryRules.StockCountMovementConstraint);
        await RefusedAsync($"UPDATE `{Table}` SET `CountedQuantity` = 9 WHERE `RequestKey` = 'client:a1'", Check, InventoryRules.StockCountMovementConstraint);

        // RESTRICT: nothing that a count refers to can be deleted from under it.
        await RefusedAsync($"DELETE FROM `inventory_movements` WHERE `Id` = '{stock.AdjustmentId}'", ShopMigrationKit.RowIsReferenced, MovementForeignKey);
        await ExecuteAsync(connection, $"DELETE FROM `{Table}` WHERE `MovementId` IS NOT NULL");
        // Without any movement left, the remaining counts alone still hold the inventory record and the shop.
        await ExecuteAsync(connection, "DELETE FROM `inventory_movements`", expectedRows: 2);
        await RefusedAsync("DELETE FROM `inventory_items`", ShopMigrationKit.RowIsReferenced, "FK_inventory_stock_counts_inventory_items_ProductId");
        await RefusedAsync($"DELETE FROM `pooja_shops` WHERE `Id` = '{stock.ShopId}'", ShopMigrationKit.RowIsReferenced);
        Assert.Equal("4", await ShopMigrationKit.ScalarAsync(connection, $"SELECT COUNT(*) FROM `{Table}`"));
    }

    /// <summary>The composite foreign key: a count and its movement always have the same product and the same shop.</summary>
    [Fact]
    public async Task AMovement_CanOnlyBeLinkedToACountOfItsOwnProductAndShop()
    {
        await using var database = MigrationDatabase.CreateNew("stockcount");
        var stock = await SeedAsync(database, null);
        var sameShop = await AddConfiguredProductAsync(database, stock, stock.ShopId);
        var otherShop = await AddConfiguredProductAsync(database, stock, Guid.Parse(ShopMigrationKit.SeedShopId));
        await using var connection = await database.OpenAsync();

        // Every product and shop below exists and has inventory, so only the link itself can be refused.
        foreach (var wrong in new[]
                 {
                     stock with { ProductId = sameShop.ProductId },     // another product of the same shop
                     stock with { ShopId = otherShop.ShopId },          // the right product, another shop
                     otherShop                                          // another product of another shop
                 })
        {
            var error = await Assert.ThrowsAsync<MySqlException>(() => ExecuteAsync(connection, Count(wrong, 5, 3, movement: stock.AdjustmentId)));
            Assert.Equal(ShopMigrationKit.NoReferencedRow, error.Number);
            Assert.Contains(MovementForeignKey, error.Message, StringComparison.Ordinal);
        }
        Assert.Equal("0", await ShopMigrationKit.ScalarAsync(connection, $"SELECT COUNT(*) FROM `{Table}`"));

        await ExecuteAsync(connection, Count(stock, 5, 3, movement: stock.AdjustmentId));
        var twice = await Assert.ThrowsAsync<MySqlException>(() => ExecuteAsync(connection, Count(stock, 5, 3, movement: stock.AdjustmentId)));
        Assert.Equal(DuplicateEntry, twice.Number);
        await ExecuteAsync(connection, Count(stock, 3, 3));

        // Known limit: without a movement there is no link to check, so the database accepts a wrong shop here. The stock-count
        // operation (step 2, part 3, not written yet) has to take the shop from the product and needs its own test for this.
        await ExecuteAsync(connection, Count(stock with { ShopId = otherShop.ShopId }, 3, 3));
    }

    [Fact]
    public async Task TheApplication_SavesCountMovementAndBalanceTogether_ButCannotChangeOrDeleteACount()
    {
        await using var database = MigrationDatabase.CreateNew("stockcount");
        var stock = await SeedAsync(database, null);
        // To the microsecond, as the column stores it.
        var now = new DateTimeOffset(2026, 12, 16, 10, 20, 30, TimeSpan.Zero).AddTicks(1234560);

        // The count is added first on purpose: EF has to insert the movement before it.
        await using (var db = database.CreateContext())
        {
            var movement = Movement(stock, 3, 4, now);
            db.InventoryStockCounts.Add(Record(stock, 3, 4, "client:difference", now, movement.Id));
            db.InventoryMovements.Add(movement);
            await SetOnHandAsync(db, 4, now);
            await db.SaveChangesAsync();
        }
        await using (var db = database.CreateContext())
        {
            db.InventoryStockCounts.Add(Record(stock, 4, 4, "client:same", now, null));
            await db.SaveChangesAsync();
        }
        // A count that the database refuses leaves neither its movement nor the new balance behind.
        await using (var db = database.CreateContext())
        {
            var movement = Movement(stock, 4, 9, now, number: 4);
            db.InventoryMovements.Add(movement);
            db.InventoryStockCounts.Add(Record(stock, 4, 9, "client:same", now, movement.Id));
            await SetOnHandAsync(db, 9, now);
            var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync()));
            Assert.Equal(DuplicateEntry, error.Number);
            Assert.Contains("IX_inventory_stock_counts_ProductId_RequestKey", error.Message, StringComparison.Ordinal);
        }

        await using (var db = database.CreateContext())
        {
            (await db.InventoryStockCounts.FirstAsync()).Note = "changed";
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
        await using (var db = database.CreateContext())
        {
            db.InventoryStockCounts.Remove(await db.InventoryStockCounts.FirstAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }

        await using (var db = database.CreateContext())
        {
            Assert.Equal((4, 3), await db.InventoryItems.Select(item => new ValueTuple<int, int>(item.OnHandQuantity, item.LastMovementNumber)).SingleAsync());
            Assert.Equal(3, await db.InventoryMovements.CountAsync());
            var counts = await db.InventoryStockCounts.AsNoTracking().OrderBy(count => count.RequestKey).ToListAsync();
            Assert.Equal(["client:difference", "client:same"], counts.Select(count => count.RequestKey));
            Assert.All(counts, count =>
            {
                Assert.Equal((now, now), (count.ResultVersionUtc, count.OccurredAtUtc));
                Assert.Equal((InventoryActorType.Partner, stock.OwnerId), (count.ActorType, count.ActorUserId));
                Assert.Null(count.Note);
            });
            Assert.Null(counts[1].MovementId);
            Assert.Equal((3, 4), (counts[0].ExpectedQuantity, counts[0].CountedQuantity));
            var linked = await db.InventoryMovements.AsNoTracking().SingleAsync(movement => movement.Id == counts[0].MovementId);
            Assert.Equal((3, InventoryMovementType.Adjustment, InventoryReasons.StockCount, 1), (linked.MovementNumber, linked.Type, linked.ReasonCode, linked.OnHandDelta));
        }
    }

    /// <summary>One configured product with an opening stock of 5 and an adjustment to 3.</summary>
    private sealed record Stock(Guid ProductId, Guid ShopId, Guid OwnerId, Guid AdjustmentId);

    private static async Task<Stock> SeedAsync(MigrationDatabase database, string? target)
    {
        await database.MigrateToAsync(ShopMigrationKit.PreviousMigration);
        var seeded = await PreMigrationData.SeedAsync(database, withSeedShop: true);
        await database.MigrateToAsync(target);
        var stock = new Stock(seeded.PartnerProductId, seeded.PartnerShopId, seeded.PartnerOwnerId, Guid.NewGuid());
        var now = DateTimeOffset.UtcNow;

        // Works before the count table exists too: only the two older tables are written. The movements are written with the columns they
        // had then: the model has gained columns since (28-stage-b-reservation-design.md §6.1) that the earlier schema does not have.
        await using var db = database.CreateContext();
        db.InventoryItems.Add(new InventoryItemRecord { ProductId = stock.ProductId, Unit = InventoryUnit.Pack, OnHandQuantity = 3, LastMovementNumber = 2, CreatedAtUtc = now, UpdatedAtUtc = now });
        var opening = Movement(stock, 0, 5, now, number: 1);
        (opening.Type, opening.ReasonCode) = (InventoryMovementType.OpeningStock, null);
        var adjustment = Movement(stock, 5, 3, now, number: 2);
        adjustment.Id = stock.AdjustmentId;
        await db.SaveChangesAsync();
        foreach (var row in new[] { opening, adjustment })
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO `inventory_movements` (`Id`, `ProductId`, `MovementNumber`, `ShopId`, `Type`, `ReasonCode`, `OnHandBefore`, `OnHandDelta`, `OnHandAfter`, `ReservedDelta`, `ReservedAfter`, `ActorType`, `ActorUserId`, `RequestKey`, `RequestLine`, `RequestFingerprint`, `CorrelationId`, `OccurredAtUtc`) VALUES ({row.Id}, {row.ProductId}, {row.MovementNumber}, {row.ShopId}, {row.Type.ToString()}, {row.ReasonCode}, {row.OnHandBefore}, {row.OnHandDelta}, {row.OnHandAfter}, {row.ReservedDelta}, {row.ReservedAfter}, {row.ActorType.ToString()}, {row.ActorUserId}, {row.RequestKey}, {row.RequestLine}, {row.RequestFingerprint}, {row.CorrelationId}, {row.OccurredAtUtc})");
        return stock;
    }

    /// <summary>One more product with inventory, in the given shop, in the category of the first product.</summary>
    private static async Task<Stock> AddConfiguredProductAsync(MigrationDatabase database, Stock stock, Guid shopId)
    {
        await using var db = database.CreateContext();
        var now = DateTimeOffset.UtcNow;
        var template = await db.Products.AsNoTracking().SingleAsync(product => product.Id == stock.ProductId);
        var added = stock with { ProductId = Guid.NewGuid(), ShopId = shopId };
        db.Products.Add(new ProductRecord
        {
            Id = added.ProductId, PoojaShopId = shopId, CategoryId = template.CategoryId, Name = "Another product", Price = 1, Currency = template.Currency,
            Sku = $"SKU-{added.ProductId:N}", ApprovalStatus = template.ApprovalStatus, CreatedAtUtc = now, UpdatedAtUtc = now
        });
        db.InventoryItems.Add(new InventoryItemRecord { ProductId = added.ProductId, Unit = InventoryUnit.Pack, OnHandQuantity = 3, LastMovementNumber = 1, CreatedAtUtc = now, UpdatedAtUtc = now });
        await db.SaveChangesAsync();
        return added;
    }

    private static InventoryMovementRecord Movement(Stock stock, int before, int after, DateTimeOffset now, int number = 3) => new()
    {
        Id = Guid.NewGuid(), ProductId = stock.ProductId, ShopId = stock.ShopId, MovementNumber = number, Type = InventoryMovementType.Adjustment, ReasonCode = InventoryReasons.StockCount,
        OnHandBefore = before, OnHandDelta = after - before, OnHandAfter = after, ActorType = InventoryActorType.Partner, ActorUserId = stock.OwnerId,
        RequestKey = $"client:m{number}", RequestLine = 1, RequestFingerprint = "f", CorrelationId = "c", OccurredAtUtc = now
    };

    private static InventoryStockCountRecord Record(Stock stock, int expected, int counted, string key, DateTimeOffset now, Guid? movementId) => new()
    {
        Id = Guid.NewGuid(), ProductId = stock.ProductId, ShopId = stock.ShopId, MovementId = movementId, ExpectedQuantity = expected, CountedQuantity = counted,
        ResultVersionUtc = now, ActorType = InventoryActorType.Partner, ActorUserId = stock.OwnerId, RequestKey = key, RequestFingerprint = "f", CorrelationId = "c", OccurredAtUtc = now
    };

    private static async Task SetOnHandAsync(DharmaDbContext db, int onHand, DateTimeOffset now)
    {
        var item = await db.InventoryItems.SingleAsync();
        (item.OnHandQuantity, item.LastMovementNumber, item.UpdatedAtUtc) = (onHand, item.LastMovementNumber + 1, now);
    }

    private static string Count(Stock stock, int expected, int counted, int reserved = 0, Guid? movement = null, string? key = null) =>
        $"INSERT INTO `{Table}` (`Id`, `ProductId`, `ShopId`, `MovementId`, `ExpectedQuantity`, `CountedQuantity`, `ReservedQuantity`, `ResultVersionUtc`, `ActorType`, `ActorUserId`, `RequestKey`, `RequestFingerprint`, `CorrelationId`, `OccurredAtUtc`) " +
        $"VALUES ('{Guid.NewGuid()}', '{stock.ProductId}', '{stock.ShopId}', {(movement is { } id ? $"'{id}'" : "NULL")}, {expected}, {counted}, {reserved}, UTC_TIMESTAMP(6), 'Partner', '{stock.OwnerId}', '{key ?? $"client:{Guid.NewGuid():N}"}', 'f', 'c', UTC_TIMESTAMP(6))";

    private static async Task ExecuteAsync(MySqlConnection connection, string sql, int expectedRows = 1)
    {
        await using var command = new MySqlCommand(sql, connection);
        Assert.Equal(expectedRows, await command.ExecuteNonQueryAsync());
    }

    private static async Task AssertSchemaAsync(MySqlConnection connection)
    {
        const string ours = $"`TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = '{Table}'";
        var columns = await ShopMigrationKit.RowsAsync(connection,
            $"SELECT `COLUMN_NAME`, `COLUMN_TYPE`, `IS_NULLABLE`, `COLUMN_DEFAULT`, `COLLATION_NAME` FROM information_schema.COLUMNS WHERE {ours} ORDER BY `ORDINAL_POSITION`");
        Assert.Equal(ExpectedColumns, columns.Select(column => column[..3]));
        // No column has a default, so nothing is ever guessed.
        Assert.All(columns, column => Assert.Equal(ShopMigrationKit.Null, column[3]));
        Assert.Equal("utf8mb4_0900_bin", columns.Single(column => column[0] == "RequestKey")[4]);
        Assert.Equal(ExpectedIndexes, await ShopMigrationKit.RowsAsync(connection,
            "SELECT `INDEX_NAME`, GROUP_CONCAT(`COLUMN_NAME` ORDER BY `SEQ_IN_INDEX`), MAX(`NON_UNIQUE`) FROM information_schema.STATISTICS " +
            $"WHERE {ours} GROUP BY `INDEX_NAME` ORDER BY `INDEX_NAME`"));
        Assert.Equal(ExpectedForeignKeys, await ShopMigrationKit.RowsAsync(connection,
            "SELECT rc.`CONSTRAINT_NAME`, GROUP_CONCAT(k.`COLUMN_NAME` ORDER BY k.`ORDINAL_POSITION`), rc.`REFERENCED_TABLE_NAME`, " +
            "GROUP_CONCAT(k.`REFERENCED_COLUMN_NAME` ORDER BY k.`ORDINAL_POSITION`), rc.`DELETE_RULE` " +
            "FROM information_schema.REFERENTIAL_CONSTRAINTS rc JOIN information_schema.KEY_COLUMN_USAGE k " +
            "ON k.`CONSTRAINT_SCHEMA` = rc.`CONSTRAINT_SCHEMA` AND k.`CONSTRAINT_NAME` = rc.`CONSTRAINT_NAME` AND k.`TABLE_NAME` = rc.`TABLE_NAME` " +
            $"WHERE rc.`CONSTRAINT_SCHEMA` = DATABASE() AND rc.`TABLE_NAME` = '{Table}' GROUP BY rc.`CONSTRAINT_NAME`, rc.`REFERENCED_TABLE_NAME`, rc.`DELETE_RULE` ORDER BY rc.`CONSTRAINT_NAME`"));
        Assert.Equal([[InventoryRules.StockCountMovementConstraint, "YES"], [InventoryRules.StockCountQuantitiesConstraint, "YES"]], await ShopMigrationKit.RowsAsync(connection,
            $"SELECT `CONSTRAINT_NAME`, `ENFORCED` FROM information_schema.TABLE_CONSTRAINTS WHERE {ours} AND `CONSTRAINT_TYPE` = 'CHECK' ORDER BY `CONSTRAINT_NAME`"));
    }
}
