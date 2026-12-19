using System.Data;
using Microsoft.EntityFrameworkCore.Storage;

namespace Dharma.Infrastructure.Persistence;

/// <summary>
/// What the current transaction of this scope has locked, so that one store can rely on the locks of another (doc 28-B §7.2). Only the
/// stores write to it, after the locking statement has returned the row.
/// <para>
/// Every entry belongs to the id of the transaction that took the lock. Another transaction, also a later one of the same context,
/// starts with nothing. The lock order is shop, order, then inventory records in ascending order of their products. It is checked before
/// the statement is sent, because otherwise the deadlock could come first.
/// </para>
/// </summary>
internal sealed class TransactionLockRegistry(DharmaDbContext dbContext)
{
    private readonly HashSet<Guid> shops = [];
    /// <summary>For each order its shop, and whether that shop was locked before the order.</summary>
    private readonly Dictionary<Guid, (Guid ShopId, bool ShopFirst)> orders = [];
    private readonly HashSet<Guid> products = [];
    private Guid? transaction;

    /// <summary>With <c>REPEATABLE READ</c>, ordinary reads after a lock could still return old rows.</summary>
    public void RequireReadCommitted()
    {
        if (dbContext.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("The stock of orders is read and changed only inside the caller's READ COMMITTED transaction.");
    }

    public void BeforeShopLock(Guid shopId)
    {
        UseCurrentTransaction();
        if (!shops.Contains(shopId) && (orders.Count > 0 || products.Count > 0))
            throw new InvalidOperationException("Wrong lock order: a shop is locked before orders and inventory records.");
    }

    public void ShopLocked(Guid shopId)
    {
        UseCurrentTransaction();
        shops.Add(shopId);
    }

    /// <summary>The order's shop is known only once the order is read. Until then, at least some shop must have been locked.</summary>
    public void BeforeOrderLock(Guid orderId)
    {
        UseCurrentTransaction();
        if (!orders.ContainsKey(orderId) && (shops.Count == 0 || products.Count > 0))
            throw new InvalidOperationException("Wrong lock order: an order is locked after its shop and before inventory records.");
    }

    public void OrderLocked(Guid orderId, Guid shopId)
    {
        UseCurrentTransaction();
        orders.TryAdd(orderId, (shopId, shops.Contains(shopId)));
    }

    public bool HoldsShop(Guid shopId)
    {
        UseCurrentTransaction();
        return shops.Contains(shopId);
    }

    public bool HoldsOrder(Guid orderId)
    {
        UseCurrentTransaction();
        return orders.ContainsKey(orderId);
    }

    /// <summary>The order's shop. Throws unless this transaction locked that shop and then the order.</summary>
    public Guid RequireOrderWithShop(Guid orderId)
    {
        RequireReadCommitted();
        UseCurrentTransaction();
        if (!orders.TryGetValue(orderId, out var order))
            throw new InvalidOperationException("The order must be locked in this transaction before its stock is read or changed.");
        if (!order.ShopFirst)
            throw new InvalidOperationException("The order's own shop must be locked in this transaction, before the order.");
        return order.ShopId;
    }

    /// <summary>False if this transaction has locked the record already, so that no statement is needed.</summary>
    public bool BeforeInventoryLock(Guid productId)
    {
        RequireReadCommitted();
        UseCurrentTransaction();
        if (products.Contains(productId)) return false;
        if (!orders.Values.Any(order => order.ShopFirst))
            throw new InvalidOperationException("Wrong lock order: inventory records are locked after the shop and the order.");
        if (products.Any(locked => locked.CompareTo(productId) > 0))
            throw new InvalidOperationException("Wrong lock order: inventory records are locked in ascending order of their products.");
        return true;
    }

    public void InventoryLocked(Guid productId)
    {
        UseCurrentTransaction();
        products.Add(productId);
    }

    public bool HoldsInventory(Guid productId)
    {
        UseCurrentTransaction();
        return products.Contains(productId);
    }

    private void UseCurrentTransaction()
    {
        var current = dbContext.Database.CurrentTransaction?.TransactionId
            ?? throw new InvalidOperationException("Rows are locked only inside the caller's transaction.");
        if (current == transaction) return;
        shops.Clear();
        orders.Clear();
        products.Clear();
        transaction = current;
    }
}
