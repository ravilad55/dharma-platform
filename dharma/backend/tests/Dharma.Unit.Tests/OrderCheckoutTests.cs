using Dharma.Order.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dharma.Unit.Tests;

public sealed class OrderCheckoutTests
{
    [Fact]
    public async Task Create_UsesRevalidatedDataCreatesPendingOrderAndClearsCart()
    {
        var customerId = Guid.NewGuid();
        var addressId = Guid.NewGuid();
        var product = new OrderProductSnapshotData(Guid.NewGuid(), "Brass Diya Set", "DIYA-001", 399m, 0m, 0m, "INR");
        var revalidation = new TestRevalidation(new RevalidatedCart(customerId, Guid.NewGuid(), Guid.NewGuid(), "INR", [new RevalidatedCartItem(Guid.NewGuid(), 2, product, 798m)], 798m, 0m, 0m, 798m));
        var store = new TestCheckoutStore(revalidation.Cart);
        var source = new TestAddressSource(new OrderAddressSnapshotData("Ravi Sharma", "+919876543210", "Flat 101", null, "Thane", "Maharashtra", "400601", "IN", null, null));

        var result = await Service(revalidation, source, store).CreateAsync(customerId, new CreateOrderRequest(addressId), "order-key-1", "request-1");

        Assert.Equal(Dharma.Order.Domain.OrderStatus.Pending, result.Status);
        Assert.Equal(798m, result.Total);
        Assert.Equal(product.Name, Assert.Single(store.Items).ProductNameSnapshot);
        Assert.Equal("Flat 101", store.Address!.AddressLine1);
        Assert.True(store.CartCleared);
        Assert.True(revalidation.UnderLockCalled);
    }

    [Fact]
    public async Task Create_RejectsMissingAddressAndInvalidIdempotencyKey()
    {
        var service = Service(new TestRevalidation(null), new TestAddressSource(null), new TestCheckoutStore(null));
        await Assert.ThrowsAsync<OrderCheckoutException>(() => service.CreateAsync(Guid.NewGuid(), new CreateOrderRequest(Guid.Empty), "key", "request-1"));
        await Assert.ThrowsAsync<OrderCheckoutException>(() => service.CreateAsync(Guid.NewGuid(), new CreateOrderRequest(Guid.NewGuid()), "", "request-1"));
    }

    /// <summary>1 to 250 visible ASCII characters without spaces and commas. Anything else is good only for an order that it created earlier.</summary>
    [Theory]
    [InlineData("a", true)]
    [InlineData("Order-Key_1:~!", true)]
    [InlineData("", false)]
    [InlineData(" ", false)]
    [InlineData("two words", false)]
    [InlineData("a,b", false)]
    [InlineData("tab\t", false)]
    [InlineData("\u00e9", false)]
    [InlineData("\u007f", false)]
    public void AKey_IsVisibleAscii(string key, bool valid) => Assert.Equal(valid, OrderCheckoutKey.IsValid(key));

    [Fact]
    public void AKey_HasAtMost250Characters()
    {
        Assert.True(OrderCheckoutKey.IsValid(new string('k', 250)));
        Assert.False(OrderCheckoutKey.IsValid(new string('k', 251)));
        Assert.False(OrderCheckoutKey.MayBeStored(new string('k', 251)));
        Assert.True(OrderCheckoutKey.MayBeStored("two words"));
    }

    private static OrderCheckoutService Service(TestRevalidation revalidation, TestAddressSource source, TestCheckoutStore store) => new(
        new ServiceCollection().AddSingleton<IOrderCartRevalidationService>(revalidation).AddSingleton<IOrderAddressSnapshotSource>(source).AddSingleton<IOrderCheckoutStore>(store)
            .AddSingleton<ITransactionBoundary>(new TestTransaction()).AddSingleton<IOrderInventory>(new TestStock()).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
        new TestLock(), TimeProvider.System, NullLogger<OrderCheckoutService>.Instance);

    private sealed class TestRevalidation(RevalidatedCart? cart) : IOrderCartRevalidationService
    {
        public RevalidatedCart? Cart => cart;
        public bool UnderLockCalled { get; private set; }
        public Task<RevalidatedCart> RevalidateAsync(Guid customerId, CancellationToken cancellationToken = default) => Task.FromResult(cart!);
        public Task<RevalidatedCart> RevalidateUnderCartLockAsync(Guid customerId, CancellationToken cancellationToken = default) { UnderLockCalled = true; return Task.FromResult(cart!); }
    }
    private sealed class TestAddressSource(OrderAddressSnapshotData? address) : IOrderAddressSnapshotSource { public Task<OrderAddressSnapshotData?> GetAsync(Guid customerId, Guid addressId, CancellationToken cancellationToken = default) => Task.FromResult(address); }
    private sealed class TestCheckoutStore(RevalidatedCart? cart) : IOrderCheckoutStore
    {
        public List<OrderItemSnapshot> Items { get; } = []; public OrderAddressSnapshot? Address { get; private set; } public bool CartCleared { get; private set; }
        public Task<LockedCart?> LockCartAsync(Guid customerId, CancellationToken cancellationToken) => Task.FromResult(cart is null ? null : new LockedCart(cart.CartId, customerId, cart.ShopId, cart.Items.Select(item => item.CartItemId).ToArray()));
        public Task<RecordedCheckout?> FindCheckoutAsync(Guid customerId, string key, CancellationToken cancellationToken) => Task.FromResult<RecordedCheckout?>(null);
        public Task<LockedOrderShop?> LockShopAsync(Guid shopId, CancellationToken cancellationToken) => Task.FromResult<LockedOrderShop?>(new LockedOrderShop(shopId, null, true));
        public Task InsertOrderAsync(NewOrder order, CancellationToken cancellationToken) { Items.AddRange(order.Lines.Select(line => line.Item)); Address = order.Address; return Task.CompletedTask; }
        public void StageCartConsumed(LockedCart cart, DateTimeOffset now) => CartCleared = true;
    }
    private sealed class TestStock : IOrderInventory
    {
        public Task<ReserveResult> ReserveAsync(OrderStockContext context, IReadOnlyCollection<OrderStockLine> lines, CancellationToken cancellationToken) => Task.FromResult(new ReserveResult([]));
        public Task<OrderStockState> GetStateAsync(Guid orderId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SettleResult> ReleaseAsync(OrderStockContext context, OrderStockReleaseReason reason, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SettleResult> DispatchAsync(OrderStockContext context, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
    private sealed class TestTransaction : ITransactionBoundary { public Task ExecuteAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken = default) => action(cancellationToken); public Task ExecuteAsync(Func<CancellationToken, Task> action, TransactionSettings settings, CancellationToken cancellationToken = default) => action(cancellationToken); }
    private sealed class TestLock : IDistributedLock { public Task<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan expiry, CancellationToken cancellationToken = default) => Task.FromResult<IAsyncDisposable?>(new Lease()); private sealed class Lease : IAsyncDisposable { public ValueTask DisposeAsync() => ValueTask.CompletedTask; } }
}
