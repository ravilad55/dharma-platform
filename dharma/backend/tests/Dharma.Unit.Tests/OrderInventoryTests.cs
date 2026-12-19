using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using static Dharma.PoojaSamagri.Domain.InventoryMovementType;

namespace Dharma.Unit.Tests;

/// <summary>
/// The rules for the stock of orders that need no database (28-stage-b-reservation-design.md §4, §6.1, §7.4). Locks, transactions and races
/// are tested against MySQL in OrderInventoryMySqlTests.
/// </summary>
public sealed class OrderInventoryTests
{
    private const int Max = InventoryRules.MaxQuantity;
    private static readonly Guid Shop = Guid.NewGuid();
    private static readonly Guid P1 = Guid.NewGuid();
    private static readonly Guid P2 = Guid.NewGuid();
    private static readonly OrderStockLine L1 = new(Guid.NewGuid(), P1, 3);
    private static readonly OrderStockLine L2 = new(Guid.NewGuid(), P2, 1);

    // ---- calculations ----

    [Theory]
    [InlineData(12, 5, 1)]
    [InlineData(12, 5, 7)]
    [InlineData(Max, 0, Max)]
    public void Reserve_MovesUnitsFromAvailableToReserved(int onHand, int reserved, int quantity)
    {
        var change = InventoryStock.Reserve(new StockBalance(onHand, reserved), quantity).Change!;
        Assert.Equal((Reserved, (string?)null, 0, quantity), (change.Type, change.ReasonCode, change.OnHandDelta, change.ReservedDelta));
        Assert.Equal(new StockBalance(onHand, reserved + quantity), change.After);
        Assert.Equal(change.Before.Available - quantity, change.After.Available);
    }

    [Fact]
    public void Reserve_RefusesMoreThanIsAvailable_AndAProductWithoutInventory()
    {
        Assert.Equal((StockRefusal?)StockRefusal.QuantityExceedsStock, InventoryStock.Reserve(new StockBalance(12, 5), 8).Refusal);
        Assert.Equal((StockRefusal?)StockRefusal.QuantityExceedsStock, InventoryStock.Reserve(new StockBalance(0, 0), 1).Refusal);
        Assert.Equal((StockRefusal?)StockRefusal.NotConfigured, InventoryStock.Reserve(null, 1).Refusal);
    }

    [Fact]
    public void Release_ReversesAReservation()
    {
        var change = InventoryStock.Release(new StockBalance(12, 5), 5, InventoryReasons.OrderCancelled);
        Assert.Equal((Released, "order_cancelled", 0, -5), (change.Type, change.ReasonCode!, change.OnHandDelta, change.ReservedDelta));
        Assert.Equal(new StockBalance(12, 0), change.After);
        Assert.Equal("reservation_expired", InventoryStock.Release(new StockBalance(12, 5), 1, InventoryReasons.ReservationExpired).ReasonCode);
    }

    [Fact]
    public void Dispatch_LowersOnHandAndReserved_SoAvailableStays()
    {
        var change = InventoryStock.Dispatch(new StockBalance(12, 5), 4);
        Assert.Equal((Dispatched, (string?)null, -4, -4), (change.Type, change.ReasonCode, change.OnHandDelta, change.ReservedDelta));
        Assert.Equal((new StockBalance(8, 1), change.Before.Available), (change.After, change.After.Available));
    }

    [Fact]
    public void AnImpossibleQuantityOrReason_IsAnError()
    {
        var stock = new StockBalance(12, 5);
        foreach (var quantity in new[] { 0, -1, Max + 1 })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => InventoryStock.Reserve(stock, quantity));
            Assert.Throws<ArgumentOutOfRangeException>(() => InventoryStock.Release(stock, quantity, InventoryReasons.OrderCancelled));
            Assert.Throws<ArgumentOutOfRangeException>(() => InventoryStock.Dispatch(stock, quantity));
        }
        // More than is reserved, although enough is on hand.
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryStock.Release(stock, 6, InventoryReasons.OrderCancelled));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryStock.Dispatch(stock, 6));
        Assert.Throws<ArgumentException>(() => InventoryStock.Release(stock, 1, InventoryReasons.Other));
    }

    [Fact]
    public void StaffCannotChooseTheReasonsOfOrders()
    {
        foreach (var allowed in new[] { InventoryReasons.ForAdjustment(1), InventoryReasons.ForAdjustment(-1), InventoryReasons.ForWriteOff(Damage), InventoryReasons.ForWriteOff(Wastage) })
            Assert.Empty(allowed.Intersect(InventoryReasons.ForRelease));
        Assert.All(InventoryReasons.ForRelease, reason => Assert.InRange(reason.Length, 1, InventoryRules.ReasonCodeMaxLength));
    }

    // ---- keys ----

    /// <summary>The expected fingerprints were calculated outside this code base.</summary>
    [Fact]
    public void KeysAndFingerprints_AreStable()
    {
        var order = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var product = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        Assert.Equal("order:11111111222233334444555555555555:reserve", InventoryOrderRequest.ReserveKey(order));
        Assert.Equal("order:11111111222233334444555555555555:settle", InventoryOrderRequest.SettleKey(order));
        Assert.Equal("aa6aba2087e2868e60eb6a20db3cc90bf888439aa745afbcc2ac662f7cae6ad6", InventoryOrderRequest.Fingerprint(Reserved, order, product, 3));
        Assert.Equal("ac902751abdbe8a15d5cc911700f0b5f26c53b8f67e626ce4b6cf416004348b5", InventoryOrderRequest.Fingerprint(Released, order, product, 3));
        Assert.Equal("ffc78aa42315b4df081a66744e58d5a5f715ae78451a19345f7cbabc3effce01", InventoryOrderRequest.Fingerprint(Dispatched, order, product, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryOrderRequest.Fingerprint(Receipt, order, product, 3));
    }

    // ---- state ----

    [Fact]
    public void TheState_FollowsFromTheLedger()
    {
        Assert.Equal(OrderStockState.None, StateOf([], []));
        Assert.Equal(OrderStockState.Held, StateOf([L1, L2], [M(L1, Reserved), M(L2, Reserved)]));
        Assert.Equal(OrderStockState.Released, StateOf([L2, L1], [M(L1, Released), M(L2, Reserved), M(L1, Reserved), M(L2, Released)]));
        Assert.Equal(OrderStockState.Dispatched, StateOf([L1, L2], [M(L1, Reserved), M(L2, Reserved), M(L1, Dispatched), M(L2, Dispatched)]));
    }

    [Fact]
    public void ContradictoryRecords_HaveNoState()
    {
        OrderStockMovement[] held = [M(L1, Reserved), M(L2, Reserved)];
        AssertCorrupt([], [M(L1, Reserved)]);
        AssertCorrupt([L1], [M(L1, Reserved)]);
        AssertCorrupt([L1, L2 with { Quantity = 2 }], held);
        AssertCorrupt([L1, L2 with { OrderItemId = Guid.NewGuid() }], held);
        AssertCorrupt([L1, L2], []);
        AssertCorrupt([L1, L2], [M(L1, Reserved)]);
        AssertCorrupt([L1, L2], [.. held, M(L1, Reserved)]);
        AssertCorrupt([L1, L2], [M(L1, Reserved), M(L2, Released)]);
        AssertCorrupt([L1, L2], [.. held, M(L1, Released)]);
        AssertCorrupt([L1, L2], [.. held, M(L1, Released), M(L2, Dispatched)]);
        AssertCorrupt([L1, L2], [.. held, M(L1, Released), M(L1, Dispatched), M(L2, Released)]);
        AssertCorrupt([L1, L2], [.. held, M(L1, Receipt)]);
        AssertCorrupt([L1, L2], [M(L1, Reserved), M(L2, Reserved) with { Quantity = 9 }]);
        AssertCorrupt([L1, L2], [M(L1, Reserved), M(L2, Reserved) with { ShopId = Guid.NewGuid() }]);
        AssertCorrupt([L1, L2], [.. held, M(L1, Reserved) with { ProductId = Guid.NewGuid() }]);
    }

    // ---- input ----

    /// <summary>Invalid input is refused before the store is asked for anything.</summary>
    [Fact]
    public async Task InvalidInput_IsRefusedFirst()
    {
        var service = new OrderInventoryService(new UntouchedStore(), NullLogger<OrderInventoryService>.Instance);
        var context = new OrderStockContext(Guid.NewGuid(), Shop, new OrderStockActor(OrderStockActorType.System, null), "c", DateTimeOffset.UtcNow);
        OrderStockLine[][] invalid =
        [
            [], [L1, null!], [L1, L1], [L1, L2 with { ProductId = P1 }], [L1, L2 with { OrderItemId = L1.OrderItemId }], [L1 with { Quantity = 0 }], [L1 with { Quantity = -1 }],
            [L1 with { Quantity = Max + 1 }], [L1 with { ProductId = Guid.Empty }], [L1 with { OrderItemId = Guid.Empty }]
        ];
        foreach (var lines in invalid) await Assert.ThrowsAsync<ArgumentException>(() => service.ReserveAsync(context, lines, default));

        OrderStockContext[] contexts =
        [
            context with { Actor = new OrderStockActor(OrderStockActorType.System, Guid.NewGuid()) }, context with { Actor = new OrderStockActor(OrderStockActorType.Admin, null) },
            context with { Actor = new OrderStockActor(OrderStockActorType.Customer, Guid.Empty) }, context with { Actor = new OrderStockActor((OrderStockActorType)9, Guid.NewGuid()) },
            context with { CorrelationId = " " }, context with { CorrelationId = new string('c', InventoryRules.CorrelationIdMaxLength + 1) }
        ];
        foreach (var wrong in contexts)
        {
            await Assert.ThrowsAsync<ArgumentException>(() => service.ReserveAsync(wrong, [L1], default));
            await Assert.ThrowsAsync<ArgumentException>(() => service.ReleaseAsync(wrong, OrderStockReleaseReason.OrderCancelled, default));
            await Assert.ThrowsAsync<ArgumentException>(() => service.DispatchAsync(wrong, default));
        }
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.ReleaseAsync(context, (OrderStockReleaseReason)9, default));
    }

    private static OrderStockMovement M(OrderStockLine line, InventoryMovementType type) => new(line.ProductId, Shop, type, line.Quantity);

    private static OrderStockState StateOf(OrderStockLine[] reservations, OrderStockMovement[] movements)
    {
        Assert.True(OrderStockLedger.TryGetState(Shop, new OrderStockRecords([L1, L2], reservations, movements), out var state, out var problem), problem);
        return state;
    }

    private static void AssertCorrupt(OrderStockLine[] reservations, OrderStockMovement[] movements)
    {
        Assert.False(OrderStockLedger.TryGetState(Shop, new OrderStockRecords([L1, L2], reservations, movements), out _, out var problem));
        Assert.NotEmpty(problem);
    }

    /// <summary>Not a substitute for the database: it only proves that nothing was asked of it.</summary>
    private sealed class UntouchedStore : IOrderInventoryStore
    {
        public Guid RequireOrderLocks(Guid orderId) => throw new NotSupportedException();
        public Task<OrderStockRecords> GetRecordsAsync(Guid orderId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, Guid>> GetProductShopsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<LockedInventory?> LockInventoryAsync(Guid productId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void Stage(OrderStockContext context, IReadOnlyList<OrderStockEntry> entries) => throw new NotSupportedException();
    }
}
