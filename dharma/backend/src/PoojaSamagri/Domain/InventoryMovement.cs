namespace Dharma.PoojaSamagri.Domain;

/// <summary>
/// Why stock changed. Stored as its name in <c>inventory_movements.Type</c>: the entries staff make, and those of orders. The types for
/// batches, shortages and returns are added with the steps that write them.
/// </summary>
public enum InventoryMovementType
{
    OpeningStock = 1,
    Receipt = 2,
    Adjustment = 3,
    Damage = 4,
    Wastage = 5,
    /// <summary>Units held for an order line (doc 28-B §6.1). Written only for orders, like the next two.</summary>
    Reserved = 6,
    /// <summary>Units of an order line that are available again: the order was cancelled or expired.</summary>
    Released = 7,
    /// <summary>Units of an order line that left the shop. Ends the reservation and lowers the units on hand.</summary>
    Dispatched = 8
}

/// <summary>Who changed the stock. Stored as its name in <c>inventory_movements.ActorType</c>.</summary>
public enum InventoryActorType
{
    Admin = 1,
    Partner = 2,
    Customer = 3,
    System = 4
}

/// <summary>API codes for <see cref="InventoryMovementType"/>.</summary>
public static class InventoryMovementTypeCodes
{
    /// <summary>What the history answers for a stored type this version does not know. Never accepted as a filter.</summary>
    public const string Unknown = "unknown";

    private static readonly Dictionary<string, InventoryMovementType> ByName =
        Enum.GetValues<InventoryMovementType>().ToDictionary(type => type.ToString(), StringComparer.OrdinalIgnoreCase);

    /// <summary>The type stored under this name, or null for one that a later version wrote.</summary>
    public static InventoryMovementType? FromStored(string? name) => name is not null && ByName.TryGetValue(name, out var type) ? type : null;

    /// <summary>True for the two entries that only hold or free units of an order; the history hides them unless they are asked for (doc 28-B D4).</summary>
    public static bool IsReservationOnly(InventoryMovementType type) => type is InventoryMovementType.Reserved or InventoryMovementType.Released;

    public static string Of(InventoryMovementType type) => type switch
    {
        InventoryMovementType.OpeningStock => "opening_stock",
        InventoryMovementType.Receipt => "receipt",
        InventoryMovementType.Adjustment => "adjustment",
        InventoryMovementType.Damage => "damage",
        InventoryMovementType.Wastage => "wastage",
        InventoryMovementType.Reserved => "reserved",
        InventoryMovementType.Released => "released",
        InventoryMovementType.Dispatched => "dispatched",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown movement type.")
    };
}

/// <summary>API codes for <see cref="InventoryActorType"/>.</summary>
public static class InventoryActorTypeCodes
{
    /// <summary>What the history answers for a stored actor type this version does not know.</summary>
    public const string Unknown = "unknown";

    private static readonly Dictionary<string, InventoryActorType> ByName =
        Enum.GetValues<InventoryActorType>().ToDictionary(type => type.ToString(), StringComparer.OrdinalIgnoreCase);

    /// <summary>The actor type stored under this name, or null for one that a later version wrote.</summary>
    public static InventoryActorType? FromStored(string? name) => name is not null && ByName.TryGetValue(name, out var type) ? type : null;

    /// <summary>Only staff may be named in the history. Customers, the system and actors this version does not know never are.</summary>
    public static bool MayBeNamed(InventoryActorType? type) => type is InventoryActorType.Admin or InventoryActorType.Partner;

    public static string Of(InventoryActorType type) => type switch
    {
        InventoryActorType.Admin => "admin",
        InventoryActorType.Partner => "partner",
        InventoryActorType.Customer => "customer",
        InventoryActorType.System => "system",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown actor type.")
    };
}
