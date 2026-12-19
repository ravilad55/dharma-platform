using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.Logging;

namespace Dharma.PoojaSamagri.Application;

/// <summary>Reserves, releases and dispatches the stock of orders (doc 28-B §4 to §7). See <see cref="IOrderInventory"/> for the rules of the transaction.</summary>
internal sealed partial class OrderInventoryService(IOrderInventoryStore store, ILogger<OrderInventoryService> logger) : IOrderInventory
{
    private static readonly SettleResult Nothing = new(0, 0);

    public async Task<ReserveResult> ReserveAsync(OrderStockContext context, IReadOnlyCollection<OrderStockLine> lines, CancellationToken cancellationToken)
    {
        RequireValid(context);
        RequireValid(lines);
        RequireOwnShop(context);

        var records = await store.GetRecordsAsync(context.OrderId, cancellationToken);
        var state = StateOf(context.OrderId, context.ShopId, records);
        if (state != OrderStockState.None)
            throw new InvalidOperationException($"Order {context.OrderId} was reserved before; its stock is {state}.");
        // A line left out would stay unreserved for ever, and the order would count as corrupt.
        if (records.Lines.Count != lines.Count || !records.Lines.ToHashSet().SetEquals(lines))
            throw new InvalidOperationException($"The lines to reserve are not the lines of order {context.OrderId}.");

        var shops = await store.GetProductShopsAsync(lines.Select(line => line.ProductId).ToArray(), cancellationToken);
        if (lines.FirstOrDefault(line => !shops.TryGetValue(line.ProductId, out var shop) || shop != context.ShopId) is { } foreign)
            throw new InvalidOperationException($"Product {foreign.ProductId} does not belong to the shop of order {context.OrderId}.");

        var key = InventoryOrderRequest.ReserveKey(context.OrderId);
        var refused = new List<OrderStockRefusalLine>();
        var entries = new List<OrderStockEntry>(lines.Count);
        foreach (var line in InLockOrder(lines))
        {
            var inventory = await store.LockInventoryAsync(line.ProductId, cancellationToken);
            var decision = InventoryStock.Reserve(inventory?.Balance, line.Quantity);
            if (decision.Change is { } change)
                entries.Add(Entry(context, line, inventory!, change, key));
            else
                refused.Add(new OrderStockRefusalLine(line.ProductId,
                    decision.Refusal == StockRefusal.NotConfigured ? OrderStockRefusal.NotConfigured : OrderStockRefusal.Insufficient,
                    inventory?.Balance.Available ?? 0));
        }
        // Nothing has been staged yet, so a refusal leaves nothing behind, whatever the caller does with the transaction.
        if (refused.Count == 0) store.Stage(context, entries);
        return new ReserveResult(refused);
    }

    public async Task<OrderStockState> GetStateAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var shopId = store.RequireOrderLocks(orderId);
        return StateOf(orderId, shopId, await store.GetRecordsAsync(orderId, cancellationToken));
    }

    public async Task<SettleResult> ReleaseAsync(OrderStockContext context, OrderStockReleaseReason reason, CancellationToken cancellationToken)
    {
        var code = reason switch
        {
            OrderStockReleaseReason.OrderCancelled => InventoryReasons.OrderCancelled,
            OrderStockReleaseReason.ReservationExpired => InventoryReasons.ReservationExpired,
            _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown release reason.")
        };
        RequireValid(context);
        RequireOwnShop(context);
        var records = await store.GetRecordsAsync(context.OrderId, cancellationToken);
        return StateOf(context.OrderId, context.ShopId, records) switch
        {
            OrderStockState.None or OrderStockState.Released => Nothing,
            OrderStockState.Held => await SettleAsync(context, records.Reservations, (balance, quantity) => InventoryStock.Release(balance, quantity, code), cancellationToken),
            var state => throw new InvalidOperationException($"The stock of order {context.OrderId} is {state} and cannot be released.")
        };
    }

    public async Task<SettleResult> DispatchAsync(OrderStockContext context, CancellationToken cancellationToken)
    {
        RequireValid(context);
        RequireOwnShop(context);
        var records = await store.GetRecordsAsync(context.OrderId, cancellationToken);
        var state = StateOf(context.OrderId, context.ShopId, records);
        return state == OrderStockState.Held
            ? await SettleAsync(context, records.Reservations, InventoryStock.Dispatch, cancellationToken)
            : throw new InvalidOperationException($"The stock of order {context.OrderId} is {state} and cannot be dispatched.");
    }

    private async Task<SettleResult> SettleAsync(OrderStockContext context, IReadOnlyList<OrderStockLine> reservations, Func<StockBalance, int, StockChange> settle, CancellationToken cancellationToken)
    {
        var key = InventoryOrderRequest.SettleKey(context.OrderId);
        var entries = new List<OrderStockEntry>(reservations.Count);
        foreach (var line in InLockOrder(reservations))
        {
            var inventory = await store.LockInventoryAsync(line.ProductId, cancellationToken);
            if (inventory is null || inventory.Balance.Reserved < line.Quantity)
                throw Corrupt(context.OrderId, $"product {line.ProductId} has fewer units reserved than the order holds");
            entries.Add(Entry(context, line, inventory, settle(inventory.Balance, line.Quantity), key));
        }
        store.Stage(context, entries);
        return new SettleResult(entries.Count, entries.Sum(entry => entry.Line.Quantity));
    }

    private static OrderStockEntry Entry(OrderStockContext context, OrderStockLine line, LockedInventory inventory, StockChange change, string key)
    {
        var (version, occurred) = (inventory.VersionUtc, EntityVersion.Truncate(context.OccurredAtUtc));
        // The version is what a staff form compares. It changes only with the units on hand, and then equals the time of the entry, as for staff.
        if (change.OnHandDelta != 0) version = occurred = EntityVersion.Next(version, occurred);
        return new OrderStockEntry(line, change, checked(inventory.LastMovementNumber + 1), version, occurred, key,
            InventoryOrderRequest.Fingerprint(change.Type, context.OrderId, line.ProductId, line.Quantity));
    }

    /// <summary>Every order locks its products in this order, whatever the order of its lines, so two orders cannot wait for each other.</summary>
    private static IEnumerable<OrderStockLine> InLockOrder(IEnumerable<OrderStockLine> lines) => lines.OrderBy(line => line.ProductId);

    private OrderStockState StateOf(Guid orderId, Guid shopId, OrderStockRecords records) =>
        OrderStockLedger.TryGetState(shopId, records, out var state, out var problem) ? state : throw Corrupt(orderId, problem);

    private OrderStockCorruptException Corrupt(Guid orderId, string problem)
    {
        LogCorrupt(logger, orderId, problem);
        return new OrderStockCorruptException($"The stock records of order {orderId} are inconsistent: {problem}.");
    }

    private void RequireOwnShop(OrderStockContext context)
    {
        if (store.RequireOrderLocks(context.OrderId) != context.ShopId)
            throw new InvalidOperationException($"Shop {context.ShopId} is not the shop of order {context.OrderId}.");
    }

    private static void RequireValid(OrderStockContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(context.Actor);
        if (!Enum.IsDefined(context.Actor.Type) || (context.Actor.Type == OrderStockActorType.System) != (context.Actor.UserId is null) || context.Actor.UserId == Guid.Empty)
            throw new ArgumentException("Every actor but the system is a user.", nameof(context));
        if (string.IsNullOrWhiteSpace(context.CorrelationId) || context.CorrelationId.Length > InventoryRules.CorrelationIdMaxLength)
            throw new ArgumentException($"A correlation id has 1 to {InventoryRules.CorrelationIdMaxLength} characters.", nameof(context));
    }

    private static void RequireValid(IReadOnlyCollection<OrderStockLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count == 0) throw new ArgumentException("An order has at least one line.", nameof(lines));
        if (lines.Any(line => line is null || line.OrderItemId == Guid.Empty || line.ProductId == Guid.Empty || !InventoryRules.IsValidUnitCount(line.Quantity)))
            throw new ArgumentException($"Every line names an order line, a product and 1 to {InventoryRules.MaxQuantity} units.", nameof(lines));
        if (lines.DistinctBy(line => line.OrderItemId).Count() != lines.Count || lines.DistinctBy(line => line.ProductId).Count() != lines.Count)
            throw new ArgumentException("An order reserves each line and each product once.", nameof(lines));
    }

    [LoggerMessage(EventId = 3111, Level = LogLevel.Error, Message = "The stock records of order {OrderId} are inconsistent: {Problem}. Nothing was changed.")]
    private static partial void LogCorrupt(ILogger logger, Guid orderId, string problem);
}
