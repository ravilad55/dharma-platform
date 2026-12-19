namespace Dharma.PoojaSamagri.Domain;

/// <summary>
/// Why a person changed stock. Stored in <c>inventory_movements.ReasonCode</c> and sent by clients in the same spelling.
/// Opening stock, receipts, reservations and dispatches have no reason. Which reasons fit depends on the type and the direction of the change.
/// </summary>
public static class InventoryReasons
{
    public const string Found = "found";
    public const string Lost = "lost";
    public const string ReturnedToSupplier = "returned_to_supplier";
    public const string EntryError = "entry_error";
    public const string Other = "other";
    /// <summary>The difference found by a stock count. Nobody chooses it: only a count records it.</summary>
    public const string StockCount = "stock_count";

    public const string Damaged = "damaged";
    public const string Broken = "broken";
    public const string Contaminated = "contaminated";

    public const string Wilted = "wilted";
    public const string Spoiled = "spoiled";
    public const string UnsoldDiscarded = "unsold_discarded";

    /// <summary>Why the units of an order were released. Nobody chooses these two: they follow from the order.</summary>
    public const string OrderCancelled = "order_cancelled";
    public const string ReservationExpired = "reservation_expired";

    private static readonly IReadOnlySet<string> Increase = Set(Found, EntryError, Other);
    private static readonly IReadOnlySet<string> Decrease = Set(Lost, ReturnedToSupplier, EntryError, Other);
    private static readonly IReadOnlySet<string> Damage = Set(Damaged, Broken, Contaminated);
    private static readonly IReadOnlySet<string> Wastage = Set(Wilted, Spoiled, UnsoldDiscarded);

    /// <summary>The reasons of a <see cref="InventoryMovementType.Released"/> movement.</summary>
    public static IReadOnlySet<string> ForRelease { get; } = Set(OrderCancelled, ReservationExpired);

    /// <summary>The reasons a person may choose for an adjustment that adds (change above 0) or removes units.</summary>
    public static IReadOnlySet<string> ForAdjustment(int change) => change switch
    {
        > 0 => Increase,
        < 0 => Decrease,
        _ => throw new ArgumentOutOfRangeException(nameof(change), change, "An adjustment changes the stock.")
    };

    /// <summary>The reasons a person may choose for a write-off, which is either damage or wastage.</summary>
    public static IReadOnlySet<string> ForWriteOff(InventoryMovementType type) => type switch
    {
        InventoryMovementType.Damage => Damage,
        InventoryMovementType.Wastage => Wastage,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "A write-off is damage or wastage.")
    };

    /// <summary>Reads a reason that a client sent, ignoring case and surrounding spaces. False if it is missing or not in <paramref name="allowed"/>.</summary>
    public static bool TryParse(string? value, IReadOnlySet<string> allowed, out string reason)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        reason = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (allowed.Contains(reason)) return true;
        reason = string.Empty;
        return false;
    }

    private static HashSet<string> Set(params string[] reasons) => new(reasons, StringComparer.Ordinal);
}
