using Dharma.PoojaSamagri.Application;

namespace Dharma.Unit.Tests;

public sealed class ShopAccessServiceTests
{
    private static readonly Guid OwnerA = Guid.NewGuid();
    private static readonly Guid OwnerB = Guid.NewGuid();
    private static readonly ShopSnapshot ShopA = new(Guid.NewGuid(), OwnerA, "Shop A", true, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
    private static readonly ShopSnapshot ShopB = new(Guid.NewGuid(), OwnerB, "Shop B", false, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    private readonly ShopAccessService service = new(new FakeShopStore(ShopA, ShopB));

    [Fact]
    public async Task Owner_GetsTheirOwnShop()
    {
        var shop = await service.GetOwnedShopAsync(OwnerA, ShopA.Id);

        Assert.NotNull(shop);
        Assert.Equal(("Shop A", true), (shop.Name, shop.IsActive));
    }

    [Fact]
    public async Task Owner_CannotGetAnotherOwnersShop()
    {
        Assert.Null(await service.GetOwnedShopAsync(OwnerA, ShopB.Id));
        Assert.Null(await service.GetOwnedShopAsync(OwnerB, ShopA.Id));
    }

    [Fact]
    public async Task MissingShop_AndEmptyUser_ReturnNothing()
    {
        Assert.Null(await service.GetOwnedShopAsync(OwnerA, Guid.NewGuid()));
        Assert.Null(await service.GetOwnedShopAsync(Guid.Empty, ShopA.Id));
    }

    [Fact]
    public async Task AdminList_IncludesInactiveShopsAndOwners()
    {
        var page = await service.ListShopsAsync(ShopListQuery.Create(1, 10));

        Assert.Equal(2, page.TotalCount);
        Assert.Contains(page.Items, s => s.Id == ShopB.Id && !s.IsActive && s.OwnerUserId == OwnerB);
    }

    [Fact]
    public async Task OwnedShops_AndOwnershipCount_CoverOnlyTheOwnersShops()
    {
        var owned = await service.ListOwnedShopsAsync(OwnerA);

        Assert.Equal([ShopA.Id], owned.Select(s => s.Id));
        Assert.Equal(1, await service.CountShopsOwnedByAsync(OwnerA));
        Assert.Equal(0, await service.CountShopsOwnedByAsync(Guid.NewGuid()));
        Assert.Empty(await service.ListOwnedShopsAsync(Guid.Empty));
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    public void ListQuery_RejectsInvalidPaging(int page, int pageSize)
    {
        var exception = Assert.Throws<ShopQueryException>(() => ShopListQuery.Create(page, pageSize));
        Assert.Equal(400, exception.Status);
    }

    private sealed class FakeShopStore(params ShopSnapshot[] shops) : IShopStore
    {
        public Task<ShopSnapshot?> GetShopAsync(Guid shopId, CancellationToken cancellationToken = default) =>
            Task.FromResult(shops.FirstOrDefault(s => s.Id == shopId));

        public Task<PagedResult<ShopSnapshot>> ListShopsAsync(ShopListQuery query, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PagedResult<ShopSnapshot>(shops.Skip(query.Skip).Take(query.PageSize).ToArray(), query.Page, query.PageSize, shops.Length));

        public Task<IReadOnlyList<ShopSnapshot>> ListShopsOwnedByAsync(Guid ownerUserId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ShopSnapshot>>(shops.Where(s => s.OwnerUserId == ownerUserId).ToArray());
    }
}
