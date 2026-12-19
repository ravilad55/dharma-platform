namespace Dharma.PoojaSamagri.Domain;

/// <summary>Quantity rules and field limits of the inventory, shared by validation and the database mapping.</summary>
public static class InventoryRules
{
    /// <summary>The most units one entry may contain, and the most a product may have on hand.</summary>
    public const int MaxQuantity = 1_000_000;

    public const string WholeNumberMessage = "Enter a whole number of pieces or packs.";

    public const int UnitMaxLength = 10;
    public const int MovementTypeMaxLength = 30;
    public const int ReasonCodeMaxLength = 50;
    public const int ReferenceNumberMaxLength = 100;
    public const int NoteMaxLength = 500;
    public const int ActorTypeMaxLength = 20;
    /// <summary>The column size. A client's key is stored as a hash of 71 characters, see <see cref="InventoryRequestKey"/>.</summary>
    public const int RequestKeyMaxLength = 120;
    public const int RequestFingerprintMaxLength = 64;
    public const int CorrelationIdMaxLength = 128;

    public const string ItemQuantitiesConstraint = "CK_inventory_items_Quantities";
    public const string ItemThresholdConstraint = "CK_inventory_items_LowStockThreshold";
    public const string ItemUnitConstraint = "CK_inventory_items_Unit";
    public const string MovementArithmeticConstraint = "CK_inventory_movements_OnHandArithmetic";
    public const string MovementQuantitiesConstraint = "CK_inventory_movements_Quantities";
    public const string MovementNotEmptyConstraint = "CK_inventory_movements_NotEmpty";
    public const string MovementOrderStockConstraint = "CK_inventory_movements_order_stock";
    public const string ReservationQuantityConstraint = "CK_inventory_reservations_quantity";
    public const string StockCountQuantitiesConstraint = "CK_inventory_stock_counts_Quantities";
    public const string StockCountMovementConstraint = "CK_inventory_stock_counts_MovementOnlyForDifference";

    /// <summary>
    /// Converts a number to whole units. A fraction or a number beyond ±<see cref="MaxQuantity"/> is refused and never
    /// rounded. This has to happen before the value reaches the database: MySQL rounds 2.5 when it writes it to an
    /// <c>int</c> column instead of refusing it.
    /// </summary>
    public static bool TryGetWholeQuantity(decimal value, out int quantity)
    {
        quantity = 0;
        if (value != decimal.Truncate(value) || value is < -MaxQuantity or > MaxQuantity) return false;
        quantity = (int)value;
        return true;
    }

    /// <summary>Opening stock: 0 is allowed, because a person may deliberately start with nothing.</summary>
    public static bool IsValidOpeningQuantity(int quantity) => quantity is >= 0 and <= MaxQuantity;

    /// <summary>Units received or written off: at least one.</summary>
    public static bool IsValidUnitCount(int quantity) => quantity is >= 1 and <= MaxQuantity;

    /// <summary>A stock count: 0 is allowed, because the shelf may be empty.</summary>
    public static bool IsValidCountedQuantity(int quantity) => quantity is >= 0 and <= MaxQuantity;

    /// <summary>The signed change of an adjustment: up or down, but not 0.</summary>
    public static bool IsValidAdjustment(int change) => change != 0 && change is >= -MaxQuantity and <= MaxQuantity;

    /// <summary>The low-stock threshold is optional; null means no warning.</summary>
    public static bool IsValidLowStockThreshold(int? threshold) => threshold is null or >= 0;

    /// <summary>
    /// The unit can be corrected only while the opening stock is the product's only movement and nobody has counted the
    /// product. Later it is fixed, because the older quantities would change their meaning. A count without a difference
    /// writes no movement, so it has to be asked for separately (decision T17).
    /// </summary>
    public static bool CanChangeUnit(int lastMovementNumber, bool hasStockCount) => lastMovementNumber <= 1 && !hasStockCount;
}
