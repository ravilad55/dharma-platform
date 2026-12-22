using Dharma.Order.Application;
using Dharma.Order.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Unit.Tests;

/// <summary>Filters, paging and access of the staff order list and summary (doc 28 §10.4), without a database.</summary>
public sealed class StaffOrderQueryTests
{
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Shop = Guid.NewGuid();

    [Fact]
    public void AnEmptyFilter_SelectsEverything()
    {
        foreach (var filter in new[] { StaffOrderFilter.Create(), StaffOrderFilter.Create("  ", ["", null, " , "], " ", "", " ") })
        {
            Assert.Null(filter.Search);
            Assert.Empty(filter.Statuses);
            Assert.Null(filter.From);
            Assert.Null(filter.To);
            Assert.Null(filter.ShopId);
        }
    }

    [Fact]
    public void Statuses_AreNumbers_SeparatedByCommasOrRepeated_EachOnce()
    {
        var filter = StaffOrderFilter.Create(statuses: ["5, 1", "1", "7"]);
        Assert.Equal([OrderStatus.Pending, OrderStatus.OutForDelivery, OrderStatus.Cancelled], filter.Statuses);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("8")]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData("1.0")]
    [InlineData("Pending")]
    [InlineData("99999999999")]
    [InlineData("1,oops")]
    public void AnUnknownStatus_IsRefused(string status) => AssertRefused(["status"], () => StaffOrderFilter.Create(statuses: [status]));

    [Theory]
    [InlineData("%")]
    [InlineData("DRM_1")]
    [InlineData("DRM 1")]
    [InlineData("+919812345678")]
    [InlineData("a@example.com")]
    [InlineData("DRM-1\\")]
    [InlineData("DRM-1\nX")]
    [InlineData("012345678901234567890123456789012")]
    public void ASearchThatCannotBeAnOrderNumber_IsRefused_WithoutRepeatingIt(string search)
    {
        var refusal = AssertRefused(["search"], () => StaffOrderFilter.Create(search));
        Assert.DoesNotContain(search, $"{refusal.Message} {string.Join(" ", refusal.Errors!["search"])}", StringComparison.Ordinal);
    }

    [Fact]
    public void ASearch_IsTrimmed_AndMayBeAWholeOrderNumber() =>
        Assert.Equal("DRM-0123456789abcdef0123456789ab", StaffOrderFilter.Create("  DRM-0123456789abcdef0123456789ab ").Search);

    [Fact]
    public void Times_AreExactMoments_InUtc()
    {
        var filter = StaffOrderFilter.Create(from: "2026-12-16T00:00:00+05:30", to: "2026-12-17T00:00Z");
        Assert.Equal((new DateTimeOffset(2026, 12, 15, 18, 30, 0, TimeSpan.Zero), TimeSpan.Zero), (filter.From!.Value, filter.From.Value.Offset));
        Assert.Equal(new DateTimeOffset(2026, 12, 17, 0, 0, 0, TimeSpan.Zero), filter.To);
    }

    [Theory]
    [InlineData("2026-12-16")]
    [InlineData("2026-12-16T00:00:00")]
    [InlineData("2026-02-30T00:00:00Z")]
    [InlineData("yesterday")]
    public void ATimeWithoutAnOffset_OrThatDoesNotExist_IsRefused(string time)
    {
        AssertRefused(["from"], () => StaffOrderFilter.Create(from: time));
        AssertRefused(["to"], () => StaffOrderFilter.Create(to: time));
    }

    [Theory]
    [InlineData("2026-12-16T00:00:00Z", "2026-12-16T00:00:00Z")]
    [InlineData("2026-12-16T00:00:00Z", "2026-12-16T05:00:00+05:30")]
    public void TheEnd_MustBeLaterThanTheStart(string from, string to) => AssertRefused(["to"], () => StaffOrderFilter.Create(from: from, to: to));

    [Fact]
    public void EveryInvalidField_IsNamedAtOnce() =>
        AssertRefused(["from", "search", "shopId", "status", "to"], () => StaffOrderFilter.Create("%", ["x"], "x", "x", "x"));

    [Theory]
    [InlineData(0, 20)]
    [InlineData(-1, 20)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    [InlineData(int.MaxValue, 100)]
    [InlineData(42_949_674, 100)]
    public void InvalidPages_AreRefused(int page, int pageSize)
    {
        var refusal = Assert.Throws<OrderActionException>(() => StaffOrderListQuery.Create(StaffOrderFilter.Create(), page, pageSize));
        Assert.Equal((StaffOrderFilter.InvalidCode, 400), (refusal.Code, refusal.Status));
    }

    [Fact]
    public void TheOffset_IsComputedFromThePage() => Assert.Equal(50, StaffOrderListQuery.Create(StaffOrderFilter.Create(), 3, 25).Skip);

    [Fact]
    public async Task AnAdministrator_ReadsEveryShop_OrTheOneOfTheFilter()
    {
        var store = new Store();
        var service = new StaffOrderQueryService(store);
        await service.ListAsync(OrderActionAccess.Administrator(Actor(Owner)), StaffOrderListQuery.Create(StaffOrderFilter.Create()));
        await service.SummarizeAsync(OrderActionAccess.Administrator(Actor(Owner)), StaffOrderFilter.Create(shopId: Shop.ToString()));
        Assert.Equal([null, Shop], store.Scopes);
    }

    [Fact]
    public async Task AnOwner_ReadsOnlyTheShopOfTheRoute_WhateverTheFilterSays()
    {
        var store = new Store();
        var service = new StaffOrderQueryService(store);
        var foreign = StaffOrderFilter.Create(shopId: Guid.NewGuid().ToString());
        await service.ListAsync(OrderActionAccess.ShopOwner(Actor(Owner), Shop), StaffOrderListQuery.Create(foreign));
        await service.SummarizeAsync(OrderActionAccess.ShopOwner(Actor(Owner), Shop), foreign);
        Assert.Equal([Shop, Shop], store.Scopes);
    }

    [Fact]
    public async Task AnotherOwner_AnUnknownShop_ADharmaShop_AndACustomer_ReadNothing()
    {
        var store = new Store();
        var service = new StaffOrderQueryService(store);
        var query = StaffOrderListQuery.Create(StaffOrderFilter.Create());
        foreach (var access in new[]
        {
            OrderActionAccess.ShopOwner(Actor(Guid.NewGuid()), Shop), OrderActionAccess.ShopOwner(Actor(Owner), Guid.NewGuid()), OrderActionAccess.ShopOwner(Actor(Owner), Store.DharmaShop)
        })
        {
            foreach (var read in new Func<Task>[] { () => service.ListAsync(access, query), () => service.SummarizeAsync(access, query.Filter) })
            {
                var refusal = await Assert.ThrowsAsync<OrderActionException>(read);
                Assert.Equal(("shop_not_found", 404), (refusal.Code, refusal.Status));
            }
        }
        await Assert.ThrowsAsync<ArgumentException>(() => service.ListAsync(OrderActionAccess.Customer(Actor(Owner)), query));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SummarizeAsync(OrderActionAccess.Customer(Actor(Owner)), query.Filter));
        Assert.Empty(store.Scopes);
    }

    [Fact]
    public async Task TheSummary_NamesEveryStatusOnce_InTheOrderOfTheLifeCycle()
    {
        var summary = await new StaffOrderQueryService(new Store()).SummarizeAsync(OrderActionAccess.Administrator(Actor(Owner)), StaffOrderFilter.Create());
        Assert.Equal(5, summary.TotalCount);
        Assert.Equal([1, 2, 3, 4, 5, 6, 7], summary.Statuses.Select(count => (int)count.Status));
        Assert.Equal([3, 0, 0, 0, 0, 0, 2], summary.Statuses.Select(count => count.Count));
    }

    [Fact]
    public void ALoggedOrder_DoesNotShowTheCustomer()
    {
        var order = new StaffOrderDto(Guid.NewGuid(), "DRM-1", Shop, OrderStatus.Pending, "o1", 1, 1, "INR", default, default, [], [], "Shop", 0, 0, 0, null,
            new StaffOrderDeliveryDto("Ravindra Doorstep", "+919812345678", "42 Hidden Lotus Lane", "Near the temple", "Pune", "MH", "411001", "IN"));
        foreach (var secret in new[] { "Ravindra", "9812345678", "Lotus", "temple", "Pune", "411001" })
            Assert.DoesNotContain(secret, $"{order} {order.Delivery}", StringComparison.Ordinal);
    }

    private static AuditActor Actor(Guid user) => new(user, Guid.NewGuid(), "test");

    private static OrderActionException AssertRefused(string[] fields, Func<StaffOrderFilter> create)
    {
        var refusal = Assert.Throws<OrderActionException>(create);
        Assert.Equal((StaffOrderFilter.InvalidCode, 400, false), (refusal.Code, refusal.Status, refusal.Audited));
        Assert.Equal(fields, refusal.Errors!.Keys.Order(StringComparer.Ordinal));
        return refusal;
    }

    private sealed class Store : IStaffOrderReadStore
    {
        public static readonly Guid DharmaShop = Guid.NewGuid();
        public List<Guid?> Scopes { get; } = [];

        public Task<StaffOrderDto?> GetAsync(Guid orderId, Guid? shopId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<(bool Exists, Guid? OwnerUserId)> GetShopOwnerAsync(Guid shopId, CancellationToken cancellationToken) =>
            Task.FromResult(shopId == Shop ? (true, (Guid?)Owner) : (shopId == DharmaShop, null));

        public Task<(IReadOnlyList<StaffOrderListItemDto> Items, int TotalCount)> ListAsync(StaffOrderListQuery query, Guid? shopId, CancellationToken cancellationToken)
        {
            Scopes.Add(shopId);
            return Task.FromResult<(IReadOnlyList<StaffOrderListItemDto>, int)>(([], 0));
        }

        public Task<IReadOnlyDictionary<OrderStatus, int>> CountByStatusAsync(StaffOrderFilter filter, Guid? shopId, CancellationToken cancellationToken)
        {
            Scopes.Add(shopId);
            return Task.FromResult<IReadOnlyDictionary<OrderStatus, int>>(new Dictionary<OrderStatus, int> { [OrderStatus.Cancelled] = 2, [OrderStatus.Pending] = 3 });
        }
    }
}
