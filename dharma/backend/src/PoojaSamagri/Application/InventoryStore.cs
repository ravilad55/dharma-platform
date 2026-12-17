using Dharma.PoojaSamagri.Domain;

namespace Dharma.PoojaSamagri.Application;

/// <summary>A shop whose row is locked (shared), so that its owner cannot change until the transaction ends.</summary>
public sealed record LockedShop(Guid Id, Guid? OwnerUserId, ShopOperatedBy OperatedBy, bool IsActive);

/// <summary>A product's inventory record, read while its row is locked.</summary>
/// <param name="Balance">On hand and reserved.</param>
/// <param name="LastMovementNumber">Number of the latest movement.</param>
/// <param name="VersionUtc">The version that clients send in <c>If-Match</c>, see <c>EntityVersion</c>.</param>
public sealed record LockedInventory(StockBalance Balance, int LastMovementNumber, DateTimeOffset VersionUtc);

/// <summary>One row of the stock ledger, as a staff operation writes it: reserved units never change.</summary>
public sealed record InventoryMovementEntry(
    Guid Id,
    Guid ProductId,
    Guid ShopId,
    int Number,
    InventoryMovementType Type,
    string? ReasonCode,
    int OnHandBefore,
    int OnHandAfter,
    int Reserved,
    string? ReferenceNumber,
    string? Note,
    InventoryActorType ActorType,
    Guid? ActorUserId,
    string RequestKey,
    string RequestFingerprint,
    string CorrelationId,
    DateTimeOffset OccurredAtUtc)
{
    public int OnHandDelta => OnHandAfter - OnHandBefore;
}

/// <summary>One recorded stock count. <see cref="MovementId"/> is null exactly when there was no difference.</summary>
public sealed record InventoryStockCountEntry(
    Guid Id,
    Guid ProductId,
    Guid ShopId,
    Guid? MovementId,
    int ExpectedQuantity,
    int CountedQuantity,
    int Reserved,
    DateTimeOffset ResultVersionUtc,
    string? Note,
    InventoryActorType ActorType,
    Guid ActorUserId,
    string RequestKey,
    string RequestFingerprint,
    string CorrelationId,
    DateTimeOffset OccurredAtUtc);

/// <summary>What one request saved: a movement, a stock count, or a count with its movement.</summary>
public sealed record InventoryRecording(InventoryMovementEntry? Movement, InventoryStockCountEntry? Count);

/// <summary>The new balance. <see cref="Configuration"/> is set exactly when the inventory record is created.</summary>
internal sealed record InventoryBalanceUpdate(Guid ProductId, StockBalance Balance, int LastMovementNumber, DateTimeOffset VersionUtc, InventoryConfiguration? Configuration);

/// <summary>What a person chooses when the inventory record is created.</summary>
public sealed record InventoryConfiguration(InventoryUnit Unit, int? LowStockThreshold);

/// <summary>
/// The inventory tables inside one transaction. Every method needs an open <c>READ COMMITTED</c> transaction in the same
/// dependency-injection scope. <see cref="InventoryTransactionRunner"/> calls them in the one allowed lock order:
/// shop, then inventory record.
/// <para>
/// Internal, and used only by the runner: other projects cannot see it, and an architecture test covers this one. New operations
/// call <see cref="InventoryTransactionRunner.RunAsync"/>.
/// </para>
/// </summary>
internal interface IInventoryStore
{
    /// <summary>Locks the shop row (<c>FOR SHARE</c>). Null if there is no such shop.</summary>
    Task<LockedShop?> LockShopAsync(Guid shopId, CancellationToken cancellationToken);

    /// <summary>The shop of a product, which never changes. Null if there is no such product.</summary>
    Task<Guid?> GetProductShopAsync(Guid productId, CancellationToken cancellationToken);

    /// <summary>Locks the inventory record (<c>FOR UPDATE</c>). Null if the product has none yet; then nothing is locked.</summary>
    Task<LockedInventory?> LockInventoryAsync(Guid productId, CancellationToken cancellationToken);

    /// <summary>
    /// What an earlier request with this key saved, or null. A stock count is looked up among the counts and never in the
    /// ledger, because a count without a difference has no movement.
    /// </summary>
    Task<InventoryRecording?> FindRecordingAsync(Guid productId, InventoryOperation operation, string requestKey, CancellationToken cancellationToken);

    /// <summary>
    /// Adds the changes to the transaction. <paramref name="balance"/> is null when the stock stays as it is.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The shop and the inventory record were not locked in this transaction; balance, movement and count do not belong
    /// together or do not continue the locked balance; or the success audit record was not staged before.
    /// </exception>
    void Stage(InventoryBalanceUpdate? balance, InventoryRecording recording);
}
