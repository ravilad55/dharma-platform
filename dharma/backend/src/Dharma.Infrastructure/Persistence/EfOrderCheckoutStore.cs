using Dharma.Order.Application;
using Dharma.Order.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace Dharma.Infrastructure.Persistence;

/// <summary>
/// Checkout with MySQL row locks (doc 28-C §3 to §5). The locks are entered in the registry, where the stock of orders relies on them.
/// </summary>
internal sealed class EfOrderCheckoutStore(DharmaDbContext dbContext, TransactionLockRegistry locks) : IOrderCheckoutStore, IOrderAddressSnapshotSource
{
    private CartRecord? lockedCart;
    private List<CartItemRecord> lockedLines = [];

    // Locking statements are not composed with LINQ: EF would wrap them in a derived table, where MySQL allows no locking clause.
    public async Task<LockedCart?> LockCartAsync(Guid customerId, CancellationToken cancellationToken)
    {
        locks.RequireReadCommitted();
        locks.BeforeCartLock();
        // EF keeps the values of a record that it already tracks, so the values read under the lock would be ignored.
        if (dbContext.ChangeTracker.Entries<CartRecord>().Any() || dbContext.ChangeTracker.Entries<CartItemRecord>().Any())
            throw new InvalidOperationException("The cart must not be loaded before it is locked.");
        var customer = customerId.ToString();
        if (await dbContext.Carts.FromSql($"SELECT * FROM `carts` WHERE `CustomerId` = {customer} FOR UPDATE").ToListAsync(cancellationToken) is not [var cart]) return null;
        locks.CartLocked(cart.Id);
        // A new line needs the cart row for its foreign key, so these stay all lines until the transaction ends.
        var id = cart.Id.ToString();
        lockedLines = await dbContext.CartItems.FromSql($"SELECT * FROM `cart_items` WHERE `CartId` = {id} ORDER BY `Id` FOR UPDATE").ToListAsync(cancellationToken);
        lockedCart = cart;
        return new LockedCart(cart.Id, cart.CustomerId, cart.ShopId, lockedLines.Select(line => line.Id).ToArray());
    }

    public async Task<RecordedCheckout?> FindCheckoutAsync(Guid customerId, string key, CancellationToken cancellationToken)
    {
        locks.RequireReadCommitted();
        var record = await (from item in dbContext.OrderIdempotencyRecords.AsNoTracking()
                            join order in dbContext.Orders.AsNoTracking() on item.OrderId equals order.Id
                            where item.CustomerId == customerId && item.Key == key
                            select new { item.Key, item.RequestFingerprint, order }).SingleOrDefaultAsync(cancellationToken);
        return record is null ? null : new RecordedCheckout(record.Key, record.RequestFingerprint, AsCreated(record.order));
    }

    public async Task<LockedOrderShop?> LockShopAsync(Guid shopId, CancellationToken cancellationToken)
    {
        locks.RequireReadCommitted();
        locks.BeforeShopLock(shopId);
        var id = shopId.ToString();
        var rows = await dbContext.Database.SqlQuery<ShopRow>($"SELECT `OwnerUserId`, `IsActive` FROM `pooja_shops` WHERE `Id` = {id} FOR SHARE").ToListAsync(cancellationToken);
        if (rows is not [var shop]) return null;
        locks.ShopLocked(shopId);
        return new LockedOrderShop(shopId, shop.OwnerUserId, shop.IsActive);
    }

    public async Task InsertOrderAsync(NewOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        var (id, shopId) = (order.Order.Id, order.Order.ShopId);
        if (lockedCart is null || !locks.HoldsCart(lockedCart.Id) || lockedCart.CustomerId != order.Order.CustomerId || lockedCart.ShopId != shopId)
            throw new InvalidOperationException("An order is created only from the cart locked in this transaction.");
        locks.BeforeOrderInsert(id, shopId);
        Add(order);
        try { await dbContext.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException exception) when (exception.InnerException is MySqlException { ErrorCode: MySqlErrorCode.DuplicateKeyEntry })
        {
            throw new DuplicateKeyException("The idempotency key or order number is already in use.", exception);
        }
        // The insert holds the row already, but only this statement shows that the row still exists (doc 28-C §5).
        var key = id.ToString();
        var rows = await dbContext.Database.SqlQuery<OrderRow>($"SELECT `Id`, `ShopId`, `Status` FROM `orders` WHERE `Id` = {key} FOR UPDATE").ToListAsync(cancellationToken);
        if (rows is not [var row] || row != new OrderRow(id, shopId, (int)OrderStatus.Pending))
            throw new InvalidOperationException("The new order was saved, but cannot be read back in its transaction.");
        locks.OrderInserted(id, shopId);
    }

    /// <remarks>A tracked line must still exist when it is deleted, or the save fails. So two orders can never consume the same line.</remarks>
    public void StageCartConsumed(LockedCart cart, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(cart);
        if (lockedCart is null || lockedCart.Id != cart.Id || !locks.HoldsCart(cart.Id) || !lockedLines.Select(line => line.Id).SequenceEqual(cart.ItemIds))
            throw new InvalidOperationException("Only the lines of the cart locked in this transaction are removed.");
        dbContext.CartItems.RemoveRange(lockedLines);
        // These were all its lines, so the next product may come from any shop.
        (lockedCart.ShopId, lockedCart.UpdatedAtUtc) = (null, now);
    }

    public async Task<OrderAddressSnapshotData?> GetAsync(Guid customerId, Guid addressId, CancellationToken cancellationToken = default) => await dbContext.CustomerAddresses.AsNoTracking()
        .Where(address => address.CustomerId == customerId && address.Id == addressId)
        .Select(address => new OrderAddressSnapshotData(address.ContactName, address.ContactPhone, address.AddressLine1, address.AddressLine2, address.City, address.State, address.PostalCode, address.Country, address.Latitude, address.Longitude))
        .SingleOrDefaultAsync(cancellationToken);

    private void Add(NewOrder added)
    {
        var (order, address, items) = (added.Order, added.Address, added.Lines.Select(line => line.Item).ToArray());
        var subtotal = items.Sum(item => item.LineTotal);
        dbContext.Orders.Add(new OrderRecord { Id = order.Id, OrderNumber = added.OrderNumber, CustomerId = order.CustomerId, ShopId = order.ShopId, Status = order.Status, Currency = order.Currency, Subtotal = subtotal, TaxAmount = items.Sum(item => item.TaxAmount * item.Quantity), DiscountAmount = items.Sum(item => item.DiscountAmount * item.Quantity), DeliveryFee = 0m, TotalAmount = subtotal, CreatedAtUtc = order.CreatedAtUtc, UpdatedAtUtc = order.CreatedAtUtc, ReservationExpiresAtUtc = added.ReservationDeadlineUtc });
        dbContext.OrderItems.AddRange(added.Lines.Select(line => new OrderItemRecord { Id = line.OrderItemId, OrderId = order.Id, ProductId = line.Item.ProductId, ProductNameSnapshot = line.Item.ProductNameSnapshot, SkuSnapshot = line.Item.SkuSnapshot, Quantity = line.Item.Quantity, UnitPrice = line.Item.UnitPrice, TaxAmount = line.Item.TaxAmount, DiscountAmount = line.Item.DiscountAmount, LineTotal = line.Item.LineTotal, Currency = line.Item.Currency }));
        dbContext.OrderAddresses.Add(new OrderAddressRecord { Id = Guid.NewGuid(), OrderId = order.Id, ContactName = address.ContactName, ContactPhone = address.ContactPhone, AddressLine1 = address.AddressLine1, AddressLine2 = address.AddressLine2, City = address.City, State = address.State, PostalCode = address.PostalCode, Country = address.Country, Latitude = address.Latitude, Longitude = address.Longitude });
        dbContext.OrderStatusHistory.AddRange(order.StatusHistory.Select(history => new OrderStatusHistoryRecord { Id = Guid.NewGuid(), OrderId = order.Id, FromStatus = history.FromStatus, ToStatus = history.ToStatus, Actor = history.Actor, Reason = history.Reason, CreatedAtUtc = history.OccurredAtUtc }));
        dbContext.OrderIdempotencyRecords.Add(new OrderIdempotencyRecord { Id = Guid.NewGuid(), CustomerId = order.CustomerId, Key = added.IdempotencyKey, RequestFingerprint = added.RequestFingerprint, OrderId = order.Id, CreatedAtUtc = order.CreatedAtUtc });
    }

    /// <summary>Number, amounts and time of an order never change; its status does, and an order is always created as Pending.</summary>
    private static OrderCreatedDto AsCreated(OrderRecord order) => new(order.Id, order.OrderNumber, OrderStatus.Pending, order.Subtotal, order.DeliveryFee, 0m, order.TotalAmount, order.Currency, order.CreatedAtUtc);

    private sealed record ShopRow(Guid? OwnerUserId, bool IsActive);

    private sealed record OrderRow(Guid Id, Guid ShopId, int Status);
}
