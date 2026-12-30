using Dharma.Restaurant.Domain;

namespace Dharma.Restaurant.Application;

/// <summary>The part of a received order that its outlet works with. Dishes, amounts and address are not in it, because nothing here can change them.</summary>
/// <param name="ReceivedAt">When it reached the outlet.</param>
/// <param name="AcceptBefore">Too late from this moment on.</param>
/// <param name="EndReason">A code of <see cref="FoodOrderEnd"/>, or of a payment review.</param>
/// <param name="NeedsReview">Whether somebody must look at the money.</param>
internal sealed record FoodOrderProgress(
    Guid OrderId, string Reference, Guid CustomerId, Guid BusinessId, Guid OutletId, FulfilmentType Fulfilment, FoodOrderStatus Status, FoodPaymentMethod Method, FoodPaymentStatus PaymentStatus,
    DateTimeOffset ReceivedAt, DateTimeOffset AcceptBefore, DateTimeOffset? EndedAt, string? EndReason, bool NeedsReview, long Version);

/// <param name="Statuses">Empty: all of them.</param>
/// <param name="Reference">Or its beginning.</param>
/// <param name="From">Received at this moment or later.</param>
/// <param name="To">Received before.</param>
/// <param name="OldestFirst">For work that is waiting. Otherwise the newest first.</param>
internal sealed record FoodOrderFilter(
    Guid? BusinessId, IReadOnlyCollection<Guid>? Outlets, IReadOnlyCollection<FoodOrderStatus> Statuses, FulfilmentType? Fulfilment, FoodPaymentMethod? Method, string? Reference, DateTimeOffset? From,
    DateTimeOffset? To, bool OldestFirst, int Skip, int Take);

/// <param name="Units">Of all dishes.</param>
internal sealed record FoodOrderRow(FoodOrderProgress Order, string OutletName, int Units, long TotalMinor, string? CustomerName);

/// <summary>A dish as the kitchen needs it: no price.</summary>
internal sealed record KitchenLine(string Name, string? SizeName, int Quantity, IReadOnlyList<(string Group, string Name)> AddOns);

/// <summary>The food orders after they have reached the outlet. An order that waits for its payment, or never got one, does not exist here.</summary>
internal interface IFoodPartnerOrderStore
{
    Task<FoodOrderProgress?> FindAsync(Guid orderId, CancellationToken cancellationToken);
    /// <summary>With a lock on the order. Every other lock of the transaction comes before it.</summary>
    Task<FoodOrderProgress?> LockAsync(Guid orderId, CancellationToken cancellationToken);
    /// <summary>The newest one.</summary>
    Task<StoredFoodOrderEvent> GetLastEventAsync(Guid orderId, CancellationToken cancellationToken);
    /// <summary>The new state of the locked order, together with its event and the notice for whoever must know.</summary>
    Task StageAsync(FoodOrderProgress order, FoodOrderActor actor, string? reason, string? note, string correlationId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<(IReadOnlyList<FoodOrderRow> Orders, int Total)> ListAsync(FoodOrderFilter filter, CancellationToken cancellationToken);
    /// <summary>How many there are in each state. The states, order and page of the filter do not count.</summary>
    Task<IReadOnlyDictionary<FoodOrderStatus, int>> CountAsync(FoodOrderFilter filter, CancellationToken cancellationToken);
    /// <summary>
    /// How many orders of the business, or of one outlet, have not ended. Also those that wait for their payment. Only certain while the business or the outlet is locked for a change:
    /// a new order needs a shared lock on both, and an order that has ended never opens again.
    /// </summary>
    Task<int> CountNotOverAsync(Guid businessId, Guid? outletId, CancellationToken cancellationToken);
    /// <summary>By position.</summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<KitchenLine>>> GetKitchenLinesAsync(IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken);
    /// <summary>Orders that nobody has accepted in time, the oldest first.</summary>
    Task<IReadOnlyList<Guid>> FindOverdueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);
}
