using System.Data;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using MySqlConnector;

namespace Dharma.Infrastructure.Persistence;

/// <summary>
/// What the current transaction of this scope has locked, so that one store can rely on the locks of another (doc 28-B §7.2). Only the
/// stores write to it, after the locking statement has returned the row.
/// <para>
/// Every entry belongs to the id of the transaction that took the lock. Another transaction, also a later one of the same context,
/// starts with nothing. The lock order is cart, shop, order, then inventory records in ascending order of their products. It is checked
/// before the statement is sent, because otherwise the deadlock could come first.
/// </para>
/// <para>
/// EF's transaction object says nothing about the server's. The registry therefore listens to what EF reports about its own context: after
/// a deadlock the server has ended the transaction, and returning to a savepoint can take back an order inserted in between (doc 28-C §5.1).
/// </para>
/// </summary>
internal sealed class TransactionLockRegistry(DharmaDbContext dbContext) : IDisposable
{
    private readonly ServerEvents server = new(dbContext);
    private readonly HashSet<Guid> carts = [];
    private readonly HashSet<Guid> shops = [];
    /// <summary>For each order its shop, and whether that shop was locked before the order.</summary>
    private readonly Dictionary<Guid, (Guid ShopId, bool ShopFirst)> orders = [];
    /// <summary>Orders announced in this transaction, with their shop. An announcement is no lock.</summary>
    private readonly Dictionary<Guid, Guid> announced = [];
    private readonly HashSet<Guid> products = [];
    private Guid? transaction;
    private int savepointReturns;

    /// <summary>With <c>REPEATABLE READ</c>, ordinary reads after a lock could still return old rows.</summary>
    public void RequireReadCommitted()
    {
        if (dbContext.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("The stock of orders is read and changed only inside the caller's READ COMMITTED transaction.");
    }

    /// <summary>The cart is the first lock of a transaction.</summary>
    public void BeforeCartLock()
    {
        UseCurrentTransaction();
        if (carts.Count > 0 || shops.Count > 0 || orders.Count > 0 || products.Count > 0)
            throw new InvalidOperationException("Wrong lock order: one cart is locked, before shops, orders and inventory records.");
    }

    public void CartLocked(Guid cartId)
    {
        UseCurrentTransaction();
        carts.Add(cartId);
    }

    public bool HoldsCart(Guid cartId)
    {
        UseCurrentTransaction();
        return carts.Contains(cartId);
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

    /// <summary>Announces a new order before it is added to the context. Its shop is known here, so exactly that shop must be locked.</summary>
    public void BeforeOrderInsert(Guid orderId, Guid shopId)
    {
        RequireReadCommitted();
        UseCurrentTransaction();
        if (!shops.Contains(shopId) || products.Count > 0)
            throw new InvalidOperationException("Wrong lock order: an order is inserted after its own shop is locked and before inventory records.");
        if (orders.ContainsKey(orderId) || announced.ContainsKey(orderId) || Tracked(orderId) is not null)
            throw new InvalidOperationException("A new order is announced once, before it is added to the context.");
        announced.Add(orderId, shopId);
    }

    /// <summary>
    /// Only after the order was saved and a locking read (<c>FOR UPDATE</c>) in this transaction has returned it. The order then counts as
    /// locked after its shop, like any other.
    /// </summary>
    public void OrderInserted(Guid orderId, Guid shopId)
    {
        RequireReadCommitted();
        UseCurrentTransaction();
        if (!announced.TryGetValue(orderId, out var shop) || shop != shopId)
            throw new InvalidOperationException("The new order was not announced in this transaction with this shop.");
        if (products.Count > 0)
            throw new InvalidOperationException("Wrong lock order: the new order is registered before inventory records are locked.");
        if (orders.ContainsKey(orderId))
            throw new InvalidOperationException("The new order is registered already.");
        if (Tracked(orderId) is not { State: EntityState.Unchanged } entry || entry.Entity.ShopId != shopId)
            throw new InvalidOperationException("The new order was not saved with this shop.");
        orders.Add(orderId, (shopId, ShopFirst: true));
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

    public void Dispose() => server.Dispose();

    private EntityEntry<OrderRecord>? Tracked(Guid orderId) =>
        dbContext.ChangeTracker.Entries<OrderRecord>().SingleOrDefault(entry => entry.Entity.Id == orderId);

    private void UseCurrentTransaction()
    {
        server.FollowCaller();
        var current = dbContext.Database.CurrentTransaction?.TransactionId
            ?? throw new InvalidOperationException("Rows are locked only inside the caller's transaction.");
        if (current == server.EndedTransaction || dbContext.Database.GetDbConnection().State != ConnectionState.Open)
            throw new InvalidOperationException("The server has ended this transaction, and its locks with it.");
        if (current != transaction)
        {
            carts.Clear();
            shops.Clear();
            orders.Clear();
            announced.Clear();
            products.Clear();
            transaction = current;
        }
        else if (savepointReturns != server.SavepointReturns && announced.Count > 0)
        {
            // Other row locks stay, but whether the new order was inserted before or after the savepoint is not known here. So no order of
            // this transaction counts as locked any more. Transactions that announced none keep their entries.
            announced.Clear();
            orders.Clear();
        }
        savepointReturns = server.SavepointReturns;
    }

    /// <summary>What EF reports about this context that changes the locks of its transaction.</summary>
    private sealed class ServerEvents : IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        // Reported before the statement is sent, so it counts whatever becomes of the statement.
        private static readonly string? ReturningToSavepoint = RelationalEventId.RollingBackToTransactionSavepoint.Name;
        /// <summary>A statement can fail when it is sent, while its rows are read, or inside a save.</summary>
        private static readonly HashSet<string?> Observed =
            [ReturningToSavepoint, RelationalEventId.CommandError.Name, CoreEventId.QueryIterationFailed.Name, CoreEventId.SaveChangesFailed.Name];

        // The registry that the running method, or one that awaits it, used last.
        private static readonly AsyncLocal<ServerEvents?> Caller = new();

        private readonly DharmaDbContext dbContext;
        private readonly IDisposable subscription;

        public ServerEvents(DharmaDbContext dbContext)
        {
            this.dbContext = dbContext;
            subscription = dbContext.GetService<DiagnosticSource>() is DiagnosticListener events
                ? events.Subscribe(this, name => Observed.Contains(name))
                : throw new InvalidOperationException("Without EF's events, the end of a transaction would stay unnoticed.");
        }

        /// <summary>The transaction that the server has ended although EF's object may still exist.</summary>
        public Guid? EndedTransaction { get; private set; }

        public int SavepointReturns { get; private set; }

        /// <summary>
        /// For an error while rows are read, EF names no context. It belongs to this one if the statement was sent by a method that had used this
        /// registry before. Every store does: it asks the registry and then sends its locking statement.
        /// </summary>
        public void FollowCaller() => Caller.Value = this;

        public void OnNext(KeyValuePair<string, object?> value)
        {
            // The events of all contexts arrive here.
            var mine = value.Value switch
            {
                DbContextEventData data => ReferenceEquals(data.Context, dbContext),
                DbContextTypeErrorEventData => ReferenceEquals(Caller.Value, this),
                _ => false
            };
            if (!mine) return;
            if (value.Key == ReturningToSavepoint) SavepointReturns++;
            else if (value.Value is IErrorEventData failure && IsDeadlock(failure.Exception)) EndedTransaction = dbContext.Database.CurrentTransaction?.TransactionId;
        }

        public void OnCompleted() { }

        public void OnError(Exception error) { }

        public void Dispose() => subscription.Dispose();

        /// <summary>MySQL ends the whole transaction only for a deadlock. After a lock timeout it has undone the statement, and the locks stay.</summary>
        private static bool IsDeadlock(Exception exception)
        {
            for (var current = exception; current is not null; current = current.InnerException)
                if (current is MySqlException { ErrorCode: MySqlErrorCode.LockDeadlock }) return true;
            return false;
        }
    }
}
