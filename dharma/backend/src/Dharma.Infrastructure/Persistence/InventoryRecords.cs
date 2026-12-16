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
}
