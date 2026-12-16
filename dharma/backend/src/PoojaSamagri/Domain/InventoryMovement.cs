namespace Dharma.PoojaSamagri.Domain;

/// <summary>
/// Why stock changed. Stored as its name in <c>inventory_movements.Type</c>. Only the entries staff make; the types for
/// batches, reservations, dispatch, shortages and returns are added with the steps that write them.
/// </summary>
public enum InventoryMovementType
{
    OpeningStock = 1,
    Receipt = 2,
    Adjustment = 3,
    Damage = 4,
    Wastage = 5
}

/// <summary>Who changed the stock. Stored as its name in <c>inventory_movements.ActorType</c>.</summary>
public enum InventoryActorType
{
    Admin = 1,
    Partner = 2,
    Customer = 3,
    System = 4
}
