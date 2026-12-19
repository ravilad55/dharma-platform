namespace Dharma.PoojaSamagri.Domain;

/// <summary>
/// The stock of one configured product: <c>0 ≤ reserved ≤ on hand</c>, always. A product without inventory has no balance
/// (null), because its stock is unknown and not 0.
/// </summary>
public readonly record struct StockBalance
{
    public StockBalance(int onHand, int reserved)
    {
        if (reserved < 0 || onHand < reserved)
            throw new ArgumentOutOfRangeException(nameof(reserved), reserved, $"Reserved must be between 0 and the {onHand} units on hand.");
        OnHand = onHand;
        Reserved = reserved;
    }

    public int OnHand { get; }
    public int Reserved { get; }
    /// <summary>Calculated, never stored.</summary>
    public int Available => OnHand - Reserved;
}

/// <summary>One ledger entry to be written together with the new balance.</summary>
/// <param name="Type">The kind of movement.</param>
/// <param name="ReasonCode">One of <see cref="InventoryReasons"/>; null for opening stock and receipts.</param>
/// <param name="Before">The balance before. Opening stock starts from nothing.</param>
/// <param name="After">The new balance. Staff entries never change the reserved units; entries of orders always do.</param>
public sealed record StockChange(InventoryMovementType Type, string? ReasonCode, StockBalance Before, StockBalance After)
{
    public int OnHandDelta => After.OnHand - Before.OnHand;
    public int ReservedDelta => After.Reserved - Before.Reserved;

    /// <summary>
    /// Whether a person has to explain the change: for the reasons "other" and "entry error", for every difference found
    /// by a count, and for everything an administrator changes in a partner's shop.
    /// </summary>
    public bool RequiresNote(bool byAdministratorInPartnerShop) =>
        byAdministratorInPartnerShop || ReasonCode is InventoryReasons.Other or InventoryReasons.EntryError or InventoryReasons.StockCount;
}

/// <summary>Why a valid request cannot be applied to the current stock.</summary>
public enum StockRefusal
{
    /// <summary>The product has no opening stock yet.</summary>
    NotConfigured = 1,
    /// <summary>Opening stock is entered only once.</summary>
    AlreadyConfigured = 2,
    /// <summary>Fewer units would be left than are reserved for orders.</summary>
    QuantityExceedsStock = 3,
    /// <summary>More than <see cref="InventoryRules.MaxQuantity"/> units would be on hand.</summary>
    AboveMaximum = 4
}

/// <summary>
/// The outcome of a stock operation: refused, or accepted with the movement to write. An accepted stock count without a
/// difference has no movement; no other accepted operation lacks one.
/// </summary>
public sealed record StockDecision
{
    private StockDecision(StockChange? change, StockRefusal? refusal)
    {
        Change = change;
        Refusal = refusal;
    }

    public StockChange? Change { get; }
    public StockRefusal? Refusal { get; }
    public bool IsAccepted => Refusal is null;

    internal static readonly StockDecision NoDifference = new(null, null);
    internal static StockDecision Accepted(StockChange change) => new(change, null);
    internal static StockDecision Refused(StockRefusal refusal) => new(null, refusal);
}

/// <summary>
/// What the five staff operations and the three movements of orders do to the stock of a product. Only calculates: the caller reads the balance under the
/// row lock and writes the result. Quantities and reasons must already have been validated (<see cref="InventoryRules"/>,
/// <see cref="InventoryReasons"/>); an invalid one is a programming error and throws.
/// </summary>
public static class InventoryStock
{
    public static StockDecision Open(StockBalance? current, int quantity)
    {
        Require(InventoryRules.IsValidOpeningQuantity(quantity), quantity);
        return current is null
            ? StockDecision.Accepted(new StockChange(InventoryMovementType.OpeningStock, null, default, new StockBalance(quantity, 0)))
            : StockDecision.Refused(StockRefusal.AlreadyConfigured);
    }

    public static StockDecision Receive(StockBalance? current, int quantity)
    {
        Require(InventoryRules.IsValidUnitCount(quantity), quantity);
        return Change(current, InventoryMovementType.Receipt, null, quantity);
    }

    public static StockDecision Adjust(StockBalance? current, int change, string reason)
    {
        Require(InventoryRules.IsValidAdjustment(change), change);
        Require(InventoryReasons.ForAdjustment(change), reason);
        return Change(current, InventoryMovementType.Adjustment, reason, change);
    }

    public static StockDecision WriteOff(StockBalance? current, InventoryMovementType type, int quantity, string reason)
    {
        Require(InventoryReasons.ForWriteOff(type), reason);
        Require(InventoryRules.IsValidUnitCount(quantity), quantity);
        return Change(current, type, reason, -quantity);
    }

    /// <summary>Sets the stock to the counted number. A difference becomes an adjustment; no difference is no movement.</summary>
    public static StockDecision Count(StockBalance? current, int countedQuantity)
    {
        Require(InventoryRules.IsValidCountedQuantity(countedQuantity), countedQuantity);
        if (current is not { } before) return StockDecision.Refused(StockRefusal.NotConfigured);
        return countedQuantity == before.OnHand
            ? StockDecision.NoDifference
            : Change(current, InventoryMovementType.Adjustment, InventoryReasons.StockCount, countedQuantity - before.OnHand);
    }

    /// <summary>Holds units for an order line. They stay on hand. Refused if fewer units are available.</summary>
    public static StockDecision Reserve(StockBalance? current, int quantity)
    {
        Require(InventoryRules.IsValidUnitCount(quantity), quantity);
        if (current is not { } before) return StockDecision.Refused(StockRefusal.NotConfigured);
        return quantity > before.Available
            ? StockDecision.Refused(StockRefusal.QuantityExceedsStock)
            : StockDecision.Accepted(new StockChange(InventoryMovementType.Reserved, null, before, new StockBalance(before.OnHand, before.Reserved + quantity)));
    }

    /// <summary>Makes the units of an order line available again. They were reserved, so nothing is refused: too few are an error.</summary>
    public static StockChange Release(StockBalance current, int quantity, string reason)
    {
        Require(InventoryRules.IsValidUnitCount(quantity) && quantity <= current.Reserved, quantity);
        Require(InventoryReasons.ForRelease, reason);
        return new StockChange(InventoryMovementType.Released, reason, current, new StockBalance(current.OnHand, current.Reserved - quantity));
    }

    /// <summary>The units of an order line leave the shop: fewer on hand and fewer reserved, so the available units stay the same.</summary>
    public static StockChange Dispatch(StockBalance current, int quantity)
    {
        Require(InventoryRules.IsValidUnitCount(quantity) && quantity <= current.Reserved, quantity);
        return new StockChange(InventoryMovementType.Dispatched, null, current, new StockBalance(current.OnHand - quantity, current.Reserved - quantity));
    }

    private static StockDecision Change(StockBalance? current, InventoryMovementType type, string? reason, int delta)
    {
        if (current is not { } before) return StockDecision.Refused(StockRefusal.NotConfigured);
        var onHand = (long)before.OnHand + delta;
        if (delta < 0 && onHand < before.Reserved) return StockDecision.Refused(StockRefusal.QuantityExceedsStock);
        if (delta > 0 && onHand > InventoryRules.MaxQuantity) return StockDecision.Refused(StockRefusal.AboveMaximum);
        return StockDecision.Accepted(new StockChange(type, reason, before, new StockBalance((int)onHand, before.Reserved)));
    }

    private static void Require(bool valid, int quantity)
    {
        if (!valid) throw new ArgumentOutOfRangeException(nameof(quantity), quantity, "The quantity was not validated.");
    }

    private static void Require(IReadOnlySet<string> allowed, string reason)
    {
        if (!allowed.Contains(reason)) throw new ArgumentException($"The reason '{reason}' does not fit this change.", nameof(reason));
    }
}
