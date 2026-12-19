using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.PoojaSamagri.Application;

/// <summary>A ledger entry of an order, as far as the state of its reservations depends on it.</summary>
internal sealed record OrderStockMovement(Guid ProductId, Guid ShopId, InventoryMovementType Type, int Quantity);

/// <summary>The lines, reservations and ledger entries of an order, read under its lock, with those staged in this transaction.</summary>
internal sealed record OrderStockRecords(IReadOnlyList<OrderStockLine> Lines, IReadOnlyList<OrderStockLine> Reservations, IReadOnlyList<OrderStockMovement> Movements);

/// <summary>One line to save: its ledger entry with the balance that follows from it and, for <c>Reserved</c>, its reservation.</summary>
/// <param name="Line">The order line.</param>
/// <param name="Change">The change of the balance read under the lock.</param>
/// <param name="Number">The movement number: one more than the latest of the product.</param>
/// <param name="VersionUtc">The inventory version afterwards. It changes only with the units on hand.</param>
/// <param name="OccurredAtUtc">The time of the entry.</param>
/// <param name="RequestKey">From <see cref="InventoryOrderRequest"/>.</param>
/// <param name="Fingerprint">From <see cref="InventoryOrderRequest"/>.</param>
internal sealed record OrderStockEntry(OrderStockLine Line, StockChange Change, int Number, DateTimeOffset VersionUtc, DateTimeOffset OccurredAtUtc, string RequestKey, string Fingerprint);

/// <summary>
/// The inventory tables for orders, inside the caller's transaction. Internal, and used only by <see cref="OrderInventoryService"/>.
/// The staff operations keep their own store.
/// </summary>
internal interface IOrderInventoryStore
{
    /// <summary>
    /// The order's shop. Throws unless a <c>READ COMMITTED</c> transaction is open in which that shop and then the order were locked.
    /// </summary>
    Guid RequireOrderLocks(Guid orderId);

    Task<OrderStockRecords> GetRecordsAsync(Guid orderId, CancellationToken cancellationToken);

    /// <summary>The shop of each product. Products that do not exist are missing.</summary>
    Task<IReadOnlyDictionary<Guid, Guid>> GetProductShopsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken);

    /// <summary>Locks one inventory record (<c>FOR UPDATE</c>) and reads it. Null if the product has none. Products are locked in ascending order.</summary>
    Task<LockedInventory?> LockInventoryAsync(Guid productId, CancellationToken cancellationToken);

    /// <summary>
    /// Adds the entries to the transaction: reservations for <c>Reserved</c>, the ledger entries and the balances. All are checked before
    /// the first is added.
    /// </summary>
    void Stage(OrderStockContext context, IReadOnlyList<OrderStockEntry> entries);
}
