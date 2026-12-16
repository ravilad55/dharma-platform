namespace Dharma.PoojaSamagri.Domain;

/// <summary>
/// The unit a product is counted and sold in (decision B8): one sold unit is one inventory unit, and nothing is
/// converted. Stored as its name in <c>inventory_items.Unit</c>. There is deliberately no member with the value 0:
/// a unit that nobody chose is invalid instead of silently being a piece.
/// </summary>
public enum InventoryUnit
{
    /// <summary>One single item, e.g. one brass lamp.</summary>
    Piece = 1,
    /// <summary>One closed sales pack, whatever it contains, e.g. "Kumkum 100 g" or a set of two diyas.</summary>
    Pack = 2
}

/// <summary>API codes for <see cref="InventoryUnit"/>: <c>piece</c> and <c>pack</c>.</summary>
public static class InventoryUnitCodes
{
    public const string Piece = "piece";
    public const string Pack = "pack";

    public static string Of(InventoryUnit unit) => unit switch
    {
        InventoryUnit.Piece => Piece,
        InventoryUnit.Pack => Pack,
        _ => throw new ArgumentOutOfRangeException(nameof(unit), unit, "The inventory unit must be a piece or a pack.")
    };

    public static bool TryParse(string? value, out InventoryUnit unit)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case Piece: unit = InventoryUnit.Piece; return true;
            case Pack: unit = InventoryUnit.Pack; return true;
            default: unit = default; return false;
        }
    }
}
