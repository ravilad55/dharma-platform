using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Domain;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>MySQL error numbers used by the stage B proofs (28-stage-b-reservation-design.md §12).</summary>
internal static class MySqlErrors
{
    public const int Duplicate = 1062;
    public const int NoPrivilege = 1142;
    public const int RowIsReferenced = 1451;
    public const int NoReferencedRow = 1452;
    public const int GeneratedColumn = 3105;
    public const int LockNotAvailable = 3572;
    public const int Check = 3819;
}

/// <summary>Runs SQL on a real connection and writes the statement, the expected and the actual result to the test log.</summary>
internal sealed class SqlProof(string requirement, ITestOutputHelper output)
{
    public async Task AcceptedAsync(MySqlConnection connection, string sql, int rows = 1)
    {
        await using var command = new MySqlCommand(sql, connection);
        var actual = await command.ExecuteNonQueryAsync();
        output.WriteLine($"[{requirement}] {sql}\n    expected: accepted, {rows} row(s) | actual: {actual} row(s)");
        Assert.Equal(rows, actual);
    }

    public async Task RefusedAsync(MySqlConnection connection, string sql, int number, string? fragment = null)
    {
        await using var command = new MySqlCommand(sql, connection);
        var error = await Assert.ThrowsAsync<MySqlException>(() => command.ExecuteNonQueryAsync());
        Refused(sql, error, number, fragment);
    }

    public void Refused(string what, MySqlException error, int number, string? fragment)
    {
        output.WriteLine($"[{requirement}] {what}\n    expected: {number} {fragment} | actual: {error.Number} {error.Message}");
        Assert.True(error.Number == number, $"{what}: {error.Number} {error.Message}");
        if (fragment is not null) Assert.Contains(fragment, error.Message, StringComparison.Ordinal);
    }

    public void Note(string text) => output.WriteLine($"[{requirement}] {text}");

    public async Task DatabaseAsync(MySqlConnection connection)
    {
        var row = (await ShopMigrationKit.RowsAsync(connection, "SELECT DATABASE(), @@server_uuid, @@version"))[0];
        Note($"database {row[0]} on server {row[1]}, MySQL {row[2]}");
        Assert.Equal("d6dc0ba2-f774-11f1-8877-26da3485ed0e", row[1]);
    }
}

/// <summary>
/// Orders, reservations and movements written with plain SQL, so that the database alone decides. Two products of the partner shop have
/// inventory (20 on hand). <c>O1</c> has one line of 3 units of <c>P1</c>, <c>O2</c> one line of 1 unit of <c>P2</c>.
/// </summary>
internal sealed class ReservationWorld
{
    private int number = 100;

    public required Guid ShopId { get; init; }
    public required Guid CustomerId { get; init; }
    public required Guid LegacyOrderId { get; init; }
    public required Guid P1 { get; init; }
    public required Guid P2 { get; init; }
    /// <summary>A product without inventory, in another shop.</summary>
    public required Guid Unconfigured { get; init; }
    public Guid O1 { get; } = Guid.NewGuid();
    public Guid L1 { get; } = Guid.NewGuid();
    public Guid O2 { get; } = Guid.NewGuid();
    public Guid L2 { get; } = Guid.NewGuid();

    /// <summary>Migrates to <paramref name="target"/> with the orders of before all of this, and adds O1 and O2 without reservations.</summary>
    public static async Task<ReservationWorld> CreateAsync(MigrationDatabase database, string? target = null)
    {
        await database.MigrateToAsync(ShopMigrationKit.PreviousMigration);
        var seeded = await PreMigrationData.SeedAsync(database, withSeedShop: true);
        await database.MigrateToAsync(target);
        await using var connection = await database.OpenAsync();
        var world = new ReservationWorld
        {
            ShopId = seeded.PartnerShopId,
            LegacyOrderId = seeded.PartnerOrderId,
            P1 = seeded.PartnerProductId,
            P2 = Guid.Parse(await ShopMigrationKit.ScalarAsync(connection, $"SELECT `Id` FROM `products` WHERE `PoojaShopId` = '{seeded.PartnerShopId}' AND `Id` <> '{seeded.PartnerProductId}'")),
            Unconfigured = Guid.Parse(await ShopMigrationKit.ScalarAsync(connection, $"SELECT `Id` FROM `products` WHERE `PoojaShopId` = '{seeded.SeedShopId}' ORDER BY `Sku` LIMIT 1")),
            CustomerId = Guid.Parse(await ShopMigrationKit.ScalarAsync(connection, $"SELECT `CustomerId` FROM `orders` WHERE `Id` = '{seeded.PartnerOrderId}'"))
        };
        foreach (var product in new[] { world.P1, world.P2 })
            await RunAsync(connection, "INSERT INTO `inventory_items` (`ProductId`, `OnHandQuantity`, `ReservedQuantity`, `Unit`, `LastMovementNumber`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
                $"VALUES ('{product}', 20, 0, 'Piece', 1, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6))");
        await world.AddOrderAsync(connection, world.O1, (world.L1, world.P1, 3));
        await world.AddOrderAsync(connection, world.O2, (world.L2, world.P2, 1));
        return world;
    }

    /// <summary>An order with its lines and first history row, with the columns that exist in every schema.</summary>
    public async Task AddOrderAsync(MySqlConnection connection, Guid order, params (Guid Line, Guid Product, int Quantity)[] lines)
    {
        await RunAsync(connection, Order(order, 1));
        await RunAsync(connection, History(order, Guid.NewGuid()));
        foreach (var (line, product, quantity) in lines) await RunAsync(connection, Line(line, order, product, quantity));
    }

    public string Order(Guid id, int status) =>
        "INSERT INTO `orders` (`Id`, `OrderNumber`, `CustomerId`, `ShopId`, `Status`, `Currency`, `Subtotal`, `TaxAmount`, `DiscountAmount`, `DeliveryFee`, `TotalAmount`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
        $"VALUES ('{id}', 'DH-{id.ToString("N")[..16]}', '{CustomerId}', '{ShopId}', {status}, 'INR', 100.50, 0, 0, 0, 100.50, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6))";

    public static string History(Guid order, Guid id, string from = "NULL", int to = 1, string reason = "NULL") =>
        "INSERT INTO `order_status_history` (`Id`, `OrderId`, `FromStatus`, `ToStatus`, `Actor`, `Reason`, `CreatedAtUtc`) " +
        $"VALUES ('{id}', '{order}', {from}, {to}, 'customer', {reason}, UTC_TIMESTAMP(6))";

    public static string Line(Guid id, Guid order, Guid product, int quantity) =>
        "INSERT INTO `order_items` (`Id`, `OrderId`, `ProductId`, `ProductNameSnapshot`, `SkuSnapshot`, `Quantity`, `UnitPrice`, `TaxAmount`, `DiscountAmount`, `LineTotal`, `Currency`) " +
        $"VALUES ('{id}', '{order}', '{product}', 'Diya', 'DIYA', {quantity}, 100, 0, 0, {100 * quantity}, 'INR')";

    public static string Reservation(Guid line, Guid order, Guid product, int quantity) =>
        "INSERT INTO `inventory_reservations` (`OrderItemId`, `OrderId`, `ProductId`, `Quantity`, `CreatedAtUtc`) " +
        $"VALUES ('{line}', '{order}', '{product}', {quantity}, UTC_TIMESTAMP(6))";

    /// <summary>
    /// A movement that satisfies every older rule (20 units before it, 5 reserved after it), with its own number and request key, so that
    /// only the rule under test can refuse it.
    /// </summary>
    public string Movement(string type, Guid product, int onHandDelta, int reservedDelta, Guid? order, int? quantity)
    {
        var next = ++number;
        return "INSERT INTO `inventory_movements` (`Id`, `ProductId`, `MovementNumber`, `ShopId`, `Type`, `OnHandBefore`, `OnHandDelta`, `OnHandAfter`, `ReservedDelta`, `ReservedAfter`, `ActorType`, `RequestKey`, `RequestLine`, `RequestFingerprint`, `CorrelationId`, `OccurredAtUtc`, `OrderId`, `OrderQuantity`) " +
            $"VALUES ('{Guid.NewGuid()}', '{product}', {next}, '{ShopId}', '{type}', 20, {onHandDelta}, {20 + onHandDelta}, {reservedDelta}, 5, 'System', 'proof:{next}', 1, 'f', 'c', UTC_TIMESTAMP(6), " +
            $"{(order is { } id ? $"'{id}'" : "NULL")}, {quantity?.ToString(CultureInfo.InvariantCulture) ?? "NULL"})";
    }

    public string Reserved(Guid order, Guid product, int quantity) => Movement("Reserved", product, 0, quantity, order, quantity);
    public string Released(Guid order, Guid product, int quantity) => Movement("Released", product, 0, -quantity, order, quantity);
    public string Dispatched(Guid order, Guid product, int quantity) => Movement("Dispatched", product, -quantity, -quantity, order, quantity);

    public static string Action(Guid order, string operation, string actorType, string key, string actorUser = "UUID()") =>
        "INSERT INTO `order_action_requests` (`Id`, `OrderId`, `Operation`, `RequestKey`, `RequestFingerprint`, `ActorType`, `ActorUserId`, `FromStatus`, `ToStatus`, `ResultVersion`, `CorrelationId`, `OccurredAtUtc`) " +
        $"VALUES ('{Guid.NewGuid()}', '{order}', '{operation}', '{key}', 'f', '{actorType}', {(actorType == "System" ? "NULL" : actorUser)}, 1, 1, 1, 'c', UTC_TIMESTAMP(6))";

    public static async Task RunAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}

/// <summary>
/// Every value of a table in one unambiguous form, for an exact comparison of two moments. MySQL itself converts each column to bytes.
/// A row is its values in column order: <c>N;</c> for NULL, otherwise <c>V</c>, the number of bytes, <c>:</c>, the bytes and <c>;</c>. So
/// NULL, an empty text and the text "NULL" differ, and no value can run into the next one. Rows are ordered by the primary key.
/// </summary>
internal sealed record CanonicalTable(string Table, string[] Columns, byte[][] Rows)
{
    public string Sha256
    {
        get
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(Encoding.UTF8.GetBytes($"{Table}|{string.Join(',', Columns)}|{Rows.Length}\n"));
            foreach (var row in Rows)
            {
                hash.AppendData(Encoding.ASCII.GetBytes($"R{row.Length}:"));
                hash.AppendData(row);
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }
    }

    public static async Task<string[]> ColumnsAsync(MySqlConnection connection, string table) =>
        (await ShopMigrationKit.RowsAsync(connection, $"SELECT `COLUMN_NAME` FROM information_schema.COLUMNS WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = '{table}' ORDER BY `ORDINAL_POSITION`"))
        .Select(row => row[0]).ToArray();

    public static async Task<CanonicalTable> ReadAsync(MySqlConnection connection, string table, string[] columns)
    {
        var key = (await ShopMigrationKit.RowsAsync(connection,
            $"SELECT `COLUMN_NAME` FROM information_schema.STATISTICS WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = '{table}' AND `INDEX_NAME` = 'PRIMARY' ORDER BY `SEQ_IN_INDEX`"))
            .Select(row => $"`{row[0]}`").ToArray();
        Assert.NotEmpty(key);
        await using var command = new MySqlCommand(
            $"SELECT {string.Join(", ", columns.Select(column => $"CAST(`{column}` AS BINARY)"))} FROM `{table}` ORDER BY {string.Join(", ", key)}", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<byte[]>();
        while (await reader.ReadAsync())
        {
            using var row = new MemoryStream();
            for (var i = 0; i < columns.Length; i++) row.Write(Field(reader.IsDBNull(i) ? null : (byte[])reader.GetValue(i)));
            rows.Add(row.ToArray());
        }
        return new CanonicalTable(table, columns, rows.ToArray());
    }

    public static byte[] Field(byte[]? value) =>
        value is null ? "N;"u8.ToArray() : [.. Encoding.ASCII.GetBytes($"V{value.Length}:"), .. value, (byte)';'];

    public static void AssertSame(CanonicalTable expected, CanonicalTable actual, string moment)
    {
        Assert.Equal(expected.Columns, actual.Columns);
        Assert.True(expected.Rows.Length == actual.Rows.Length, $"{moment}: {expected.Table} had {expected.Rows.Length} rows, now {actual.Rows.Length}.");
        for (var i = 0; i < expected.Rows.Length; i++)
            Assert.True(expected.Rows[i].AsSpan().SequenceEqual(actual.Rows[i]),
                $"{moment}: row {i} of {expected.Table} changed.\nbefore: {Encoding.UTF8.GetString(expected.Rows[i])}\nafter:  {Encoding.UTF8.GetString(actual.Rows[i])}");
        Assert.Equal(expected.Sha256, actual.Sha256);
    }
}

/// <summary>Compares balances, ledger, reservations and orders of a whole test database, whatever has been done in it.</summary>
internal static class StockReconciliation
{
    /// <summary>The reconciliation of the design (§12.2, 1 to 3 and 5) over the whole database. Each query must find nothing.</summary>
    public static async Task AssertAsync(MigrationDatabase database)
    {
        await using var connection = await database.OpenAsync();
        Assert.Empty(await ShopMigrationKit.RowsAsync(connection,
            "SELECT i.`ProductId`, i.`ReservedQuantity`, h.`Held` FROM `inventory_items` i LEFT JOIN (SELECT r.`ProductId`, SUM(r.`Quantity`) AS `Held` FROM `inventory_reservations` r WHERE NOT EXISTS " +
            "(SELECT 1 FROM `inventory_movements` m WHERE m.`OrderId` = r.`OrderId` AND m.`ProductId` = r.`ProductId` AND m.`OrderStockPhase` = 2) GROUP BY r.`ProductId`) h ON h.`ProductId` = i.`ProductId` WHERE i.`ReservedQuantity` <> IFNULL(h.`Held`, 0)"));
        Assert.Empty(await ShopMigrationKit.RowsAsync(connection,
            "SELECT i.`ProductId` FROM `inventory_items` i JOIN `inventory_movements` m ON m.`ProductId` = i.`ProductId` GROUP BY i.`ProductId`, i.`OnHandQuantity`, i.`ReservedQuantity`, i.`LastMovementNumber` " +
            "HAVING i.`OnHandQuantity` <> SUM(m.`OnHandDelta`) OR i.`ReservedQuantity` <> SUM(m.`ReservedDelta`) OR i.`LastMovementNumber` <> MAX(m.`MovementNumber`) OR COUNT(*) <> MAX(m.`MovementNumber`)"));
        Assert.Empty(await ShopMigrationKit.RowsAsync(connection,
            "SELECT r.`OrderItemId` FROM `inventory_reservations` r LEFT JOIN `inventory_movements` m ON m.`OrderId` = r.`OrderId` AND m.`ProductId` = r.`ProductId` AND m.`OrderStockPhase` = 1 WHERE m.`Id` IS NULL"));
        Assert.Empty(await ShopMigrationKit.RowsAsync(connection,
            "SELECT r.`OrderId` FROM `inventory_reservations` r LEFT JOIN `inventory_movements` m ON m.`OrderId` = r.`OrderId` AND m.`ProductId` = r.`ProductId` AND m.`OrderStockPhase` = 2 " +
            "GROUP BY r.`OrderId` HAVING COUNT(DISTINCT IFNULL(m.`Type`, '-')) > 1 OR COUNT(*) <> (SELECT COUNT(*) FROM `order_items` i WHERE i.`OrderId` = r.`OrderId`)"));
    }

    /// <summary>§12.2, 4 and 6: the status of every order with reservations fits their state.</summary>
    public static async Task AssertOrdersAsync(MigrationDatabase database)
    {
        await using var connection = await database.OpenAsync();
        Assert.Empty(await ShopMigrationKit.RowsAsync(connection,
            "SELECT o.`Id`, o.`Status`, m.`Type` FROM `orders` o JOIN `inventory_reservations` r ON r.`OrderId` = o.`Id` LEFT JOIN `inventory_movements` m ON m.`OrderId` = r.`OrderId` AND m.`ProductId` = r.`ProductId` " +
            "AND m.`OrderStockPhase` = 2 WHERE IFNULL(m.`Type`, 'Held') <> CASE WHEN o.`Status` = 7 THEN 'Released' WHEN o.`Status` IN (5, 6) THEN 'Dispatched' ELSE 'Held' END"));
        Assert.Empty(await ShopMigrationKit.RowsAsync(connection,
            "SELECT o.`Id` FROM `orders` o WHERE o.`Status` = 1 AND o.`ReservationExpiresAtUtc` IS NULL AND EXISTS (SELECT 1 FROM `inventory_reservations` r WHERE r.`OrderId` = o.`Id`)"));
    }
}

/// <summary>Reserves the stock of an order as checkout will (stage C): inventory, reservation, ledger and, while it is Pending, the deadline.</summary>
internal static class OrderStockSeed
{
    public static readonly TimeSpan Window = TimeSpan.FromHours(2);

    /// <summary>Products without inventory get 1,000 units. Not for use while other transactions change the same products.</summary>
    public static async Task HoldAsync(DharmaDbContext db, Guid orderId, DateTimeOffset? deadline = null)
    {
        var now = EntityVersion.Truncate(DateTimeOffset.UtcNow);
        var order = await db.Orders.SingleAsync(row => row.Id == orderId);
        if (order.Status == OrderStatus.Pending) order.ReservationExpiresAtUtc = deadline ?? now + Window;
        foreach (var line in await db.OrderItems.AsNoTracking().Where(row => row.OrderId == orderId).ToListAsync())
        {
            var item = await db.InventoryItems.SingleOrDefaultAsync(row => row.ProductId == line.ProductId);
            if (item is null)
            {
                item = new InventoryItemRecord { ProductId = line.ProductId, OnHandQuantity = 1000, Unit = InventoryUnit.Piece, LastMovementNumber = 1, CreatedAtUtc = now, UpdatedAtUtc = now };
                db.InventoryItems.Add(item);
                db.InventoryMovements.Add(new InventoryMovementRecord
                {
                    Id = Guid.NewGuid(), ProductId = line.ProductId, ShopId = order.ShopId, MovementNumber = 1, Type = InventoryMovementType.OpeningStock, OnHandDelta = 1000, OnHandAfter = 1000,
                    ActorType = InventoryActorType.Admin, ActorUserId = Guid.NewGuid(), RequestKey = "client:opening", RequestLine = 1, RequestFingerprint = "f", CorrelationId = "seed", OccurredAtUtc = now
                });
            }
            item.ReservedQuantity += line.Quantity;
            item.LastMovementNumber++;
            db.InventoryReservations.Add(new InventoryReservationRecord { OrderItemId = line.Id, OrderId = orderId, ProductId = line.ProductId, Quantity = line.Quantity, CreatedAtUtc = now });
            db.InventoryMovements.Add(new InventoryMovementRecord
            {
                Id = Guid.NewGuid(), ProductId = line.ProductId, ShopId = order.ShopId, MovementNumber = item.LastMovementNumber, Type = InventoryMovementType.Reserved,
                OnHandBefore = item.OnHandQuantity, OnHandAfter = item.OnHandQuantity, ReservedDelta = line.Quantity, ReservedAfter = item.ReservedQuantity,
                ActorType = InventoryActorType.Customer, ActorUserId = order.CustomerId, RequestKey = InventoryOrderRequest.ReserveKey(orderId), RequestLine = 1,
                RequestFingerprint = InventoryOrderRequest.Fingerprint(InventoryMovementType.Reserved, orderId, line.ProductId, line.Quantity), CorrelationId = "seed", OccurredAtUtc = now,
                OrderId = orderId, OrderQuantity = line.Quantity
            });
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }
}
