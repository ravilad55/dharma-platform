namespace Dharma.SharedKernel.Abstractions;

/// <summary>Who causes a stock movement of an order.</summary>
public enum OrderStockActorType { Admin, Partner, Customer, System }

/// <param name="Type">The kind of actor.</param>
/// <param name="UserId">The signed-in user; null exactly for <see cref="OrderStockActorType.System"/>.</param>
public sealed record OrderStockActor(OrderStockActorType Type, Guid? UserId);

/// <param name="OrderId">The order; its row is locked by the caller.</param>
/// <param name="ShopId">The order's own shop; its row is locked by the caller, before the order.</param>
/// <param name="Actor">Recorded in the stock ledger.</param>
/// <param name="CorrelationId">Recorded in the stock ledger.</param>
/// <param name="OccurredAtUtc">The moment of the order action.</param>
public sealed record OrderStockContext(Guid OrderId, Guid ShopId, OrderStockActor Actor, string CorrelationId, DateTimeOffset OccurredAtUtc);

public sealed record OrderStockLine(Guid OrderItemId, Guid ProductId, int Quantity);

/// <summary>What the stock ledger says about an order as a whole (doc 28-B §4).</summary>
public enum OrderStockState
{
    /// <summary>The order has no reservation: it was placed before reservations existed.</summary>
    None,
    /// <summary>Every line is reserved and not settled.</summary>
    Held,
    Released,
    Dispatched
}

public enum OrderStockReleaseReason { OrderCancelled, ReservationExpired }

public enum OrderStockRefusal { Insufficient, NotConfigured }

/// <param name="ProductId">The product that cannot be reserved.</param>
/// <param name="Reason">Why.</param>
/// <param name="Available">Units on hand that no order holds; 0 for a product without inventory.</param>
public sealed record OrderStockRefusalLine(Guid ProductId, OrderStockRefusal Reason, int Available);

/// <param name="Refused">Every product that cannot be reserved. Empty: all lines were reserved. Otherwise nothing was.</param>
public sealed record ReserveResult(IReadOnlyList<OrderStockRefusalLine> Refused);

/// <param name="Lines">The order lines settled by this call; 0 if there was nothing to do.</param>
/// <param name="Units">Their units.</param>
public sealed record SettleResult(int Lines, int Units);

/// <summary>
/// The reservations, ledger entries and balances of an order contradict each other. Nothing was changed, and nothing is repaired
/// automatically. This is never a refusal that a person could resolve by trying again.
/// </summary>
public sealed class OrderStockCorruptException(string message) : Exception(message);

/// <summary>
/// The stock of orders, for the Order module (doc 28-B §7.2). Every method works inside the caller's open <c>READ COMMITTED</c>
/// transaction, in which the order's shop and then the order are already locked. Changes are only staged: the caller saves and commits
/// them together with the order, and repeats the whole transaction if necessary. No method begins, saves, commits, rolls back or repeats.
/// </summary>
/// <remarks>
/// <see cref="InvalidOperationException"/> and <see cref="ArgumentException"/> mean that the caller broke one of these rules,
/// <see cref="OrderStockCorruptException"/> that the stored data is contradictory.
/// </remarks>
public interface IOrderInventory
{
    /// <summary>Reserves all lines of an order without reservations, or none of them. <paramref name="lines"/> are all lines of the order.</summary>
    Task<ReserveResult> ReserveAsync(OrderStockContext context, IReadOnlyCollection<OrderStockLine> lines, CancellationToken cancellationToken);

    /// <summary>The state of the order, including what this transaction has staged.</summary>
    Task<OrderStockState> GetStateAsync(Guid orderId, CancellationToken cancellationToken);

    /// <summary>Makes the held units available again. Does nothing for an order without reservations or already released; a dispatched order is an error.</summary>
    Task<SettleResult> ReleaseAsync(OrderStockContext context, OrderStockReleaseReason reason, CancellationToken cancellationToken);

    /// <summary>Takes the held units out of stock. Every state but <see cref="OrderStockState.Held"/> is an error, so a second dispatch is too.</summary>
    Task<SettleResult> DispatchAsync(OrderStockContext context, CancellationToken cancellationToken);
}
