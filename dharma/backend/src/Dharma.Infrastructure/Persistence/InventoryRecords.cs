using Dharma.PoojaSamagri.Domain;

namespace Dharma.Infrastructure.Persistence;

/// <summary>
/// A row of <c>inventory_items</c>: the current balance of one product. A product without a row is "not configured";
/// its stock is unknown, not 0. The shop is the product's shop, so it is not repeated here.
/// </summary>
public sealed class InventoryItemRecord
{
    public Guid ProductId { get; set; }
    public int OnHandQuantity { get; set; }
    public int ReservedQuantity { get; set; }
    public InventoryUnit Unit { get; set; }
    public int? LowStockThreshold { get; set; }
    /// <summary>Number of the product's latest movement.</summary>
    public int LastMovementNumber { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>
/// A row of <c>inventory_movements</c>, the stock ledger. Append-only: <see cref="DharmaDbContext"/> refuses to update
/// or delete these rows, and a mistake is corrected by a new movement.
/// </summary>
public sealed class InventoryMovementRecord
{
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    /// <summary>1, 2, 3 … per product, so a missing number reveals a deleted row.</summary>
    public int MovementNumber { get; set; }
    /// <summary>Copy of the product's shop, for the history of a shop.</summary>
    public Guid ShopId { get; set; }
    public InventoryMovementType Type { get; set; }
    public string? ReasonCode { get; set; }
    public int OnHandBefore { get; set; }
    public int OnHandDelta { get; set; }
    public int OnHandAfter { get; set; }
    public int ReservedDelta { get; set; }
    public int ReservedAfter { get; set; }
    /// <summary>Supplier bill or delivery note.</summary>
    public string? ReferenceNumber { get; set; }
    public string? Note { get; set; }
    public InventoryActorType ActorType { get; set; }
    /// <summary>Null for <see cref="InventoryActorType.System"/>. No foreign key, as in the audit trail.</summary>
    public Guid? ActorUserId { get; set; }
    /// <summary>With <see cref="RequestLine"/>, identifies the request, so that it cannot be applied twice.</summary>
    public string RequestKey { get; set; } = string.Empty;
    public int RequestLine { get; set; }
    public string RequestFingerprint { get; set; } = string.Empty;
    public string CorrelationId { get; set; } = string.Empty;
    public DateTimeOffset OccurredAtUtc { get; set; }
    /// <summary>The order, exactly for <c>Reserved</c>, <c>Released</c> and <c>Dispatched</c>.</summary>
    public Guid? OrderId { get; set; }
    /// <summary>The quantity of the order's reservation, set together with <see cref="OrderId"/>. Part of the foreign key, so a movement cannot have another quantity.</summary>
    public int? OrderQuantity { get; set; }
    /// <summary>
    /// Calculated by MySQL: 1 for <c>Reserved</c>, 2 for <c>Released</c> and <c>Dispatched</c>, otherwise null. Unique with the order and
    /// the product, so a reservation is either released or dispatched, once (doc 28-B §5).
    /// </summary>
    public int? OrderStockPhase { get; private set; }
}

/// <summary>
/// A row of <c>inventory_reservations</c>: the units one order line holds. Never changed and never deleted. Whether they are still held
/// follows from the ledger: there is a <c>Reserved</c> movement and neither a <c>Released</c> nor a <c>Dispatched</c> one (doc 28-B §4).
/// </summary>
public sealed class InventoryReservationRecord
{
    public Guid OrderItemId { get; set; }
    public Guid OrderId { get; set; }
    public Guid ProductId { get; set; }
    /// <summary>The ordered quantity; the foreign key to the order line compares it.</summary>
    public int Quantity { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

/// <summary>
/// A row of <c>inventory_stock_counts</c>: one successful stock count, also when it found no difference. Keeps the request
/// key of every count, because a count without a difference writes no movement that could keep it. Append-only, like the
/// ledger: a wrong count is corrected by counting again.
/// </summary>
public sealed class InventoryStockCountRecord
{
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    /// <summary>Copy of the product's shop, for the history of a shop.</summary>
    public Guid ShopId { get; set; }
    /// <summary>The adjustment that corrected the stock. Null exactly when the count found no difference.</summary>
    public Guid? MovementId { get; set; }
    /// <summary>Units on hand according to the system when the count was recorded.</summary>
    public int ExpectedQuantity { get; set; }
    public int CountedQuantity { get; set; }
    /// <summary>Units reserved for orders at that moment. A count never changes them.</summary>
    public int ReservedQuantity { get; set; }
    /// <summary>Version of the inventory record after the count, so that a repeated request gets the first answer again.</summary>
    public DateTimeOffset ResultVersionUtc { get; set; }
    public string? Note { get; set; }
    public InventoryActorType ActorType { get; set; }
    /// <summary>Required, unlike in the ledger: only people count. No foreign key, as in the audit trail.</summary>
    public Guid ActorUserId { get; set; }
    public string RequestKey { get; set; } = string.Empty;
    public string RequestFingerprint { get; set; } = string.Empty;
    public string CorrelationId { get; set; } = string.Empty;
    public DateTimeOffset OccurredAtUtc { get; set; }
}
