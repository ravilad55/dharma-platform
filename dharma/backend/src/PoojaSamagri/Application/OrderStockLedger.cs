using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.PoojaSamagri.Application;

/// <summary>Derives the state of an order's stock from its append-only records (doc 28-B §4). Only calculates.</summary>
internal static class OrderStockLedger
{
    /// <summary>False if the records contradict each other; <paramref name="problem"/> then says how.</summary>
    public static bool TryGetState(Guid shopId, OrderStockRecords records, out OrderStockState state, out string problem)
    {
        state = OrderStockState.None;
        problem = string.Empty;
        var (lines, reservations, movements) = records;
        if (reservations.Count == 0)
            return movements.Count == 0 || Fail("there are stock movements without a reservation", out problem);
        if (reservations.Count != lines.Count || !lines.ToHashSet().SetEquals(reservations))
            return Fail("the reservations are not those of the order lines", out problem);
        if (movements.ExceptBy(reservations.Select(reservation => reservation.ProductId), movement => movement.ProductId).Any())
            return Fail("there is a movement for a product without a reservation", out problem);

        var byProduct = movements.ToLookup(movement => movement.ProductId);
        var states = new HashSet<OrderStockState>();
        foreach (var reservation in reservations)
        {
            var own = byProduct[reservation.ProductId].ToArray();
            if (own.Any(movement => movement.Quantity != reservation.Quantity || movement.ShopId != shopId))
                return Fail($"a movement of product {reservation.ProductId} does not fit its reservation", out problem);
            if (own.Count(movement => movement.Type == InventoryMovementType.Reserved) != 1)
                return Fail($"product {reservation.ProductId} does not have exactly one Reserved movement", out problem);
            switch (own.Where(movement => movement.Type != InventoryMovementType.Reserved).ToArray())
            {
                case []: states.Add(OrderStockState.Held); break;
                case [{ Type: InventoryMovementType.Released }]: states.Add(OrderStockState.Released); break;
                case [{ Type: InventoryMovementType.Dispatched }]: states.Add(OrderStockState.Dispatched); break;
                default: return Fail($"the reservation of product {reservation.ProductId} has several outcomes", out problem);
            }
        }
        if (states.Count != 1) return Fail("its lines have different states", out problem);
        state = states.Single();
        return true;
    }

    private static bool Fail(string reason, out string problem)
    {
        problem = reason;
        return false;
    }
}
