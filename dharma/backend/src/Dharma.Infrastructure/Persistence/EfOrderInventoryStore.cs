using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <summary>
/// Reservations, ledger and balances of orders with MySQL row locks (doc 28-B §7). Only stages: the caller's transaction saves. The
/// database decides in the end (doc 28-B §5); its errors are passed on and never taken for success.
/// </summary>
internal sealed class EfOrderInventoryStore(DharmaDbContext dbContext, TransactionLockRegistry locks) : IOrderInventoryStore
{
    // An order has one entry per product and request key.
    private const int FirstLine = 1;

    public Guid RequireOrderLocks(Guid orderId) => locks.RequireOrderWithShop(orderId);

    public async Task<OrderStockRecords> GetRecordsAsync(Guid orderId, CancellationToken cancellationToken)
    {
        locks.RequireOrderWithShop(orderId);
        var lines = await dbContext.OrderItems.AsNoTracking().Where(item => item.OrderId == orderId)
            .Select(item => new OrderStockLine(item.Id, item.ProductId, item.Quantity)).ToListAsync(cancellationToken);
        var reservations = await dbContext.InventoryReservations.AsNoTracking().Where(row => row.OrderId == orderId)
            .Select(row => new OrderStockLine(row.OrderItemId, row.ProductId, row.Quantity)).ToListAsync(cancellationToken);
        var movements = await dbContext.InventoryMovements.AsNoTracking().Where(row => row.OrderId == orderId)
            .Select(row => new OrderStockMovement(row.ProductId, row.ShopId, row.Type, row.OrderQuantity ?? 0)).ToListAsync(cancellationToken);

        // Staged in this transaction and not saved yet: without them, a second release before the save would look like the first.
        lines.AddRange(Staged<OrderItemRecord>().Where(item => item.OrderId == orderId)
            .Select(item => new OrderStockLine(item.Id, item.ProductId, item.Quantity)));
        reservations.AddRange(Staged<InventoryReservationRecord>().Where(row => row.OrderId == orderId)
            .Select(row => new OrderStockLine(row.OrderItemId, row.ProductId, row.Quantity)));
        movements.AddRange(Staged<InventoryMovementRecord>().Where(row => row.OrderId == orderId)
            .Select(row => new OrderStockMovement(row.ProductId, row.ShopId, row.Type, row.OrderQuantity ?? 0)));
        return new OrderStockRecords(lines, reservations, movements);
    }

    public async Task<IReadOnlyDictionary<Guid, Guid>> GetProductShopsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        locks.RequireReadCommitted();
        return await dbContext.Products.AsNoTracking().Where(product => productIds.Contains(product.Id))
            .ToDictionaryAsync(product => product.Id, product => product.PoojaShopId, cancellationToken);
    }

    public async Task<LockedInventory?> LockInventoryAsync(Guid productId, CancellationToken cancellationToken)
    {
        if (locks.BeforeInventoryLock(productId))
        {
            // EF keeps the values of a record that it already tracks, so the numbers read under the lock would be ignored.
            if (Tracked(productId) is not null)
                throw new InvalidOperationException("The inventory record must not be loaded before it is locked.");
            var id = productId.ToString();
            // Not composed with LINQ: EF would wrap the statement in a derived table, where MySQL allows no locking clause.
            await dbContext.InventoryItems.FromSql($"SELECT * FROM `inventory_items` WHERE `ProductId` = {id} FOR UPDATE").LoadAsync(cancellationToken);
            locks.InventoryLocked(productId);
        }
        return Tracked(productId) is { } item
            ? new LockedInventory(new StockBalance(item.OnHandQuantity, item.ReservedQuantity), item.LastMovementNumber, item.UpdatedAtUtc)
            : null;
    }

    public void Stage(OrderStockContext context, IReadOnlyList<OrderStockEntry> entries)
    {
        // All checks first, so that an error leaves nothing staged.
        Require(locks.RequireOrderWithShop(context.OrderId) == context.ShopId, "The stock entry names another shop than the order's.");
        Require(entries.DistinctBy(entry => entry.Line.ProductId).Count() == entries.Count, "A product has several entries.");
        foreach (var entry in entries) RequireConsistent(entry);

        foreach (var entry in entries)
        {
            var (line, change) = (entry.Line, entry.Change);
            if (change.Type == InventoryMovementType.Reserved)
            {
                dbContext.InventoryReservations.Add(new InventoryReservationRecord
                {
                    OrderItemId = line.OrderItemId,
                    OrderId = context.OrderId,
                    ProductId = line.ProductId,
                    Quantity = line.Quantity,
                    CreatedAtUtc = entry.OccurredAtUtc
                });
            }
            dbContext.InventoryMovements.Add(ToRecord(context, entry));
            var item = Tracked(line.ProductId)!;
            item.OnHandQuantity = change.After.OnHand;
            item.ReservedQuantity = change.After.Reserved;
            item.LastMovementNumber = entry.Number;
            item.UpdatedAtUtc = entry.VersionUtc;
        }
    }

    /// <summary>MySQL does not compare the balance with the ledger, so this is checked again at the last point before the database.</summary>
    private void RequireConsistent(OrderStockEntry entry)
    {
        var change = entry.Change;
        Require(change.Type is InventoryMovementType.Reserved or InventoryMovementType.Released or InventoryMovementType.Dispatched, "Only movements of orders are written here.");
        Require(locks.HoldsInventory(entry.Line.ProductId), "The inventory record must be locked before its stock is changed.");
        var item = Tracked(entry.Line.ProductId) ?? throw new InvalidOperationException("The product has no inventory record.");
        Require(change.Before == new StockBalance(item.OnHandQuantity, item.ReservedQuantity) && entry.Number == item.LastMovementNumber + 1, "The entry does not continue the locked balance.");
        Require(change.OnHandDelta == 0 ? entry.VersionUtc == item.UpdatedAtUtc : entry.VersionUtc > item.UpdatedAtUtc && entry.VersionUtc == entry.OccurredAtUtc,
            "The inventory version changes exactly with the units on hand.");
    }

    private InventoryItemRecord? Tracked(Guid productId) => dbContext.InventoryItems.Local.SingleOrDefault(row => row.ProductId == productId);

    private IEnumerable<T> Staged<T>() where T : class =>
        dbContext.ChangeTracker.Entries<T>().Where(entry => entry.State == EntityState.Added).Select(entry => entry.Entity);

    private static InventoryMovementRecord ToRecord(OrderStockContext context, OrderStockEntry entry) => new()
    {
        Id = Guid.NewGuid(),
        ProductId = entry.Line.ProductId,
        ShopId = context.ShopId,
        MovementNumber = entry.Number,
        Type = entry.Change.Type,
        ReasonCode = entry.Change.ReasonCode,
        OnHandBefore = entry.Change.Before.OnHand,
        OnHandDelta = entry.Change.OnHandDelta,
        OnHandAfter = entry.Change.After.OnHand,
        ReservedDelta = entry.Change.ReservedDelta,
        ReservedAfter = entry.Change.After.Reserved,
        ActorType = ActorOf(context.Actor.Type),
        ActorUserId = context.Actor.UserId,
        RequestKey = entry.RequestKey,
        RequestLine = FirstLine,
        RequestFingerprint = entry.Fingerprint,
        CorrelationId = context.CorrelationId,
        OccurredAtUtc = entry.OccurredAtUtc,
        OrderId = context.OrderId,
        OrderQuantity = entry.Line.Quantity
    };

    private static InventoryActorType ActorOf(OrderStockActorType type) => type switch
    {
        OrderStockActorType.Admin => InventoryActorType.Admin,
        OrderStockActorType.Partner => InventoryActorType.Partner,
        OrderStockActorType.Customer => InventoryActorType.Customer,
        OrderStockActorType.System => InventoryActorType.System,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown actor type.")
    };

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }
}
