using Dharma.Order.Domain;

namespace Dharma.Order.Application;

/// <summary>The shop of an order, read while its row is locked (shared).</summary>
public sealed record LockedOrderShop(Guid Id, Guid? OwnerUserId, bool IsActive);

/// <summary>An order, read while its row is locked (exclusive).</summary>
public sealed record LockedOrder(Guid Id, string OrderNumber, Guid CustomerId, Guid ShopId, OrderStatus Status, long Version, DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? ReservationExpiresAtUtc);

/// <summary>One row of <c>order_action_requests</c>: an accepted order action, with or without a status change.</summary>
public sealed record RecordedOrderAction(
    Guid Id,
    Guid OrderId,
    OrderAction Action,
    string RequestKey,
    string RequestFingerprint,
    OrderActorType ActorType,
    Guid? ActorUserId,
    OrderStatus FromStatus,
    OrderStatus ToStatus,
    long ResultVersion,
    Guid? StatusHistoryId,
    string? ReasonCode,
    string? Note,
    string CorrelationId,
    DateTimeOffset OccurredAtUtc);

/// <summary>The status change of an order, and the history row that records it.</summary>
public sealed record OrderStatusChange(
    Guid OrderId,
    OrderStatus FromStatus,
    OrderStatus ToStatus,
    long Version,
    DateTimeOffset UpdatedAtUtc,
    Guid HistoryId,
    string Actor,
    string? Reason);

/// <summary>
/// Orders with MySQL row locks, for <see cref="OrderActionService"/> and <see cref="ReservationExpiryService"/> only. Every method needs the caller's open transaction.
/// Staged changes are saved by that transaction.
/// </summary>
public interface IOrderActionStore
{
    /// <summary>The shop of an order, without a lock: orders never change their shop. Null if the order does not exist.</summary>
    Task<Guid?> GetOrderShopAsync(Guid orderId, CancellationToken cancellationToken);

    /// <summary><c>SELECT … FOR SHARE</c> on the shop row. Null if there is no such shop.</summary>
    Task<LockedOrderShop?> LockShopAsync(Guid shopId, CancellationToken cancellationToken);

    /// <summary><c>SELECT … FOR UPDATE</c> on the order row. The order must not have been loaded before in this context.</summary>
    Task<LockedOrder?> LockOrderAsync(Guid orderId, CancellationToken cancellationToken);

    /// <summary>The same with <c>SKIP LOCKED</c>: null at once if another transaction holds the order, instead of waiting for it.</summary>
    Task<LockedOrder?> TryLockOrderAsync(Guid orderId, CancellationToken cancellationToken);

    /// <summary>The action recorded for this order and request key, if any.</summary>
    Task<RecordedOrderAction?> FindActionAsync(Guid orderId, string requestKey, CancellationToken cancellationToken);

    /// <summary>
    /// Stages the action and, if the status changed, the order and its history row. Only for an order locked in this transaction. A changed
    /// order has no reservation deadline any more, because only a <c>Pending</c> order has one.
    /// </summary>
    void Stage(OrderStatusChange? change, RecordedOrderAction action);
}

/// <summary>Reads orders for staff. No locks, no writes.</summary>
public interface IStaffOrderReadStore
{
    /// <summary>Null if the order does not exist, or belongs to another shop than <paramref name="shopId"/> (null: any shop).</summary>
    Task<StaffOrderDto?> GetAsync(Guid orderId, Guid? shopId, CancellationToken cancellationToken);

    /// <summary>One page and the number of all matches, in <paramref name="shopId"/> only (null: every shop). The shop of the filter is not looked at.</summary>
    Task<(IReadOnlyList<StaffOrderListItemDto> Items, int TotalCount)> ListAsync(StaffOrderListQuery query, Guid? shopId, CancellationToken cancellationToken);

    /// <summary>The number of matches per status, without statuses that have none. Neither the statuses nor the shop of the filter are looked at.</summary>
    Task<IReadOnlyDictionary<OrderStatus, int>> CountByStatusAsync(StaffOrderFilter filter, Guid? shopId, CancellationToken cancellationToken);

    /// <summary>Whether the shop exists, and its owner.</summary>
    Task<(bool Exists, Guid? OwnerUserId)> GetShopOwnerAsync(Guid shopId, CancellationToken cancellationToken);
}
