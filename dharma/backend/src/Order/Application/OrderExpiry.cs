using Dharma.Order.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Order.Application;

/// <summary>Why the system closes a pending order.</summary>
internal enum OrderExpiryCause
{
    /// <summary>It was not confirmed in time.</summary>
    DeadlinePassed,
    /// <summary>Its shop was deactivated, so nobody can confirm it.</summary>
    ShopInactive
}

/// <summary>
/// How the system closes a pending order (doc 28-B §8.1, §8.4, §8.5). A late confirmation and the expiry worker both come here, so they cannot
/// decide or record an expiry differently. It works in the caller's transaction, on the order and shop locked there.
/// </summary>
internal static class OrderExpiry
{
    /// <summary>How long stock is held for an order that nobody confirms.</summary>
    public static readonly TimeSpan ReservationWindow = TimeSpan.FromHours(24);

    /// <summary>The deadline that checkout stores with a new order.</summary>
    public static DateTimeOffset DeadlineFor(DateTimeOffset createdAtUtc) => createdAtUtc + ReservationWindow;

    /// <summary>From the exact moment of the deadline. Orders from before reservations existed have none and never expire.</summary>
    public static bool IsDue(LockedOrder order, DateTimeOffset now) =>
        order.Status == OrderStatus.Pending && order.ReservationExpiresAtUtc is { } deadline && now >= deadline;

    /// <summary>Null: the order stays as it is. If both causes apply, the deadline counts.</summary>
    public static OrderExpiryCause? CauseOf(LockedOrder order, LockedOrderShop shop, DateTimeOffset now)
    {
        if (order.ShopId != shop.Id) throw new ArgumentException("This is not the shop of the order.", nameof(shop));
        if (IsDue(order, now)) return OrderExpiryCause.DeadlinePassed;
        return order is { Status: OrderStatus.Pending, ReservationExpiresAtUtc: not null } && !shop.IsActive ? OrderExpiryCause.ShopInactive : null;
    }

    /// <summary>
    /// Cancels the order as the system and releases its stock, with history and action but no audit. The request key is unique per order and
    /// cause, and the stock can be settled only once whatever the cause.
    /// </summary>
    public static async Task CloseAsync(LockedOrder order, OrderExpiryCause cause, DateTimeOffset now, string correlationId, IOrderActionStore store, IOrderInventory stock, CancellationToken cancellationToken)
    {
        var (key, reason, release) = cause switch
        {
            OrderExpiryCause.DeadlinePassed => (OrderActionRequestKey.SystemExpire, OrderCancellationRules.ReservationExpired, OrderStockReleaseReason.ReservationExpired),
            OrderExpiryCause.ShopInactive => (OrderActionRequestKey.SystemShopInactive, OrderCancellationRules.ShopInactive, OrderStockReleaseReason.OrderCancelled),
            _ => throw new ArgumentOutOfRangeException(nameof(cause), cause, "Unknown cause.")
        };
        var change = new OrderStatusChange(order.Id, order.Status, OrderStatus.Cancelled, checked(order.Version + 1), EntityVersion.Next(order.UpdatedAtUtc, now), Guid.NewGuid(),
            OrderActionCodes.HistoryActorOf(OrderActorType.System), reason);
        await stock.ReleaseAsync(new OrderStockContext(order.Id, order.ShopId, new OrderStockActor(OrderStockActorType.System, null), correlationId, change.UpdatedAtUtc), release, cancellationToken);
        store.Stage(change, new RecordedOrderAction(Guid.NewGuid(), order.Id, OrderAction.Expire, key, OrderActionFingerprint.Of(OrderAction.Expire, order.Id),
            OrderActorType.System, null, order.Status, change.ToStatus, change.Version, change.HistoryId, reason, null, correlationId, change.UpdatedAtUtc));
    }
}
