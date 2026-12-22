using Dharma.Order.Application;
using Dharma.Order.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <summary>
/// Orders with MySQL row locks (doc 28 §20.3). Staged changes are saved by the caller's transaction. The locks are entered in the
/// registry, where the stock of orders relies on them (doc 28-B §7.2).
/// </summary>
internal sealed class EfOrderActionStore(DharmaDbContext dbContext, TransactionLockRegistry locks) : IOrderActionStore
{
    private readonly Dictionary<Guid, OrderRecord> lockedOrders = [];

    public Task<Guid?> GetOrderShopAsync(Guid orderId, CancellationToken cancellationToken)
    {
        RequireTransaction();
        return dbContext.Orders.AsNoTracking().Where(order => order.Id == orderId).Select(order => (Guid?)order.ShopId).SingleOrDefaultAsync(cancellationToken);
    }

    // Locking statements are not composed with LINQ: EF would wrap them in a derived table, where MySQL allows no locking clause.
    public async Task<LockedOrderShop?> LockShopAsync(Guid shopId, CancellationToken cancellationToken)
    {
        RequireTransaction();
        locks.BeforeShopLock(shopId);
        var id = shopId.ToString();
        var rows = await dbContext.Database
            .SqlQuery<ShopRow>($"SELECT `OwnerUserId`, `IsActive` FROM `pooja_shops` WHERE `Id` = {id} FOR SHARE")
            .ToListAsync(cancellationToken);
        if (rows is not [var shop]) return null;
        locks.ShopLocked(shopId);
        return new LockedOrderShop(shopId, shop.OwnerUserId, shop.IsActive);
    }

    public Task<LockedOrder?> LockOrderAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var id = orderId.ToString();
        return LockOrderAsync(orderId, $"SELECT * FROM `orders` WHERE `Id` = {id} FOR UPDATE", cancellationToken);
    }

    public Task<LockedOrder?> TryLockOrderAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var id = orderId.ToString();
        return LockOrderAsync(orderId, $"SELECT * FROM `orders` WHERE `Id` = {id} FOR UPDATE SKIP LOCKED", cancellationToken);
    }

    private async Task<LockedOrder?> LockOrderAsync(Guid orderId, FormattableString statement, CancellationToken cancellationToken)
    {
        RequireTransaction();
        locks.BeforeOrderLock(orderId);
        // EF keeps the values of a record that it already tracks, so the values read under the lock would be ignored.
        if (dbContext.ChangeTracker.Entries<OrderRecord>().Any(entry => entry.Entity.Id == orderId))
            throw new InvalidOperationException("The order must not be loaded before it is locked.");
        var rows = await dbContext.Orders.FromSql(statement).ToListAsync(cancellationToken);
        if (rows is not [var order]) return null;
        locks.OrderLocked(order.Id, order.ShopId);
        lockedOrders[order.Id] = order;
        return new LockedOrder(order.Id, order.OrderNumber, order.CustomerId, order.ShopId, order.Status, order.Version, order.UpdatedAtUtc, order.ReservationExpiresAtUtc);
    }

    public async Task<RecordedOrderAction?> FindActionAsync(Guid orderId, string requestKey, CancellationToken cancellationToken)
    {
        RequireTransaction();
        var row = await dbContext.OrderActionRequests.AsNoTracking()
            .SingleOrDefaultAsync(action => action.OrderId == orderId && action.RequestKey == requestKey, cancellationToken);
        return row is null ? null : new RecordedOrderAction(row.Id, row.OrderId, OrderActionCodes.Parse(row.Operation), row.RequestKey, row.RequestFingerprint,
            Enum.Parse<OrderActorType>(row.ActorType), row.ActorUserId, row.FromStatus, row.ToStatus, row.ResultVersion, row.StatusHistoryId, row.ReasonCode,
            row.Note, row.CorrelationId, row.OccurredAtUtc);
    }

    public void Stage(OrderStatusChange? change, RecordedOrderAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        RequireTransaction();
        if (!locks.HoldsOrder(action.OrderId) || !lockedOrders.TryGetValue(action.OrderId, out var order))
            throw new InvalidOperationException("An order action is saved only for an order locked in this transaction.");
        // The lock order is shop, then order (doc 28 §13.1). A wrong route may lock another shop first; it must never save.
        if (!locks.HoldsShop(order.ShopId))
            throw new InvalidOperationException("An order action is saved only while the order's own shop is locked.");
        if ((change is null) != (action.StatusHistoryId is null) || (change is not null && (change.OrderId != action.OrderId || change.HistoryId != action.StatusHistoryId
            || change.FromStatus != order.Status || change.ToStatus != action.ToStatus || change.Version != order.Version + 1 || change.Version != action.ResultVersion)))
            throw new InvalidOperationException("The status change does not fit the recorded action or the locked order.");
        if (change is null && (action.FromStatus != order.Status || action.ToStatus != order.Status || action.ResultVersion != order.Version))
            throw new InvalidOperationException("An action without a change must record the locked order as it is.");

        if (change is not null)
        {
            order.Status = change.ToStatus;
            order.Version = change.Version;
            order.UpdatedAtUtc = change.UpdatedAtUtc;
            // No action leads to Pending, the only status with a deadline. The database refuses a deadline on any other.
            order.ReservationExpiresAtUtc = null;
            dbContext.OrderStatusHistory.Add(new OrderStatusHistoryRecord
            {
                Id = change.HistoryId, OrderId = change.OrderId, FromStatus = change.FromStatus, ToStatus = change.ToStatus,
                Actor = change.Actor, Reason = change.Reason, CreatedAtUtc = change.UpdatedAtUtc
            });
        }

        dbContext.OrderActionRequests.Add(new OrderActionRequestRecord
        {
            Id = action.Id, OrderId = action.OrderId, Operation = OrderActionCodes.Of(action.Action), RequestKey = action.RequestKey,
            RequestFingerprint = action.RequestFingerprint, ActorType = action.ActorType.ToString(), ActorUserId = action.ActorType == OrderActorType.System ? null : action.ActorUserId,
            FromStatus = action.FromStatus, ToStatus = action.ToStatus, ResultVersion = action.ResultVersion, StatusHistoryId = action.StatusHistoryId,
            ReasonCode = action.ReasonCode, Note = action.Note, CorrelationId = action.CorrelationId, OccurredAtUtc = action.OccurredAtUtc
        });
    }

    private void RequireTransaction()
    {
        if (dbContext.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Order actions run inside the caller's transaction.");
    }

    private sealed record ShopRow(Guid? OwnerUserId, bool IsActive);
}

/// <summary>Reads orders for staff. No tracking, no locks, no writes.</summary>
internal sealed class EfStaffOrderReadStore(DharmaDbContext dbContext) : IStaffOrderReadStore
{
    public async Task<StaffOrderDto?> GetAsync(Guid orderId, Guid? shopId, CancellationToken cancellationToken)
    {
        var order = await InShop(shopId).SingleOrDefaultAsync(row => row.Id == orderId, cancellationToken);
        if (order is null) return null;
        var shopName = await dbContext.PoojaShops.AsNoTracking().Where(shop => shop.Id == order.ShopId).Select(shop => shop.Name).SingleAsync(cancellationToken);
        var items = await dbContext.OrderItems.AsNoTracking().Where(item => item.OrderId == orderId).OrderBy(item => item.ProductNameSnapshot).ThenBy(item => item.Id)
            .Select(item => new StaffOrderItemDto(item.ProductId, item.ProductNameSnapshot, item.SkuSnapshot, item.Quantity, item.UnitPrice, item.LineTotal))
            .ToListAsync(cancellationToken);
        var history = await dbContext.OrderStatusHistory.AsNoTracking().Where(row => row.OrderId == orderId).OrderBy(row => row.CreatedAtUtc).ThenBy(row => row.Id)
            .Select(row => new StaffOrderHistoryDto(row.FromStatus, row.ToStatus, row.Actor, row.Reason, row.CreatedAtUtc))
            .ToListAsync(cancellationToken);
        var delivery = await dbContext.OrderAddresses.AsNoTracking().Where(address => address.OrderId == orderId)
            .Select(address => new StaffOrderDeliveryDto(address.ContactName, address.ContactPhone, address.AddressLine1, address.AddressLine2, address.City,
                address.State, address.PostalCode, address.Country))
            .SingleOrDefaultAsync(cancellationToken);
        return new StaffOrderDto(order.Id, order.OrderNumber, order.ShopId, order.Status, OrderVersion.Of(order.Version), order.Subtotal, order.TotalAmount,
            order.Currency, order.CreatedAtUtc, order.UpdatedAtUtc, items, history, shopName, order.TaxAmount, order.DiscountAmount, order.DeliveryFee,
            order.ReservationExpiresAtUtc, delivery);
    }

    /// <remarks>Three queries whatever the page size: the count, the page, and one grouped count of the page's order lines.</remarks>
    public async Task<(IReadOnlyList<StaffOrderListItemDto> Items, int TotalCount)> ListAsync(StaffOrderListQuery query, Guid? shopId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var orders = Matching(query.Filter, shopId);
        if (query.Filter.Statuses.Count > 0)
        {
            var statuses = query.Filter.Statuses.ToArray();
            orders = orders.Where(order => statuses.Contains(order.Status));
        }
        var totalCount = await orders.CountAsync(cancellationToken);
        if (totalCount <= query.Skip) return ([], totalCount);

        var rows = await (from order in orders
                          join shop in dbContext.PoojaShops.AsNoTracking() on order.ShopId equals shop.Id
                          orderby order.CreatedAtUtc descending, order.Id descending
                          select new { order.Id, order.OrderNumber, order.ShopId, ShopName = shop.Name, order.Status, order.TotalAmount, order.Currency, order.CreatedAtUtc, order.ReservationExpiresAtUtc })
            .Skip(query.Skip).Take(query.PageSize).ToListAsync(cancellationToken);
        var ids = rows.Select(row => row.Id).ToArray();
        var lines = await dbContext.OrderItems.AsNoTracking().Where(item => ids.Contains(item.OrderId)).GroupBy(item => item.OrderId)
            .Select(group => new { OrderId = group.Key, Count = group.Count() }).ToDictionaryAsync(group => group.OrderId, group => group.Count, cancellationToken);
        return (rows.Select(row => new StaffOrderListItemDto(row.Id, row.OrderNumber, row.ShopId, row.ShopName, row.Status, row.TotalAmount, row.Currency,
            lines.GetValueOrDefault(row.Id), row.CreatedAtUtc, row.ReservationExpiresAtUtc)).ToArray(), totalCount);
    }

    public async Task<IReadOnlyDictionary<OrderStatus, int>> CountByStatusAsync(StaffOrderFilter filter, Guid? shopId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return await Matching(filter, shopId).GroupBy(order => order.Status).Select(group => new { Status = group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.Status, group => group.Count, cancellationToken);
    }

    private IQueryable<OrderRecord> InShop(Guid? shopId)
    {
        var orders = dbContext.Orders.AsNoTracking();
        return shopId is { } id ? orders.Where(order => order.ShopId == id) : orders;
    }

    /// <summary>Everything of the filter except its statuses and its shop: the shop that may be read is decided by the caller.</summary>
    private IQueryable<OrderRecord> Matching(StaffOrderFilter filter, Guid? shopId)
    {
        var orders = InShop(shopId);
        if (filter.Search is { } search) orders = orders.Where(order => order.OrderNumber.Contains(search));
        if (filter.From is { } from) orders = orders.Where(order => order.CreatedAtUtc >= from);
        if (filter.To is { } to) orders = orders.Where(order => order.CreatedAtUtc < to);
        return orders;
    }

    public async Task<(bool Exists, Guid? OwnerUserId)> GetShopOwnerAsync(Guid shopId, CancellationToken cancellationToken)
    {
        var shop = await dbContext.PoojaShops.AsNoTracking().Where(row => row.Id == shopId).Select(row => new { row.OwnerUserId }).SingleOrDefaultAsync(cancellationToken);
        return shop is null ? (false, null) : (true, shop.OwnerUserId);
    }
}
